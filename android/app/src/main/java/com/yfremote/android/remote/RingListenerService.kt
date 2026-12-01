package com.yfremote.android.remote

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.os.BatteryManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import com.yfremote.android.R
import com.yfremote.android.media.MediaAccessListener
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONObject

// "Im Hintergrund erreichbar" (Tab "Steuern", standardmaessig aus): haelt zu jedem gekoppelten PC eine
// Verbindung offen, damit "Gerät klingeln lassen" auch bei geschlossener App klingelt. Vordergrund-
// Dienst, weil Android einer App im Hintergrund sonst nach wenigen Sekunden das Netz sperrt.
// Ueber dieselben Verbindungen laufen, falls eingeschaltet, die Benachrichtigungen ans Handy
// (MediaAccessListener) und der Zwischenablage-Abgleich PC -> Handy; Handy -> PC geht per
// POST /clipboard/text (ClipboardSendActivity).
// ponytail: dataSync wie die uebrigen Dienste; ab targetSdk 35 begrenzt Android ihn auf 6 h am Tag,
// dann auf connectedDevice (mit CHANGE_NETWORK_STATE) umstellen.
class RingListenerService : Service() {

    private val main = Handler(Looper.getMainLooper())
    private val sockets = mutableListOf<WebSocket>()
    private var generation = 0

    // Akkustand fuer das YFRemote-Fenster am PC; ACTION_BATTERY_CHANGED kommt auch bei jeder
    // Temperaturaenderung, gesendet wird nur ein neuer Stand.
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

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        registerReceiver(batteryReceiver, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (!isEnabled(this)) {
            stopSelf()
            return START_NOT_STICKY
        }
        instance = this
        val notification = notification()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
        // Neu gekoppelt oder entfernt: alle Verbindungen neu, mit der aktuellen Liste.
        closeAll()
        val devices = RemoteDevices(this)
        devices.load().forEach { device -> devices.token(device.url)?.let { connect(device, it, 0) } }
        return START_STICKY
    }

    override fun onDestroy() {
        if (instance === this) instance = null
        unregisterReceiver(batteryReceiver)
        closeAll()
        stopForeground(STOP_FOREGROUND_REMOVE)
        super.onDestroy()
    }

    private fun closeAll() {
        generation++
        main.removeCallbacksAndMessages(null)
        sockets.forEach { it.close(1000, null) }
        sockets.clear()
    }

