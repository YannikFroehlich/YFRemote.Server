package com.yfremote.android.remote

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.ConnectivityManager
import android.net.Network
import android.os.BatteryManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import com.yfremote.android.R
import com.yfremote.android.SetupActivity
import com.yfremote.android.media.MediaAccessListener
import com.yfremote.android.server.ClipboardBridge
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.security.MessageDigest
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference

// Dauerhafte Hintergrundverbindung zu genau einem in den App-Einstellungen gewaehlten PC:
// darueber laufen Zwischenablage, Handy-Benachrichtigungen (MediaAccessListener), Akkustand und
// "Geraet klingeln lassen". Eine dauerhafte Benachrichtigung zeigt jederzeit klar an, mit welchem
// PC das Handy gerade verbunden ist. Das Oeffnen eines anderen PCs unter "Steuern" aendert diesen
// Sync-PC nicht.
// ponytail: dataSync wie die uebrigen Dienste; ab targetSdk 35 begrenzt Android ihn auf 6 h am Tag,
// dann auf connectedDevice (mit CHANGE_NETWORK_STATE) umstellen.
class RingListenerService : Service() {

    enum class ConnectionState {
        DISABLED,
        NO_DEVICE,
        CONNECTING,
        CONNECTED,
        AUTH_REQUIRED,
    }

    data class Status(
        val state: ConnectionState,
        val deviceUrl: String? = null,
        val deviceName: String? = null,
    )

    private val main = Handler(Looper.getMainLooper())
    private var socket: WebSocket? = null
    private var generation = 0

