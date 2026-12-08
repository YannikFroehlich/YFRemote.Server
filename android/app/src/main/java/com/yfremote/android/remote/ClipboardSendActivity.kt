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
import kotlin.concurrent.thread

// Handy -> PC beim Zwischenablage-Abgleich (Text und Bilder). Seit Android 10 liest nur die App mit
// Fokus die Zwischenablage: die Bedienungshilfe erkennt ein Tippen auf "Kopieren" und startet dieses
// durchsichtige Fenster, das fuer einen Moment den Fokus hat, den Inhalt liest und sich schliesst.
// ponytail: Heuristik ueber die Beschriftung; Kopieren per Tastenkuerzel oder ohne Text an der
// Schaltflaeche bemerkt sie nicht.
class ClipboardSendActivity : Activity() {

    private val main = Handler(Looper.getMainLooper())
    private var handled = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Bekommt das Fenster keinen Fokus (Sperrbildschirm, anderes Overlay), nicht stehen bleiben.
        main.postDelayed({ close() }, 3_000)
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus || isFinishing || handled) return
        handled = true

        val clip = (getSystemService(CLIPBOARD_SERVICE) as ClipboardManager).primaryClip
            ?.takeIf { it.itemCount > 0 }
        // ClipDescription.EXTRA_IS_SENSITIVE: so markieren Passwortmanager ihren Inhalt. Die Konstante gibt
        // es erst ab Android 13, gesetzt wird der Wert auch auf aelteren Versionen.
        if (clip == null || clip.description.extras?.getBoolean("android.content.extra.IS_SENSITIVE") == true) {
            close()
            return
        }

        val item = clip.getItemAt(0)
        val uri = item.uri
        val imageMime = uri?.let { resolveImageMime(it, clip.description) }
        if (uri != null && imageMime != null) {
            // Eigene vom PC empfangene Bilder (FileProvider) nicht wieder zuruecksenden.
            if (uri.authority == "$packageName.fileprovider") {
                close()
                return
            }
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
        private val COPY = Regex("(?i)\\b(kopieren|kopiert|copy|copied)\\b")

        /** Angetippte Schaltflaeche oder System-Meldung -> "Kopieren", "Link kopieren", "Copy", "... kopiert."? */
        fun isCopyLabel(label: CharSequence?): Boolean = label != null && COPY.containsMatchIn(label)

        // Kurz warten: die App schreibt die Zwischenablage erst nach dem Klick-Ereignis. Gerade vom PC
        // gekommener Inhalt loest bei One UI dieselbe Kopier-Meldung aus - dann nicht noch einmal lesen.
        fun start(context: Context) {
            if (System.currentTimeMillis() - RingListenerService.receivedAt < 3_000) return
            Handler(Looper.getMainLooper()).postDelayed({
                runCatching {
                    context.startActivity(
                        Intent(context, ClipboardSendActivity::class.java)
                            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION),
                    )
                }
            }, 300)
        }
    }
}
