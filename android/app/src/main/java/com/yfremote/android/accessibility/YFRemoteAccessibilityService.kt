package com.yfremote.android.accessibility

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.AccessibilityService.GestureResultCallback
import android.accessibilityservice.GestureDescription
import android.content.Context
import android.graphics.Path
import android.os.Build
import android.util.DisplayMetrics
import android.util.Log
import android.view.WindowManager
import android.view.accessibility.AccessibilityEvent
import com.yfremote.android.remote.ClipboardSendActivity
import com.yfremote.android.remote.RingListenerService

// Android-Aequivalent zur Kombination aus WindowsMouseService/WindowsInputSender fuer alles,
// was ueber Gesten und globale Aktionen laeuft (siehe PLAN.md, Stufen 2 und 4). Eine
// AccessibilityService-Instanz pro Prozess, per Companion-Singleton erreichbar - gleiches Muster
// wie schon in Stufe 0 (TapAccessibilityService.instance).
class YFRemoteAccessibilityService : AccessibilityService() {

    companion object {
        var instance: YFRemoteAccessibilityService? = null
            private set

        private const val TAG = "YFRemoteAccessibility"
        private const val TAP_DURATION_MS = 50L
        private const val LONG_PRESS_DURATION_MS = 600L
        private const val SCROLL_DURATION_MS = 150L
        private const val SCROLL_PIXELS_PER_UNIT = 0.5f
        private const val MIN_SCROLL_DISTANCE_PX = 40f
        private const val MAX_SCROLL_DISTANCE_PX = 400f
    }

    private var overlay: VirtualCursorOverlay? = null
    private var cursorX = 0f
    private var cursorY = 0f
    private var activeStroke: GestureDescription.StrokeDescription? = null
    private var dragEndX = 0f
    private var dragEndY = 0f

    override fun onServiceConnected() {
        super.onServiceConnected()
        instance = this
        overlay = VirtualCursorOverlay(this)
        val (w, h) = screenSize()
        cursorX = w / 2f
        cursorY = h / 2f
        Log.i(TAG, "Accessibility-Dienst verbunden.")
    }

    override fun onDestroy() {
        overlay?.hide()
        overlay = null
        instance = null
        super.onDestroy()
    }