    // Akkustand fuer das YFRemote-Fenster am gewaehlten PC; ACTION_BATTERY_CHANGED kommt auch bei
    // jeder Temperaturaenderung, gesendet wird nur ein neuer Stand.
    @Volatile
    private var battery: JSONObject? = null
    private val batteryReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            val level = intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
            val scale = intent.getIntExtra(BatteryManager.EXTRA_SCALE, 100)
            if (level < 0 || scale <= 0) return
            val status = intent.getIntExtra(BatteryManager.EXTRA_STATUS, -1)
            val message = JSONObject()
                .put("type", "phoneStatus")
                .put("batteryLevel", level * 100 / scale)
                .put("charging", status == BatteryManager.BATTERY_STATUS_CHARGING || status == BatteryManager.BATTERY_STATUS_FULL)
            if (message.toString() == battery?.toString()) return
            battery = message
            broadcast(message)
        }
    }

    // Im Tiefschlaf steht die Wartezeit bis zum naechsten Versuch still. Ohne das fehlte nach dem Aufwachen
    // oder zurueck im WLAN bis zu eine Minute lang alles vom PC.
    private val screenOnReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) = reconnectNow()
    }
    private val networkCallback = object : ConnectivityManager.NetworkCallback() {
        override fun onAvailable(network: Network) {
            main.post { reconnectNow() }
        }
    }

    /** Wartet die Verbindung gerade auf den naechsten Versuch, dann jetzt. */
    private fun reconnectNow() {
        if (socket == null && liveStatus.state == ConnectionState.CONNECTING) onStartCommand(null, 0, 0)
    }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        registerReceiver(batteryReceiver, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        registerReceiver(screenOnReceiver, IntentFilter(Intent.ACTION_SCREEN_ON))
        getSystemService(ConnectivityManager::class.java).registerDefaultNetworkCallback(networkCallback)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        // "Stoppen" in der Benachrichtigung: wie "Verbindung ausschalten" in der App, bleibt also auch nach einem Neustart aus.
        if (intent?.action == ACTION_STOP) setEnabled(this, false)
        if (!isEnabled(this)) {
            updateStatus(Status(ConnectionState.DISABLED))
            stopSelf()
            return START_NOT_STICKY
        }
        instance = this
        closeSocket()

        val devices = RemoteDevices(this)
        val device = resolveAndPersistTarget(this, devices)
        val token = device?.let { devices.token(it.url) }
        updateStatus(
            when {
                device == null -> Status(ConnectionState.NO_DEVICE)
                token == null -> Status(ConnectionState.AUTH_REQUIRED, device.url, device.name)
                else -> Status(ConnectionState.CONNECTING, device.url, device.name)
            },
        )

        val notification = notification(liveStatus)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }

        if (device != null && token != null) {
            connect(device, token, 0)
        }
        return START_STICKY
    }

    override fun onDestroy() {
        if (instance === this) instance = null
        updateStatus(Status(ConnectionState.DISABLED))
        unregisterReceiver(batteryReceiver)
        unregisterReceiver(screenOnReceiver)
        getSystemService(ConnectivityManager::class.java).unregisterNetworkCallback(networkCallback)
        closeSocket()
        stopForeground(STOP_FOREGROUND_REMOVE)
        super.onDestroy()
    }

    private fun closeSocket() {
        generation++
        main.removeCallbacksAndMessages(null)
        socket?.close(1000, null)
        socket = null
    }

    private fun connect(device: RemoteDevice, token: String, attempt: Int) {
        val current = generation
        val ws = RemoteClient(device, token).listen(
            object : WebSocketListener() {
                private var opened = false

                override fun onOpen(webSocket: WebSocket, response: Response) {
                    opened = true
                    main.post {
                        if (current != generation) return@post
                        updateStatus(Status(ConnectionState.CONNECTED, device.url, device.name))
                        updateNotification()
                    }
                    battery?.let { webSocket.send(it.toString()) }
                    if (syncsClipboard(this@RingListenerService)) {
                        // Erst Liegengebliebenes an den PC, dann nachholen, was dort kopiert wurde ("catchUp") -
                        // andersherum ueberschriebe der PC das am Handy Kopierte.
                        clipboardQueue.execute {
                            sendOutgoing(applicationContext)
                            webSocket.send(
                                JSONObject().put("type", "clipboardSync").put("enabled", true).put("catchUp", true).toString(),
                            )
                        }
                    }
                }

                override fun onMessage(webSocket: WebSocket, text: String) {
                    val message = runCatching { JSONObject(text) }.getOrNull() ?: return
                    when (message.optString("type")) {
                        "ring" -> PhoneRinger.start(this@RingListenerService)
                        "clipboard" -> {
                            val copiedText = message.optString("text").ifEmpty { null }
                            val imageId = message.optString("imageId").ifEmpty { null }
                            when {
                                copiedText != null -> main.post { receiveClipboard(copiedText, device) }
                                imageId != null -> receiveClipboardImage(imageId, device, token, current)
                            }
                        }
                        // Text aus einem Makro. Windows-Benachrichtigungen gehen nur an eine offene Oberflaeche.
                        "notification" -> message.optString("text").ifEmpty { null }?.let { body ->
                            main.post { showMessage(body, device) }
                        }
                        "dismissPhoneNotification" -> message.optString("id").ifEmpty { null }?.let { id ->
                            main.post { MediaAccessListener.instance?.dismiss(id) }
                        }
                        "replyPhoneNotification" -> main.post {
                            val sent = forwardsNotifications(this@RingListenerService) &&
                                MediaAccessListener.instance?.reply(message.optString("id"), message.optString("text")) == true
                            webSocket.send(
                                JSONObject()
                                    .put("type", "phoneReplyResult")
                                    .put("id", message.optString("replyId"))
                                    .put("sent", sent)
                                    .toString(),
                            )
                        }
                    }
                }

                // Schliesst der PC (Neustart, Beenden), muss die App den Abschluss bestaetigen, sonst kommt onClosed nie.
                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    webSocket.close(1000, null)
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) = retry(webSocket, null)

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) = retry(webSocket, response?.code)

                private fun retry(webSocket: WebSocket, status: Int?) {
                    main.post {
                        if (socket === webSocket) socket = null
                        if (current != generation) return@post
                        // 401: nicht mehr gekoppelt - erst ein neues Token (setToken -> refresh) verbindet wieder.
                        if (status == 401) {
                            updateStatus(Status(ConnectionState.AUTH_REQUIRED, device.url, device.name))
                            updateNotification()
                            return@post
                        }
                        updateStatus(Status(ConnectionState.CONNECTING, device.url, device.name))
                        updateNotification()
                        val next = if (opened) 0 else attempt + 1
                        main.postDelayed({ if (current == generation) connect(device, token, next) }, retryDelayMs(next))
                    }
                }
            },
        )
        socket = ws
    }

    /** Sendet eine Meldung (Benachrichtigungen, Akkustand) ausschliesslich an den gewaehlten Sync-PC. */
    fun broadcast(message: JSONObject) = main.post {
        if (liveStatus.state == ConnectionState.CONNECTED) {
            socket?.send(message.toString())
        }
    }

    private fun updateNotification() {
        if (instance !== this) return
        getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, notification(liveStatus))
        WidgetStateStore.refreshAllWidgets(this)
    }

    private fun ensureClipboardChannel(): NotificationManager {
        val notifications = getSystemService(NotificationManager::class.java)
        if (notifications.getNotificationChannel(CLIPBOARD_CHANNEL_ID) == null) {
            notifications.createNotificationChannel(
                NotificationChannel(CLIPBOARD_CHANNEL_ID, getString(R.string.clipboard_channel_name), NotificationManager.IMPORTANCE_DEFAULT)
                    .apply { setSound(null, null) },
            )
        }
        return notifications
    }

    private fun showMessage(text: String, device: RemoteDevice) {
        if (RemoteWebActivity.visibleOrigin == device.url) return
        val notifications = getSystemService(NotificationManager::class.java)
        if (notifications.getNotificationChannel(MESSAGE_CHANNEL_ID) == null) {
            notifications.createNotificationChannel(
                NotificationChannel(MESSAGE_CHANNEL_ID, getString(R.string.message_channel_name), NotificationManager.IMPORTANCE_HIGH),
            )
        }
        val open = Intent(this, RemoteWebActivity::class.java)
            .putExtra(RemoteWebActivity.EXTRA_URL, device.url)
            .putExtra(RemoteWebActivity.EXTRA_NAME, device.name)
            .putExtra(RemoteWebActivity.EXTRA_CA, device.ca)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        // Der Text als Kennung: verschiedene Meldungen stehen nebeneinander, dieselbe nur einmal.
        notifications.notify(
            text,
            MESSAGE_NOTIFICATION_ID,
            Notification.Builder(this, MESSAGE_CHANNEL_ID)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(device.name)
                .setContentText(text)
                .setStyle(Notification.BigTextStyle().bigText(text))
                .setContentIntent(
                    PendingIntent.getActivity(
                        this,
                        MESSAGE_NOTIFICATION_ID,
                        open,
                        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
                    ),
                )
                .setAutoCancel(true)
                .build(),
        )
    }

    // Kommt der eigene, gerade gesendete Text vom PC zurueck, bleibt es still - "Am PC kopiert" nur fuer wirklich Neues.
    private fun receiveClipboard(text: String, device: RemoteDevice) {
        if (text == lastClipboard) return
        outgoing.set(null)
        lastClipboard = text
        lastImageId = null
        lastImageHash = null
        receivedAt = System.currentTimeMillis()
        ClipboardBridge(this).setText(text)
        ensureClipboardChannel().notify(
            CLIPBOARD_NOTIFICATION_ID,
            Notification.Builder(this, CLIPBOARD_CHANNEL_ID)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(getString(R.string.clipboard_copied_title, device.name))
                .setContentText(text.take(200))
                .setTimeoutAfter(10_000)
                .setAutoCancel(true)
                .build(),
        )
    }

    // PC -> Handy fuer Bilder: serielle Queue verhindert ein Rennen mit dem Echo von POST /clipboard/image.
    private fun receiveClipboardImage(imageId: String, device: RemoteDevice, token: String, expectedGeneration: Int) {
        clipboardQueue.execute {
            if (expectedGeneration != generation || !syncsClipboard(this)) return@execute
            if (imageId == lastImageId) return@execute
            val bytes = RemoteClient(device, token).getClipboardImage() ?: return@execute
            val hash = sha256Hex(bytes)
            if (hash == lastImageHash) {
                lastImageId = imageId
                return@execute
            }
            outgoing.set(null)
            lastImageId = imageId
            lastImageHash = hash
            lastClipboard = null
            val preview = decodePreview(bytes)
            main.post {
                if (expectedGeneration != generation) return@post
                receivedAt = System.currentTimeMillis()
                if (ClipboardBridge(this).setImage(bytes).isFailure) return@post
                val builder = Notification.Builder(this, CLIPBOARD_CHANNEL_ID)
                    .setSmallIcon(R.drawable.ic_notification)
                    .setContentTitle(getString(R.string.clipboard_copied_title, device.name))
                    .setContentText(getString(R.string.clipboard_copied_image))
                    .setTimeoutAfter(10_000)
                    .setAutoCancel(true)
                if (preview != null) {
                    builder.setLargeIcon(preview)
                    builder.setStyle(Notification.BigPictureStyle().bigPicture(preview).bigLargeIcon(null as Bitmap?))
                }
                ensureClipboardChannel().notify(CLIPBOARD_NOTIFICATION_ID, builder.build())
            }
        }
    }

    private fun decodePreview(bytes: ByteArray): Bitmap? = runCatching {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
        val opts = BitmapFactory.Options().apply {
            inSampleSize = calculateInSampleSize(bounds.outWidth, bounds.outHeight, PREVIEW_MAX_PX)
        }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, opts)
    }.getOrNull()

    private fun notification(status: Status): Notification {
        val notifications = getSystemService(NotificationManager::class.java)
        // Alter Kanal mit IMPORTANCE_MIN wurde eingeklappt/versteckt; der neue Kanal bleibt leise sichtbar.
        notifications.deleteNotificationChannel(LEGACY_CHANNEL_ID)
        if (notifications.getNotificationChannel(CHANNEL_ID) == null) {
            notifications.createNotificationChannel(
                NotificationChannel(CHANNEL_ID, getString(R.string.listener_channel_name), NotificationManager.IMPORTANCE_LOW)
                    .apply {
                        setShowBadge(false)
                        setSound(null, null)
                    },
            )
        }
        val openIntent = Intent(this, SetupActivity::class.java)
            .putExtra(SetupActivity.EXTRA_OPEN_SETTINGS, true)
            .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        val open = PendingIntent.getActivity(
            this,
            NOTIFICATION_ID,
            openIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val stop = PendingIntent.getService(
            this,
            NOTIFICATION_ID,
            Intent(this, RingListenerService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val title = when (status.state) {
            ConnectionState.CONNECTED -> getString(R.string.listener_title_connected, status.deviceName.orEmpty())
            ConnectionState.CONNECTING -> getString(R.string.listener_title_connecting, status.deviceName.orEmpty())
            ConnectionState.AUTH_REQUIRED -> getString(R.string.listener_title_auth_required, status.deviceName.orEmpty())
            ConnectionState.NO_DEVICE, ConnectionState.DISABLED -> getString(R.string.listener_title_no_device)
        }
        return Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(notificationSubtitle(status.state, forwardsNotifications(this), syncsClipboard(this)))
            .setContentIntent(open)
            .addAction(Notification.Action.Builder(null, getString(R.string.notification_stop), stop).build())
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .build()
    }

    /**
     * Startet den Dienst nach dem Hochfahren und nach einem App-Update, wenn er an war. Ohne das liefen
     * Klingeln, Benachrichtigungen und Zwischenablage nach einem Update erst wieder, wenn man die App oeffnet.
     * Beide Broadcasts duerfen laut Android einen Vordergrund-Dienst aus dem Hintergrund starten.
     */
    class BootReceiver : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            if (intent.action == Intent.ACTION_BOOT_COMPLETED || intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) {
                refresh(context)
            }
        }
    }

    companion object {
        private const val ACTION_STOP = "com.yfremote.android.action.STOP_LISTENER"
        private const val NOTIFICATION_ID = 5
        private const val LEGACY_CHANNEL_ID = "yfremote_listener"
        private const val CHANNEL_ID = "yfremote_connection"
        private const val PREFS = "ring_listener"
        private const val KEY_ENABLED = "enabled"
        private const val KEY_TARGET_URL = "targetUrl"
        private const val KEY_TARGET_CHOSEN = "targetChosen"
        private const val KEY_NOTIFICATIONS = "notifications"
        private const val KEY_CLIPBOARD = "clipboard"
        private const val KEY_MUTED_APPS = "mutedApps"
        private const val KEY_SEEN_APPS = "seenApps"
        private const val CLIPBOARD_NOTIFICATION_ID = 6
        private const val CLIPBOARD_CHANNEL_ID = "yfremote_clipboard"
        private const val MESSAGE_NOTIFICATION_ID = 7
        private const val MESSAGE_CHANNEL_ID = "yfremote_message"
        private const val PREVIEW_MAX_PX = 512

        // Ein gemeinsamer serieller Thread fuer Bild-Senden und -Empfangen: die imageId-Antwort von
        // POST /clipboard/image ist immer gespeichert, bevor das Echo ueber den WebSocket geprueft wird.
        private val clipboardQueue = Executors.newSingleThreadScheduledExecutor()

        // So lange geht am Handy Kopiertes noch an den PC, wenn er gerade nicht erreichbar war.
        private const val KEEP_UNSENT_MS = 5 * 60_000L

        private class Outgoing(val copiedAt: Long, val send: (RemoteClient) -> RemoteClient.Result)

        /** Am Handy kopiert und noch nicht beim PC. Neueres von einer der beiden Seiten ersetzt es. */
        private val outgoing = AtomicReference<Outgoing?>()

        /** Laufender Dienst, solange die PC-Hintergrundverbindung an ist. */
        @Volatile
        var instance: RingListenerService? = null
            private set

        @Volatile
        private var liveStatus: Status = Status(ConnectionState.DISABLED)

        val listeners = CopyOnWriteArrayList<() -> Unit>()

        private fun updateStatus(status: Status) {
            if (liveStatus == status) return
            liveStatus = status
            listeners.forEach { it() }
        }

        /** Zuletzt zwischen Handy und PC abgeglichener Text, gegen das Echo des PCs. */
        @Volatile
        var lastClipboard: String? = null

        /** Zuletzt zwischen Handy und PC abgeglichenes Bild (PC-Sequenznummer + SHA-256), gegen Echo. */
        @Volatile
        var lastImageId: String? = null

        @Volatile
        var lastImageHash: String? = null

        /** Zeitpunkt des letzten Inhalts vom PC (System.currentTimeMillis). */
        @Volatile
        var receivedAt = 0L

        fun currentStatus(context: Context): Status {
            if (!isEnabled(context)) return Status(ConnectionState.DISABLED)
            val saved = targetUrl(context)
            val current = liveStatus
            if (instance != null && current.state != ConnectionState.DISABLED && current.deviceUrl == saved) {
                return current
            }
            val devices = RemoteDevices(context)
            val target = resolveTarget(devices.load(), { devices.token(it) != null }, saved, !hasChosenTarget(context))
            return when {
                target == null -> Status(ConnectionState.NO_DEVICE)
                devices.token(target.url) == null -> Status(ConnectionState.AUTH_REQUIRED, target.url, target.name)
                else -> Status(ConnectionState.CONNECTING, target.url, target.name)
            }
        }

        fun isEnabled(context: Context): Boolean = prefs(context).getBoolean(KEY_ENABLED, false)

        fun setEnabled(context: Context, enabled: Boolean) {
            prefs(context).edit().putBoolean(KEY_ENABLED, enabled).apply()
            if (enabled) {
                refresh(context)
            } else {
                updateStatus(Status(ConnectionState.DISABLED))
                context.stopService(Intent(context, RingListenerService::class.java))
            }
        }

        /** Explizit gewaehlter Sync-PC (unabhaengig vom zuletzt unter "Steuern" geoeffneten Geraet). */
        fun targetUrl(context: Context): String? = prefs(context).getString(KEY_TARGET_URL, null)

        fun setTargetUrl(context: Context, url: String?) {
            prefs(context).edit().apply {
                putBoolean(KEY_TARGET_CHOSEN, true)
                if (url == null) remove(KEY_TARGET_URL) else putString(KEY_TARGET_URL, url)
            }.apply()
            refresh(context)
        }

        fun clearTargetIfMatches(context: Context, removedUrl: String) {
            if (targetUrl(context) != removedUrl) return
            setTargetUrl(context, null)
        }

        private fun hasChosenTarget(context: Context): Boolean = prefs(context).getBoolean(KEY_TARGET_CHOSEN, false)

        private fun resolveAndPersistTarget(context: Context, devices: RemoteDevices): RemoteDevice? {
            val saved = targetUrl(context)
            val chosen = hasChosenTarget(context)
            val resolved = resolveTarget(devices.load(), { devices.token(it) != null }, saved, allowFallback = !chosen)
            if (saved == null && !chosen && resolved != null) {
                prefs(context).edit()
                    .putString(KEY_TARGET_URL, resolved.url)
                    .putBoolean(KEY_TARGET_CHOSEN, true)
                    .apply()
            }
            return resolved
        }

        /** Benachrichtigungen des Handys an den gewaehlten PC - nur zusammen mit dem Dienst. */
        fun forwardsNotifications(context: Context): Boolean = isEnabled(context) && option(context, KEY_NOTIFICATIONS)

        fun setForwardsNotifications(context: Context, enabled: Boolean) = setOption(context, KEY_NOTIFICATIONS, enabled)

        fun syncsClipboard(context: Context): Boolean = isEnabled(context) && option(context, KEY_CLIPBOARD)

        fun setSyncsClipboard(context: Context, enabled: Boolean) = setOption(context, KEY_CLIPBOARD, enabled)

        /** Apps, deren Benachrichtigungen nicht an den PC gehen ("Apps auswaehlen"). */
        fun isAppMuted(context: Context, packageName: String): Boolean =
            packageName in prefs(context).getStringSet(KEY_MUTED_APPS, emptySet())!!

        fun setAppMuted(context: Context, packageName: String, muted: Boolean) {
            val current = prefs(context).getStringSet(KEY_MUTED_APPS, emptySet())!!
            prefs(context).edit().putStringSet(KEY_MUTED_APPS, if (muted) current + packageName else current - packageName).apply()
        }

        /** Apps, die schon einmal benachrichtigt haben - die Auswahl zeigt nur diese statt aller Apps. */
        fun notifyingApps(context: Context): Set<String> = prefs(context).getStringSet(KEY_SEEN_APPS, emptySet())!!

        fun rememberNotifyingApp(context: Context, packageName: String) {
            val seen = notifyingApps(context)
            if (packageName !in seen) prefs(context).edit().putStringSet(KEY_SEEN_APPS, seen + packageName).apply()
        }

        private fun prefs(context: Context) = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

        private fun option(context: Context, key: String) = prefs(context).getBoolean(key, false)

        // Neu verbinden: der Abgleich wird beim Verbinden eingeschaltet, ausschalten schliesst ihn mit.
        private fun setOption(context: Context, key: String, enabled: Boolean) {
            prefs(context).edit().putBoolean(key, enabled).apply()
            refresh(context)
        }

        /** Handy -> PC: sendet Text ausschliesslich an den gewaehlten Sync-PC. */
        fun sendClipboard(context: Context, text: String) {
            if (!syncsClipboard(context)) return
            lastClipboard = text
            lastImageId = null
            lastImageHash = null
            outgoing.set(Outgoing(System.currentTimeMillis()) { it.clipboardText(text) })
            flushOutgoing(context.applicationContext, 0)
        }

        /** Handy -> PC: sendet ein kopiertes Bild ausschliesslich an den gewaehlten Sync-PC. */
        fun sendClipboardImage(context: Context, bytes: ByteArray, mimeType: String) {
            if (!syncsClipboard(context) || bytes.isEmpty()) return
            val appContext = context.applicationContext
            clipboardQueue.execute {
                val (payload, payloadMime) = normalizeImageForPc(bytes, mimeType) ?: return@execute
                if (payload.size > RemoteClient.MAX_CLIPBOARD_IMAGE_BYTES) return@execute
                lastClipboard = null
                outgoing.set(
                    Outgoing(System.currentTimeMillis()) { client ->
                        val (result, imageId) = client.clipboardImage(payload, payloadMime)
                        if (result == RemoteClient.Result.Ok) {
                            lastImageHash = sha256Hex(payload)
                            if (imageId != null) lastImageId = imageId
                        }
                        result
                    },
                )
                flushOutgoing(appContext, 0)
            }
        }

        /** Sendet jetzt und, solange der PC nicht erreichbar ist, in wachsenden Abstaenden noch einmal. */
        private fun flushOutgoing(context: Context, attempt: Int) {
            clipboardQueue.schedule(
                { if (sendOutgoing(context) == RemoteClient.Result.Unreachable) flushOutgoing(context, attempt + 1) },
                if (attempt == 0) 0L else retryDelayMs(attempt - 1),
                TimeUnit.MILLISECONDS,
            )
        }

        /** Nur auf [clipboardQueue]. null: nichts (mehr) zu senden. */
        private fun sendOutgoing(context: Context): RemoteClient.Result? {
            val next = outgoing.get() ?: return null
            val devices = RemoteDevices(context)
            val target = resolveTarget(devices.load(), { devices.token(it) != null }, targetUrl(context), allowFallback = false)
            val token = target?.let { devices.token(it.url) }
            val expired = System.currentTimeMillis() - next.copiedAt > KEEP_UNSENT_MS
            val result = if (token == null || expired || !syncsClipboard(context)) null else next.send(RemoteClient(target, token))
            if (result != RemoteClient.Result.Unreachable) outgoing.compareAndSet(next, null)
            return result
        }

        private fun normalizeImageForPc(bytes: ByteArray, mimeType: String): Pair<ByteArray, String>? {
            val cleanMime = mimeType.substringBefore(';').trim().lowercase()
            if (isSupportedDirectImageMime(cleanMime)) return bytes to cleanMime
            // WebP/HEIC/GIF (z. B. Chrome oder Galerie auf Android) versteht System.Drawing unter Windows
            // nicht direkt - Android dekodiert sie nativ und reicht sie als PNG weiter.
            val bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.size) ?: return null
            return try {
                val out = ByteArrayOutputStream()
                if (!bitmap.compress(Bitmap.CompressFormat.PNG, 100, out)) return null
                out.toByteArray() to "image/png"
            } finally {
                bitmap.recycle()
            }
        }

        fun isSupportedDirectImageMime(mimeType: String): Boolean {
            val clean = mimeType.substringBefore(';').trim().lowercase()
            return clean == "image/png" || clean == "image/jpeg"
        }

        fun calculateInSampleSize(width: Int, height: Int, maxDim: Int): Int {
            if (width <= 0 || height <= 0 || maxDim <= 0) return 1
            var sample = 1
            while (width / sample > maxDim * 2 || height / sample > maxDim * 2) {
                sample *= 2
            }
            return sample
        }

        fun sha256Hex(bytes: ByteArray): String =
            MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }

        /** Verbindet neu, falls an - nach PC-Wechsel, Koppeln, Umbenennen oder Entfernen eines Geraets. */
        fun refresh(context: Context) {
            if (!isEnabled(context)) return
            // Aus dem Hintergrund (z. B. ein Widget-Dienst) darf Android den Start ablehnen; dann gilt
            // die neue Einstellung beim naechsten Start.
            runCatching { context.startForegroundService(Intent(context, RingListenerService::class.java)) }
        }

        /** Bestimmt den einen Sync-PC. Kein automatischer Wechsel, sobald einmal eine Wahl getroffen wurde. */
        fun resolveTarget(
            devices: List<RemoteDevice>,
            hasToken: (String) -> Boolean,
            savedTargetUrl: String?,
            allowFallback: Boolean,
        ): RemoteDevice? {
            if (savedTargetUrl != null) return devices.firstOrNull { it.url == savedTargetUrl }
            if (!allowFallback) return null
            return devices.firstOrNull { hasToken(it.url) }
        }

        fun notificationSubtitle(
            state: ConnectionState,
            forwardsNotifications: Boolean,
            syncsClipboard: Boolean,
        ): String = when (state) {
            ConnectionState.CONNECTED -> listOfNotNull(
                "Zwischenablage".takeIf { syncsClipboard },
                "Benachrichtigungen".takeIf { forwardsNotifications },
                "Klingeln & Akku",
            ).joinToString(" · ")
            ConnectionState.CONNECTING -> "Wartet auf Verbindung"
            ConnectionState.AUTH_REQUIRED -> "Gerät unter „Steuern“ einmal öffnen"
            ConnectionState.NO_DEVICE, ConnectionState.DISABLED -> "Tippen, um einen PC auszuwählen"
        }

        /** Versuch 0 (die Verbindung stand schon): 2 s. Danach 5 s, 10 s, 20 s ... hoechstens 1 min. */
        fun retryDelayMs(attempt: Int): Long =
            if (attempt == 0) 2_000L else minOf(60_000L, 5_000L shl (attempt - 1).coerceAtMost(4))
    }
}
