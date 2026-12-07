package com.yfremote.android.server

import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.PixelFormat
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.Image
import android.media.ImageReader
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaFormat
import android.media.projection.MediaProjection
import android.media.projection.MediaProjectionManager
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.os.Looper
import android.util.DisplayMetrics
import android.util.Log
import android.view.Surface
import android.view.WindowManager
import com.yfremote.android.server.models.ScreenMonitorInfo
import java.io.ByteArrayOutputStream
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

class ScreenCaptureInactiveException : IllegalStateException("Bildschirmfreigabe ist nicht aktiv.")

data class DisplayDimensions(val width: Int, val height: Int, val densityDpi: Int)

// Berechnet die Zielgroesse fuer JPEG (align=2) oder H.264-Hardware-Encoder (align=16).
internal fun computeScaledDimensions(
    srcWidth: Int,
    srcHeight: Int,
    maxWidth: Int,
    align: Int = 2,
): Pair<Int, Int> {
    val safeAlign = align.coerceAtLeast(2)
    val safeSrcW = srcWidth.coerceAtLeast(safeAlign)
    val safeSrcH = srcHeight.coerceAtLeast(safeAlign)
    val scale = if (safeSrcW <= maxWidth) 1.0 else maxWidth.toDouble() / safeSrcW.toDouble()
    val w = (((safeSrcW * scale).toInt() + safeAlign / 2) / safeAlign * safeAlign).coerceAtLeast(safeAlign)
    val h = (((safeSrcH * scale).toInt() + safeAlign / 2) / safeAlign * safeAlign).coerceAtLeast(safeAlign)
    return w to h
}

