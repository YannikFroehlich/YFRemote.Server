package com.yfremote.android.remote

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.util.Range
import android.view.Surface
import kotlin.math.pow

/** Name in `/camera/ws?codec=` und in "codecs" von `/camera/status` zum MIME-Typ von Android. */
private val VIDEO_MIMES = linkedMapOf(
    "h264" to MediaFormat.MIMETYPE_VIDEO_AVC,
    "hevc" to MediaFormat.MIMETYPE_VIDEO_HEVC,
)

/**
 * Kodiert das Kamerabild mit dem Encoder-Chip des Handys: die Kamera malt direkt in [surface], und jedes
 * fertige Bild geht als Annex B an [onFrame]. Alle Aufrufe laufen auf dem Thread von `handler`.
 */
internal class CameraVideoEncoder private constructor(
    private val codec: MediaCodec,
    private val bitrates: Range<Int>,
    format: MediaFormat,
    handler: Handler,
    private val onFrame: (data: ByteArray, keyFrame: Boolean) -> Unit,
    private val onError: () -> Unit,
) {
    val surface: Surface
    private var parameterSets = ByteArray(0)
    private var released = false

    init {
        codec.setCallback(object : MediaCodec.Callback() {
            override fun onInputBufferAvailable(codec: MediaCodec, index: Int) = Unit

            override fun onOutputBufferAvailable(codec: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
                if (!released) read(index, info)
            }

            override fun onOutputFormatChanged(codec: MediaCodec, format: MediaFormat) = Unit

            override fun onError(codec: MediaCodec, error: MediaCodec.CodecException) {
                if (!released) onError()
            }
        }, handler)
        codec.configure(format, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
        surface = codec.createInputSurface()
        codec.start()
    }

    private fun read(index: Int, info: MediaCodec.BufferInfo) {
        val data = ByteArray(info.size)
        codec.getOutputBuffer(index)?.apply {
            position(info.offset)
            get(data)
        }
        codec.releaseOutputBuffer(index, false)
        val keyFrame = info.flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0
        when {
            info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0 -> parameterSets = data
            // Nur ganz am Anfang schickt der Encoder die Parametersaetze; nach einer Luecke braucht der
            // PC sie wieder.
            data.isNotEmpty() -> onFrame(if (keyFrame) parameterSets + data else data, keyFrame)
        }
    }

    fun setBitrate(bitrate: Int) = set(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE, bitrates.clamp(bitrate))

    fun requestKeyFrame() = set(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0)

    private fun set(key: String, value: Int) {
        if (!released) codec.setParameters(Bundle().apply { putInt(key, value) })
    }

    fun release() {
        if (released) return
        released = true
        runCatching { codec.stop() }
        codec.release()
        surface.release()
    }

    companion object {
        private const val KEY_FRAME_SECONDS = 5

        fun supports(codec: String, width: Int, height: Int, fps: Int = 24): Boolean {
            val mime = VIDEO_MIMES[codec] ?: return false
            val video = findEncoder(mime)?.getCapabilitiesForType(mime)?.videoCapabilities ?: return false
            return video.isSizeSupported(width, height) && video.areSizeAndRateSupported(width, height, fps.toDouble())
        }

        /** [limitFps]: die Kamera liefert mehr Bilder als gewuenscht. Wirft, wenn der Encoder nicht startet. */
        fun open(
            name: String,
            width: Int,
            height: Int,
            fps: Int,
            limitFps: Boolean,
            bitrate: Int,
            handler: Handler,
            onFrame: (ByteArray, Boolean) -> Unit,
            onError: () -> Unit,
        ): CameraVideoEncoder {
            val mime = VIDEO_MIMES.getValue(name)
            val encoder = findEncoder(mime) ?: throw IllegalStateException("No encoder for $mime")
            val capabilities = encoder.getCapabilitiesForType(mime)
            val bitrates = capabilities.videoCapabilities.bitrateRange

            fun start(tuned: Boolean): CameraVideoEncoder {
                val format = MediaFormat.createVideoFormat(mime, width, height).apply {
                    setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface)
                    setInteger(MediaFormat.KEY_BIT_RATE, bitrates.clamp(bitrate))
                    setInteger(MediaFormat.KEY_FRAME_RATE, fps)
                    setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, KEY_FRAME_SECONDS)
                    setInteger(MediaFormat.KEY_COLOR_STANDARD, MediaFormat.COLOR_STANDARD_BT709)
                    setInteger(MediaFormat.KEY_COLOR_RANGE, MediaFormat.COLOR_RANGE_LIMITED)
                    setInteger(MediaFormat.KEY_COLOR_TRANSFER, MediaFormat.COLOR_TRANSFER_SDR_VIDEO)
                    if (limitFps && Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                        setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER, fps.toFloat())
                    }
                    if (tuned) tune(this, name, capabilities)
                }
                val codec = MediaCodec.createByCodecName(encoder.name)
                try {
                    return CameraVideoEncoder(codec, bitrates, format, handler, onFrame, onError)
                } catch (error: Exception) {
                    codec.release()
                    throw error
                }
            }

            // Nicht jeder Encoder nimmt die Feinheiten an.
            return try {
                start(tuned = true)
            } catch (_: Exception) {
                start(tuned = false)
            }
        }

        private fun tune(format: MediaFormat, name: String, capabilities: MediaCodecInfo.CodecCapabilities) {
            format.setInteger(MediaFormat.KEY_PRIORITY, 0)
            format.setInteger(MediaFormat.KEY_LATENCY, 1)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) format.setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0)
            // Gleich grosse Bilder kommen gleichmaessiger an.
            val constant = MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR
            if (capabilities.encoderCapabilities.isBitrateModeSupported(constant)) {
                format.setInteger(MediaFormat.KEY_BITRATE_MODE, constant)
            }
            val high = MediaCodecInfo.CodecProfileLevel.AVCProfileHigh
            if (name == "h264" && capabilities.profileLevels.any { it.profile == high }) {
                format.setInteger(MediaFormat.KEY_PROFILE, high)
            }
        }

        /** Bevorzugt den Chip; ein Encoder in Software schafft das Kamerabild nicht. */
        private fun findEncoder(mime: String): MediaCodecInfo? =
            MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
                .filter { info -> info.isEncoder && info.supportedTypes.any { it.equals(mime, ignoreCase = true) } }
                .firstOrNull {
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                        it.isHardwareAccelerated
                    } else {
                        !it.name.startsWith("OMX.google.") && !it.name.startsWith("c2.android.")
                    }
                }
    }
}