    // Zwischenablage-Abgleich Handy -> PC: ein Kopieren holt den Text (ClipboardSendActivity). Erkannt
    // am Tippen auf "Kopieren" oder an der Kopier-Meldung des Systems: Chromes Auswahlleiste meldet
    // keinen Klick, One UI zeigt nach jedem Kopieren aber einen Toast von systemui ("... kopiert.",
    // gemessen am S25 am 30.11.2026). Manche Apps melden es nur mit einem eigenen Toast ("Nachricht
    // kopiert"). Eine Bedienungshilfe darf aus dem Hintergrund ein Fenster starten. notificationTimeout
    // muss 0 sein: sonst liefert Android von mehreren Ereignissen eines Typs kurz nacheinander nur das
    // letzte, und eine Benachrichtigung verschluckt den Kopier-Toast.
    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        if (event == null || event.packageName == packageName) return
        val clicked = event.eventType == AccessibilityEvent.TYPE_VIEW_CLICKED
        val copied = clicked ||
            event.packageName == "com.android.systemui" ||
            event.className == "android.widget.Toast"
        if (!copied) return
        val label = event.text.joinToString(" ") + " " + (event.contentDescription ?: "")
        if (ClipboardSendActivity.isCopyLabel(label) && RingListenerService.syncsClipboard(this)) {
            ClipboardSendActivity.start(this, clicked)
        }
    }

    override fun onInterrupt() {}

    /** Bewegt den virtuellen Cursor; setzt waehrend eines aktiven Drags die Gesture-Stroke fort. */
    fun moveCursor(deltaX: Int, deltaY: Int) {
        val (w, h) = screenSize()
        cursorX = (cursorX + deltaX).coerceIn(0f, (w - 1).coerceAtLeast(0).toFloat())
        cursorY = (cursorY + deltaY).coerceIn(0f, (h - 1).coerceAtLeast(0).toFloat())

        if (overlay == null) overlay = VirtualCursorOverlay(this)
        overlay?.show(cursorX, cursorY)

        activeStroke?.let { continueDragStroke(willContinue = true) }
    }

    /** Setzt den Cursor auf normierte Bildschirmkoordinaten (0..1, passend zu MediaProjection und dispatchGesture). */
    fun moveCursorAbsolute(normX: Double, normY: Double) {
        val (w, h) = screenSize()
        cursorX = (normX.coerceIn(0.0, 1.0) * (w - 1).coerceAtLeast(0)).toFloat()
        cursorY = (normY.coerceIn(0.0, 1.0) * (h - 1).coerceAtLeast(0)).toFloat()

        if (overlay == null) overlay = VirtualCursorOverlay(this)
        overlay?.show(cursorX, cursorY)

        activeStroke?.let { continueDragStroke(willContinue = true) }
    }

    /** Tippt oder haelt direkt an normierten Bildschirmkoordinaten (Tab "Bildschirm"). */
    fun screenClick(normX: Double, normY: Double, longPress: Boolean) {
        val (w, h) = screenSize()
        cursorX = (normX.coerceIn(0.0, 1.0) * (w - 1).coerceAtLeast(0)).toFloat()
        cursorY = (normY.coerceIn(0.0, 1.0) * (h - 1).coerceAtLeast(0)).toFloat()
        if (longPress) longPress() else tap()
    }

    private fun screenSize(): Pair<Int, Int> {
        val wm = getSystemService(Context.WINDOW_SERVICE) as WindowManager
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val bounds = wm.maximumWindowMetrics.bounds
            bounds.width().coerceAtLeast(1) to bounds.height().coerceAtLeast(1)
        } else {
            val metrics = DisplayMetrics()
            @Suppress("DEPRECATION")
            wm.defaultDisplay.getRealMetrics(metrics)
            metrics.widthPixels.coerceAtLeast(1) to metrics.heightPixels.coerceAtLeast(1)
        }
    }

    // Der Dienst laeuft weiter, solange er in den Einstellungen aktiv ist - ohne diesen Aufruf
    // bliebe der Marker nach dem Trennen oder nach "Dienst stoppen" stehen. Der naechste
    // moveCursor() zeigt ihn wieder an.
    fun hideCursor() {
        overlay?.hide()
    }

    fun tap() = dispatchStroke(cursorPath(), TAP_DURATION_MS)

    fun longPress() = dispatchStroke(cursorPath(), LONG_PRESS_DURATION_MS)

    fun mouseDown() {
        val stroke = GestureDescription.StrokeDescription(cursorPath(), 0, TAP_DURATION_MS, true)
        activeStroke = stroke
        dragEndX = cursorX
        dragEndY = cursorY
        dispatch(GestureDescription.Builder().addStroke(stroke).build())
    }

    fun mouseUp() = continueDragStroke(willContinue = false)

    // Eine fortgesetzte Stroke muss dort beginnen, wo die vorherige endete - ein blosser
    // moveTo(Cursor) an neuer Position bricht die Geste ab (Log: "Geste abgebrochen").
    private fun continueDragStroke(willContinue: Boolean) {
        val stroke = activeStroke ?: return
        val path = Path().apply {
            moveTo(dragEndX, dragEndY)
            if (dragEndX != cursorX || dragEndY != cursorY) lineTo(cursorX, cursorY)
        }
        dragEndX = cursorX
        dragEndY = cursorY
        val continued = stroke.continueStroke(path, 0, TAP_DURATION_MS, willContinue)
        activeStroke = if (willContinue) continued else null
        dispatch(GestureDescription.Builder().addStroke(continued).build())
    }

    fun scroll(deltaX: Int?, deltaY: Int?) {
        // Gleiche Bedeutung wie das Mausrad unter Windows (WindowsMouseService): positives delta
        // scrollt nach oben, positives deltaX nach rechts. Der Finger wischt jeweils in die
        // Gegenrichtung - nach unten, um nach oben zu scrollen, nach links, um nach rechts zu scrollen.
        val dx = -(deltaX ?: 0) * SCROLL_PIXELS_PER_UNIT
        val dy = (deltaY ?: 0) * SCROLL_PIXELS_PER_UNIT

        val distance = kotlin.math.hypot(dx, dy).coerceIn(MIN_SCROLL_DISTANCE_PX, MAX_SCROLL_DISTANCE_PX)
        if (distance <= 0f) return

        val (w, h) = screenSize()
        val scale = distance / kotlin.math.max(kotlin.math.hypot(dx, dy), 0.01f)
        val endX = (cursorX + dx * scale).coerceIn(0f, (w - 1).coerceAtLeast(0).toFloat())
        val endY = (cursorY + dy * scale).coerceIn(0f, (h - 1).coerceAtLeast(0).toFloat())

        val path = Path().apply {
            moveTo(cursorX, cursorY)
            lineTo(endX, endY)
        }
        dispatchStroke(path, SCROLL_DURATION_MS)
    }

    fun lockScreen(): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.P) return false
        return performGlobalAction(GLOBAL_ACTION_LOCK_SCREEN)
    }

    fun goHome(): Boolean = performGlobalAction(GLOBAL_ACTION_HOME)

    fun goBack(): Boolean = performGlobalAction(GLOBAL_ACTION_BACK)

    fun openRecents(): Boolean = performGlobalAction(GLOBAL_ACTION_RECENTS)

    private fun cursorPath() = Path().apply { moveTo(cursorX, cursorY) }

    private fun dispatchStroke(path: Path, durationMs: Long) {
        val stroke = GestureDescription.StrokeDescription(path, 0, durationMs)
        dispatch(GestureDescription.Builder().addStroke(stroke).build())
    }

    // dispatchGesture() meldet Fehler nur ueber Rueckgabewert und Callback - ohne das Log ist eine
    // abgelehnte oder abgebrochene Geste auf dem steuernden Geraet nicht von "Erfolg" zu
    // unterscheiden, weil die Antwort schon raus ist, bevor die Geste laeuft.
    private fun dispatch(gesture: GestureDescription) {
        val accepted = dispatchGesture(gesture, object : GestureResultCallback() {
            override fun onCancelled(description: GestureDescription?) {
                Log.w(TAG, "Geste abgebrochen (x=$cursorX, y=$cursorY).")
            }
        }, null)
        if (!accepted) Log.w(TAG, "Geste abgelehnt (x=$cursorX, y=$cursorY).")
    }
}
