package com.yfremote.android.remote

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageFormat
import android.graphics.Rect
import android.graphics.YuvImage
import android.hardware.camera2.CameraCaptureSession
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraDevice
import android.hardware.camera2.CameraManager
import android.hardware.camera2.CaptureRequest
import android.media.Image
import android.media.ImageReader
import android.media.MediaCodec
import android.net.wifi.WifiManager
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.os.PowerManager
import android.util.Base64
import android.util.Range
import android.util.Size
import android.view.OrientationEventListener
import android.view.Surface
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.security.cert.X509Certificate
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.math.abs
import kotlin.math.atan
import kotlin.math.hypot
import kotlin.math.roundToInt
import kotlin.math.tan
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString.Companion.toByteString
import org.json.JSONArray
import org.json.JSONObject

/**
 * Streamt die Handykamera an `/camera/ws`, als Video, wenn PC und Handy eins der Formate in
 * [CameraSettings.codecs] koennen, sonst als JPEG-Folge. Jede Nachricht beginnt mit [pictureHeader].
 * Alles nach [start] laeuft auf einem eigenen Thread, nur die Vorschau auf einem zweiten. [onEvent]
 * bekommt die Ereignisse fuer client/src/app/remote/phone-camera.ts; "close" kommt hoechstens einmal.
 */
