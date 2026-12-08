package com.yfremote.android.service

import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.media.AudioManager
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import androidx.core.app.NotificationCompat
import com.yfremote.android.R
import com.yfremote.android.SetupActivity
import com.yfremote.android.accessibility.YFRemoteAccessibilityService
import com.yfremote.android.ime.YFRemoteInputMethodService
import com.yfremote.android.media.MediaStatusReader
import com.yfremote.android.server.AndroidScreenCapture
import com.yfremote.android.server.AppLauncher
import com.yfremote.android.server.ClipboardBridge
import com.yfremote.android.server.ClipboardOptions
import com.yfremote.android.server.ConnectionRegistry
import com.yfremote.android.server.DevicePermission
import com.yfremote.android.server.FileOfferRepository
import com.yfremote.android.server.FileTransferBridge
import com.yfremote.android.server.FileTransferOptions
import com.yfremote.android.server.KtorServer
import com.yfremote.android.server.PairingRepository
import com.yfremote.android.server.RemoteActionRouter
import java.io.File
import java.time.Duration
import java.time.Instant

// Haelt den Prozess am Leben, waehrend der Ktor-Server laeuft - Android wuerde einen reinen
// Hintergrundprozess sonst jederzeit beenden (siehe PLAN.md, Stufe 5). Android-Aequivalent zum
// dauerhaft laufenden YFRemote.Server.exe-Prozess unter Windows/Linux.
class YFRemoteForegroundService : Service() {

    companion object {
        const val ACTION_STOP = "com.yfremote.android.action.STOP"
        const val ACTION_REGENERATE_PIN = "com.yfremote.android.action.REGENERATE_PIN"
        const val ACTION_ENABLE_SCREEN_CAPTURE = "com.yfremote.android.action.ENABLE_SCREEN_CAPTURE"
        const val ACTION_DISABLE_SCREEN_CAPTURE = "com.yfremote.android.action.DISABLE_SCREEN_CAPTURE"
        const val EXTRA_RESULT_CODE = "result_code"
        const val EXTRA_RESULT_DATA = "result_data"
        private const val ACTION_NOTIFICATION_DISMISSED = "com.yfremote.android.action.NOTIFICATION_DISMISSED"
        private const val CHANNEL_ID = "yfremote_service"
        private const val NOTIFICATION_ID = 1

        var instance: YFRemoteForegroundService? = null
            private set
        var isRunning = false
            private set
    }

    lateinit var pairing: PairingRepository
        private set

    lateinit var fileOffers: FileOfferRepository
        private set

    lateinit var screenCapture: AndroidScreenCapture
        private set

    private lateinit var connectionRegistry: ConnectionRegistry
    private lateinit var server: KtorServer

    private val handler = Handler(Looper.getMainLooper())
    private val refreshRunnable = Runnable { if (isRunning) refreshNotification() }

