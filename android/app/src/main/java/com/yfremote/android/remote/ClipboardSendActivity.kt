package com.yfremote.android.remote

import android.app.Activity
import android.content.ClipDescription
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import com.yfremote.android.server.ClipboardBridge
import kotlin.concurrent.thread

// Handy -> PC beim Zwischenablage-Abgleich (Text und Bilder). Seit Android 10 liest nur die App mit
// Fokus die Zwischenablage: die Bedienungshilfe erkennt ein Tippen auf "Kopieren" und startet dieses
// durchsichtige Fenster, das fuer einen Moment den Fokus hat, den Inhalt liest und sich schliesst.
// ponytail: Heuristik ueber die Beschriftung; Kopieren per Tastenkuerzel oder ohne Text an der
// Schaltflaeche bemerkt sie nicht.
class ClipboardSendActivity : Activity() {

    private val main = Handler(Looper.getMainLooper())
    private val clipboard by lazy { getSystemService(CLIPBOARD_SERVICE) as ClipboardManager }
    private val onClipChanged = ClipboardManager.OnPrimaryClipChangedListener { sendIfNew() }
    private var handled = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        clipboard.addPrimaryClipChangedListener(onClipChanged)
        // Bei offener Benachrichtigungsleiste ("Code kopieren") kommt der Fokus erst, wenn sie zugeht.
        // Kommt er gar nicht (Sperrbildschirm, anderes Overlay), nicht stehen bleiben.
        main.postDelayed({ close() }, WAIT_FOR_FOCUS_MS)
    }

    override fun onDestroy() {
        clipboard.removePrimaryClipChangedListener(onClipChanged)
        super.onDestroy()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus || isFinishing || handled) return
        sendIfNew()
        if (handled) return
        // Nach einem Klick hat die App vielleicht noch nicht geschrieben: kurz darauf warten. Eine
        // Kopier-Meldung kommt erst nach dem Schreiben, da ist nichts Neues mehr zu erwarten.
        main.removeCallbacksAndMessages(null)
        main.postDelayed({ close() }, if (intent.getBooleanExtra(EXTRA_CLICKED, false)) WAIT_FOR_COPY_MS else 0)
    }

    private fun sendIfNew() {
        if (handled || isFinishing || !hasWindowFocus()) return
        // Erst nur die Beschreibung: das Lesen des Inhalts zeigt Android dem Nutzer jedes Mal an.
        val description = clipboard.primaryClipDescription ?: return
        val copiedAt = description.timestamp
        if (!isNewCopy(copiedAt, intent.getLongExtra(EXTRA_COPIED_AFTER, 0), sentCopyAt)) return
        handled = true
        sentCopyAt = copiedAt

        // Vom PC (oder einem anderen Geraet) hierher Geschriebenes nicht zuruecksenden. EXTRA_IS_SENSITIVE:
        // so markieren Passwortmanager ihren Inhalt. Die Konstante gibt es erst ab Android 13, gesetzt wird
        // der Wert auch auf aelteren Versionen.
        val clip = if (description.label?.startsWith(ClipboardBridge.LABEL) == true ||
            description.extras?.getBoolean("android.content.extra.IS_SENSITIVE") == true
        ) {
            null
        } else {
            clipboard.primaryClip?.takeIf { it.itemCount > 0 }
        }
        if (clip == null) {
            close()
            return
        }

        val item = clip.getItemAt(0)
        val uri = item.uri
        val imageMime = uri?.let { resolveImageMime(it, clip.description) }
        if (uri != null && imageMime != null) {
            val appContext = applicationContext
            // URI-Leserechte gelten nur solange diese Activity den Fokus hat: Bytes erst lesen, dann schliessen.
            thread(name = "YFRemote-ReadClipboardImage") {
                val bytes = runCatching {
                    contentResolver.openInputStream(uri)?.use {
                        RemoteClient.readBounded(it, RemoteClient.MAX_CLIPBOARD_IMAGE_BYTES)
                    }
                }.getOrNull()
                if (bytes != null && bytes.isNotEmpty()) {
                    RingListenerService.sendClipboardImage(appContext, bytes, imageMime)
                }
                main.post { close() }
            }
            return
        }

        val text = item.coerceToText(this)?.toString()
        if (!text.isNullOrEmpty()) RingListenerService.sendClipboard(this, text)
        close()
    }

    private fun resolveImageMime(uri: Uri, description: ClipDescription?): String? {
        val direct = runCatching { contentResolver.getType(uri) }.getOrNull()
        if (direct != null && direct.startsWith("image/", ignoreCase = true)) return direct
        if (description != null) {
            for (i in 0 until description.mimeTypeCount) {
                val mime = description.getMimeType(i)
                if (mime.startsWith("image/", ignoreCase = true) && mime != "image/*") return mime
            }
            if (description.hasMimeType("image/*")) return "image/png"
        }
        return null
    }

    private fun close() {
        main.removeCallbacksAndMessages(null)
        if (!isFinishing) finish()
        @Suppress("DEPRECATION")
        overridePendingTransition(0, 0)
    }

    companion object {
        private const val EXTRA_COPIED_AFTER = "copiedAfter"
        private const val EXTRA_CLICKED = "clicked"
        private const val WAIT_FOR_FOCUS_MS = 10_000L
        private const val WAIT_FOR_COPY_MS = 1_000L

        // Android zeigt Toasts nacheinander: der Kopier-Toast kommt Sekunden nach dem Kopieren, wenn noch
        // andere anstehen (gemessen 4,2 s hinter "YFRemote hat aus der Zwischenablage eingefuegt").
        private const val MAX_TOAST_DELAY_MS = 15_000L
        private const val MAX_CLICK_DELAY_MS = 3_000L
        private val starter by lazy { Handler(Looper.getMainLooper()) }

        /** Zeitpunkt der zuletzt gesendeten Kopie (ClipDescription.timestamp). */
        @Volatile
        private var sentCopyAt = 0L

        private val COPY = Regex("(?i)\\b(kopieren|kopiert|copy|copied)\\b")

        /** Angetippte Schaltflaeche oder System-Meldung -> "Kopieren", "Link kopieren", "Copy", "... kopiert."? */
        fun isCopyLabel(label: CharSequence?): Boolean = label != null && COPY.containsMatchIn(label)

        /**
         * Wurde der Inhalt nach [copiedAfter] kopiert, gehoert also zur Meldung, und ging er noch nicht raus?
         * Verglichen wird der Zeitpunkt, nicht der Text: derselbe Text noch einmal kopiert soll
         * wieder an den PC, der inzwischen etwas anderes haben kann. 0: Android nennt keinen Zeitpunkt.
         */
        fun isNewCopy(copiedAt: Long, copiedAfter: Long, sentCopyAt: Long): Boolean =
            copiedAt == 0L || (copiedAt != sentCopyAt && copiedAt > copiedAfter)

        // Kurz warten: die App schreibt die Zwischenablage erst nach dem Klick-Ereignis, und Klick und
        // Kopier-Meldung sollen zusammen nur ein Fenster starten. Gerade vom PC gekommener Inhalt loest
        // dieselbe Meldung aus (aber keinen Klick) - dafuer gar nicht erst starten.
        fun start(context: Context, clicked: Boolean) {
            val now = System.currentTimeMillis()
            if (!clicked && now - RingListenerService.receivedAt < 1_000) return
            starter.removeCallbacksAndMessages(null)
            starter.postDelayed({
                runCatching {
                    context.startActivity(
                        Intent(context, ClipboardSendActivity::class.java)
                            .putExtra(EXTRA_COPIED_AFTER, now - if (clicked) MAX_CLICK_DELAY_MS else MAX_TOAST_DELAY_MS)
                            .putExtra(EXTRA_CLICKED, clicked)
                            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION),
                    )
                }
            }, 300)
        }
    }
}
