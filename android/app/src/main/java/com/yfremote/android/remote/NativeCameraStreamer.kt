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
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.util.Base64
import android.util.Range
import android.util.Size
import android.view.OrientationEventListener
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.security.cert.X509Certificate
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
 * Streamt die Handykamera als JPEG-Folge an `/camera/ws`. Jede Nachricht beginnt mit einem Byte:
 * so viele Vierteldrehungen im Uhrzeigersinn braucht das Bild, bis es aufrecht steht (+4: gespiegelt).
 * Alles nach [start] laeuft auf einem eigenen Thread. [onEvent] bekommt die Ereignisse fuer
 * client/src/app/remote/phone-camera.ts; "close" kommt hoechstens einmal.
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

    @Volatile
    private var closed = false

    @Volatile
    private var deviceDegrees = 0

    private var client: OkHttpClient? = null
    private var socket: WebSocket? = null
    private var camera: CameraDevice? = null
    private var session: CameraCaptureSession? = null
    private var request: CaptureRequest.Builder? = null
    private var reader: ImageReader? = null
    private var characteristics: CameraCharacteristics? = null
    private var lenses = emptyList<CameraLens>()
    private var lens: CameraLens? = null
    private var maxFps = 30
    private var nextFrameAt = 0L
    private var lastPreviewAt = 0L
    private var rateSince = 0L
    private var rateFrames = 0
    private var rate = 0

    // Unabhaengig von der Drehsperre des Handys; flach auf dem Tisch bleibt die letzte Lage.
    private val orientation = object : OrientationEventListener(context) {
        override fun onOrientationChanged(degrees: Int) {
            if (degrees != ORIENTATION_UNKNOWN) deviceDegrees = (degrees + 45) / 90 * 90 % 360
        }
    }

    fun start() {
        orientation.enable()
        run(::connect)
    }

    /** Aufloesung und Bildrate gelten erst nach einem Neustart: der PC legt sie beim Verbinden fest. */
    fun configure(change: (CameraSettings) -> CameraSettings) = run {
        val previous = settings
        settings = change(previous)
        if (settings.lens != previous.lens) {
            closeCamera()
            openCamera()
        } else {
            applyRequest()
        }
    }

    /** Fuer die Oberflaeche aelterer PCs, die nur vorn und hinten kennt. */
    fun switchCamera() = configure {
        it.copy(lens = if (lens?.front == true) LENS_BACK else LENS_FRONT, torch = false, zoom = 1f)
    }

    fun stop() {
        if (closed) return
        closed = true
        orientation.disable()
        handler.post {
            closeCamera()
            socket?.close(1000, "Stopped")
            client?.dispatcher?.executorService?.shutdown()
            thread.quitSafely()
        }
    }

    private fun run(action: () -> Unit) {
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

    private fun connect() {
        val url = cameraUrl(origin, settings) ?: return close("no-connection")
        val http = streamHttpClient(ca).also { client = it }
        socket = http.newWebSocket(
            Request.Builder()
                .url(url)
                .header("Origin", origin)
                .header("Authorization", "Bearer $token")
                .build(),
            object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) = run(::openCamera)

                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    webSocket.close(1000, null)
                    close("closed")
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) =
                    close(if (response?.code == 503) "camera-busy" else "ws-failed")
            },
        )
    }

    @SuppressLint("MissingPermission") // RemoteWebActivity prueft vorher.
    private fun openCamera() {
        // Jede Kamera kann ihre eigene Zeitbasis haben.
        nextFrameAt = 0
        if (lenses.isEmpty()) lenses = readLenses()
        val selected = chooseLens(lenses, settings.lens) ?: return close("camera-not-found")
        val id = selected.id
        val info = cameras.getCameraCharacteristics(id)
        lens = selected
        characteristics = info
        val streams = info.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
        val size = chooseCameraSize(cameraSizes(info), settings.height)
            ?.let { Size(it.first, it.second) }
            ?: return close("camera-failed")
        // 0: das Handy nennt keine Dauer.
        val frameNanos = streams?.getOutputMinFrameDuration(ImageFormat.YUV_420_888, size) ?: 0L
        maxFps = if (fpsRanges().any { it.second >= 60 } && frameNanos <= 17_000_000L) 60 else 30

        val images = ImageReader.newInstance(size.width, size.height, ImageFormat.YUV_420_888, 3)
        images.setOnImageAvailableListener({ source ->
            try {
                source.acquireLatestImage()?.use(::send)
            } catch (_: IllegalStateException) {
                // Reader beim Kamerawechsel gerade geschlossen.
            }
        }, handler)
        reader = images

        cameras.openCamera(id, object : CameraDevice.StateCallback() {
            override fun onOpened(device: CameraDevice) {
                // Inzwischen gestoppt oder gewechselt.
                if (closed || reader !== images) {
                    device.close()
                    return
                }
                camera = device
                // Dazwischen kann ein Linsenwechsel diese Kamera schon geschlossen haben.
                run { if (camera === device) startCapture(device, images) }
            }

            override fun onDisconnected(device: CameraDevice) {
                device.close()
                if (camera === device) close("camera-in-use")
            }

            override fun onError(device: CameraDevice, error: Int) {
                device.close()
                if (reader === images) {
                    close(if (error == ERROR_CAMERA_IN_USE) "camera-in-use" else "camera-failed")
                }
            }
        }, handler)
    }

    @Suppress("DEPRECATION") // Der Nachfolger SessionConfiguration braucht API 28.
    private fun startCapture(device: CameraDevice, images: ImageReader) {
        device.createCaptureSession(listOf(images.surface), object : CameraCaptureSession.StateCallback() {
            override fun onConfigured(configured: CameraCaptureSession) {
                if (closed || camera !== device) return
                session = configured
                run {
                    if (camera !== device) return@run
                    request = device.createCaptureRequest(CameraDevice.TEMPLATE_RECORD).apply {
                        addTarget(images.surface)
                        set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_VIDEO)
                    }
                    applyRequest()
                    onEvent(describe())
                }
            }

            override fun onConfigureFailed(configured: CameraCaptureSession) {
                if (camera === device) close("camera-failed")
            }
        }, handler)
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
            .put("maxFps", maxFps)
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
        chooseFpsRange(fpsRanges(), settings.fps)?.let {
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
        applyZoom(builder)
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

    private fun send(image: Image) {
        val target = socket ?: return
        // Bei Rueckstau im Netz Bild verwerfen statt Verzoegerung aufzustauen.
        if (closed || target.queueSize() > MAX_QUEUE_BYTES * settings.height / 720) return
        // Nicht jede Kamera kann die gewaehlte Bildrate selbst, dann faellt hier jedes ueberzaehlige Bild weg.
        val interval = 1_000_000_000L / settings.fps
        if (image.timestamp < nextFrameAt - interval / 4) return
        nextFrameAt = maxOf(nextFrameAt + interval, image.timestamp + interval / 2)

        val turns = cameraQuarterTurns(
            characteristics?.get(CameraCharacteristics.SENSOR_ORIENTATION) ?: 0,
            deviceDegrees,
            characteristics?.get(CameraCharacteristics.LENS_FACING) == CameraCharacteristics.LENS_FACING_FRONT,
        )
        val planes = image.planes
        val nv21 = yuvToNv21(
            image.width,
            image.height,
            planes.map { Yuv420Plane(it.buffer, it.rowStride, it.pixelStride) },
        )
        val message = ByteArrayOutputStream(nv21.size / 8)
        message.write(if (settings.mirror) turns + 4 else turns)
        YuvImage(nv21, ImageFormat.NV21, image.width, image.height, null)
            .compressToJpeg(Rect(0, 0, image.width, image.height), settings.quality, message)
        val bytes = message.toByteArray()
        target.send(bytes.toByteString())

        val now = System.nanoTime()
        rateFrames++
        if (now - rateSince >= 1_000_000_000L) {
            rate = (rateFrames * 1_000_000_000.0 / (now - rateSince)).roundToInt()
            rateSince = now
            rateFrames = 0
        }
        if (now - lastPreviewAt >= PREVIEW_INTERVAL_NS) {
            lastPreviewAt = now
            onEvent(
                JSONObject()
                    .put("type", "preview")
                    .put("turns", turns)
                    .put("width", image.width)
                    .put("height", image.height)
                    .put("fps", rate)
                    .put("data", Base64.encodeToString(preview(bytes, image.width), Base64.NO_WRAP)),
            )
        }
    }

    /** Verkleinert: ein Bild in 1080p waere als Text fuer das WebView mehrere hundert KB gross. */
    private fun preview(message: ByteArray, width: Int): ByteArray {
        val options = BitmapFactory.Options().apply { inSampleSize = (width / PREVIEW_WIDTH).coerceAtLeast(1) }
        val bitmap = BitmapFactory.decodeByteArray(message, 1, message.size - 1, options) ?: return ByteArray(0)
        val out = ByteArrayOutputStream()
        bitmap.compress(Bitmap.CompressFormat.JPEG, PREVIEW_QUALITY, out)
        bitmap.recycle()
        return out.toByteArray()
    }

    private fun closeCamera() {
        val device = camera
        camera = null
        session = null
        request = null
        device?.close()
        reader?.close()
        reader = null
    }

    private companion object {
        const val MAX_QUEUE_BYTES = 300_000L
        const val MAX_ZOOM = 8f
        const val PREVIEW_INTERVAL_NS = 200_000_000L
        const val PREVIEW_WIDTH = 640
        const val PREVIEW_QUALITY = 70
    }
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
) {
    companion object {
        /** Unbekanntes und Unbrauchbares faellt auf die Vorgabe zurueck. */
        fun parse(json: String): CameraSettings {
            val value = runCatching { JSONObject(json) }.getOrNull() ?: return CameraSettings()
            return CameraSettings(
                lens = value.optString("lens").ifEmpty { LENS_FRONT },
                height = value.optInt("height").takeIf { it in listOf(540, 720, 1080) } ?: 720,
                fps = value.optInt("fps").takeIf { it in listOf(15, 24, 30, 60) } ?: 30,
                quality = value.optInt("quality", 80).coerceIn(30, 95),
                zoom = value.optDouble("zoom", 1.0).toFloat(),
                torch = value.optBoolean("torch"),
                exposure = value.optDouble("exposure", 0.0).toFloat(),
                whiteBalance = value.optString("whiteBalance"),
                locked = value.optBoolean("locked"),
                mirror = value.optBoolean("mirror"),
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
internal fun cameraUrl(origin: String, settings: CameraSettings): HttpUrl? =
    origin.toHttpUrlOrNull()?.newBuilder()
        ?.encodedPath("/camera/ws")
        ?.query("height=${settings.height}&fps=${settings.fps}")
        ?.build()

/** [wantedHeight] in 16:9 oder die naechstliegende 16:9-Groesse, sonst irgendeine nahe daran. */
internal fun chooseCameraSize(sizes: List<Pair<Int, Int>>, wantedHeight: Int): Pair<Int, Int>? =
    sizes.minByOrNull { (width, height) ->
        abs(width - wantedHeight * 16 / 9) + abs(height - wantedHeight) + if (width * 9 == height * 16) 0 else 400
    }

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