    private fun connect(device: RemoteDevice, token: String, attempt: Int) {
        val current = generation
        val socket = RemoteClient(device, token).listen(
            object : WebSocketListener() {
                private var opened = false

                override fun onOpen(webSocket: WebSocket, response: Response) {
                    opened = true
                    battery?.let { webSocket.send(it.toString()) }
                    if (syncsClipboard(this@RingListenerService)) {
                        webSocket.send(JSONObject().put("type", "clipboardSync").put("enabled", true).toString())
                    }
                }

                override fun onMessage(webSocket: WebSocket, text: String) {
                    val message = runCatching { JSONObject(text) }.getOrNull() ?: return
                    when (message.optString("type")) {
                        "ring" -> PhoneRinger.start(this@RingListenerService)
                        "clipboard" -> message.optString("text").ifEmpty { null }?.let { main.post { receiveClipboard(it, device) } }
                        "dismissPhoneNotification" -> message.optString("id").ifEmpty { null }?.let { id ->
                            main.post { MediaAccessListener.instance?.dismiss(id) }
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
                        sockets -= webSocket
                        // 401: nicht mehr gekoppelt - erst ein neues Token (setToken -> refresh) verbindet wieder.
                        if (current == generation && status != 401) {
                            val next = if (opened) 0 else attempt + 1
                            main.postDelayed({ if (current == generation) connect(device, token, next) }, retryDelayMs(next))
                        }
                    }
                }
            },
        )
        sockets += socket
    }

    /** Eine Meldung an alle verbundenen PCs (Benachrichtigungen des Handys). */
    fun broadcast(message: JSONObject) = main.post { sockets.forEach { it.send(message.toString()) } }

    // Kommt der eigene, gerade gesendete Text vom PC zurueck (oder derselbe von einem zweiten PC),
    // bleibt es still - "Am PC kopiert" nur fuer wirklich Neues.
    private fun receiveClipboard(text: String, device: RemoteDevice) {
        if (text == lastClipboard) return
        lastClipboard = text
        receivedAt = System.currentTimeMillis()
        (getSystemService(CLIPBOARD_SERVICE) as ClipboardManager).setPrimaryClip(ClipData.newPlainText("YFRemote", text))
        val notifications = getSystemService(NotificationManager::class.java)
        if (notifications.getNotificationChannel(CLIPBOARD_CHANNEL_ID) == null) {
            notifications.createNotificationChannel(
                NotificationChannel(CLIPBOARD_CHANNEL_ID, getString(R.string.clipboard_channel_name), NotificationManager.IMPORTANCE_DEFAULT)
                    .apply { setSound(null, null) },
            )
        }
        notifications.notify(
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

    private fun notification(): Notification {
        val notifications = getSystemService(NotificationManager::class.java)
        if (notifications.getNotificationChannel(CHANNEL_ID) == null) {
            notifications.createNotificationChannel(
                NotificationChannel(CHANNEL_ID, getString(R.string.listener_channel_name), NotificationManager.IMPORTANCE_MIN),
            )
        }
        val open = packageManager.getLaunchIntentForPackage(packageName)?.let {
            PendingIntent.getActivity(this, 0, it, PendingIntent.FLAG_IMMUTABLE)
        }
        return Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(getString(R.string.listener_title))
            .setContentText(
                listOfNotNull(
                    "Klingeln",
                    "Benachrichtigungen an PC".takeIf { forwardsNotifications(this) },
                    "Zwischenablage".takeIf { syncsClipboard(this) },
                ).joinToString(" · "),
            )
            .setContentIntent(open)
            .setOngoing(true)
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
        private const val NOTIFICATION_ID = 5
        private const val CHANNEL_ID = "yfremote_listener"
        private const val PREFS = "ring_listener"
        private const val KEY_ENABLED = "enabled"
        private const val KEY_NOTIFICATIONS = "notifications"
        private const val KEY_CLIPBOARD = "clipboard"
        private const val KEY_MUTED_APPS = "mutedApps"
        private const val KEY_SEEN_APPS = "seenApps"
        private const val CLIPBOARD_NOTIFICATION_ID = 6
        private const val CLIPBOARD_CHANNEL_ID = "yfremote_clipboard"

        /** Laufender Dienst, solange "Im Hintergrund erreichbar" an ist. */
        @Volatile
        var instance: RingListenerService? = null
            private set

        /** Zuletzt zwischen Handy und PC abgeglichener Text, gegen das Echo des PCs. */
        @Volatile
        var lastClipboard: String? = null

        /** Zeitpunkt des letzten Texts vom PC (System.currentTimeMillis). */
        @Volatile
        var receivedAt = 0L

        fun isEnabled(context: Context): Boolean =
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(KEY_ENABLED, false)

        fun setEnabled(context: Context, enabled: Boolean) {
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putBoolean(KEY_ENABLED, enabled).apply()
            if (enabled) refresh(context) else context.stopService(Intent(context, RingListenerService::class.java))
        }

        /** Benachrichtigungen des Handys an die PCs - nur zusammen mit dem Dienst. */
        fun forwardsNotifications(context: Context): Boolean = isEnabled(context) && option(context, KEY_NOTIFICATIONS)

        fun setForwardsNotifications(context: Context, enabled: Boolean) = setOption(context, KEY_NOTIFICATIONS, enabled)

        fun syncsClipboard(context: Context): Boolean = isEnabled(context) && option(context, KEY_CLIPBOARD)

        fun setSyncsClipboard(context: Context, enabled: Boolean) = setOption(context, KEY_CLIPBOARD, enabled)

        /** Apps, deren Benachrichtigungen nicht an den PC gehen ("Apps auswählen"). */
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

        private fun option(context: Context, key: String) =
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getBoolean(key, false)

        // Neu verbinden: der Abgleich wird beim Verbinden eingeschaltet, ausschalten schliesst ihn mit.
        private fun setOption(context: Context, key: String, enabled: Boolean) {
            context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit().putBoolean(key, enabled).apply()
            refresh(context)
        }

        /** Handy -> PC: an jeden gekoppelten PC, jeder in eigenem Thread, damit ein offline-PC nicht bremst. */
        fun sendClipboard(context: Context, text: String) {
            if (text == lastClipboard) return
            lastClipboard = text
            val devices = RemoteDevices(context)
            devices.load().forEach { device ->
                val token = devices.token(device.url) ?: return@forEach
                Thread { RemoteClient(device, token).clipboardText(text) }.start()
            }
        }

        /** Verbindet neu, falls an - nach Koppeln oder Entfernen eines Geraets. */
        fun refresh(context: Context) {
            if (!isEnabled(context)) return
            // Aus dem Hintergrund (z. B. ein Widget-Dienst) darf Android den Start ablehnen; dann gilt
            // die neue Liste beim naechsten Start.
            runCatching { context.startForegroundService(Intent(context, RingListenerService::class.java)) }
        }

        /** Versuch 0 (die Verbindung stand schon): 2 s. Danach 5 s, 10 s, 20 s ... hoechstens 1 min. */
        fun retryDelayMs(attempt: Int): Long =
            if (attempt == 0) 2_000L else minOf(60_000L, 5_000L shl (attempt - 1).coerceAtMost(4))
    }
}
