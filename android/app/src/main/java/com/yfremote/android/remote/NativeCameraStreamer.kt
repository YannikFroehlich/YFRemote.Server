package com.yfremote.android.remote

import android.annotation.SuppressLint
import android.content.Context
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
import android.os.Handler
import android.os.HandlerThread
import android.util.Base64
import android.util.Size
import android.view.OrientationEventListener
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.security.cert.X509Certificate
import kotlin.math.abs
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString.Companion.toByteString
import org.json.JSONObject

/**
 * Streamt die Handykamera als JPEG-Folge an `/camera/ws`. Jede Nachricht beginnt mit einem Byte:
 * so viele Vierteldrehungen im Uhrzeigersinn braucht das Bild, bis es aufrecht steht.
 * Alles nach [start] laeuft auf einem eigenen Thread. [onEvent] bekommt die Ereignisse fuer
 * client/src/app/remote/phone-camera.ts; "close" kommt hoechstens einmal.
 */
internal class NativeCameraStreamer(
    private val context: Context,
    private val origin: String,
    private val ca: X509Certificate?,
    private val token: String,
    private var front: Boolean,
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
    private var torch = false
    private var zoom = 1f
    private var lastPreviewAt = 0L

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

    fun switchCamera() = run {
        front = !front
        torch = false
        zoom = 1f
        closeCamera()
        openCamera()
    }

    fun setTorch(on: Boolean) = run {
        torch = on
        applyRequest()
    }

    fun setZoom(value: Float) = run {
        zoom = value.coerceIn(1f, maxZoom())
        applyRequest()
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
        val url = buildCameraWsUrl(origin, token) ?: return close("no-connection")
        val http = streamHttpClient(ca).also { client = it }
        socket = http.newWebSocket(
            Request.Builder().url(url).header("Origin", origin).build(),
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
        val ids = cameras.cameraIdList
        val wanted = if (front) CameraCharacteristics.LENS_FACING_FRONT else CameraCharacteristics.LENS_FACING_BACK
        val id = ids.firstOrNull { cameras.getCameraCharacteristics(it).get(CameraCharacteristics.LENS_FACING) == wanted }
            ?: ids.firstOrNull()
            ?: return close("camera-not-found")
        val info = cameras.getCameraCharacteristics(id)
        characteristics = info
        val size = chooseCameraSize(
            info.get(CameraCharacteristics.SCALER_STREAM_CONFIGURATION_MAP)
                ?.getOutputSizes(ImageFormat.YUV_420_888)
                .orEmpty()
                .map { it.width to it.height },
        )?.let { Size(it.first, it.second) } ?: return close("camera-failed")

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
                run { startCapture(device, images) }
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
                    request = device.createCaptureRequest(CameraDevice.TEMPLATE_RECORD).apply {
                        addTarget(images.surface)
                        set(CaptureRequest.CONTROL_AF_MODE, CaptureRequest.CONTROL_AF_MODE_CONTINUOUS_VIDEO)
                    }
                    applyRequest()
                    onEvent(
                        JSONObject()
                            .put("type", "started")
                            .put("front", front)
                            .put("torch", characteristics?.get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true)
                            .put("maxZoom", maxZoom().toDouble()),
                    )
                }
            }

            override fun onConfigureFailed(configured: CameraCaptureSession) {
                if (camera === device) close("camera-failed")
            }
        }, handler)
    }

    private fun applyRequest() {
        val builder = request ?: return
        builder.set(
            CaptureRequest.FLASH_MODE,
            if (torch) CaptureRequest.FLASH_MODE_TORCH else CaptureRequest.FLASH_MODE_OFF,
        )
        characteristics?.get(CameraCharacteristics.SENSOR_INFO_ACTIVE_ARRAY_SIZE)?.let { sensor ->
            val width = (sensor.width() / zoom).toInt()
            val height = (sensor.height() / zoom).toInt()
            val left = (sensor.width() - width) / 2
            val top = (sensor.height() - height) / 2
            builder.set(CaptureRequest.SCALER_CROP_REGION, Rect(left, top, left + width, top + height))
        }
        session?.setRepeatingRequest(builder.build(), null, handler)
    }

    private fun maxZoom(): Float =
        (characteristics?.get(CameraCharacteristics.SCALER_AVAILABLE_MAX_DIGITAL_ZOOM) ?: 1f).coerceIn(1f, MAX_ZOOM)

    private fun send(image: Image) {
        val target = socket ?: return
        // Bei Rueckstau im Netz Bild verwerfen statt Verzoegerung aufzustauen.
        if (closed || target.queueSize() > MAX_QUEUE_BYTES) return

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
        message.write(turns)
        YuvImage(nv21, ImageFormat.NV21, image.width, image.height, null)
            .compressToJpeg(Rect(0, 0, image.width, image.height), JPEG_QUALITY, message)
        val bytes = message.toByteArray()
        target.send(bytes.toByteString())

        val now = System.nanoTime()
        if (now - lastPreviewAt >= PREVIEW_INTERVAL_NS) {
            lastPreviewAt = now
            onEvent(
                JSONObject()
                    .put("type", "preview")
                    .put("turns", turns)
                    .put("data", Base64.encodeToString(bytes, 1, bytes.size - 1, Base64.NO_WRAP)),
            )
        }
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
        const val JPEG_QUALITY = 80
        const val MAX_QUEUE_BYTES = 300_000L
        const val MAX_ZOOM = 8f
        const val PREVIEW_INTERVAL_NS = 250_000_000L
    }
}

/** Das Token kommt aus der Seite (JavaScript-Bruecke) und darf die Adresse nicht veraendern: nur das
 *  Format von PairingService, und HttpUrl setzt es als Parameter. OkHttp macht aus http(s) ws(s). */
internal fun buildCameraWsUrl(origin: String, token: String): HttpUrl? {
    if (!token.matches(Regex("[A-Za-z0-9_-]{1,200}"))) return null
    return origin.toHttpUrlOrNull()?.newBuilder()
        ?.encodedPath("/camera/ws")
        ?.query(null)
        ?.addQueryParameter("token", token)
        ?.build()
}

/** 1280x720 oder die naechstliegende 16:9-Groesse, sonst irgendeine nahe daran. */
internal fun chooseCameraSize(sizes: List<Pair<Int, Int>>): Pair<Int, Int>? =
    sizes.minByOrNull { (width, height) ->
        abs(width - 1280) + abs(height - 720) + if (width * 9 == height * 16) 0 else 400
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