internal class NativeCameraStreamer(
    private val context: Context,
    private val origin: String,
    private val ca: X509Certificate?,
    private val token: String,
    private var settings: CameraSettings,
    private val onEvent: (JSONObject) -> Unit,
) {
    private val cameras = context.getSystemService(CameraManager::class.java)
    private val thread = HandlerThread("yfremote-camera").apply { start() }
    private val handler = Handler(thread.looper)
    // Eine Vorschau darf kein Bild fuer den PC aufhalten.
    private val previewThread = HandlerThread("yfremote-camera-preview").apply { start() }
    private val previewHandler = Handler(previewThread.looper)
    private val previewBusy = AtomicBoolean()

    // Sonst schlaeft das WLAN des Handys zwischen den Bildern kurz ein.
    private val wifiLocks = wifiModes().mapNotNull { mode ->
        context.applicationContext.getSystemService(WifiManager::class.java)
            ?.createWifiLock(mode, "yfremote:camera")
            ?.apply { setReferenceCounted(false) }
    }

    // Bei ausgeschaltetem Display schliefe sonst auch der Prozessor.
    private val wakeLock = context.getSystemService(PowerManager::class.java)
        ?.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "yfremote:camera")
        ?.apply { setReferenceCounted(false) }

    @Volatile
    private var closed = false

    @Volatile
    private var deviceDegrees = 0

    /** Zaehlt die Verbindungen; eine abgeloeste darf den Strom nicht mehr beenden. */
    @Volatile
    private var connection = 0

    private var client: OkHttpClient? = null
    private var socket: WebSocket? = null

    /** Mit dem PC vereinbart, gilt bis zum naechsten [connect]; [codec] `null`: JPEG. */
    private var codec: String? = null
    private var height = 720
    private var jpegOnly = false
    private var encoder: CameraVideoEncoder? = null
    private var flow: CameraFlow? = null
    private var preview: ImageReader? = null
    private var opening = 0
    private var camera: CameraDevice? = null
    private var session: CameraCaptureSession? = null
    private var request: CaptureRequest.Builder? = null
    private var reader: ImageReader? = null
    private var characteristics: CameraCharacteristics? = null
    private var lenses = emptyList<CameraLens>()
    private var lens: CameraLens? = null
    private var maxFps = 30
    private var fps = 30
    private var frameSize = Size(0, 0)
    private var nextFrameAt = 0L
    private var rateSince = 0L
    private var rateFrames = 0
    private var encoding = false

    @Volatile
    private var lastPreviewAt = 0L

    @Volatile
    private var previewShown = true

    @Volatile
    private var rate = 0

    // Unabhaengig von der Drehsperre des Handys; flach auf dem Tisch bleibt die letzte Lage.
    private val orientation = object : OrientationEventListener(context) {
        override fun onOrientationChanged(degrees: Int) {
            if (degrees != ORIENTATION_UNKNOWN) deviceDegrees = (degrees + 45) / 90 * 90 % 360
        }
    }

    fun start() {
        orientation.enable()
        // Fehlt die Berechtigung in einem abgewandelten Android, geht es ohne.
        runCatching { wakeLock?.acquire() }
        wifiLocks.forEach { runCatching { it.acquire() } }
        onCameraThread(::connect)
    }

    /** Aufloesung und Bildrate gelten erst nach einem Neustart: der PC legt sie beim Verbinden fest. */
    fun configure(change: (CameraSettings) -> CameraSettings) = onCameraThread {
        val previous = settings
        settings = change(previous)
        if (jpegOnly) settings = settings.copy(codecs = emptyList())
        if (settings.lens != previous.lens) {
            val selected = chooseLens(lenses, settings.lens)
            // Die neue Linse kann mehr oder weniger Aufloesung haben, und die gilt je Verbindung.
            if (selected == null || agree(cameras.getCameraCharacteristics(selected.id)) == height to codec) {
                openCamera()
            } else {
                closeCamera()
                disconnect()
                connect()
            }
        } else {
            if (settings.quality != previous.quality) resetFlow()
            applyRequest()
        }
    }

    /** Fuer die Oberflaeche aelterer PCs, die nur vorn und hinten kennt. */
    fun switchCamera() = configure {
        it.copy(lens = if (lens?.front == true) LENS_BACK else LENS_FRONT, torch = false, zoom = 1f)
    }

    /** Ohne Zuschauer kostet die Vorschau nur Akku. */
    fun showPreview(shown: Boolean) {
        previewShown = shown
        onCameraThread(::applyRequest)
    }

    fun stop() {
        if (closed) return
        closed = true
        orientation.disable()
        handler.post {
            closeCamera()
            disconnect()
            wifiLocks.forEach { runCatching { it.release() } }
            runCatching { wakeLock?.release() }
            previewThread.quitSafely()
            thread.quitSafely()
        }
    }

    // Nicht "run": in den Rueckruf-Objekten waere das die Funktion aus der Standardbibliothek.
    private fun onCameraThread(action: () -> Unit) {
        handler.post {
            if (closed) return@post
            try {
                action()
            } catch (_: Exception) {
                // CameraAccessException, SecurityException oder ein gerade geschlossenes Geraet.
                close("camera-failed")
            }
        }
    }

    private fun close(reason: String) {
        if (closed) return
        stop()
        onEvent(JSONObject().put("type", "close").put("reason", reason))
    }

    private fun disconnect() {
        connection++
        socket?.close(1000, "Stopped")
        client?.dispatcher?.executorService?.shutdown()
        socket = null
        client = null
    }

    /** Der Encoder oder der PC kommt mit dem Video nicht zurecht: noch einmal mit JPEG. */
    private fun fallBackToJpeg() {
        closeCamera()
        disconnect()
        jpegOnly = true
        settings = settings.copy(codecs = emptyList())
        connect()
    }

    /** Hoehe und Format, die der PC fuer diese Linse beim Verbinden bekommt. */
    private fun agree(info: CameraCharacteristics): Pair<Int, String?> {
        // Den gewaehlten Wert kann eine andere Linse oder ein anderes Handy hinterlassen haben.
        val heights = heights(info)
        val height = heights.lastOrNull { it <= settings.height } ?: heights.firstOrNull() ?: 720
        return height to chooseVideo(info, height, settings.codecs)?.second
    }

    private fun connect() {
        if (lenses.isEmpty()) lenses = readLenses()
        val selected = chooseLens(lenses, settings.lens) ?: return close("camera-not-found")
        val info = cameras.getCameraCharacteristics(selected.id)
        agree(info).let { (agreedHeight, agreedCodec) ->
            height = agreedHeight
            codec = agreedCodec
        }
        val url = cameraUrl(origin, height, settings.fps, codec) ?: return close("no-connection")
        val attempt = ++connection
        val http = streamHttpClient(ca).also { client = it }
        socket = http.newWebSocket(
            Request.Builder()
                .url(url)
                .header("Origin", origin)
                .header("Authorization", "Bearer $token")
                .build(),
            object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) =
                    onCameraThread { if (attempt == connection) openCamera() }

                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    webSocket.close(1000, null)
                    if (attempt != connection) return
                    if (code == UNREADABLE_DATA) {
                        onCameraThread { if (attempt == connection && codec != null) fallBackToJpeg() else close("closed") }
                    } else {
                        close("closed")
                    }
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    if (attempt != connection) return
                    if (response?.code != 503) return close("ws-failed")
                    // Belegt oder der Decoder startet nicht; belegt ist die Kamera auch fuer JPEG.
                    onCameraThread { if (attempt == connection && codec != null) fallBackToJpeg() else close("camera-busy") }
                }
            },
        )
    }

    @SuppressLint("MissingPermission") // RemoteWebActivity prueft vorher.
    private fun openCamera() {
        closeCamera()
        // Jede Kamera kann ihre eigene Zeitbasis haben.
        nextFrameAt = 0
        val selected = chooseLens(lenses, settings.lens) ?: return close("camera-not-found")
        val id = selected.id
        val info = cameras.getCameraCharacteristics(id)
        lens = selected
        characteristics = info
        val surfaces = codec?.let {
            try {
                openVideo(info, it)
            } catch (_: Exception) {
                return fallBackToJpeg()
            }
        } ?: openJpeg(info)
        // Ein Linsenwechsel zaehlt weiter, waehrend diese Kamera noch oeffnet.
        val attempt = ++opening

        cameras.openCamera(id, object : CameraDevice.StateCallback() {
            override fun onOpened(device: CameraDevice) {
                // Inzwischen gestoppt oder gewechselt.
                if (closed || attempt != opening) {
                    device.close()
                    return
                }
                camera = device
                // Dazwischen kann ein Linsenwechsel diese Kamera schon geschlossen haben.
                onCameraThread { if (camera === device) startCapture(device, surfaces) }
            }

            override fun onDisconnected(device: CameraDevice) {
                device.close()
                if (camera === device) close("camera-in-use")
            }

            override fun onError(device: CameraDevice, error: Int) {
                device.close()
                if (attempt == opening) {
                    close(if (error == ERROR_CAMERA_IN_USE) "camera-in-use" else "camera-failed")
                }
            }
        }, handler)
    }

    /** Der Encoder bekommt das volle Bild direkt von der Kamera, die Vorschau ein kleines daneben. */
    private fun openVideo(info: CameraCharacteristics, name: String): List<Surface> {
        val size = chooseVideo(info, height, listOf(name))?.first ?: throw IllegalStateException("No size for $name")
        frameSize = Size(size.first, size.second)
        maxFps = if (fastEnough(info, MediaCodec::class.java) &&
            CameraVideoEncoder.supports(name, size.first, size.second, 60)
        ) {
            60
        } else {
            30
        }
        fps = settings.fps.coerceAtMost(maxFps)
        val cameraFps = chooseFpsRange(fpsRanges(), fps)?.second ?: fps
        resetFlow()
        val opened = CameraVideoEncoder.open(
            name,
            size.first,
            size.second,
            fps,
            limitFps = cameraFps > fps,
            bitrate = videoBitrate(name, size.first, size.second, fps, settings.quality),
            handler,
            ::sendVideo,
            onError = { onCameraThread(::fallBackToJpeg) },
        )
        encoder = opened

        val small = chooseCameraSize(cameraSizes(info).filter { it.first <= 1280 }, PREVIEW_HEIGHT)
            ?: return listOf(opened.surface)
        val images = ImageReader.newInstance(small.first, small.second, ImageFormat.YUV_420_888, 2)
        images.setOnImageAvailableListener({ source ->
            try {
                source.acquireLatestImage()?.use {
                    if (previewDue()) sendPreview(encodeJpeg(it, PREVIEW_QUALITY, ByteArray(0)), turns())
                }
            } catch (_: IllegalStateException) {
                // Reader beim Kamerawechsel gerade geschlossen.
            }
        }, previewHandler)
        preview = images
        return listOf(opened.surface, images.surface)
    }

    private fun openJpeg(info: CameraCharacteristics): List<Surface> {
        val size = chooseCameraSize(cameraSizes(info), height)
            ?: throw IllegalStateException("No camera size")
        frameSize = Size(size.first, size.second)
        maxFps = if (fastEnough(info, null)) 60 else 30
        fps = settings.fps.coerceAtMost(maxFps)
        val images = ImageReader.newInstance(size.first, size.second, ImageFormat.YUV_420_888, 3)
        images.setOnImageAvailableListener({ source ->
            try {
                source.acquireLatestImage()?.use(::sendJpeg)
            } catch (_: IllegalStateException) {
                // Reader beim Kamerawechsel gerade geschlossen.
            }
        }, handler)
        reader = images
        return listOf(images.surface)
    }

    /** Schafft die Kamera [frameSize] mit 60 Bildern? [target]: wohin sie malt, `null` = [ImageReader] in YUV. */
    private fun fastEnough(info: CameraCharacteristics, target: Class<*>?): Boolean {
        val streams = info.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP) ?: return false
        // 0: das Handy nennt keine Dauer.
        val frameNanos = if (target == null) {
            streams.getOutputMinFrameDuration(ImageFormat.YUV_420_888, frameSize)
        } else {
            streams.getOutputMinFrameDuration(target, frameSize)
        }
        return fpsRanges().any { it.second >= 60 } && frameNanos <= 17_000_000L
    }

    private fun resetFlow() {
        val name = codec ?: return
        val bitrate = videoBitrate(name, frameSize.width, frameSize.height, fps, settings.quality)
        flow = CameraFlow(bitrate)
        encoder?.setBitrate(bitrate)
    }

    @Suppress("DEPRECATION") // Der Nachfolger SessionConfiguration braucht API 28.
    private fun startCapture(device: CameraDevice, surfaces: List<Surface>) {
        device.createCaptureSession(surfaces, object : CameraCaptureSession.StateCallback() {
            override fun onConfigured(configured: CameraCaptureSession) {
                if (closed || camera !== device) return
                session = configured
                onCameraThread {
                    if (camera !== device) return@onCameraThread
                    request = device.createCaptureRequest(CameraDevice.TEMPLATE_RECORD).apply {
                        surfaces.forEach(::addTarget)
                    }
                    applyRequest()
                    onEvent(describe())
                    encoder?.let(::watch)
                }
            }

            override fun onConfigureFailed(configured: CameraCaptureSession) {
                if (camera !== device) return
                when {
                    // Nicht jedes Handy kann neben einem grossen Video noch eine Vorschau.
                    surfaces.size > 1 -> onCameraThread {
                        if (camera !== device) return@onCameraThread
                        preview?.close()
                        preview = null
                        startCapture(device, surfaces.take(1))
                    }
                    encoder != null -> onCameraThread { if (camera === device) fallBackToJpeg() }
                    else -> close("camera-failed")
                }
            }
        }, handler)
    }

    /** Ein Encoder, der gar nichts liefert, meldet das nicht. */
    private fun watch(started: CameraVideoEncoder) {
        encoding = false
        handler.postDelayed({
            onCameraThread { if (encoder === started && !encoding) fallBackToJpeg() }
        }, ENCODER_TIMEOUT_MS)
    }

    /** Was die offene Kamera kann; danach richtet sich der Tab "Webcam". */
    private fun describe(): JSONObject {
        val zoom = zoomRange()
        val exposure = exposureRange()
        return JSONObject()
            .put("type", "started")
            .put("front", lens?.front == true)
            .put("lens", lens?.id)
            .put("lenses", JSONArray(lenses.map(CameraLens::toJson)))
            .put("torch", characteristics?.get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true)
            .put("minZoom", zoom.lower.toDouble())
            .put("maxZoom", zoom.upper.toDouble())
            .put("minExposure", exposure.lower.toDouble())
            .put("maxExposure", exposure.upper.toDouble())
            .put("whiteBalances", JSONArray(whiteBalances()))
            .put("lock", characteristics?.get(CameraCharacteristics.CONTROL_AE_LOCK_AVAILABLE) == true)
            .put("maxHeight", characteristics?.let(::cameraSizes)?.maxOfOrNull { it.second } ?: 720)
            .put("heights", JSONArray(characteristics?.let(::heights).orEmpty()))
            .put("maxFps", maxFps)
            .put("manualFocus", nearestFocus() > 0f)
            .put("stabilization", canStabilize())
            .put("antiFlicker", JSONArray(antiFlickerModes()))
            .put("adjust", true)
    }

    /** Alles bis 1080p rechnet der PC notfalls um; darueber zaehlt nur, was die Kamera wirklich liefert. */
    private fun heights(info: CameraCharacteristics): List<Int> {
        val offered = settings.codecs
        val sizes = videoSizes(info).filter { chooseCodec(it, offered, CameraVideoEncoder::supports) != null }
        if (sizes.isEmpty()) {
            val max = cameraSizes(info).maxOfOrNull { it.second } ?: return emptyList()
            return CAMERA_HEIGHTS.filter { it <= minOf(max, MAX_JPEG_HEIGHT) }
        }
        val max = sizes.maxOf { it.second }
        return CAMERA_HEIGHTS.filter { it <= max && (it <= 1080 || sizes.contains(it * 16 / 9 to it)) }
    }

    private fun chooseVideo(
        info: CameraCharacteristics,
        height: Int,
        offered: List<String>,
    ): Pair<Pair<Int, Int>, String>? {
        val sizes = videoSizes(info).filter { chooseCodec(it, offered, CameraVideoEncoder::supports) != null }
        val size = chooseCameraSize(sizes, height) ?: return null
        return chooseCodec(size, offered, CameraVideoEncoder::supports)?.let { size to it }
    }

    /** Alle Linsen, die Android einzeln freigibt; die erste je Seite ist die Hauptkamera. */
    private fun readLenses(): List<CameraLens> {
        val found = cameras.cameraIdList.mapNotNull { id ->
            val info = cameras.getCameraCharacteristics(id)
            val usable = info.get(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES)
                ?.contains(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES_BACKWARD_COMPATIBLE) == true
            // Tiefensensoren und Aehnliches liefern kein Bild.
            if (!usable || cameraSizes(info).isEmpty()) return@mapNotNull null
            val front = info.get(CameraCharacteristics.LENS_FACING) == CameraCharacteristics.LENS_FACING_FRONT
            Triple(id, front, viewDegrees(info))
        }
        return found.map { (id, front, degrees) ->
            CameraLens(id, front, degrees, lensKind(degrees, found.first { it.second == front }.third))
        }.distinctBy { it.copy(id = "") }
    }

    /** Bildwinkel ueber die Diagonale, wie ihn die Hersteller angeben; 0 = unbekannt. */
    private fun viewDegrees(info: CameraCharacteristics): Int {
        val focal = info.get(CameraCharacteristics.LENS_INFO_AVAILABLE_FOCAL_LENGTHS)?.firstOrNull() ?: return 0
        val sensor = info.get(CameraCharacteristics.SENSOR_INFO_PHYSICAL_SIZE) ?: return 0
        val pixels = info.get(CameraCharacteristics.SENSOR_INFO_PIXEL_ARRAY_SIZE) ?: return 0
        val active = info.get(CameraCharacteristics.SENSOR_INFO_ACTIVE_ARRAY_SIZE) ?: return 0
        if (focal <= 0f || pixels.width <= 0 || pixels.height <= 0) return 0
        // Manche Frontkameras gibt es doppelt: ganzer Sensor und beschnitten.
        return viewDegrees(
            focal,
            sensor.width * active.width() / pixels.width,
            sensor.height * active.height() / pixels.height,
        )
    }

    private fun cameraSizes(info: CameraCharacteristics): List<Pair<Int, Int>> =
        info.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
            ?.getOutputSizes(ImageFormat.YUV_420_888)
            .orEmpty()
            .map { it.width to it.height }

    private fun videoSizes(info: CameraCharacteristics): List<Pair<Int, Int>> =
        info.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
            ?.getOutputSizes(MediaCodec::class.java)
            .orEmpty()
            .map { it.width to it.height }

    /** In Dioptrien; 0: Fixfokus oder von Android nicht freigegeben. */
    private fun nearestFocus(): Float {
        val info = characteristics ?: return 0f
        val manual = info.availableCaptureRequestKeys.contains(CaptureRequest.LENS_FOCUS_DISTANCE) &&
            info.get(CameraCharacteristics.CONTROL_AF_AVAILABLE_MODES)
                ?.contains(CaptureRequest.CONTROL_AF_MODE_OFF) == true
        return if (manual) info.get(CameraCharacteristics.LENS_INFO_MINIMUM_FOCUS_DISTANCE) ?: 0f else 0f
    }

    private fun canStabilize(): Boolean =
        characteristics?.get(CameraCharacteristics.CONTROL_AVAILABLE_VIDEO_STABILIZATION_MODES)
            ?.contains(CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE_ON) == true

    private fun antiFlickerModes(): List<String> {
        val modes = characteristics?.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_ANTIBANDING_MODES)
            ?: return emptyList()
        return ANTI_FLICKER.filterValues(modes::contains).keys.toList()
    }

    private fun fpsRanges(): List<Pair<Int, Int>> =
        characteristics?.get(CameraCharacteristics.CONTROL_AE_AVAILABLE_TARGET_FPS_RANGES)
            .orEmpty()
            .map { it.lower to it.upper }

    private fun whiteBalances(): List<String> {
        val modes = characteristics?.get(CameraCharacteristics.CONTROL_AWB_AVAILABLE_MODES) ?: return emptyList()
        return WHITE_BALANCES.filterValues(modes::contains).keys.toList()
    }

    /** In Blendenstufen (EV). */
    private fun exposureRange(): Range<Float> {
        val steps = characteristics?.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_RANGE)
        val step = exposureStep()
        return if (steps == null) Range(0f, 0f) else Range(steps.lower * step, steps.upper * step)
    }

    private fun exposureStep(): Float =
        characteristics?.get(CameraCharacteristics.CONTROL_AE_COMPENSATION_STEP)?.toFloat() ?: 0f

    /** Unter 1 nimmt eine zusammengefasste Rueckkamera (z. B. Pixel) ihr Weitwinkel. */
    private fun zoomRange(): Range<Float> {
        val ratio = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            characteristics?.get(CameraCharacteristics.CONTROL_ZOOM_RATIO_RANGE)
        } else {
            null
        }
        val max = characteristics?.get(CameraCharacteristics.SCALER_AVAILABLE_MAX_DIGITAL_ZOOM) ?: 1f
        return Range(ratio?.lower ?: 1f, (ratio?.upper ?: max).coerceIn(1f, MAX_ZOOM))
    }

    private fun applyRequest() {
        val builder = request ?: return
        builder.set(
            CaptureRequest.FLASH_MODE,
            if (settings.torch) CaptureRequest.FLASH_MODE_TORCH else CaptureRequest.FLASH_MODE_OFF,
        )
        chooseFpsRange(fpsRanges(), fps)?.let {
            builder.set(CaptureRequest.CONTROL_AE_TARGET_FPS_RANGE, Range(it.first, it.second))
        }
        val step = exposureStep()
        if (step > 0f) {
            val exposure = exposureRange().clamp(settings.exposure)
            builder.set(CaptureRequest.CONTROL_AE_EXPOSURE_COMPENSATION, (exposure / step).roundToInt())
        }
        val balance = settings.whiteBalance.takeIf(whiteBalances()::contains)?.let(WHITE_BALANCES::get)
        builder.set(CaptureRequest.CONTROL_AWB_MODE, balance ?: CaptureRequest.CONTROL_AWB_MODE_AUTO)
        builder.set(CaptureRequest.CONTROL_AE_LOCK, settings.locked)
        builder.set(CaptureRequest.CONTROL_AWB_LOCK, settings.locked)
        val nearest = nearestFocus()
        if (settings.focus in 0..100 && nearest > 0f) {
            builder.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_OFF)
            builder.set(CaptureRequest.LENS_FOCUS_DISTANCE, nearest * settings.focus / 100)
        } else {
            builder.set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_VIDEO)
        }
        if (canStabilize()) {
            // Manche Handys schalten sie sonst von selbst ein, und sie haelt Bilder zurueck.
            builder.set(
                CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE,
                if (settings.stabilize) {
                    CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE_ON
                } else {
                    CaptureRequest.CONTROL_VIDEO_STABILIZATION_MODE_OFF
                },
            )
        }
        settings.antiFlicker.takeIf(antiFlickerModes()::contains)?.let(ANTI_FLICKER::get)?.let {
            builder.set(CaptureRequest.CONTROL_AE_ANTIBANDING_MODE, it)
        }
        applyZoom(builder)
        preview?.surface?.let { if (previewShown) builder.addTarget(it) else builder.removeTarget(it) }
        session?.setRepeatingRequest(builder.build(), null, handler)
    }

    private fun applyZoom(builder: CaptureRequest.Builder) {
        val zoom = zoomRange().clamp(settings.zoom)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R &&
            characteristics?.get(CameraCharacteristics.CONTROL_ZOOM_RATIO_RANGE) != null
        ) {
            builder.set(CaptureRequest.CONTROL_ZOOM_RATIO, zoom)
            return
        }
        characteristics?.get(CameraCharacteristics.SENSOR_INFO_ACTIVE_ARRAY_SIZE)?.let { sensor ->
            val width = (sensor.width() / zoom).toInt()
            val height = (sensor.height() / zoom).toInt()
            val left = (sensor.width() - width) / 2
            val top = (sensor.height() - height) / 2
            builder.set(CaptureRequest.SCALER_CROP_REGION, Rect(left, top, left + width, top + height))
        }
    }

    private fun sendVideo(data: ByteArray, keyFrame: Boolean) {
        encoding = true
        val target = socket ?: return
        val pacing = flow ?: return
        if (closed) return
        val before = pacing.bitrate
        val step = pacing.next(target.queueSize(), keyFrame, System.nanoTime())
        if (pacing.bitrate != before) encoder?.setBitrate(pacing.bitrate)
        if (step == CameraFlow.Step.DROP_AND_REQUEST_KEY) encoder?.requestKeyFrame()
        if (step != CameraFlow.Step.SEND) return
        target.send((pictureHeader(turns(), settings, keyFrame) + data).toByteString())
        countFrame()
        // Ohne Vorschau erfaehrt die Seite wenigstens Groesse und Bildrate.
        if (preview == null && previewDue()) sendPreview(null, turns())
    }

    private fun sendJpeg(image: Image) {
        val target = socket ?: return
        // Bei Rueckstau im Netz Bild verwerfen statt Verzoegerung aufzustauen.
        if (closed || target.queueSize() > MAX_QUEUE_BYTES * image.height / 720) return
        // Nicht jede Kamera kann die gewaehlte Bildrate selbst, dann faellt hier jedes ueberzaehlige Bild weg.
        val interval = 1_000_000_000L / settings.fps
        if (image.timestamp < nextFrameAt - interval / 4) return
        nextFrameAt = maxOf(nextFrameAt + interval, image.timestamp + interval / 2)

        val turns = turns()
        val header = pictureHeader(turns, settings, keyFrame = false)
        val bytes = encodeJpeg(image, settings.quality, header)
        target.send(bytes.toByteString())
        countFrame()
        if (previewDue() && previewBusy.compareAndSet(false, true)) {
            val width = image.width
            previewHandler.post {
                sendPreview(shrink(bytes, header.size, width), turns)
                previewBusy.set(false)
            }
        }
    }

    private fun turns(): Int = cameraQuarterTurns(
        characteristics?.get(CameraCharacteristics.SENSOR_ORIENTATION) ?: 0,
        deviceDegrees,
        characteristics?.get(CameraCharacteristics.LENS_FACING) == CameraCharacteristics.LENS_FACING_FRONT,
    )

    private fun countFrame() {
        val now = System.nanoTime()
        rateFrames++
        if (now - rateSince >= 1_000_000_000L) {
            rate = (rateFrames * 1_000_000_000.0 / (now - rateSince)).roundToInt()
            rateSince = now
            rateFrames = 0
        }
    }

    private fun previewDue(): Boolean {
        if (!previewShown) return false
        val now = System.nanoTime()
        if (now - lastPreviewAt < PREVIEW_INTERVAL_NS) return false
        lastPreviewAt = now
        return true
    }

    private fun sendPreview(jpeg: ByteArray?, turns: Int) {
        val event = JSONObject()
            .put("type", "preview")
            .put("turns", turns)
            .put("width", frameSize.width)
            .put("height", frameSize.height)
            .put("fps", rate)
            .put("codec", codec ?: "jpeg")
        if (jpeg != null) event.put("data", Base64.encodeToString(jpeg, Base64.NO_WRAP))
        onEvent(event)
    }

    private fun encodeJpeg(image: Image, quality: Int, header: ByteArray): ByteArray {
        val nv21 = yuvToNv21(
            image.width,
            image.height,
            image.planes.map { Yuv420Plane(it.buffer, it.rowStride, it.pixelStride) },
        )
        val message = ByteArrayOutputStream(nv21.size / 8)
        message.write(header)
        YuvImage(nv21, ImageFormat.NV21, image.width, image.height, null)
            .compressToJpeg(Rect(0, 0, image.width, image.height), quality, message)
        return message.toByteArray()
    }

    /** Ein Bild in 1080p waere als Text fuer das WebView mehrere hundert KB gross. */
    private fun shrink(message: ByteArray, offset: Int, width: Int): ByteArray? {
        val options = BitmapFactory.Options().apply { inSampleSize = (width / PREVIEW_WIDTH).coerceAtLeast(1) }
        val bitmap = BitmapFactory.decodeByteArray(message, offset, message.size - offset, options) ?: return null
        val out = ByteArrayOutputStream()
        bitmap.compress(Bitmap.CompressFormat.JPEG, PREVIEW_QUALITY, out)
        bitmap.recycle()
        return out.toByteArray()
    }

    private fun closeCamera() {
        opening++
        val device = camera
        camera = null
        session = null
        request = null
        device?.close()
        reader?.close()
        reader = null
        preview?.close()
        preview = null
        encoder?.release()
        encoder = null
    }

    private companion object {
        const val MAX_QUEUE_BYTES = 300_000L
        /** Mehr schafft das Handy in Einzelbildern nicht fluessig. */
        const val MAX_JPEG_HEIGHT = 1080
        /** WebSocket-Code des Servers fuer ein Bild, das er nicht dekodieren kann. */
        const val UNREADABLE_DATA = 1007
        const val ENCODER_TIMEOUT_MS = 4_000L
        const val MAX_ZOOM = 8f
        const val PREVIEW_INTERVAL_NS = 150_000_000L
        const val PREVIEW_WIDTH = 640
        const val PREVIEW_HEIGHT = 360
        const val PREVIEW_QUALITY = 70
    }
}