// Hält die laufende MediaProjection-Sitzung fuer GET /screen (JPEG) und GET /screen/video (H.264 fMP4).
class AndroidScreenCapture(
    private val context: Context,
    private val onStateChanged: () -> Unit = {},
) {
    private val mainHandler = Handler(Looper.getMainLooper())
    private val stateLock = Any()

    @Volatile
    private var projection: MediaProjection? = null

    private var projectionCallback: MediaProjection.Callback? = null

    // Android 14 erlaubt pro Freigabe nur ein createVirtualDisplay() und beendet sie beim zweiten.
    // Video und JPEG teilen sich deshalb dieses eine und haengen nur ihre Surface um.
    private val displayLock = Any()
    private var display: VirtualDisplay? = null
    private var displaySurface: Surface? = null
    private var videoDeviceId: String? = null

    // Wiederverwendeter ImageReader fuer JPEG-Abrufe; wird nach 5s Inaktivitaet automatisch freigegeben.
    private val jpegLock = Any()
    private var jpegThread: HandlerThread? = null
    private var jpegHandler: Handler? = null
    private var jpegReader: ImageReader? = null
    private var jpegWidth = 0
    private var jpegHeight = 0
    private var lastJpeg: ByteArray? = null
    private var lastJpegQuality = 0
    @Volatile
    private var frameLatch: CountDownLatch? = null
    private val jpegIdleRelease = Runnable { synchronized(jpegLock) { releaseJpegLocked() } }

    val isActive: Boolean
        get() = projection != null

    fun currentDisplayDimensions(): DisplayDimensions {
        val wm = context.getSystemService(Context.WINDOW_SERVICE) as WindowManager
        val densityDpi = context.resources.displayMetrics.densityDpi.coerceAtLeast(160)
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val bounds = wm.maximumWindowMetrics.bounds
            DisplayDimensions(bounds.width().coerceAtLeast(1), bounds.height().coerceAtLeast(1), densityDpi)
        } else {
            val metrics = DisplayMetrics()
            @Suppress("DEPRECATION")
            wm.defaultDisplay.getRealMetrics(metrics)
            DisplayDimensions(metrics.widthPixels.coerceAtLeast(1), metrics.heightPixels.coerceAtLeast(1), densityDpi)
        }
    }

    fun listMonitors(): List<ScreenMonitorInfo> {
        val dim = currentDisplayDimensions()
        return listOf(ScreenMonitorInfo(id = "android-main", width = dim.width, height = dim.height, primary = true))
    }

    // Muss erst aufgerufen werden, nachdem der Foreground-Service mit FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION laeuft.
    fun start(resultCode: Int, data: Intent): Boolean {
        stop()
        val manager = context.getSystemService(Context.MEDIA_PROJECTION_SERVICE) as MediaProjectionManager
        val created = try {
            manager.getMediaProjection(resultCode, data)
        } catch (e: Exception) {
            Log.w(TAG, "MediaProjection konnte nicht gestartet werden.", e)
            return false
        } ?: return false

        val callback = object : MediaProjection.Callback() {
            override fun onStop() {
                Log.i(TAG, "MediaProjection vom System beendet.")
                stopInternal(fromCallback = true)
            }
        }
        // Android 14 verlangt einen registrierten Callback vor dem ersten createVirtualDisplay().
        created.registerCallback(callback, mainHandler)
        synchronized(stateLock) {
            projection = created
            projectionCallback = callback
        }
        onStateChanged()
        return true
    }

    fun stop() = stopInternal(fromCallback = false)

    private fun stopInternal(fromCallback: Boolean) {
        val oldProjection: MediaProjection?
        val oldCallback: MediaProjection.Callback?
        synchronized(stateLock) {
            oldProjection = projection
            oldCallback = projectionCallback
            projection = null
            projectionCallback = null
        }
        synchronized(displayLock) {
            runCatching { display?.release() }
            display = null
            displaySurface = null
            videoDeviceId = null
        }
        synchronized(jpegLock) {
            releaseJpegLocked()
        }
        if (oldProjection != null) {
            if (oldCallback != null) {
                runCatching { oldProjection.unregisterCallback(oldCallback) }
            }
            if (!fromCallback) {
                runCatching { oldProjection.stop() }
            }
            onStateChanged()
        }
    }

    // Die neueste Surface bekommt das Bild; wer sie verliert, merkt es an isAttached. Nur das Video
    // eines anderen Geraets hat Vorrang, sonst naehmen sich zwei Zuschauer das Bild im Wechsel weg.
    private fun attach(
        activeProjection: MediaProjection,
        surface: Surface,
        dimensions: Pair<Int, Int>,
        densityDpi: Int,
        deviceId: String,
        video: Boolean,
    ) = synchronized(displayLock) {
        if (projection !== activeProjection) throw ScreenCaptureInactiveException()
        if (videoDeviceId != null && videoDeviceId != deviceId) throw ScreenCaptureInactiveException()

        val (width, height) = dimensions
        val existing = display
        if (existing == null) {
            display = activeProjection.createVirtualDisplay(
                "YFRemote",
                width,
                height,
                densityDpi,
                DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                surface,
                null,
                mainHandler,
            )
        } else {
            existing.surface = null
            existing.resize(width, height, densityDpi)
            existing.surface = surface
        }
        displaySurface = surface
        videoDeviceId = if (video) deviceId else null
    }

    private fun isAttached(surface: Surface?): Boolean =
        synchronized(displayLock) { surface != null && displaySurface === surface }

    private fun detach(surface: Surface?) = synchronized(displayLock) {
        if (surface == null || displaySurface !== surface) return@synchronized
        runCatching { display?.surface = null }
        displaySurface = null
        videoDeviceId = null
    }

    // Ein Standbild als JPEG; null, wenn die Bildschirmfreigabe nicht aktiv ist oder ein anderes
    // Geraet gerade Video sieht (-> 503).
    fun captureJpeg(maxWidth: Int, quality: Int, deviceId: String): ByteArray? {
        val activeProjection = projection ?: return null
        val dim = currentDisplayDimensions()
        val (targetW, targetH) = computeScaledDimensions(dim.width, dim.height, maxWidth, align = 2)

        synchronized(jpegLock) {
            if (projection !== activeProjection) return null
            mainHandler.removeCallbacks(jpegIdleRelease)
            try {
                ensureJpegReaderLocked(activeProjection, targetW, targetH, dim.densityDpi, deviceId)
            } catch (_: ScreenCaptureInactiveException) {
                releaseJpegLocked()
                return null
            }

            val reader = jpegReader ?: return null
            var image = drainToLatestImage(reader)
            if (image == null) {
                val latch = CountDownLatch(1)
                frameLatch = latch
                // Auf ein neues Bild warten: beim ersten Frame bis 1,5s, bei stehendem Bild 100ms.
                val waitMs = if (lastJpeg == null) 1500L else 100L
                latch.await(waitMs, TimeUnit.MILLISECONDS)
                frameLatch = null
                image = drainToLatestImage(reader)
            }

            mainHandler.postDelayed(jpegIdleRelease, JPEG_IDLE_TIMEOUT_MS)

            if (image != null) {
                try {
                    val encoded = encodeImageToJpeg(image, targetW, targetH, quality)
                    lastJpeg = encoded
                    lastJpegQuality = quality
                    return encoded
                } finally {
                    image.close()
                }
            }

            // Stehender Bildschirm: letztes Bild wiederverwenden, falls Qualitaet passt.
            val cached = lastJpeg
            return if (cached != null && lastJpegQuality == quality) cached else cached
        }
    }

    private fun ensureJpegReaderLocked(
        activeProjection: MediaProjection,
        width: Int,
        height: Int,
        densityDpi: Int,
        deviceId: String,
    ) {
        if (isAttached(jpegReader?.surface) && jpegWidth == width && jpegHeight == height) {
            return
        }
        releaseJpegLocked()
        val thread = HandlerThread("YFRemote-JpegCapture").apply { start() }
        val handler = Handler(thread.looper)
        val reader = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 2)
        reader.setOnImageAvailableListener({ frameLatch?.countDown() }, handler)
        jpegThread = thread
        jpegHandler = handler
        jpegReader = reader
        jpegWidth = width
        jpegHeight = height
        lastJpeg = null
        attach(activeProjection, reader.surface, width to height, densityDpi, deviceId, video = false)
    }

    private fun releaseJpegLocked() {
        mainHandler.removeCallbacks(jpegIdleRelease)
        frameLatch?.countDown()
        frameLatch = null
        detach(jpegReader?.surface)
        runCatching { jpegReader?.close() }
        jpegReader = null
        runCatching { jpegThread?.quitSafely() }
        jpegThread = null
        jpegHandler = null
        jpegWidth = 0
        jpegHeight = 0
        lastJpeg = null
    }

    // Startet einen H.264-Hardware-Stream im fMP4-Format; wartet auf das erste Schluesselbild,
    // damit der Caller X-Codec vor dem Oeffnen des HTTP-Streams setzen kann.
    fun openVideoStream(maxWidth: Int, bitrateKbps: Int, fps: Int, deviceId: String): AndroidVideoStream {
        val activeProjection = projection ?: throw ScreenCaptureInactiveException()
        val dim = currentDisplayDimensions()
        val (encW, encH) = computeScaledDimensions(dim.width, dim.height, maxWidth, align = 16)
        val safeFps = fps.coerceIn(15, 60)

        var codec: MediaCodec? = null
        var inputSurface: Surface? = null

        try {
            val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, encW, encH).apply {
                setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
                setInteger(MediaFormat.KEY_BIT_RATE, bitrateKbps * 1000)
                setInteger(MediaFormat.KEY_FRAME_RATE, safeFps)
                setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 2)
                // Bei stehendem Bildschirm alle 500 ms ein Bild wiederholen, damit der Browser keinen Stillstand meldet.
                setLong(MediaFormat.KEY_REPEAT_PREVIOUS_FRAME_AFTER, 500_000L)
            }
            val encoder = MediaCodec.createEncoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
            codec = encoder
            encoder.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
            val surface = encoder.createInputSurface()
            inputSurface = surface
            encoder.start()

            attach(activeProjection, surface, encW to encH, dim.densityDpi, deviceId, video = true)

            val writer = Fmp4Writer(encW, encH, timescale = 90_000, frameDuration = 90_000 / safeFps)
            val info = MediaCodec.BufferInfo()
            val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5)
            var firstFragment: ByteArray? = null

            while (firstFragment == null && System.nanoTime() < deadline) {
                if (!isAttached(surface)) throw ScreenCaptureInactiveException()
                val index = encoder.dequeueOutputBuffer(info, 100_000L)
                if (index >= 0) {
                    try {
                        if (info.size > 0) {
                            val buf = encoder.getOutputBuffer(index)
                            if (buf != null) {
                                buf.position(info.offset)
                                buf.limit(info.offset + info.size)
                                val bytes = ByteArray(info.size)
                                buf.get(bytes)
                                firstFragment = writer.writeFrame(bytes)
                            }
                        }
                    } finally {
                        encoder.releaseOutputBuffer(index, false)
                    }
                }
            }

            val codecHeader = writer.codec
            if (firstFragment == null || codecHeader == null) {
                throw UnsupportedOperationException("H.264-Encoder lieferte kein Schluesselbild.")
            }

            return AndroidVideoStream(
                codec = codecHeader,
                firstFragment = firstFragment,
                encoder = encoder,
                inputSurface = surface,
                detach = { detach(surface) },
                writer = writer,
                expectedWidth = dim.width,
                expectedHeight = dim.height,
                isStillValid = {
                    isAttached(surface) &&
                        currentDisplayDimensions().let { it.width == dim.width && it.height == dim.height }
                },
            )
        } catch (e: Exception) {
            detach(inputSurface)
            runCatching { codec?.stop() }
            runCatching { codec?.release() }
            runCatching { inputSurface?.release() }
            throw e
        }
    }

    private fun drainToLatestImage(reader: ImageReader): Image? {
        var latest: Image? = null
        while (true) {
            val next = runCatching { reader.acquireNextImage() }.getOrNull() ?: break
            latest?.close()
            latest = next
        }
        return latest
    }

    private fun encodeImageToJpeg(image: Image, width: Int, height: Int, quality: Int): ByteArray {
        val plane = image.planes[0]
        val buffer = plane.buffer
        val pixelStride = plane.pixelStride
        val rowStride = plane.rowStride
        val rowPadding = rowStride - pixelStride * width
        val paddedWidth = width + rowPadding / pixelStride

        val raw = Bitmap.createBitmap(paddedWidth, height, Bitmap.Config.ARGB_8888)
        return try {
            raw.copyPixelsFromBuffer(buffer)
            val cropped = if (paddedWidth == width) raw else Bitmap.createBitmap(raw, 0, 0, width, height)
            try {
                ByteArrayOutputStream().use { out ->
                    cropped.compress(Bitmap.CompressFormat.JPEG, quality, out)
                    out.toByteArray()
                }
            } finally {
                if (cropped !== raw) cropped.recycle()
            }
        } finally {
            raw.recycle()
        }
    }

    companion object {
        private const val TAG = "AndroidScreenCapture"
        private const val JPEG_IDLE_TIMEOUT_MS = 5_000L
    }
}

