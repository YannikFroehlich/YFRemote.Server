package com.yfremote.android.media

import android.app.Notification
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import com.yfremote.android.remote.RingListenerService
import org.json.JSONObject

// Vom Nutzer freigegebener NotificationListener ("Benachrichtigungszugriff"): ihn verlangt
// MediaSessionManager.getActiveSessions fuer Titel, Zeitleiste und Cover. Benachrichtigungen selbst
// liest YFRemote nur mit "Benachrichtigungen an PC senden" und schickt sie dann an die PCs.
class MediaAccessListener : NotificationListenerService() {

    // Viele Apps posten dieselbe Benachrichtigung mehrfach (Fortschritt, Gruppen) - nur Neues senden.
    private val sent = HashMap<String, String>()

    override fun onNotificationPosted(sbn: StatusBarNotification) {
        if (!RingListenerService.forwardsNotifications(this)) return
        val notification = sbn.notification
        if (sbn.packageName == packageName || sbn.isOngoing || !sbn.isClearable ||
            notification.flags and Notification.FLAG_GROUP_SUMMARY != 0
        ) {
            return
        }
        val extras = notification.extras
        val title = extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty()
        val text = (extras.getCharSequence(Notification.EXTRA_BIG_TEXT) ?: extras.getCharSequence(Notification.EXTRA_TEXT))
            ?.toString().orEmpty()
        if (title.isEmpty() && text.isEmpty()) return
        if (sent.put(sbn.key, "$title\n$text") == "$title\n$text") return

        val app = runCatching {
            packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName, 0)).toString()
        }.getOrDefault(sbn.packageName)
        RingListenerService.instance?.broadcast(
            JSONObject()
                .put("type", "phoneNotification")
                .put("name", app.take(100))
                .put("title", title.take(200))
                .put("text", text.take(1000)),
        )
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        sent.remove(sbn.key)
    }
}
