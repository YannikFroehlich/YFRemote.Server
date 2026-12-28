package com.yfremote.android.remote

import android.app.Activity
import android.content.pm.ActivityInfo
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.media.MediaCodec
import android.media.MediaFormat
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.util.Base64
import android.util.TypedValue
import android.view.Gravity
import android.view.MotionEvent
import android.view.Surface
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.View
import android.view.ViewGroup
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.widget.FrameLayout
import android.widget.ImageButton
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import com.yfremote.android.R
import java.io.BufferedInputStream
import java.io.DataInputStream
import java.io.EOFException
import java.io.IOException
import java.net.InetAddress
import java.net.Socket
import java.net.URLEncoder
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import javax.net.SocketFactory
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.pow
import kotlin.math.roundToInt
import kotlin.math.sin
import okhttp3.Call
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONArray
import org.json.JSONObject

// Nativer 120-Hz-Zeichentablett-Modus nach scrcpy-Prinzip: Hardware-MediaCodec dekodiert den
// Roh-H.264-Strom (/screen/video/raw) ohne Browser-/fMP4-Puffer direkt in eine SurfaceView,
// waehrend MotionEvent den S-Pen mit voller 240-Hz-Historie ueber TCP_NODELAY an den PC schickt.
class TabletActivity : Activity(), SurfaceHolder.Callback {

    private lateinit var root: FrameLayout
    private lateinit var surfaceView: SurfaceView
    private lateinit var statusView: TextView
    private lateinit var quickBar: LinearLayout
    private lateinit var eraserButton: ImageButton
    private lateinit var handleButton: ImageButton
    private lateinit var menuCard: LinearLayout
    private lateinit var monitorRow: LinearLayout
    private lateinit var monitorLabel: TextView
    private lateinit var curveLabel: TextView
    private lateinit var barrelRow: LinearLayout
    private lateinit var barrelIcon: ImageView
    private lateinit var barrelLabel: TextView
    private lateinit var quickRow: LinearLayout
    private lateinit var quickIcon: ImageView
    private lateinit var quickLabel: TextView
    private lateinit var http: OkHttpClient

    private var themeBackground: Int = 0
    private var themeSurface: Int = 0
    private var themeLine: Int = 0
    private var themeText: Int = 0
    private var themeAccent: Int = 0
    private var themeDanger: Int = 0
    private var menuOpen: Boolean = false
    private var handleDownRawX = 0f
    private var handleDownRawY = 0f
    private var handleStartX = 0f
    private var handleStartY = 0f
    private var handleMoved = false

    private lateinit var origin: String
    private lateinit var token: String
    private var caBase64: String? = null
    private var mode: String = MODE_TABLET
    private var requestedFpsExtra: Int = 0
    private var pressureCurve: String = "linear"
    private var barrelEraser: Boolean = false
    private var quality: String = "balanced"
    @Volatile
    private var selectedMonitor: String? = null
    @Volatile
    private var monitors: List<String> = emptyList()

    @Volatile
    private var videoWidth: Int = 1920
    @Volatile
    private var videoHeight: Int = 1080

    private val running = AtomicBoolean(true)
    private val streamGeneration = AtomicInteger(0)
    private val activeCall = AtomicReference<Call?>(null)
    private val activeSocket = AtomicReference<WebSocket?>(null)
    private val socketAttempt = AtomicInteger(0)

    // Was dem Bild oder der Eingabe gerade fehlt, null = laeuft; steht in statusView.
    @Volatile
    private var videoProblem: String? = null
    @Volatile
    private var socketProblem: String? = null

    @Volatile
    private var currentSurface: Surface? = null
    private var videoThread: Thread? = null
    private var wsReconnectThread: Thread? = null
    private var displayHeartbeatThread: Thread? = null

    private var eraserMode = false
    private var penInRange = false
    private val penGone = Runnable { sendPenOutOfRange() }
    private var lastPenSentMs = 0L

    // Ein-Finger-Klick und Ziehen im nativen Zweitmonitor-Modus.
    private var displayTouchPointerId = MotionEvent.INVALID_POINTER_ID
    private var displayTouchDownX = 0f
    private var displayTouchDownY = 0f
    private var displayDragging = false
    private var displayLastMoveMs = 0L

    // 2-Finger-Zoom und Scrollen ohne Stift.
    private var gestureMode: String? = null
    private var pinchStartDist = 0f
    private var zoomDist = 0f
    private var pinchStartX = 0f
    private var pinchStartY = 0f
    private var lastCenterX = 0f
    private var lastCenterY = 0f
    private var scrollTargetSent = false
    private var lastScrollMs = 0L

    private val isDisplayMode: Boolean
        get() = mode == MODE_DISPLAY

    private val isUsbConnection: Boolean
        get() = origin == RemoteDevices.USB_URL