/** Wie CAMERA_HEIGHTS in client/src/app/remote/phone-camera.ts. */
private val CAMERA_HEIGHTS = listOf(540, 720, 1080, 1440, 2160, 4320)

private val ANTI_FLICKER = linkedMapOf(
    "auto" to CaptureRequest.CONTROL_AE_ANTIBANDING_MODE_AUTO,
    "50" to CaptureRequest.CONTROL_AE_ANTIBANDING_MODE_50HZ,
    "60" to CaptureRequest.CONTROL_AE_ANTIBANDING_MODE_60HZ,
)

/** Der schnellere Modus (ab Android 10) wirkt nur bei eingeschaltetem Display. */
@Suppress("DEPRECATION")
private fun wifiModes(): List<Int> = buildList {
    add(WifiManager.WIFI_MODE_FULL_HIGH_PERF)
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) add(WifiManager.WIFI_MODE_FULL_LOW_LATENCY)
}

internal const val LENS_FRONT = "front"
internal const val LENS_BACK = "back"

/** Namen wie in client/src/app/remote/phone-camera.ts. */
private val WHITE_BALANCES = linkedMapOf(
    "auto" to CaptureRequest.CONTROL_AWB_MODE_AUTO,
    "daylight" to CaptureRequest.CONTROL_AWB_MODE_DAYLIGHT,
    "cloudy" to CaptureRequest.CONTROL_AWB_MODE_CLOUDY_DAYLIGHT,
    "fluorescent" to CaptureRequest.CONTROL_AWB_MODE_FLUORESCENT,
    "incandescent" to CaptureRequest.CONTROL_AWB_MODE_INCANDESCENT,
)