    override fun onCreate() {
        super.onCreate()
        instance = this

        connectionRegistry = ConnectionRegistry { handler.post { YFRemoteAccessibilityService.instance?.hideCursor() } }
        // Kopplung, Entkoppeln (auch per DELETE /pair) und Ablauf wechseln die PIN ohne die App.
        pairing = PairingRepository(filesDir, isConnected = connectionRegistry::isConnected) {
            handler.post(refreshRunnable)
        }
        fileOffers = FileOfferRepository(File(cacheDir, "offers"))

        val audioManager = getSystemService(AUDIO_SERVICE) as AudioManager
        val media = MediaStatusReader(applicationContext, audioManager)
        val appLauncher = AppLauncher(packageManager)
        screenCapture = AndroidScreenCapture(applicationContext) {
            handler.post {
                if (isRunning) {
                    startForegroundCompat(withMediaProjection = screenCapture.isActive)
                }
            }
        }
        val router = RemoteActionRouter(
            audioManager = audioManager,
            accessibilityService = { YFRemoteAccessibilityService.instance },
            imeService = { YFRemoteInputMethodService.instance },
            media = media,
            appLauncher = appLauncher,
        )

        server = KtorServer(
            context = applicationContext,
            port = KtorServer.DEFAULT_PORT,
            pairing = pairing,
            router = router,
            connectionRegistry = connectionRegistry,
            fileTransferBridge = FileTransferBridge(applicationContext, FileTransferOptions().maxFileSizeBytes),
            clipboardBridge = ClipboardBridge(applicationContext),
            clipboardOptions = ClipboardOptions(),
            fileTransferOptions = FileTransferOptions(),
            fileOffers = fileOffers,
            media = media,
            appLauncher = appLauncher,
            screenCapture = screenCapture,
        )
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopSelf()
            return START_NOT_STICKY
        }
        // Seit Android 14 laesst sich auch die Benachrichtigung eines Vordergrunddienstes wegwischen,
        // der Dienst laeuft dabei weiter. Sie soll aber nur mit dem Dienst verschwinden.
        if (intent?.action == ACTION_NOTIFICATION_DISMISSED) {
            if (isRunning) refreshNotification()
            return START_STICKY
        }
        if (intent?.action == ACTION_ENABLE_SCREEN_CAPTURE) {
            val resultCode = intent.getIntExtra(EXTRA_RESULT_CODE, Activity.RESULT_CANCELED)
            val resultData = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                intent.getParcelableExtra(EXTRA_RESULT_DATA, Intent::class.java)
            } else {
                @Suppress("DEPRECATION")
                intent.getParcelableExtra(EXTRA_RESULT_DATA)
            }
            if (resultCode == Activity.RESULT_OK && resultData != null) {
                // Android 14 verlangt FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION vor getMediaProjection().
                startForegroundCompat(withMediaProjection = true)
                val started = screenCapture.start(resultCode, resultData)
                if (!started) {
                    startForegroundCompat(withMediaProjection = false)
                }
                server.start()
                isRunning = true
                return START_STICKY
            }
        }
        if (intent?.action == ACTION_DISABLE_SCREEN_CAPTURE) {
            screenCapture.stop()
            if (isRunning) {
                startForegroundCompat(withMediaProjection = false)
            }
            return START_STICKY
        }
        // Weiter zu startForeground: aktualisiert die Benachrichtigung mit der neuen PIN und startet
        // den Server, falls Android den Dienst zwischenzeitlich beendet hatte (start() ist idempotent).
        if (intent?.action == ACTION_REGENERATE_PIN) pairing.regeneratePin()

        startForegroundCompat(withMediaProjection = screenCapture.isActive)
        server.start()
        isRunning = true
        return START_STICKY
    }

    override fun onDestroy() {
        handler.removeCallbacks(refreshRunnable)
        screenCapture.stop()
        server.stop()
        // Direkt statt ueber onAllClosed: ob server.stop() die Verbindungen noch sauber beendet,
        // bevor der Prozess weg ist, ist nicht garantiert.
        YFRemoteAccessibilityService.instance?.hideCursor()
        isRunning = false
        instance = null
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    fun removeDevice(deviceId: String) {
        if (!pairing.removeDevice(deviceId)) return
        connectionRegistry.closeConnections(deviceId)
    }

    // Schliessen, der Client verbindet sich mit den neuen Rechten neu. false, wenn das Speichern scheitert.
    fun setPermissions(deviceId: String, permissions: Set<DevicePermission>): Boolean {
        if (!pairing.setPermissions(deviceId, permissions)) return false
        connectionRegistry.closeConnections(deviceId)
        return true
    }

    private fun startForegroundCompat(withMediaProjection: Boolean) {
        val notification = buildNotification()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            val type = if (withMediaProjection) {
                ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC or ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION
            } else {
                ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
            }
            startForeground(NOTIFICATION_ID, notification, type)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    private fun refreshNotification() {
        val manager = getSystemService(NotificationManager::class.java)
        manager.notify(NOTIFICATION_ID, buildNotification())
    }

    private fun buildNotification(): Notification {
        ensureChannel()

        val stopIntent = PendingIntent.getService(
            this,
            0,
            Intent(this, YFRemoteForegroundService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE,
        )
        // Eigener requestCode, sonst ersetzt dieser PendingIntent den von "Stoppen".
        val regeneratePinIntent = PendingIntent.getService(
            this,
            1,
            Intent(this, YFRemoteForegroundService::class.java).setAction(ACTION_REGENERATE_PIN),
            PendingIntent.FLAG_IMMUTABLE,
        )
        val dismissedIntent = PendingIntent.getService(
            this,
            2,
            Intent(this, YFRemoteForegroundService::class.java).setAction(ACTION_NOTIFICATION_DISMISSED),
            PendingIntent.FLAG_IMMUTABLE,
        )
        val contentIntent = PendingIntent.getActivity(
            this,
            0,
            Intent(this, SetupActivity::class.java),
            PendingIntent.FLAG_IMMUTABLE,
        )
        val (pin, expiresAt) = pairing.getCurrentPin()
        // Abgelaufen ersetzt getCurrentPin die PIN erst beim naechsten Aufruf - ohne diesen Timer
        // stuende die ungueltige bis dahin in der Benachrichtigung. +1 s, damit sie sicher abgelaufen ist.
        handler.removeCallbacks(refreshRunnable)
        handler.postDelayed(refreshRunnable, Duration.between(Instant.now(), expiresAt).toMillis().coerceAtLeast(0) + 1000)

        val text = getString(R.string.notification_text, pin) +
            if (screenCapture.isActive) " · Bildschirm aktiv" else ""
        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setContentTitle(getString(R.string.notification_title))
            .setContentText(text)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentIntent(contentIntent)
            .addAction(0, getString(R.string.notification_regenerate_pin), regeneratePinIntent)
            .addAction(0, getString(R.string.notification_stop), stopIntent)
            .setDeleteIntent(dismissedIntent)
            .setOngoing(true)
            .build()
    }

    private fun ensureChannel() {
        val manager = getSystemService(NotificationManager::class.java)
        if (manager.getNotificationChannel(CHANNEL_ID) == null) {
            manager.createNotificationChannel(
                NotificationChannel(CHANNEL_ID, getString(R.string.notification_channel_name), NotificationManager.IMPORTANCE_LOW),
            )
        }
    }
}
