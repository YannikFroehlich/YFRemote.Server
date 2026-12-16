package com.yfremote.android.remote

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.appwidget.AppWidgetManager
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.widget.Toast
import com.yfremote.android.R
import kotlin.concurrent.thread
import org.json.JSONArray
import org.json.JSONObject

// Fuehrt Aktionen aller Homescreen-Widgets aus (Medien, Makro-Buttons, Schnellaktionen,
// PC-Status-/Verbindungsabfrage). Ein Vordergrund-Dienst, weil die App nur so im Hintergrund
// Netz hat (siehe RemoteMediaService); einen Tipp aufs Widget darf Android dafuer starten lassen.
// Er endet direkt nach der Antwort - schneller als die 10 s, nach denen Android seine
// Benachrichtigung ueberhaupt erst zeigt.
class MediaWidgetService : Service() {

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        startInForeground()
        intent?.getStringExtra(EXTRA_TARGET)?.let { return runButton(it, startId) }
        intent?.getStringExtra(EXTRA_QUICK_ACTION)?.let { actionId ->
            val widgetId = intent.getIntExtra(EXTRA_WIDGET_ID, AppWidgetManager.INVALID_APPWIDGET_ID)
            return runQuickAction(actionId, widgetId, startId)
        }
        val refreshWidgetId = intent?.getIntExtra(EXTRA_REFRESH_WIDGET_ID, AppWidgetManager.INVALID_APPWIDGET_ID)
            ?: AppWidgetManager.INVALID_APPWIDGET_ID
        if (refreshWidgetId != AppWidgetManager.INVALID_APPWIDGET_ID) {
            val includeStats = intent?.getBooleanExtra(EXTRA_INCLUDE_STATS, false) == true
            return runRefresh(refreshWidgetId, includeStats, startId)
        }

        val key = intent?.getStringExtra(MediaWidget.EXTRA_KEY)?.takeIf { it in MediaWidget.KEYS }
        val widgetId = intent?.getIntExtra(EXTRA_WIDGET_ID, AppWidgetManager.INVALID_APPWIDGET_ID)
            ?: AppWidgetManager.INVALID_APPWIDGET_ID
        val devices = RemoteDevices(this)
        val device = if (widgetId != AppWidgetManager.INVALID_APPWIDGET_ID) {
            WidgetConfig(this).resolveDevice(widgetId, devices)
        } else {
            devices.last()
        }
        val token = device?.let { devices.token(it.url) }
        if (key == null || device == null || token == null) {
            if (key != null) toast(getString(R.string.widget_no_device))
            stopSelf(startId)
            return START_NOT_STICKY
        }