    private val targetFps: Int
        get() = if (requestedFpsExtra > 0) {
            requestedFpsExtra.coerceIn(30, 120)
        } else if (isUsbConnection) {
            USB_FPS
        } else {
            WIFI_FPS
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        mode = intent.getStringExtra(EXTRA_MODE) ?: MODE_TABLET
        requestedFpsExtra = intent.getIntExtra(EXTRA_FPS, 0)
        origin = intent.getStringExtra(EXTRA_ORIGIN) ?: return finish()
        token = intent.getStringExtra(EXTRA_TOKEN) ?: return finish()
        caBase64 = intent.getStringExtra(EXTRA_CA)
        selectedMonitor = intent.getStringExtra(EXTRA_MONITOR)?.takeIf { it.isNotEmpty() }
        pressureCurve = intent.getStringExtra(EXTRA_PRESSURE_CURVE) ?: "linear"
        barrelEraser = intent.getBooleanExtra(EXTRA_BARREL_ERASERS, false)
        quality = intent.getStringExtra(EXTRA_QUALITY) ?: "balanced"
        loadThemeColors(intent.getStringExtra(EXTRA_THEME_JSON))

        requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        if (isUsbConnection || targetFps > 60) {
            lockMaxRefreshRate()
        }

        http = buildHttpClient(caBase64)
        buildLayout()
        setSystemBarsHidden()
        if (!isDisplayMode) {
            loadMonitorsAsync()
        } else {
            startDisplayHeartbeat()
        }
        connectWebSocket()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) {
            setSystemBarsHidden()
        }
    }

    override fun onDestroy() {
        running.set(false)
        sendPenOutOfRange()
        if (displayDragging) {
            displayDragging = false
            activeSocket.get()?.send(JSONObject().put("type", "mouseUp").put("button", "left").toString())
        }
        stopVideoStream()
        displayHeartbeatThread?.interrupt()
        displayHeartbeatThread = null
        activeSocket.getAndSet(null)?.close(1000, "closed")
        wsReconnectThread?.interrupt()
        super.onDestroy()
    }

    override fun surfaceCreated(holder: SurfaceHolder) {
        currentSurface = holder.surface
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            runCatching {
                holder.surface.setFrameRate(
                    targetFps.toFloat(),
                    Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE,
                )
            }
        }
        startVideoStream(holder.surface)
    }

    override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
        currentSurface = holder.surface
    }

    override fun surfaceDestroyed(holder: SurfaceHolder) {
        currentSurface = null
        stopVideoStream()
    }

    private fun loadThemeColors(themeJson: String?) {
        themeBackground = getColor(R.color.brand_background)
        themeSurface = getColor(R.color.brand_surface)
        themeLine = getColor(R.color.brand_surface_stroke)
        themeText = getColor(R.color.brand_text)
        themeAccent = getColor(R.color.brand_accent)
        themeDanger = getColor(R.color.brand_error)
        if (themeJson.isNullOrBlank()) return
        runCatching {
            val obj = JSONObject(themeJson)
            parseCssColor(obj.optString("background"))?.let { themeBackground = it }
            parseCssColor(obj.optString("surface"))?.let { themeSurface = it }
            parseCssColor(obj.optString("line"))?.let { themeLine = it }
            parseCssColor(obj.optString("text"))?.let { themeText = it }
            parseCssColor(obj.optString("accent"))?.let { themeAccent = it }
            parseCssColor(obj.optString("danger"))?.let { themeDanger = it }
        }
    }

    private fun withAlpha(color: Int, alpha: Int): Int =
        Color.argb(alpha.coerceIn(0, 255), Color.red(color), Color.green(color), Color.blue(color))

    private fun buildLayout() {
        root = FrameLayout(this).apply {
            setBackgroundColor(themeBackground)
        }

        surfaceView = SurfaceView(this).apply {
            holder.addCallback(this@TabletActivity)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                isAutoHandwritingEnabled = false
            }
            setOnTouchListener { view, event ->
                if (menuOpen && event.actionMasked == MotionEvent.ACTION_DOWN) {
                    setMenuOpen(false)
                }
                handleInputEvent(view, event, isHover = false)
            }
            setOnHoverListener { view, event -> handleInputEvent(view, event, isHover = true) }
        }
        root.addView(
            surfaceView,
            FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT,
                Gravity.CENTER,
            ),
        )
        root.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> updateSurfaceAspect() }

        videoProblem = "$targetFps Hz Verbindung..."
        statusView = TextView(this).apply {
            text = videoProblem
            setTextColor(withAlpha(themeText, 215))
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
            gravity = Gravity.CENTER
            background = cardDrawable(withAlpha(themeSurface, 220), themeLine, 12)
            setPadding(dp(16), dp(10), dp(16), dp(10))
        }
        root.addView(
            statusView,
            FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT,
                ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.CENTER,
            ),
        )

        // Oben links: schnelle Zeichen-Symbole im YFRemote-.snap-switch-Stil (nur im Zeichentablett-Modus).
        // Erst nach dem Einschalten im Menue, weil jede Zeichen-App eigene Knoepfe und Kuerzel hat.
        quickBar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            visibility = View.GONE
        }
        quickBar.addView(makeQuickIconButton(R.drawable.ic_tablet_undo, "Rueckgaengig") { sendHotkey("CTRL", "Z") })
        quickBar.addView(makeQuickIconButton(R.drawable.ic_tablet_redo, "Wiederholen") { sendRedo() })
        eraserButton = makeQuickIconButton(R.drawable.ic_tablet_eraser, "Radierer") {
            eraserMode = !eraserMode
            updateEraserButton()
        }
        quickBar.addView(eraserButton)
        root.addView(
            quickBar,
            FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT,
                ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.TOP or Gravity.START,
            ).apply {
                setMargins(dp(12), dp(12), dp(12), dp(12))
            },
        )

        // Oben rechts: verschiebbarer runder YFRemote-Menue-Griff (wie screen-view__handle).
        handleButton = ImageButton(this).apply {
            contentDescription = "Menue"
            setImageResource(R.mipmap.ic_launcher_foreground)
            scaleType = ImageView.ScaleType.CENTER_CROP
            setPadding(dp(4), dp(4), dp(4), dp(4))
            background = circleDrawable(withAlpha(themeSurface, 225), themeLine)
            elevation = dp(6).toFloat()
            setOnTouchListener { view, event -> handleMenuHandleTouch(view, event) }
        }
        root.addView(
            handleButton,
            FrameLayout.LayoutParams(dp(44), dp(44), Gravity.TOP or Gravity.END).apply {
                setMargins(dp(12), dp(12), dp(12), dp(12))
            },
        )

        // Ausklappbares YFRemote-Menue (Monitor, Druckkurve, Seitentaste, Vollbild beenden).
        menuCard = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            val pad = dp(8)
            setPadding(pad, pad, pad, pad)
            background = cardDrawable(withAlpha(themeSurface, 240), themeLine, 14)
            elevation = dp(10).toFloat()
            visibility = View.GONE
        }

        val (mRow, _, mLabel) = makeMenuRow(R.drawable.ic_tablet_monitor, "Monitor") {
            cycleMonitor()
            setMenuOpen(false)
        }
        monitorRow = mRow.apply { visibility = View.GONE }
        monitorLabel = mLabel
        menuCard.addView(monitorRow)

        val (cRow, _, cLabel) = makeMenuRow(R.drawable.ic_tablet_pen, pressureCurveLabel()) {
            cyclePressureCurve()
        }
        curveLabel = cLabel
        if (isDisplayMode) cRow.visibility = View.GONE
        menuCard.addView(cRow)

        val (bRow, bIcon, bLabel) = makeMenuRow(R.drawable.ic_tablet_eraser, "Seitentaste = Radierer") {
            barrelEraser = !barrelEraser
            updateBarrelRow()
        }
        barrelRow = bRow
        barrelIcon = bIcon
        barrelLabel = bLabel
        updateBarrelRow()
        if (isDisplayMode) barrelRow.visibility = View.GONE
        menuCard.addView(barrelRow)

        val (qRow, qIcon, qLabel) = makeMenuRow(R.drawable.ic_tablet_undo, "Zeichen-Tasten") {
            showQuickButtons(quickBar.visibility != View.VISIBLE)
        }
        quickRow = qRow
        quickIcon = qIcon
        quickLabel = qLabel
        if (isDisplayMode) quickRow.visibility = View.GONE else showQuickButtons(prefs().getBoolean(PREF_QUICK_BUTTONS, false))
        menuCard.addView(quickRow)

        val (closeRow, _, _) = makeMenuRow(R.drawable.ic_nav_close, "Vollbild beenden", isLast = true) {
            finish()
        }
        menuCard.addView(closeRow)

        root.addView(
            menuCard,
            FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT,
                ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.TOP or Gravity.END,
            ).apply {
                setMargins(dp(12), dp(64), dp(12), dp(12))
            },
        )

        setContentView(root)
    }

    private fun makeQuickIconButton(iconRes: Int, description: String, onClick: () -> Unit): ImageButton =
        ImageButton(this).apply {
            contentDescription = description
            setImageResource(iconRes)
            imageTintList = ColorStateList.valueOf(themeText)
            scaleType = ImageView.ScaleType.CENTER_INSIDE
            setPadding(dp(10), dp(10), dp(10), dp(10))
            background = cardDrawable(withAlpha(themeSurface, 200), themeLine, 10)
            elevation = dp(4).toFloat()
            layoutParams = LinearLayout.LayoutParams(dp(40), dp(40)).apply {
                marginEnd = dp(6)
            }
            setOnClickListener { onClick() }
        }

    private fun makeMenuRow(
        iconRes: Int,
        title: String,
        isLast: Boolean = false,
        onClick: () -> Unit,
    ): Triple<LinearLayout, ImageView, TextView> {
        val icon = ImageView(this).apply {
            setImageResource(iconRes)
            imageTintList = ColorStateList.valueOf(themeText)
            layoutParams = LinearLayout.LayoutParams(dp(18), dp(18)).apply {
                marginEnd = dp(10)
            }
        }
        val label = TextView(this).apply {
            text = title
            setTextColor(themeText)
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 13.5f)
            typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
        }
        val row = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(12), dp(10), dp(14), dp(10))
            minimumWidth = dp(190)
            background = cardDrawable(withAlpha(themeLine, 70), Color.TRANSPARENT, 10)
            layoutParams = LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.WRAP_CONTENT,
            ).apply {
                if (!isLast) bottomMargin = dp(6)
            }
            addView(icon)
            addView(label)
            setOnClickListener { onClick() }
        }
        return Triple(row, icon, label)
    }

    private fun handleMenuHandleTouch(view: View, event: MotionEvent): Boolean {
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                handleDownRawX = event.rawX
                handleDownRawY = event.rawY
                handleStartX = view.x
                handleStartY = view.y
                handleMoved = false
                return true
            }
            MotionEvent.ACTION_MOVE -> {
                val dx = event.rawX - handleDownRawX
                val dy = event.rawY - handleDownRawY
                if (!handleMoved && hypot(dx, dy) >= dp(8)) {
                    handleMoved = true
                    if (menuOpen) setMenuOpen(false)
                }
                if (handleMoved && root.width > view.width && root.height > view.height) {
                    val margin = dp(8).toFloat()
                    view.x = (handleStartX + dx).coerceIn(margin, (root.width - view.width - margin).coerceAtLeast(margin))
                    view.y = (handleStartY + dy).coerceIn(margin, (root.height - view.height - margin).coerceAtLeast(margin))
                }
                return true
            }
            MotionEvent.ACTION_UP -> {
                if (!handleMoved) {
                    setMenuOpen(!menuOpen)
                }
                return true
            }
            MotionEvent.ACTION_CANCEL -> return true
        }
        return false
    }

    private fun setMenuOpen(open: Boolean) {
        menuOpen = open
        handleButton.background = if (open) {
            circleDrawable(withAlpha(themeAccent, 65), themeAccent)
        } else {
            circleDrawable(withAlpha(themeSurface, 225), themeLine)
        }
        if (open) {
            menuCard.visibility = View.VISIBLE
            menuCard.post { positionMenuNearHandle() }
        } else {
            menuCard.visibility = View.GONE
        }
    }

    private fun positionMenuNearHandle() {
        if (!menuOpen || root.width <= 0 || root.height <= 0) return
        val margin = dp(12).toFloat()
        val gap = dp(8).toFloat()
        val cardW = menuCard.width.toFloat().coerceAtLeast(dp(200).toFloat())
        val cardH = menuCard.height.toFloat().coerceAtLeast(dp(120).toFloat())
        val openLeft = handleButton.x + handleButton.width / 2f >= root.width / 2f
        val openUp = handleButton.y + handleButton.height / 2f >= root.height / 2f
        val targetX = if (openLeft) handleButton.x + handleButton.width - cardW else handleButton.x
        val targetY = if (openUp) handleButton.y - cardH - gap else handleButton.y + handleButton.height + gap
        menuCard.x = targetX.coerceIn(margin, (root.width - cardW - margin).coerceAtLeast(margin))
        menuCard.y = targetY.coerceIn(margin, (root.height - cardH - margin).coerceAtLeast(margin))
    }

    private fun updateEraserButton() {
        if (eraserMode) {
            eraserButton.background = cardDrawable(withAlpha(themeAccent, 85), themeAccent, 10)
            eraserButton.imageTintList = ColorStateList.valueOf(themeAccent)
        } else {
            eraserButton.background = cardDrawable(withAlpha(themeSurface, 200), themeLine, 10)
            eraserButton.imageTintList = ColorStateList.valueOf(themeText)
        }
    }

    private fun updateBarrelRow() = markRow(barrelRow, barrelIcon, barrelLabel, barrelEraser)

    private fun prefs() = getSharedPreferences("tablet", MODE_PRIVATE)

    private fun showQuickButtons(show: Boolean) {
        prefs().edit().putBoolean(PREF_QUICK_BUTTONS, show).apply()
        quickBar.visibility = if (show) View.VISIBLE else View.GONE
        markRow(quickRow, quickIcon, quickLabel, show)
        if (!show) {
            // Ohne den Knopf liesse sich der Radierer nicht mehr ausschalten.
            eraserMode = false
            updateEraserButton()
        }
    }

    private fun markRow(row: LinearLayout, icon: ImageView, label: TextView, on: Boolean) {
        row.background = if (on) {
            cardDrawable(withAlpha(themeAccent, 60), themeAccent, 10)
        } else {
            cardDrawable(withAlpha(themeLine, 70), Color.TRANSPARENT, 10)
        }
        val color = if (on) themeAccent else themeText
        icon.imageTintList = ColorStateList.valueOf(color)
        label.setTextColor(color)
    }

    private fun pressureCurveLabel(): String = when (pressureCurve) {
        "soft" -> "Druck: Weich"
        "firm" -> "Druck: Fest"
        else -> "Druck: Linear"
    }

    private fun cyclePressureCurve() {
        pressureCurve = when (pressureCurve) {
            "soft" -> "linear"
            "linear" -> "firm"
            else -> "soft"
        }
        curveLabel.text = pressureCurveLabel()
    }

    private fun cardDrawable(fill: Int, stroke: Int, radiusDp: Int): GradientDrawable =
        GradientDrawable().apply {
            shape = GradientDrawable.RECTANGLE
            cornerRadius = dp(radiusDp).toFloat()
            setColor(fill)
            if (stroke != Color.TRANSPARENT) {
                setStroke(dp(1), stroke)
            }
        }

    private fun circleDrawable(fill: Int, stroke: Int): GradientDrawable =
        GradientDrawable().apply {
            shape = GradientDrawable.OVAL
            setColor(fill)
            if (stroke != Color.TRANSPARENT) {
                setStroke(dp(1), stroke)
            }
        }

    private fun dp(value: Int): Int =
        TypedValue.applyDimension(
            TypedValue.COMPLEX_UNIT_DIP,
            value.toFloat(),
            resources.displayMetrics,
        ).roundToInt()

    private fun updateSurfaceAspect() {
        val parentWidth = root.width
        val parentHeight = root.height
        if (parentWidth <= 0 || parentHeight <= 0 || videoWidth <= 0 || videoHeight <= 0) {
            return
        }
        val videoAspect = videoWidth.toDouble() / videoHeight.toDouble()
        val parentAspect = parentWidth.toDouble() / parentHeight.toDouble()
        val targetWidth: Int
        val targetHeight: Int
        if (videoAspect > parentAspect) {
            targetWidth = parentWidth
            targetHeight = (parentWidth / videoAspect).roundToInt().coerceAtLeast(1)
        } else {
            targetHeight = parentHeight
            targetWidth = (parentHeight * videoAspect).roundToInt().coerceAtLeast(1)
        }

        val params = surfaceView.layoutParams as FrameLayout.LayoutParams
        if (params.width != targetWidth || params.height != targetHeight) {
            params.width = targetWidth
            params.height = targetHeight
            surfaceView.layoutParams = params
        }
    }

    private fun lockMaxRefreshRate() {
        @Suppress("DEPRECATION")
        val currentDisplay = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) display else windowManager.defaultDisplay
        val modes = currentDisplay?.supportedModes ?: return
        val active = currentDisplay.mode ?: return
        val best = modes
            .filter { it.physicalWidth == active.physicalWidth && it.physicalHeight == active.physicalHeight }
            .maxByOrNull { it.refreshRate }
            ?: modes.maxByOrNull { it.refreshRate }
            ?: return
        window.attributes = window.attributes.apply {
            preferredDisplayModeId = best.modeId
            preferredRefreshRate = best.refreshRate
        }
    }

    @Suppress("DEPRECATION")
    private fun setSystemBarsHidden() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            window.insetsController?.run {
                hide(WindowInsets.Type.systemBars())
                systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            }
        } else {
            window.decorView.systemUiVisibility =
                View.SYSTEM_UI_FLAG_FULLSCREEN or
                    View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or
                    View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
        }
    }

    private fun loadMonitorsAsync() {
        Thread {
            val request = Request.Builder()
                .url("$origin/screen/monitors")
                .header("Authorization", "Bearer $token")
                .header("Origin", origin)
                .get()
                .build()
            runCatching {
                http.newCall(request).execute().use { response ->
                    if (!response.isSuccessful) return@use
                    val body = response.body?.string() ?: return@use
                    val array = JSONObject(body).optJSONArray("monitors") ?: return@use
                    val ids = mutableListOf<String>()
                    for (i in 0 until array.length()) {
                        val id = array.optJSONObject(i)?.optString("id").orEmpty()
                        if (id.isNotEmpty()) ids.add(id)
                    }
                    monitors = ids
                    if (ids.size > 1) {
                        runOnUiThread {
                            monitorRow.visibility = View.VISIBLE
                            updateMonitorLabel()
                        }
                    }
                }
            }
        }.start()
    }

    private fun cycleMonitor() {
        val list = monitors
        if (list.size <= 1) return
        sendPenOutOfRange()
        val currentIdx = list.indexOf(selectedMonitor)
        selectedMonitor = list[(currentIdx + 1) % list.size]
        updateMonitorLabel()
        currentSurface?.let { startVideoStream(it) }
    }

    private fun updateMonitorLabel() {
        val idx = monitors.indexOf(selectedMonitor)
        monitorLabel.text = if (idx >= 0) "Monitor ${idx + 1} / ${monitors.size}" else "Monitor wechseln"
    }

    private fun startVideoStream(surface: Surface) {
        stopVideoStream()
        val generation = streamGeneration.incrementAndGet()
        videoThread = Thread({
            while (running.get() && streamGeneration.get() == generation) {
                var status: Int? = null
                try {
                    runRawVideoSession(surface, generation)
                } catch (e: Exception) {
                    // Bei Aufloesungswechsel oder kurzer Unterbrechung direkt neu verbinden.
                    status = (e as? HttpStatusException)?.code
                    if (running.get() && streamGeneration.get() == generation) {
                        videoProblem = connectionProblem(status)
                        updateStatus()
                    }
                }
                if (running.get() && streamGeneration.get() == generation) {
                    SystemClock.sleep(retryDelayMs(status, 250))
                }
            }
        }, "YFRemote-RawVideo").apply { start() }
    }

    private fun stopVideoStream() {
        streamGeneration.incrementAndGet()
        activeCall.getAndSet(null)?.cancel()
        videoThread?.interrupt()
        videoThread = null
    }

    private fun runRawVideoSession(surface: Surface, generation: Int) {
        val (targetWidth, bitrateKbps) = when (quality) {
            "performance" -> 1280 to 8000
            "quality" -> 2560 to 24000
            else -> 1920 to 16000
        }
        val monitorQuery = selectedMonitor?.let { "&monitor=${URLEncoder.encode(it, "UTF-8")}" }.orEmpty()
        val requestedFps = targetFps
        val url = "$origin/screen/video/raw?width=$targetWidth&bitrate=$bitrateKbps&fps=$requestedFps$monitorQuery"
        val request = Request.Builder()
            .url(url)
            .header("Authorization", "Bearer $token")
            .header("Origin", origin)
            .get()
            .build()

        val call = http.newCall(request)
        activeCall.set(call)
        call.execute().use { response ->
            if (!response.isSuccessful) {
                throw HttpStatusException(response.code)
            }
            val width = response.header("X-Width")?.toIntOrNull()?.coerceAtLeast(16) ?: 1920
            val height = response.header("X-Height")?.toIntOrNull()?.coerceAtLeast(16) ?: 1080
            val fps = response.header("X-Fps")?.toIntOrNull()?.coerceIn(30, 120) ?: requestedFps
            videoWidth = width
            videoHeight = height
            videoProblem = null
            runOnUiThread { updateSurfaceAspect() }
            updateStatus()

            val bodyStream = response.body?.byteStream() ?: throw IOException("Empty stream")
            val input = DataInputStream(BufferedInputStream(bodyStream, 64 * 1024))

            val codec = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
            val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, width, height).apply {
                setInteger(MediaFormat.KEY_PRIORITY, 0)
                setInteger(MediaFormat.KEY_OPERATING_RATE, fps)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
                }
            }
            codec.configure(format, surface, null, 0)
            codec.start()

            val sessionAlive = AtomicBoolean(true)
            val outputThread = Thread({
                val info = MediaCodec.BufferInfo()
                while (sessionAlive.get() && running.get() && streamGeneration.get() == generation) {
                    try {
                        var index = codec.dequeueOutputBuffer(info, 10_000)
                        if (index < 0) continue
                        // Falls mehrere Bilder fertig im Decoder liegen, aeltere ueberspringen und
                        // nur das allerneueste ohne Pufferverzoegerung darstellen.
                        while (true) {
                            val next = codec.dequeueOutputBuffer(info, 0)
                            if (next >= 0) {
                                codec.releaseOutputBuffer(index, false)
                                index = next
                            } else {
                                break
                            }
                        }
                        codec.releaseOutputBuffer(index, true)
                    } catch (_: IllegalStateException) {
                        break
                    }
                }
            }, "YFRemote-VideoOut").apply { start() }

            try {
                var packetBuf = ByteArray(128 * 1024)
                while (running.get() && streamGeneration.get() == generation) {
                    val header = try {
                        input.readLong()
                    } catch (_: EOFException) {
                        break
                    }
                    val length = input.readInt()
                    if (length <= 0 || length > MAX_PACKET_BYTES) {
                        throw IOException("Invalid raw packet length: $length")
                    }
                    if (length > packetBuf.size) {
                        packetBuf = ByteArray(length)
                    }
                    input.readFully(packetBuf, 0, length)

                    val isConfig = (header and RAW_FLAG_CONFIG) != 0L
                    val isKeyframe = (header and RAW_FLAG_KEYFRAME) != 0L
                    val ptsUs = header and RAW_PTS_MASK
                    var flags = 0
                    if (isConfig) flags = flags or MediaCodec.BUFFER_FLAG_CODEC_CONFIG
                    if (isKeyframe) flags = flags or MediaCodec.BUFFER_FLAG_KEY_FRAME

                    var inputIndex = -1
                    while (inputIndex < 0 && running.get() && streamGeneration.get() == generation) {
                        inputIndex = codec.dequeueInputBuffer(10_000)
                    }
                    if (inputIndex < 0) break

                    val inputBuffer = codec.getInputBuffer(inputIndex) ?: continue
                    inputBuffer.clear()
                    inputBuffer.put(packetBuf, 0, length)
                    codec.queueInputBuffer(inputIndex, 0, length, ptsUs, flags)
                }
            } finally {
                sessionAlive.set(false)
                outputThread.interrupt()
                runCatching { outputThread.join(300) }
                runCatching { codec.stop() }
                runCatching { codec.release() }
            }
        }
    }

    private fun updateStatus() = runOnUiThread {
        val problem = videoProblem ?: socketProblem
        if (problem != null) statusView.text = problem
        statusView.visibility = if (problem == null) View.GONE else View.VISIBLE
    }

    private fun connectWebSocket() {
        val attempt = socketAttempt.incrementAndGet()
        val wsUrl = origin.replaceFirst("http", "ws") +
            "/ws?token=" + URLEncoder.encode(token, "UTF-8")
        val request = Request.Builder()
            .url(wsUrl)
            .header("Origin", origin)
            .build()
        val ws = http.newWebSocket(
            request,
            object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    socketProblem = null
                    updateStatus()
                }

                // Schliesst der PC (Neustart, Update), muss die App das bestaetigen, sonst kommt onClosed nie
                // und Stift und Touch bleiben tot, obwohl das Bild zurueckkommt.
                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    webSocket.close(1000, null)
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) =
                    scheduleWsReconnect(attempt, null)

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) =
                    scheduleWsReconnect(attempt, response?.code)
            },
        )
        activeSocket.getAndSet(ws)?.close(1000, "replaced")
    }

    // Ueber die Nummer des Versuchs statt ueber activeSocket: lehnt der PC sofort ab (USB-Tunnel ohne
    // laufendes YFRemote), kommt onFailure, bevor connectWebSocket den Socket eingetragen hat.
    private fun scheduleWsReconnect(attempt: Int, status: Int?) {
        if (!running.get() || socketAttempt.get() != attempt) return
        socketProblem = connectionProblem(status)
        updateStatus()
        wsReconnectThread = Thread {
            SystemClock.sleep(retryDelayMs(status, 500))
            if (running.get() && socketAttempt.get() == attempt) {
                connectWebSocket()
            }
        }.apply { start() }
    }

    private fun handleInputEvent(view: View, event: MotionEvent, isHover: Boolean): Boolean {
        if (view.width <= 0 || view.height <= 0) return false
        val toolType = event.getToolType(0)
        val isStylus = toolType == MotionEvent.TOOL_TYPE_STYLUS || toolType == MotionEvent.TOOL_TYPE_ERASER
        val isMouse = toolType == MotionEvent.TOOL_TYPE_MOUSE

        if (isStylus || isMouse) {
            return handleStylusEvent(view, event, toolType, isHover)
        }

        if (toolType == MotionEvent.TOOL_TYPE_FINGER && !isHover) {
            // Handballenerkennung: solange der Stift ueber dem Display schwebt oder zeichnet, Finger ignorieren.
            if (penInRange) return true
            if (isDisplayMode) {
                return handleDisplayFinger(view, event)
            }
            return handleFingerGesture(view, event)
        }

        return false
    }

    // Haelt den virtuellen Zweitmonitor am PC aktiv, solange die native Vollbild-Activity offen ist.
    private fun startDisplayHeartbeat() {
        displayHeartbeatThread = Thread({
            while (running.get()) {
                runCatching {
                    val request = Request.Builder()
                        .url("$origin/display/virtual/heartbeat")
                        .header("Authorization", "Bearer $token")
                        .header("Origin", origin)
                        .post(ByteArray(0).toRequestBody(null))
                        .build()
                    http.newCall(request).execute().close()
                }
                try {
                    Thread.sleep(DISPLAY_HEARTBEAT_MS)
                } catch (_: InterruptedException) {
                    break
                }
            }
        }, "YFRemote-DisplayHeartbeat").apply {
            isDaemon = true
            start()
        }
    }

    private fun handleDisplayFinger(view: View, event: MotionEvent): Boolean {
        if (event.pointerCount >= 2) {
            if (displayDragging) {
                displayDragging = false
                activeSocket.get()?.send(JSONObject().put("type", "mouseUp").put("button", "left").toString())
            }
            displayTouchPointerId = MotionEvent.INVALID_POINTER_ID
            return handleFingerGesture(view, event)
        }

        val w = view.width.toFloat().coerceAtLeast(1f)
        val h = view.height.toFloat().coerceAtLeast(1f)
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                displayTouchPointerId = event.getPointerId(0)
                displayTouchDownX = event.x
                displayTouchDownY = event.y
                displayDragging = false
            }
            MotionEvent.ACTION_MOVE -> {
                val idx = event.findPointerIndex(displayTouchPointerId)
                if (idx < 0) return true
                val x = event.getX(idx)
                val y = event.getY(idx)
                if (!displayDragging && hypot(x - displayTouchDownX, y - displayTouchDownY) >= dp(8)) {
                    displayDragging = true
                    sendScreenMove(displayTouchDownX / w, displayTouchDownY / h)
                    activeSocket.get()?.send(JSONObject().put("type", "mouseDown").put("button", "left").toString())
                }
                if (displayDragging) {
                    val now = SystemClock.uptimeMillis()
                    if (now - displayLastMoveMs >= 8L) {
                        displayLastMoveMs = now
                        sendScreenMove(x / w, y / h)
                    }
                }
            }
            MotionEvent.ACTION_UP -> {
                val idx = event.findPointerIndex(displayTouchPointerId)
                if (idx >= 0) {
                    val x = event.getX(idx)
                    val y = event.getY(idx)
                    if (displayDragging) {
                        sendScreenMove(x / w, y / h)
                        activeSocket.get()?.send(JSONObject().put("type", "mouseUp").put("button", "left").toString())
                    } else {
                        sendScreenMove(x / w, y / h)
                        activeSocket.get()?.send(JSONObject().put("type", "mouseDown").put("button", "left").toString())
                        activeSocket.get()?.send(JSONObject().put("type", "mouseUp").put("button", "left").toString())
                    }
                }
                displayDragging = false
                displayTouchPointerId = MotionEvent.INVALID_POINTER_ID
            }
            MotionEvent.ACTION_CANCEL -> {
                if (displayDragging) {
                    activeSocket.get()?.send(JSONObject().put("type", "mouseUp").put("button", "left").toString())
                }
                displayDragging = false
                displayTouchPointerId = MotionEvent.INVALID_POINTER_ID
            }
        }
        return true
    }

    private fun sendScreenMove(normX: Float, normY: Float) {
        val move = JSONObject()
            .put("type", "screenMove")
            .put("x", normX.coerceIn(0f, 1f).toDouble())
            .put("y", normY.coerceIn(0f, 1f).toDouble())
        selectedMonitor?.let { move.put("monitor", it) }
        activeSocket.get()?.send(move.toString())
    }

    private fun handleStylusEvent(view: View, event: MotionEvent, toolType: Int, isHover: Boolean): Boolean {
        val action = event.actionMasked
        if (action == MotionEvent.ACTION_HOVER_EXIT || action == MotionEvent.ACTION_CANCEL) {
            sendPenOutOfRange()
            return true
        }

        val contact = !isHover &&
            (action == MotionEvent.ACTION_DOWN || action == MotionEvent.ACTION_MOVE) &&
            (toolType != MotionEvent.TOOL_TYPE_MOUSE || (event.buttonState and MotionEvent.BUTTON_PRIMARY) != 0)
        val rawBarrel = (event.buttonState and MotionEvent.BUTTON_STYLUS_PRIMARY) != 0
        val rawEraser = toolType == MotionEvent.TOOL_TYPE_ERASER
        val eraser = rawEraser || eraserMode || (barrelEraser && rawBarrel)
        val barrel = rawBarrel && !barrelEraser

        val now = SystemClock.uptimeMillis()
        val isStateEdge = action == MotionEvent.ACTION_DOWN || action == MotionEvent.ACTION_UP
        if (!isStateEdge && now - lastPenSentMs < MIN_PEN_INTERVAL_MS && event.historySize == 0) {
            return true
        }
        lastPenSentMs = now
        penInRange = true
        // Hebt der Stift so schnell ab, dass Android kein HOVER_EXIT meldet, bliebe er am PC in der Luft
        // haengen und die Finger waeren gesperrt.
        view.removeCallbacks(penGone)
        if (!contact) view.postDelayed(penGone, PEN_GONE_MS)

        val w = view.width.toFloat()
        val h = view.height.toFloat()
        val points = JSONArray()

        if (action == MotionEvent.ACTION_MOVE || action == MotionEvent.ACTION_HOVER_MOVE) {
            val historyCount = event.historySize
            val step = if (historyCount >= MAX_PEN_BATCH) (historyCount / (MAX_PEN_BATCH - 1)).coerceAtLeast(1) else 1
            var idx = 0
            while (idx < historyCount && points.length() < MAX_PEN_BATCH - 1) {
                points.put(
                    buildPenJson(
                        x = (event.getHistoricalX(0, idx) / w).coerceIn(0f, 1f),
                        y = (event.getHistoricalY(0, idx) / h).coerceIn(0f, 1f),
                        rawPressure = if (contact) event.getHistoricalPressure(0, idx) else 0f,
                        tiltRad = event.getHistoricalAxisValue(MotionEvent.AXIS_TILT, 0, idx),
                        orientationRad = event.getHistoricalAxisValue(MotionEvent.AXIS_ORIENTATION, 0, idx),
                        contact = contact,
                        barrel = barrel,
                        eraser = eraser,
                    ),
                )
                idx += step
            }
        }

        points.put(
            buildPenJson(
                x = (event.x / w).coerceIn(0f, 1f),
                y = (event.y / h).coerceIn(0f, 1f),
                rawPressure = if (contact) event.pressure else 0f,
                tiltRad = event.getAxisValue(MotionEvent.AXIS_TILT, 0),
                orientationRad = event.getAxisValue(MotionEvent.AXIS_ORIENTATION, 0),
                contact = contact,
                barrel = barrel,
                eraser = eraser,
            ),
        )

        val payload = JSONObject().put("type", "pen")
        selectedMonitor?.let { payload.put("monitor", it) }
        if (points.length() == 1) {
            payload.put("pen", points.getJSONObject(0))
        } else {
            payload.put("penPoints", points)
        }
        activeSocket.get()?.send(payload.toString())
        return true
    }

    private fun buildPenJson(
        x: Float,
        y: Float,
        rawPressure: Float,
        tiltRad: Float,
        orientationRad: Float,
        contact: Boolean,
        barrel: Boolean,
        eraser: Boolean,
    ): JSONObject {
        val pressure = if (contact) applyPressureCurve(rawPressure.toDouble(), pressureCurve) else 0.0
        val tiltX = Math.toDegrees(sin(orientationRad.toDouble()) * tiltRad.toDouble()).coerceIn(-90.0, 90.0)
        val tiltY = Math.toDegrees(cos(orientationRad.toDouble()) * tiltRad.toDouble()).coerceIn(-90.0, 90.0)
        return JSONObject()
            .put("x", x.toDouble())
            .put("y", y.toDouble())
            .put("pressure", pressure)
            .put("tiltX", tiltX)
            .put("tiltY", tiltY)
            .put("contact", contact)
            .put("barrel", barrel)
            .put("eraser", eraser)
    }

    private fun sendPenOutOfRange() {
        if (!penInRange) return
        penInRange = false
        val payload = JSONObject()
            .put("type", "pen")
            .put("pen", JSONObject.NULL)
        selectedMonitor?.let { payload.put("monitor", it) }
        activeSocket.get()?.send(payload.toString())
    }

    private fun handleFingerGesture(view: View, event: MotionEvent): Boolean {
        when (event.actionMasked) {
            MotionEvent.ACTION_POINTER_DOWN -> {
                if (event.pointerCount == 2) {
                    pinchStartDist = hypot(event.getX(1) - event.getX(0), event.getY(1) - event.getY(0))
                    zoomDist = pinchStartDist.coerceAtLeast(1f)
                    pinchStartX = (event.getX(0) + event.getX(1)) / 2f
                    pinchStartY = (event.getY(0) + event.getY(1)) / 2f
                    lastCenterX = pinchStartX
                    lastCenterY = pinchStartY
                    gestureMode = null
                    scrollTargetSent = false
                }
            }
            MotionEvent.ACTION_MOVE -> {
                if (event.pointerCount != 2) return true
                val dist = hypot(event.getX(1) - event.getX(0), event.getY(1) - event.getY(0))
                val cx = (event.getX(0) + event.getX(1)) / 2f
                val cy = (event.getY(0) + event.getY(1)) / 2f
                if (gestureMode == null) {
                    val moved = hypot(cx - pinchStartX, cy - pinchStartY)
                    val spread = kotlin.math.abs(dist - pinchStartDist)
                    if (maxOf(moved, spread) < dp(8)) return true
                    gestureMode = if (spread > moved) "zoom" else "scroll"
                    zoomDist = dist.coerceAtLeast(1f)
                    lastCenterX = cx
                    lastCenterY = cy
                    return true
                }

                if (!scrollTargetSent) {
                    scrollTargetSent = true
                    val move = JSONObject()
                        .put("type", "screenMove")
                        .put("x", (cx / view.width).coerceIn(0f, 1f).toDouble())
                        .put("y", (cy / view.height).coerceIn(0f, 1f).toDouble())
                    selectedMonitor?.let { move.put("monitor", it) }
                    activeSocket.get()?.send(move.toString())
                }

                if (gestureMode == "zoom") {
                    while (dist >= zoomDist * ZOOM_STEP) {
                        zoomDist *= ZOOM_STEP
                        activeSocket.get()?.send(JSONObject().put("type", "mouseZoom").put("delta", 120).toString())
                    }
                    while (dist <= zoomDist / ZOOM_STEP) {
                        zoomDist /= ZOOM_STEP
                        activeSocket.get()?.send(JSONObject().put("type", "mouseZoom").put("delta", -120).toString())
                    }
                } else {
                    val now = SystemClock.uptimeMillis()
                    if (now - lastScrollMs >= 16L) {
                        val dx = (-(cx - lastCenterX) * 1.6f).roundToInt().coerceIn(-360, 360)
                        val dy = ((cy - lastCenterY) * 1.6f).roundToInt().coerceIn(-360, 360)
                        if (dx != 0 || dy != 0) {
                            lastScrollMs = now
                            lastCenterX = cx
                            lastCenterY = cy
                            val scroll = JSONObject().put("type", "mouseScroll")
                            if (dy != 0) scroll.put("delta", dy)
                            if (dx != 0) scroll.put("deltaX", dx)
                            activeSocket.get()?.send(scroll.toString())
                        }
                    }
                }
            }
            MotionEvent.ACTION_POINTER_UP, MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                if (event.pointerCount <= 2) {
                    gestureMode = null
                    scrollTargetSent = false
                }
            }
        }
        return true
    }

    private fun sendHotkey(vararg keys: String) {
        val arr = JSONArray()
        keys.forEach { arr.put(it) }
        activeSocket.get()?.send(JSONObject().put("type", "hotkey").put("keys", arr).toString())
    }

    private fun sendRedo() {
        activeSocket.get()?.send(JSONObject().put("type", "redo").toString())
    }

    private fun buildHttpClient(encodedCa: String?): OkHttpClient =
        OkHttpClient.Builder()
            .connectTimeout(4, TimeUnit.SECONDS)
            // Auch bei stehendem Bild kommt jede Sekunde ein Paket. Reisst das WLAN still ab, faellt das so
            // nach Sekunden auf, statt dass Bild und Eingabe einfrieren; fuer /ws gilt nur der Ping.
            .readTimeout(8, TimeUnit.SECONDS)
            .pingInterval(5, TimeUnit.SECONDS)
            .socketFactory(NoDelaySocketFactory(SocketFactory.getDefault()))
            .apply {
                encodedCa?.let { raw ->
                    val parsedCa = PinnedCa.parse(Base64.decode(raw, Base64.DEFAULT))
                    sslSocketFactory(
                        PinnedCa.sslContext(parsedCa).socketFactory,
                        PinnedCa.trustManager(parsedCa),
                    )
                }
            }
            .build()

    // Deaktiviert Nagle-Algorithmus (TCP_NODELAY) fuer sofortigen Paketversand bei 120 Hz.
    private class NoDelaySocketFactory(private val delegate: SocketFactory) : SocketFactory() {
        private fun configure(socket: Socket): Socket = socket.apply { tcpNoDelay = true }

        override fun createSocket(): Socket = configure(delegate.createSocket())
        override fun createSocket(host: String, port: Int): Socket = configure(delegate.createSocket(host, port))
        override fun createSocket(host: String, port: Int, localHost: InetAddress, localPort: Int): Socket =
            configure(delegate.createSocket(host, port, localHost, localPort))
        override fun createSocket(host: InetAddress, port: Int): Socket = configure(delegate.createSocket(host, port))
        override fun createSocket(address: InetAddress, port: Int, localAddress: InetAddress, localPort: Int): Socket =
            configure(delegate.createSocket(address, port, localAddress, localPort))
    }

    companion object {
        const val MODE_TABLET = "tablet"
        const val MODE_DISPLAY = "display"

        const val EXTRA_MODE = "mode"
        const val EXTRA_FPS = "fps"
        const val EXTRA_ORIGIN = "origin"
        const val EXTRA_TOKEN = "token"
        const val EXTRA_CA = "ca"
        const val EXTRA_MONITOR = "monitor"
        const val EXTRA_PRESSURE_CURVE = "pressureCurve"
        const val EXTRA_BARREL_ERASERS = "barrelEraser"
        const val EXTRA_QUALITY = "quality"
        const val EXTRA_THEME_JSON = "themeJson"

        private const val USB_FPS = 120
        private const val WIFI_FPS = 60
        private const val DISPLAY_HEARTBEAT_MS = 10_000L
        private const val MAX_PEN_BATCH = 32
        private const val MIN_PEN_INTERVAL_MS = 4L
        private const val PEN_GONE_MS = 1_500L
        private const val PREF_QUICK_BUTTONS = "quickButtons"
        private const val MAX_PACKET_BYTES = 16 * 1024 * 1024
        private const val ZOOM_STEP = 1.15f
        private const val RAW_FLAG_CONFIG = 1L shl 62
        private const val RAW_FLAG_KEYFRAME = 1L shl 61
        private const val RAW_PTS_MASK = RAW_FLAG_KEYFRAME - 1L

        internal fun applyPressureCurve(raw: Double, curve: String): Double {
            val clamped = raw.coerceIn(0.0, 1.0)
            return when (curve) {
                "soft" -> clamped.pow(0.65)
                "firm" -> clamped.pow(1.5)
                else -> clamped
            }
        }
    }
}

