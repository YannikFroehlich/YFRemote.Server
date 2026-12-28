package com.yfremote.android.remote

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.graphics.drawable.Icon
import android.os.Build
import android.os.IBinder
import com.yfremote.android.R

/**
 * Vordergrund-Dienst, solange das Handy die Webcam ist: Nur mit ihm laesst Android einer App die Kamera und
 * das Netz, wenn das Display aus ist oder eine andere App davor liegt. Die Kamera selbst gehoert weiter
 * RemoteWebActivity.
 */
class CameraService : Service() {

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopCamera?.invoke() ?: stopSelf()
            return START_NOT_STICKY
        }
        // Lehnt Android den Dienst ab, endet die Webcam wie ohne ihn beim Verlassen der App.
        isRunning = runCatching { startInForeground(intent?.getStringExtra(EXTRA_DEVICE)) }.isSuccess
        if (!isRunning) stopSelf()
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        isRunning = false
        super.onDestroy()
    }

    private fun startInForeground(device: String?) {
        val notifications = getSystemService(NotificationManager::class.java)
        if (notifications.getNotificationChannel(CHANNEL_ID) == null) {
            notifications.createNotificationChannel(
                NotificationChannel(CHANNEL_ID, getString(R.string.camera_channel_name), NotificationManager.IMPORTANCE_LOW),
            )
        }
        val open = PendingIntent.getActivity(
            this,
            0,
            Intent(this, RemoteWebActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_REORDER_TO_FRONT),
            PendingIntent.FLAG_IMMUTABLE,
        )
        val stop = PendingIntent.getService(
            this,
            0,
            Intent(this, CameraService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_IMMUTABLE,
        )
        val icon = Icon.createWithResource(this, R.drawable.ic_notification)
        val notification = Notification.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(getString(R.string.camera_title))
            .setContentText(getString(R.string.camera_text))
            .setSubText(device)
            .setContentIntent(open)
            // Auch auf dem Sperrbildschirm beenden koennen.
            .setVisibility(Notification.VISIBILITY_PUBLIC)
            .setOngoing(true)
            .addAction(Notification.Action.Builder(icon, getString(R.string.camera_stop), stop).build())
            .build()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_CAMERA)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    internal companion object {
        private const val NOTIFICATION_ID = 8
        private const val CHANNEL_ID = "yfremote_camera"
        private const val ACTION_STOP = "com.yfremote.android.CAMERA_STOP"
        private const val EXTRA_DEVICE = "device"

        /** Darf die Kamera im Hintergrund weiterlaufen? */
        var isRunning = false
            private set

        private var stopCamera: (() -> Unit)? = null

        /** [stopCamera]: "Beenden" in der Benachrichtigung, oder ein anderes Fenster uebernimmt die Kamera. */
        fun start(context: Context, device: String?, stopCamera: () -> Unit) {
            this.stopCamera?.invoke()
            this.stopCamera = stopCamera
            // Kein startForegroundService: das wuerde eine Ablehnung mit einem Absturz bestrafen.
            runCatching {
                context.startService(Intent(context, CameraService::class.java).putExtra(EXTRA_DEVICE, device))
            }
        }

        fun stop(context: Context) {
            stopCamera = null
            context.stopService(Intent(context, CameraService::class.java))
        }
    }
}
