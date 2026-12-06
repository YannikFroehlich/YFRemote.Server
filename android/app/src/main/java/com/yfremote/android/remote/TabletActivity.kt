package com.yfremote.android.remote

import android.app.Activity
import android.content.pm.ActivityInfo
import android.graphics.Color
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
import android.widget.LinearLayout
import android.widget.TextView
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
    private lateinit var eraserButton: TextView
    private lateinit var monitorButton: TextView
    private lateinit var http: OkHttpClient

    private lateinit var origin: String
    private lateinit var token: String
    private var caBase64: String? = null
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

    @Volatile
    private var currentSurface: Surface? = null
    private var videoThread: Thread? = null
    private var wsReconnectThread: Thread? = null

    private var eraserMode = false
    private var penInRange = false
    private var lastPenSentMs = 0L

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

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        origin = intent.getStringExtra(EXTRA_ORIGIN) ?: return finish()
        token = intent.getStringExtra(EXTRA_TOKEN) ?: return finish()
        caBase64 = intent.getStringExtra(EXTRA_CA)
        selectedMonitor = intent.getStringExtra(EXTRA_MONITOR)?.takeIf { it.isNotEmpty() }
        pressureCurve = intent.getStringExtra(EXTRA_PRESSURE_CURVE) ?: "linear"
        barrelEraser = intent.getBooleanExtra(EXTRA_BARREL_ERASERS, false)
        quality = intent.getStringExtra(EXTRA_QUALITY) ?: "balanced"

        requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        lockMaxRefreshRate()

        http = buildHttpClient(caBase64)
        buildLayout()
        setSystemBarsHidden()
        loadMonitorsAsync()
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
        stopVideoStream()
        activeSocket.getAndSet(null)?.close(1000, "closed")
        wsReconnectThread?.interrupt()
        super.onDestroy()
    }

    override fun surfaceCreated(holder: SurfaceHolder) {
        currentSurface = holder.surface
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            runCatching {
                holder.surface.setFrameRate(
                    TARGET_FPS.toFloat(),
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

    private fun buildLayout() {
        root = FrameLayout(this).apply {
            setBackgroundColor(Color.BLACK)
        }

        surfaceView = SurfaceView(this).apply {
            holder.addCallback(this@TabletActivity)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                isAutoHandwritingEnabled = false
            }
            setOnTouchListener { view, event -> handleInputEvent(view, event, isHover = false) }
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

        statusView = TextView(this).apply {
            text = "120 Hz Verbindung..."
            setTextColor(Color.argb(210, 255, 255, 255))
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 14f)
            gravity = Gravity.CENTER
        }
        root.addView(
            statusView,
            FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT,
                ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.CENTER,
            ),
        )

        val toolbar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            val pad = dp(6)
            setPadding(pad, pad, pad, pad)
            background = pillDrawable(Color.argb(175, 20, 22, 28), Color.argb(90, 255, 255, 255))
        }
        toolbar.addView(makeToolButton("↩") { sendHotkey("CTRL", "Z") })
        toolbar.addView(makeToolButton("↪") { sendHotkey("CTRL", "Y") })
        eraserButton = makeToolButton("Radierer") {
            eraserMode = !eraserMode
            updateEraserButton()
        }
        toolbar.addView(eraserButton)
        monitorButton = makeToolButton("Monitor") { cycleMonitor() }.apply {
            visibility = View.GONE
        }
        toolbar.addView(monitorButton)
        toolbar.addView(makeToolButton("✕") { finish() })

        val toolbarParams = FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.WRAP_CONTENT,
            ViewGroup.LayoutParams.WRAP_CONTENT,
            Gravity.TOP or Gravity.START,
        ).apply {
            setMargins(dp(12), dp(12), dp(12), dp(12))
        }
        root.addView(toolbar, toolbarParams)

        setContentView(root)
    }

    private fun makeToolButton(label: String, onClick: () -> Unit): TextView =
        TextView(this).apply {
            text = label
            setTextColor(Color.WHITE)
            setTextSize(TypedValue.COMPLEX_UNIT_SP, 13f)
            gravity = Gravity.CENTER
            val hPad = dp(12)
            val vPad = dp(8)
            setPadding(hPad, vPad, hPad, vPad)
            minWidth = dp(40)
            minHeight = dp(36)
            background = pillDrawable(Color.argb(60, 255, 255, 255), Color.TRANSPARENT)
            layoutParams = LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT,
                ViewGroup.LayoutParams.WRAP_CONTENT,
            ).apply {
                marginEnd = dp(4)
            }
            setOnClickListener { onClick() }
        }

    private fun updateEraserButton() {
        eraserButton.background = if (eraserMode) {
            pillDrawable(Color.argb(190, 220, 68, 68), Color.argb(200, 255, 160, 160))
        } else {
            pillDrawable(Color.argb(60, 255, 255, 255), Color.TRANSPARENT)
        }
    }

    private fun pillDrawable(fill: Int, stroke: Int): GradientDrawable =
        GradientDrawable().apply {
            shape = GradientDrawable.RECTANGLE
            cornerRadius = dp(18).toFloat()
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
                            monitorButton.visibility = View.VISIBLE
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
        monitorButton.text = if (idx >= 0) "Monitor ${idx + 1}" else "Monitor"
    }

    private fun startVideoStream(surface: Surface) {
        stopVideoStream()
        val generation = streamGeneration.incrementAndGet()
        videoThread = Thread({
            while (running.get() && streamGeneration.get() == generation) {
                try {
                    runRawVideoSession(surface, generation)
                } catch (_: Exception) {
                    // Bei Aufloesungswechsel oder kurzer Unterbrechung direkt neu verbinden.
                }
                if (running.get() && streamGeneration.get() == generation) {
                    SystemClock.sleep(250)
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
        val url = "$origin/screen/video/raw?width=$targetWidth&bitrate=$bitrateKbps&fps=$TARGET_FPS$monitorQuery"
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
                throw IOException("HTTP ${response.code}")
            }
            val width = response.header("X-Width")?.toIntOrNull()?.coerceAtLeast(16) ?: 1920
            val height = response.header("X-Height")?.toIntOrNull()?.coerceAtLeast(16) ?: 1080
            val fps = response.header("X-Fps")?.toIntOrNull()?.coerceIn(30, 120) ?: TARGET_FPS
            videoWidth = width
            videoHeight = height
            runOnUiThread {
                updateSurfaceAspect()
                statusView.visibility = View.GONE
            }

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

    private fun connectWebSocket() {
        val wsUrl = origin.replaceFirst("http", "ws") +
            "/ws?token=" + URLEncoder.encode(token, "UTF-8")
        val request = Request.Builder()
            .url(wsUrl)
            .header("Origin", origin)
            .build()
        val ws = http.newWebSocket(
            request,
            object : WebSocketListener() {
                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                    scheduleWsReconnect(webSocket)
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    scheduleWsReconnect(webSocket)
                }
            },
        )
        activeSocket.getAndSet(ws)?.close(1000, "replaced")
    }

    private fun scheduleWsReconnect(failed: WebSocket) {
        if (!running.get()) return
        if (!activeSocket.compareAndSet(failed, null)) return
        wsReconnectThread = Thread {
            SystemClock.sleep(500)
            if (running.get() && activeSocket.get() == null) {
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
            return handleFingerGesture(view, event)
        }

        return false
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

    private fun buildHttpClient(encodedCa: String?): OkHttpClient =
        OkHttpClient.Builder()
            .connectTimeout(4, TimeUnit.SECONDS)
            .readTimeout(0, TimeUnit.MILLISECONDS)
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
        const val EXTRA_ORIGIN = "origin"
        const val EXTRA_TOKEN = "token"
        const val EXTRA_CA = "ca"
        const val EXTRA_MONITOR = "monitor"
        const val EXTRA_PRESSURE_CURVE = "pressureCurve"
        const val EXTRA_BARREL_ERASERS = "barrelEraser"
        const val EXTRA_QUALITY = "quality"

        private const val TARGET_FPS = 120
        private const val MAX_PEN_BATCH = 32
        private const val MIN_PEN_INTERVAL_MS = 4L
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