private class HttpStatusException(val code: Int) : IOException("HTTP $code")

// 401/403 aendern sich nur, wenn jemand am PC etwas tut - dafuer nicht viermal pro Sekunde fragen.
internal fun retryDelayMs(status: Int?, normalMs: Long): Long = if (status == 401 || status == 403) 5_000L else normalMs

internal fun connectionProblem(status: Int?): String = when (status) {
    401 -> "Nicht mehr gekoppelt – bitte in YFRemote neu koppeln"
    403 -> "Dieses Gerät darf den Bildschirm am PC nicht sehen"
    503 -> "Bild am PC gerade nicht verfügbar (Sperrbildschirm?)"
    else -> "Verbindung zum PC unterbrochen – verbinde neu …"
}

/** `#rgb`, `#rrggbb` und `rgb()`/`rgba()`, wie sie die Oberflaeche aus ihrem Design liest. */
internal fun parseCssColor(raw: String?): Int? {
    val value = raw?.trim().orEmpty()
    if (value.isEmpty()) return null
    if (value.startsWith("#")) {
        val hex = if (value.length == 4) {
            "#${value[1]}${value[1]}${value[2]}${value[2]}${value[3]}${value[3]}"
        } else {
            value
        }
        return runCatching { Color.parseColor(hex) }.getOrNull()
    }
    val match = Regex("""rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)(?:\s*,\s*([0-9.]+))?\s*\)""").matchEntire(value)
        ?: return null
    val r = match.groupValues[1].toInt().coerceIn(0, 255)
    val g = match.groupValues[2].toInt().coerceIn(0, 255)
    val b = match.groupValues[3].toInt().coerceIn(0, 255)
    val a = match.groupValues[4].takeIf { it.isNotEmpty() }?.toFloatOrNull()?.let { (it * 255f).roundToInt().coerceIn(0, 255) } ?: 255
    return Color.argb(a, r, g, b)
}
