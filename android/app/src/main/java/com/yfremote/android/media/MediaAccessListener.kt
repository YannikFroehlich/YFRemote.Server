package com.yfremote.android.media

import android.app.Notification
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import com.yfremote.android.remote.RingListenerService
import org.json.JSONObject

// Vom Nutzer freigegebener NotificationListener ("Benachrichtigungszugriff"): ihn verlangt
// MediaSessionManager.getActiveSessions fuer Titel, Zeitleiste und Cover. Benachrichtigungen selbst
// liest YFRemote nur mit "Benachrichtigungen an PC senden" und schickt sie dann an die PCs, ausser
// von Apps, die unter "Apps auswählen" abgewaehlt sind. Weggewischt wird in beide Richtungen.
class MediaAccessListener : NotificationListenerService() {

    // Schluessel -> zuletzt gesendeter Inhalt: viele Apps posten dieselbe Benachrichtigung mehrfach.
    private val sent = HashMap<String, String>()

    override fun onListenerConnected() {
        instance = this
    }

    override fun onListenerDisconnected() {
        if (instance === this) instance = null
    }

    override fun onDestroy() {
        if (instance === this) instance = null
        super.onDestroy()
    }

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
        RingListenerService.rememberNotifyingApp(this, sbn.packageName)
        if (RingListenerService.isAppMuted(this, sbn.packageName)) return
        if (sent.put(sbn.key, "$title\n$text") == "$title\n$text") return

        RingListenerService.instance?.broadcast(
            JSONObject()
                .put("type", "phoneNotification")
                .put("id", idOf(sbn.key))
                .put("name", appLabel(sbn.packageName).take(100))
                .put("title", title.take(200))
                .put("text", text.take(1000)),
        )
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        if (sent.remove(sbn.key) == null) return
        RingListenerService.instance?.broadcast(
            JSONObject().put("type", "phoneNotificationRemoved").put("id", idOf(sbn.key)),
        )
    }

    /** Am PC weggeklickt - auch hier entfernen (sofern sie noch da ist). */
    fun dismiss(id: String) {
        val key = sent.keys.firstOrNull { idOf(it) == id } ?: return
        runCatching { cancelNotification(key) }
    }

    private fun appLabel(packageName: String): String = runCatching {
        packageManager.getApplicationLabel(packageManager.getApplicationInfo(packageName, 0)).toString()
    }.getOrDefault(packageName)

    companion object {
        @Volatile
        var instance: MediaAccessListener? = null
            private set

        /** Kurze, stabile Kennung statt des langen Schluessels: Tag der Windows-Benachrichtigung (max. 64 Zeichen). */
        fun idOf(key: String): String = Integer.toHexString(key.hashCode())
    }
}