/** Einstellungen aus dem Tab "Webcam" (PhoneCameraSettings in phone-camera.ts). */
internal data class CameraSettings(
    /** Kennung aus "lenses" oder [LENS_FRONT]/[LENS_BACK] fuer die Hauptkamera einer Seite. */
    val lens: String = LENS_FRONT,
    val height: Int = 720,
    val fps: Int = 30,
    val quality: Int = 80,
    val zoom: Float = 1f,
    val torch: Boolean = false,
    val exposure: Float = 0f,
    val whiteBalance: String = "auto",
    val locked: Boolean = false,
    val mirror: Boolean = false,
    /** Von -100 bis 100; der PC regelt das fertige Bild nach. */
    val brightness: Int = 0,
    val contrast: Int = 0,
    val saturation: Int = 0,
    /** 0 = weit weg bis 100 = ganz nah, sonst Autofokus. */
    val focus: Int = -1,
    val stabilize: Boolean = false,
    val antiFlicker: String = "auto",
    /** Videoformate, die der PC dekodieren kann; aeltere PCs nennen keine. */
    val codecs: List<String> = emptyList(),
) {
    companion object {
        /** Unbekanntes und Unbrauchbares faellt auf die Vorgabe zurueck. */
        fun parse(json: String): CameraSettings {
            val value = runCatching { JSONObject(json) }.getOrNull() ?: return CameraSettings()
            return CameraSettings(
                lens = value.optString("lens").ifEmpty { LENS_FRONT },
                height = value.optInt("height").takeIf { it in CAMERA_HEIGHTS } ?: 720,
                fps = value.optInt("fps").takeIf { it in listOf(15, 24, 30, 60) } ?: 30,
                quality = value.optInt("quality", 80).coerceIn(30, 95),
                zoom = value.optDouble("zoom", 1.0).toFloat(),
                torch = value.optBoolean("torch"),
                exposure = value.optDouble("exposure", 0.0).toFloat(),
                whiteBalance = value.optString("whiteBalance"),
                locked = value.optBoolean("locked"),
                mirror = value.optBoolean("mirror"),
                brightness = value.optInt("brightness").coerceIn(-100, 100),
                contrast = value.optInt("contrast").coerceIn(-100, 100),
                saturation = value.optInt("saturation").coerceIn(-100, 100),
                focus = value.optInt("focus", -1),
                stabilize = value.optBoolean("stabilize"),
                antiFlicker = value.optString("antiFlicker", "auto"),
                codecs = value.optJSONArray("codecs")
                    ?.let { list -> List(list.length()) { list.optString(it) } }
                    .orEmpty(),
            )
        }
    }
}

