package com.yfremote.android.media

import android.app.KeyguardManager
import android.app.Notification
import android.app.RemoteInput
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Build
import android.os.Bundle
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Base64
import com.yfremote.android.remote.RingListenerService
import java.io.ByteArrayOutputStream
import java.util.concurrent.ConcurrentHashMap
import org.json.JSONObject

// Vom Nutzer freigegebener NotificationListener ("Benachrichtigungszugriff"): ihn verlangt
// MediaSessionManager.getActiveSessions fuer Titel, Zeitleiste und Cover. Benachrichtigungen selbst
// liest YFRemote nur mit "Benachrichtigungen an PC senden" und schickt sie dann an die PCs, ausser
// von Apps, die unter "Apps auswählen" abgewaehlt sind. Weggewischt wird in beide Richtungen.
class MediaAccessListener : NotificationListenerService() {

    // Schluessel -> zuletzt gesendeter Inhalt: viele Apps posten dieselbe Benachrichtigung mehrfach.
    private val sent = HashMap<String, String>()
    // Schluessel -> am PC getippte Antwort: viele Apps zeigen sie danach selbst in der Benachrichtigung.
    private val replied = HashMap<String, String>()
    // Paketname -> Base64-PNG des App-Icons (einmal pro App rendern, nicht bei jeder Nachricht neu).
    private val icons = ConcurrentHashMap<String, String>()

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
        if (replied.remove(sbn.key)?.let { text.endsWith(it) } == true) return

        val payload = JSONObject()
            .put("type", "phoneNotification")
            .put("id", idOf(sbn.key))
            .put("name", appLabel(sbn.packageName).take(100))
            .put("title", title.take(200))
            .put("text", text.take(1000))
        if (replyAction(notification) != null) payload.put("canReply", true)
        appIconBase64(sbn.packageName)?.let { payload.put("icon", it) }
        RingListenerService.instance?.broadcast(payload)
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        replied.remove(sbn.key)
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

    /**
     * Am PC beantwortet: gibt den Text an die App weiter, wie das Antwortfeld der Benachrichtigung. Nur fuer
     * Benachrichtigungen, die auch an den PC gingen. false, wenn sie weg ist oder die App ihn nicht annimmt.
     */
    fun reply(id: String, text: String): Boolean {
        val key = sent.keys.firstOrNull { idOf(it) == id } ?: return false
        return runCatching {
            val action = getActiveNotifications(arrayOf(key)).firstOrNull()?.let { replyAction(it.notification) } ?: return false
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && action.isAuthenticationRequired &&
                getSystemService(KeyguardManager::class.java).isDeviceLocked
            ) {
                return false
            }
            val results = Bundle()
            action.remoteInputs.filter { it.allowFreeFormInput }.forEach { results.putCharSequence(it.resultKey, text) }
            val intent = Intent()
            RemoteInput.addResultsToIntent(action.remoteInputs, intent, results)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                RemoteInput.setResultsSource(intent, RemoteInput.SOURCE_FREE_FORM_INPUT)
            }
            replied[key] = text
            action.actionIntent.send(this, 0, intent)
        }.onFailure { replied.remove(key) }.isSuccess
    }

    private fun replyAction(notification: Notification): Notification.Action? =
        notification.actions?.firstOrNull { action ->
            action.actionIntent != null && action.remoteInputs?.any { it.allowFreeFormInput } == true
        }

    private fun appLabel(packageName: String): String = runCatching {
        packageManager.getApplicationLabel(packageManager.getApplicationInfo(packageName, 0)).toString()
    }.getOrDefault(packageName)

    private fun appIconBase64(packageName: String): String? {
        icons[packageName]?.let { return it.ifEmpty { null } }
        val encoded = runCatching {
            val drawable = packageManager.getApplicationIcon(packageName)
            for (size in intArrayOf(96, 64, 48)) {
                val bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
                val png = try {
                    val canvas = Canvas(bitmap)
                    drawable.setBounds(0, 0, size, size)
                    drawable.draw(canvas)
                    val out = ByteArrayOutputStream()
                    if (!bitmap.compress(Bitmap.CompressFormat.PNG, 100, out)) null else out.toByteArray()
                } finally {
                    bitmap.recycle()
                }
                if (png != null && png.size <= MAX_ICON_BYTES) {
                    return@runCatching Base64.encodeToString(png, Base64.NO_WRAP)
                }
            }
            null
        }.getOrNull()
        icons[packageName] = encoded.orEmpty()
        return encoded
    }

    companion object {
        private const val MAX_ICON_BYTES = 24 * 1024

        @Volatile
        var instance: MediaAccessListener? = null
            private set

        /** Kurze, stabile Kennung statt des langen Schluessels: Tag der Windows-Benachrichtigung (max. 64 Zeichen). */
        fun idOf(key: String): String = Integer.toHexString(key.hashCode())
    }
}