/** H.264 zuerst: das dekodiert jeder PC. Der Decoder von Windows endet dabei aber kurz ueber 4K. */
internal fun chooseCodec(
    size: Pair<Int, Int>,
    offered: List<String>,
    supports: (codec: String, width: Int, height: Int) -> Boolean,
): String? = VIDEO_MIMES.keys.firstOrNull {
    it in offered && (it != "h264" || size.first <= 4096 && size.second <= 2304) &&
        supports(it, size.first, size.second)
}

/** Bit pro Sekunde; [quality] ist die JPEG-Qualitaet aus dem Tab "Webcam". */
internal fun videoBitrate(codec: String, width: Int, height: Int, fps: Int, quality: Int): Int {
    val fullHd = if (quality >= 90) 30_000_000 else if (quality >= 75) 16_000_000 else 8_000_000
    // Mehr Pixel und mehr Bilder kosten je Pixel und Bild weniger.
    val size = (width.toDouble() * height / (1920 * 1080)).pow(0.75)
    val rate = (fps / 30.0).pow(0.6)
    return (fullHd * size * rate * if (codec == "hevc") 0.7 else 1.0).coerceAtMost(100_000_000.0).toInt()
}

/**
 * Passt das Video ans Netz an. Fehlt dem Video ein Bild, ist bis zum naechsten Schluesselbild nichts mehr
 * zu gebrauchen; darum sinkt schon bei wenig Rueckstau die Bitrate, und erst bei viel wird verworfen.
 */
internal class CameraFlow(private val target: Int) {
    enum class Step { SEND, DROP, DROP_AND_REQUEST_KEY }

    var bitrate = target
        private set
    private var waitingForKey = false
    private var requestedAt = 0L
    private var loweredAt = 0L
    private var calmSince = 0L

    fun next(queuedBytes: Long, keyFrame: Boolean, nowNs: Long): Step {
        val delay = queuedBytes * 8.0 / bitrate
        if (delay > CALM_SECONDS) calmSince = nowNs
        if (waitingForKey) {
            if (delay > CALM_SECONDS) return Step.DROP
            if (keyFrame) {
                waitingForKey = false
                return Step.SEND
            }
            if (nowNs - requestedAt < REQUEST_NS) return Step.DROP
            requestedAt = nowNs
            return Step.DROP_AND_REQUEST_KEY
        }
        if (delay > MAX_SECONDS) {
            waitingForKey = true
            requestedAt = 0L
            bitrate = (bitrate / 2).coerceAtLeast(target / 10)
            return Step.DROP
        }
        if (delay > SLOW_SECONDS && nowNs - loweredAt >= LOWER_NS) {
            loweredAt = nowNs
            bitrate = (bitrate * 0.75).toInt().coerceAtLeast(target / 10)
        } else if (bitrate < target && nowNs - calmSince >= RAISE_NS) {
            calmSince = nowNs
            bitrate = (bitrate * 1.25).toInt().coerceAtMost(target)
        }
        return Step.SEND
    }

    private companion object {
        const val CALM_SECONDS = 0.03
        const val SLOW_SECONDS = 0.1
        const val MAX_SECONDS = 0.5
        const val REQUEST_NS = 500_000_000L
        const val LOWER_NS = 400_000_000L
        const val RAISE_NS = 3_000_000_000L
    }
}