class AndroidVideoStream(
    val codec: String,
    val firstFragment: ByteArray,
    private val encoder: MediaCodec,
    private val inputSurface: Surface,
    private val detach: () -> Unit,
    private val writer: Fmp4Writer,
    private val expectedWidth: Int,
    private val expectedHeight: Int,
    private val isStillValid: () -> Boolean,
) : AutoCloseable {
    private val closed = AtomicBoolean(false)
    private val info = MediaCodec.BufferInfo()

    // Liefert das naechste fMP4-Fragment; null, wenn die Freigabe stoppte, der Bildschirm gedreht
    // wurde oder ein neuerer Abruf das Bild uebernommen hat.
    fun nextFragment(): ByteArray? {
        while (!closed.get() && isStillValid()) {
            val index = try {
                encoder.dequeueOutputBuffer(info, 100_000L)
            } catch (_: Exception) {
                return null
            }
            if (index >= 0) {
                try {
                    if ((info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) return null
                    if (info.size > 0) {
                        val buf = encoder.getOutputBuffer(index) ?: continue
                        buf.position(info.offset)
                        buf.limit(info.offset + info.size)
                        val bytes = ByteArray(info.size)
                        buf.get(bytes)
                        val fragment = writer.writeFrame(bytes)
                        if (fragment != null) return fragment
                    }
                } finally {
                    runCatching { encoder.releaseOutputBuffer(index, false) }
                }
            }
        }
        return null
    }

    override fun close() {
        if (!closed.compareAndSet(false, true)) return
        detach()
        runCatching { encoder.stop() }
        runCatching { encoder.release() }
        runCatching { inputSurface.release() }
    }
}
