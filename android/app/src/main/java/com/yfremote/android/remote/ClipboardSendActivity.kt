package com.yfremote.android.remote

import android.app.Activity
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.os.Handler
import android.os.Looper

// Handy -> PC beim Zwischenablage-Abgleich. Seit Android 10 liest nur die App mit Fokus die
// Zwischenablage: die Bedienungshilfe erkennt ein Tippen auf "Kopieren" und startet dieses
// durchsichtige Fenster, das fuer einen Moment den Fokus hat, den Text liest und sich schliesst.
// ponytail: Heuristik ueber die Beschriftung; Kopieren per Tastenkuerzel oder ohne Text an der
// Schaltflaeche bemerkt sie nicht.
class ClipboardSendActivity : Activity() {

    private val main = Handler(Looper.getMainLooper())

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Bekommt das Fenster keinen Fokus (Sperrbildschirm, anderes Overlay), nicht stehen bleiben.
        main.postDelayed({ close() }, 1_500)
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus || isFinishing) return
        val text = (getSystemService(CLIPBOARD_SERVICE) as ClipboardManager).primaryClip
            ?.takeIf { it.itemCount > 0 }
            ?.getItemAt(0)
            ?.coerceToText(this)
            ?.toString()
        if (!text.isNullOrEmpty()) RingListenerService.sendClipboard(this, text)
        close()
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
        // gekommener Text loest bei One UI dieselbe Kopier-Meldung aus - dann nicht noch einmal lesen.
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