/** [kind]: "main", "wide" oder "tele", verglichen mit der Hauptkamera derselben Seite. */
internal data class CameraLens(val id: String, val front: Boolean, val degrees: Int, val kind: String) {
    fun toJson(): JSONObject =
        JSONObject().put("id", id).put("front", front).put("degrees", degrees).put("kind", kind)
}

/** Eine nicht mehr vorhandene Kennung faellt auf die Frontkamera zurueck, zur Not auf irgendeine. */
internal fun chooseLens(lenses: List<CameraLens>, wanted: String): CameraLens? =
    lenses.firstOrNull { it.id == wanted }
        ?: lenses.firstOrNull { it.front == (wanted != LENS_BACK) }
        ?: lenses.firstOrNull()

internal fun viewDegrees(focal: Float, width: Float, height: Float): Int =
    Math.toDegrees(2.0 * atan(hypot(width, height) / (2.0 * focal))).roundToInt()

internal fun lensKind(degrees: Int, mainDegrees: Int): String {
    if (degrees <= 0 || mainDegrees <= 0) return "main"
    val magnification = tan(Math.toRadians(mainDegrees / 2.0)) / tan(Math.toRadians(degrees / 2.0))
    return if (magnification < 0.87) "wide" else if (magnification > 1.3) "tele" else "main"
}