        val stateStore = WidgetStateStore(this)
        thread {
            val result = RemoteClient(device, token).send(keyAction(key))
            stateStore.setStatus(device.url, WidgetStateStore.statusFromResult(result))
            result.message(device.name)?.let(::toast)
            if (result == RemoteClient.Result.Ok) {
                // Kurz aktuellen Medienstand (Play/Pause, Lautstaerke) nachziehen.
                val snapshot = RemoteClient(device, token).fetchSnapshot(includeStats = false)
                stateStore.updateSnapshot(device.url, WidgetStateStore.statusFromResult(snapshot.result), media = snapshot.media)
            }
            WidgetStateStore.refreshAllWidgets(this)
            stopSelf(startId)
        }
        return START_NOT_STICKY
    }

    // Eigener Button aus einem ButtonWidget oder einer Schnellkachel (ButtonTargets-Schluessel).
    private fun runButton(targetKey: String, startId: Int): Int {
        val resolved = ButtonTargets(this).resolve(targetKey)
        val token = resolved?.token
        if (resolved == null || token == null) {
            toast(getString(if (resolved == null) R.string.button_target_missing else R.string.widget_no_device))
            stopSelf(startId)
            return START_NOT_STICKY
        }

        val stateStore = WidgetStateStore(this)
        thread {
            val result = RemoteClient(resolved.device, token).sendSteps(resolved.button.steps)
            stateStore.setStatus(resolved.device.url, WidgetStateStore.statusFromResult(result))
            result.message(resolved.device.name)?.let(::toast)
            WidgetStateStore.refreshAllWidgets(this)
            stopSelf(startId)
        }
        return START_NOT_STICKY
    }

    private fun runQuickAction(actionId: String, widgetId: Int, startId: Int): Int {
        val action = QuickAction.byId(actionId)
        val devices = RemoteDevices(this)
        val device = if (widgetId != AppWidgetManager.INVALID_APPWIDGET_ID) {
            WidgetConfig(this).resolveDevice(widgetId, devices)
        } else {
            devices.last()
        }
        if (action == null || device == null) {
            toast(getString(R.string.widget_no_device))
            stopSelf(startId)
            return START_NOT_STICKY
        }

        if (action == QuickAction.WAKE) {
            val mac = device.mac
            if (mac.isNullOrBlank()) {
                toast(getString(R.string.widget_wake_no_mac, device.name))
                stopSelf(startId)
                return START_NOT_STICKY
            }
            thread {
                if (WakeOnLan.send(mac)) {
                    toast(getString(R.string.widget_wake_sent, device.name))
                }
                stopSelf(startId)
            }
            return START_NOT_STICKY
        }

        val token = devices.token(device.url)
        val wsType = action.wsType
        if (token == null || wsType == null) {
            toast(getString(R.string.widget_no_device))
            stopSelf(startId)
            return START_NOT_STICKY
        }

        val stateStore = WidgetStateStore(this)
        thread {
            val result = RemoteClient(device, token).send(JSONObject().put("type", wsType))
            stateStore.setStatus(device.url, WidgetStateStore.statusFromResult(result))
            result.message(device.name)?.let(::toast)
            WidgetStateStore.refreshAllWidgets(this)
            stopSelf(startId)
        }
        return START_NOT_STICKY
    }

    private fun runRefresh(widgetId: Int, includeStats: Boolean, startId: Int): Int {
        val devices = RemoteDevices(this)
        val device = WidgetConfig(this).resolveDevice(widgetId, devices)
        if (device == null) {
            toast(getString(R.string.widget_no_device))
            stopSelf(startId)
            return START_NOT_STICKY
        }
        val stateStore = WidgetStateStore(this)
        val token = devices.token(device.url)
        if (token == null) {
            stateStore.setStatus(device.url, WidgetStateStore.ConnectionStatus.AUTH_REQUIRED)
            WidgetStateStore.refreshAllWidgets(this)
            stopSelf(startId)
            return START_NOT_STICKY
        }

        stateStore.setStatus(device.url, WidgetStateStore.ConnectionStatus.CONNECTING)
        WidgetStateStore.refreshAllWidgets(this)

        thread {
            val snapshot = RemoteClient(device, token).fetchSnapshot(includeStats = includeStats)
            stateStore.updateSnapshot(
                url = device.url,
                status = WidgetStateStore.statusFromResult(snapshot.result),
                media = snapshot.media,
                stats = snapshot.stats,
            )
            WidgetStateStore.refreshAllWidgets(this)
            stopSelf(startId)
        }
        return START_NOT_STICKY
    }

    private fun startInForeground() {
        val notifications = getSystemService(NotificationManager::class.java)
        if (notifications.getNotificationChannel(CHANNEL_ID) == null) {
            notifications.createNotificationChannel(
                NotificationChannel(CHANNEL_ID, getString(R.string.widget_channel_name), NotificationManager.IMPORTANCE_MIN),
            )
        }
        val notification = Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(getString(R.string.widget_channel_name))
            .build()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    private fun toast(message: String) =
        Handler(mainLooper).post { Toast.makeText(applicationContext, message, Toast.LENGTH_SHORT).show() }

    internal companion object {
        const val EXTRA_TARGET = "target"
        const val EXTRA_WIDGET_ID = "widgetId"
        const val EXTRA_QUICK_ACTION = "quickAction"
        const val EXTRA_REFRESH_WIDGET_ID = "refreshWidgetId"
        const val EXTRA_INCLUDE_STATS = "includeStats"
        private const val CHANNEL_ID = "yfremote_widget"
        private const val NOTIFICATION_ID = 3

        /** Baut die /ws-Aktion fuer eine einzelne Taste (RemoteActionRequest erwartet `keys` als Array). */
        fun keyAction(key: String): JSONObject =
            JSONObject().put("type", "key").put("keys", JSONArray().put(key))
    }
}