/** Die kleinste Bildrate ab [wanted], moeglichst ohne Schwanken; was zu viel ist, verwirft der Versand. */
internal fun chooseFpsRange(ranges: List<Pair<Int, Int>>, wanted: Int): Pair<Int, Int>? {
    val upper = ranges.map { it.second }.let { all -> all.filter { it >= wanted }.minOrNull() ?: all.maxOrNull() }
    return ranges.filter { it.second == upper }.maxByOrNull { it.first }
}

/** OkHttp macht aus http(s) selbst ws(s). */
internal fun cameraUrl(origin: String, height: Int, fps: Int, codec: String?): HttpUrl? =
    origin.toHttpUrlOrNull()?.newBuilder()
        ?.encodedPath("/camera/ws")
        ?.query("height=$height&fps=$fps" + if (codec == null) "" else "&codec=$codec")
        ?.build()

/**
 * Kopf jeder Nachricht (CameraPicture.Read im Server): so viele Vierteldrehungen im Uhrzeigersinn braucht das
 * Bild, bis es aufrecht steht, +4 gespiegelt, +8 es folgen drei Bytes mit den Reglern, +16 Schluesselbild.
 */
internal fun pictureHeader(turns: Int, settings: CameraSettings, keyFrame: Boolean): ByteArray {
    val levels = listOf(settings.brightness, settings.contrast, settings.saturation)
    val adjusted = levels.any { it != 0 }
    val flags = turns + (if (settings.mirror) 4 else 0) + (if (adjusted) 8 else 0) + if (keyFrame) 16 else 0
    return byteArrayOf(flags.toByte()) + if (adjusted) levels.map(Int::toByte) else emptyList()
}

/** [wantedHeight] in 16:9 oder die naechstliegende 16:9-Groesse; nur ohne eine solche irgendeine nahe daran. */
internal fun chooseCameraSize(sizes: List<Pair<Int, Int>>, wantedHeight: Int): Pair<Int, Int>? =
    sizes.filter { (width, height) -> width * 9 == height * 16 }.ifEmpty { sizes }
        .minByOrNull { (width, height) -> abs(width - wantedHeight * 16 / 9) + abs(height - wantedHeight) }

/** Wie im Beispiel zu CaptureRequest.JPEG_ORIENTATION. */
internal fun cameraQuarterTurns(sensorDegrees: Int, deviceDegrees: Int, front: Boolean): Int =
    (sensorDegrees + (if (front) -deviceDegrees else deviceDegrees) + 360) % 360 / 90

internal class Yuv420Plane(val buffer: ByteBuffer, val rowStride: Int, val pixelStride: Int)

/** Camera2 liefert die Ebenen mit beliebigem Zeilen- und Pixelabstand, YuvImage will dichtes NV21. */
internal fun yuvToNv21(width: Int, height: Int, planes: List<Yuv420Plane>): ByteArray {
    val out = ByteArray(width * height * 3 / 2)
    val (y, u, v) = planes
    val luma = y.buffer.duplicate()
    for (row in 0 until height) {
        luma.position(row * y.rowStride)
        luma.get(out, row * width, width)
    }

    val rowBytes = (width / 2 - 1) * u.pixelStride + 1
    val uRow = ByteArray(rowBytes)
    val vRow = ByteArray(rowBytes)
    val uBuffer = u.buffer.duplicate()
    val vBuffer = v.buffer.duplicate()
    var index = width * height
    for (row in 0 until height / 2) {
        uBuffer.position(row * u.rowStride)
        uBuffer.get(uRow)
        vBuffer.position(row * v.rowStride)
        vBuffer.get(vRow)
        for (column in 0 until width / 2) {
            out[index++] = vRow[column * v.pixelStride]
            out[index++] = uRow[column * u.pixelStride]
        }
    }
    return out
}
