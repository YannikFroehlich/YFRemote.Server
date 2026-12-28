package com.yfremote.android.remote

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import java.net.InetAddress
import java.net.Socket
import java.net.URLEncoder
import java.security.cert.X509Certificate
import java.util.Locale
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.SocketFactory
import kotlin.math.min
import kotlin.math.sqrt
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString.Companion.toByteString

/**
 * Streamt das Handy-Mikrofon nativ ueber AudioRecord und OkHttp-WebSocket direkt an `/microphone/ws`.
 * Umgeht die WebView-Einschraenkungen bei selbstsigniertem HTTPS (onReceivedSslError) und HTTP.
 */
internal class NativeMicrophoneStreamer(
    private val origin: String,
    private val ca: X509Certificate?,
    private val token: String,
    private val requestedSampleRate: Int = DEFAULT_SAMPLE_RATE,
    private val onStarted: () -> Unit,
    private val onLevel: (Double) -> Unit,
    private val onError: (String, String?) -> Unit,
    private val onClose: (String?) -> Unit,
) {
    private val stopped = AtomicBoolean(false)
    private val started = AtomicBoolean(false)
    private val captureStarted = AtomicBoolean(false)

    @Volatile
    private var muted = false

    @Volatile
    private var audioRecord: AudioRecord? = null

    @Volatile
    private var webSocket: WebSocket? = null

    @Volatile
    private var httpClient: OkHttpClient? = null

    fun start() {
        Thread(::initAndConnect, "yfremote-mic-init").start()
    }

    fun setMuted(nextMuted: Boolean) {
        muted = nextMuted
        if (nextMuted) {
            onLevel(0.0)
        }
    }

    fun stop() {
        if (!stopped.compareAndSet(false, true)) return
        val record = audioRecord
        if (record != null) {
            runCatching { record.stop() }
            // Laeuft der Aufnahme-Thread schon, gibt sein finally-Block AudioRecord frei -
            // release() parallel zu read() kann nativ abstuerzen.
            if (!captureStarted.get()) {
                audioRecord = null
                runCatching { record.release() }
            }
        }
        val socket = webSocket
        webSocket = null
        runCatching { socket?.close(1000, "Stopped") }
        shutdownClient()
        onLevel(0.0)
    }

    private fun initAndConnect() {
        if (stopped.get()) return

        val opened = openAudioRecord(requestedSampleRate)
        if (opened == null) {
            failBeforeStart("audio-init-failed", "AudioRecord could not be initialized")
            return
        }
        val (record, sampleRate, frameSamples) = opened
        audioRecord = record
        if (stopped.get()) {
            audioRecord = null
            runCatching { record.release() }
            return
        }

        val wsUrl = buildMicrophoneWsUrl(origin, token, sampleRate, channels = 1)
        if (wsUrl == null) {
            failBeforeStart("no-connection", "Invalid microphone WebSocket URL")
            return
        }

        val client = try {
            streamHttpClient(ca)
        } catch (e: Exception) {
            failBeforeStart("tls-failed", e.message)
            return
        }
        httpClient = client

        val request = Request.Builder()
            .url(wsUrl)
            .header("Origin", origin)
            .build()

        webSocket = client.newWebSocket(
            request,
            object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    if (stopped.get()) {
                        runCatching { webSocket.close(1000, "Stopped") }
                        return
                    }
                    try {
                        record.startRecording()
                    } catch (e: Exception) {
                        failBeforeStart("audio-start-failed", e.message)
                        return
                    }
                    if (record.recordingState != AudioRecord.RECORDSTATE_RECORDING) {
                        failBeforeStart("audio-start-failed", "AudioRecord did not enter recording state")
                        return
                    }
                    if (!started.compareAndSet(false, true)) return
                    captureStarted.set(true)
                    onStarted()
                    Thread({ captureLoop(record, webSocket, frameSamples) }, "yfremote-mic-capture").start()
                }

                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    runCatching { webSocket.close(1000, "Closed") }
                    handleRemoteClose(reason.ifEmpty { null })
                }

                override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                    handleRemoteClose(reason.ifEmpty { null })
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    val code = mapMicrophoneWsFailureCode(response?.code)
                    if (!started.get()) {
                        failBeforeStart(code, t.message ?: response?.message)
                    } else {
                        handleRemoteClose(code)
                    }
                }
            },
        )
    }

    private fun captureLoop(record: AudioRecord, ws: WebSocket, frameSamples: Int) {
        val shorts = ShortArray(frameSamples)
        val pcmBytes = ByteArray(frameSamples * 2)
        var lastLevelAt = 0L
        var hadNonZeroLevel = false
        try {
            while (!stopped.get()) {
                val read = record.read(shorts, 0, shorts.size)
                if (read <= 0) {
                    if (stopped.get()) break
                    if (read < 0) {
                        handleRemoteClose("audio-read-failed")
                        break
                    }
                    continue
                }

                if (muted) {
                    if (hadNonZeroLevel) {
                        hadNonZeroLevel = false
                        onLevel(0.0)
                    }
                    continue
                }

                val now = System.nanoTime()
                if (now - lastLevelAt >= LEVEL_INTERVAL_NS) {
                    lastLevelAt = now
                    val level = computePcm16AudioLevel(shorts, read)
                    hadNonZeroLevel = level > 0.0
                    onLevel(level)
                }

                // Bei Rueckstau im Netz Frame verwerfen statt Latenz aufzustauen.
                if (ws.queueSize() > MAX_WS_QUEUE_BYTES) {
                    continue
                }

                pcm16ToLittleEndianBytes(shorts, read, pcmBytes)
                if (!ws.send(pcmBytes.toByteString(0, read * 2))) {
                    break
                }
            }
        } catch (_: Exception) {
            if (!stopped.get()) {
                handleRemoteClose("audio-read-failed")
            }
        } finally {
            audioRecord = null
            runCatching { record.stop() }
            runCatching { record.release() }
        }
    }

    private fun failBeforeStart(code: String, detail: String?) {
        if (!stopped.compareAndSet(false, true)) return
        val record = audioRecord
        audioRecord = null
        if (record != null) {
            runCatching { record.stop() }
            runCatching { record.release() }
        }
        val socket = webSocket
        webSocket = null
        runCatching { socket?.cancel() }
        shutdownClient()
        onError(code, detail)
    }

    private fun handleRemoteClose(reason: String?) {
        if (!stopped.compareAndSet(false, true)) return
        val record = audioRecord
        if (record != null) {
            runCatching { record.stop() }
            if (!captureStarted.get()) {
                audioRecord = null
                runCatching { record.release() }
            }
        }
        webSocket = null
        shutdownClient()
        onLevel(0.0)
        onClose(reason)
    }

    private fun shutdownClient() {
        val client = httpClient
        httpClient = null
        if (client != null) {
            runCatching { client.dispatcher.executorService.shutdown() }
            runCatching { client.connectionPool.evictAll() }
        }
    }

    @SuppressLint("MissingPermission")
    private fun openAudioRecord(requestedRate: Int): Triple<AudioRecord, Int, Int>? {
        val sources = intArrayOf(
            MediaRecorder.AudioSource.VOICE_COMMUNICATION,
            MediaRecorder.AudioSource.MIC,
        )
        for (source in sources) {
            for (rate in microphoneCandidateRates(requestedRate)) {
                val minBuffer = AudioRecord.getMinBufferSize(
                    rate,
                    AudioFormat.CHANNEL_IN_MONO,
                    AudioFormat.ENCODING_PCM_16BIT,
                )
                if (minBuffer <= 0) continue

                val frameSamples = (rate / FRAMES_PER_SECOND).coerceAtLeast(320)
                val frameBytes = frameSamples * 2
                val bufferBytes = maxOf(minBuffer * 2, frameBytes * 4)
                val candidate = try {
                    AudioRecord(
                        source,
                        rate,
                        AudioFormat.CHANNEL_IN_MONO,
                        AudioFormat.ENCODING_PCM_16BIT,
                        bufferBytes,
                    )
                } catch (_: Exception) {
                    null
                } ?: continue

                if (candidate.state == AudioRecord.STATE_INITIALIZED) {
                    return Triple(candidate, rate, frameSamples)
                }
                runCatching { candidate.release() }
            }
        }
        return null
    }

    companion object {
        const val DEFAULT_SAMPLE_RATE = 48000
        private const val FRAMES_PER_SECOND = 50
        private const val MAX_WS_QUEUE_BYTES = 32768L
        private const val LEVEL_INTERVAL_NS = 66_000_000L
    }
}

/** Fuer die Streams zum PC (Mikrofon, Kamera); wirft, wenn die lokale CA nicht ladbar ist. */
internal fun streamHttpClient(ca: X509Certificate?): OkHttpClient = OkHttpClient.Builder()
    .connectTimeout(5, TimeUnit.SECONDS)
    .readTimeout(0, TimeUnit.MILLISECONDS)
    .pingInterval(15, TimeUnit.SECONDS)
    .socketFactory(StreamSocketFactory)
    .apply {
        ca?.let { pinned ->
            sslSocketFactory(
                PinnedCa.sslContext(pinned).socketFactory,
                PinnedCa.trustManager(pinned),
            )
        }
    }
    .build()

/** Kleine Nachrichten gehen sofort raus, und im Betriebssystem staut sich wenig: dort zaehlt es niemand mit. */
private object StreamSocketFactory : SocketFactory() {
    private const val SEND_BUFFER_BYTES = 256 * 1024
    private val sockets = SocketFactory.getDefault()

    private fun Socket.tuned() = apply {
        tcpNoDelay = true
        sendBufferSize = SEND_BUFFER_BYTES
    }

    override fun createSocket(): Socket = sockets.createSocket().tuned()

    override fun createSocket(host: String, port: Int): Socket = sockets.createSocket(host, port).tuned()

    override fun createSocket(host: String, port: Int, localHost: InetAddress, localPort: Int): Socket =
        sockets.createSocket(host, port, localHost, localPort).tuned()

    override fun createSocket(host: InetAddress, port: Int): Socket = sockets.createSocket(host, port).tuned()

    override fun createSocket(address: InetAddress, port: Int, localAddress: InetAddress, localPort: Int): Socket =
        sockets.createSocket(address, port, localAddress, localPort).tuned()
}

internal fun microphoneCandidateRates(requested: Int): List<Int> {
    val clamped = requested.coerceIn(8000, 96000)
    return listOf(clamped, 48000, 44100, 16000).distinct()
}

internal fun buildMicrophoneWsUrl(
    origin: String,
    token: String,
    sampleRate: Int,
    channels: Int = 1,
): String? {
    val normalized = normalizeOrigin(origin) ?: return null
    if (token.isBlank()) return null
    val wsOrigin = when {
        normalized.startsWith("https://") -> "wss://" + normalized.removePrefix("https://")
        normalized.startsWith("http://") -> "ws://" + normalized.removePrefix("http://")
        else -> return null
    }
    val rate = sampleRate.coerceIn(8000, 96000)
    val ch = channels.coerceIn(1, 2)
    val encodedToken = URLEncoder.encode(token, "UTF-8")
    return String.format(
        Locale.ROOT,
        "%s/microphone/ws?token=%s&sampleRate=%d&channels=%d",
        wsOrigin,
        encodedToken,
        rate,
        ch,
    )
}

internal fun pcm16ToLittleEndianBytes(
    samples: ShortArray,
    count: Int = samples.size,
    target: ByteArray = ByteArray(count * 2),
): ByteArray {
    val safeCount = count.coerceIn(0, min(samples.size, target.size / 2))
    for (i in 0 until safeCount) {
        val value = samples[i].toInt()
        target[i * 2] = (value and 0xFF).toByte()
        target[i * 2 + 1] = ((value ushr 8) and 0xFF).toByte()
    }
    return target
}

internal fun computePcm16AudioLevel(samples: ShortArray, count: Int = samples.size): Double {
    val safeCount = count.coerceIn(0, samples.size)
    if (safeCount == 0) return 0.0
    var sum = 0.0
    for (i in 0 until safeCount) {
        val normalized = samples[i].toDouble() / 32768.0
        sum += normalized * normalized
    }
    val rms = sqrt(sum / safeCount)
    // Gleiche Skalierung wie client/src/app/remote/phone-microphone.ts.
    return min(1.0, rms * 4.0)
}

internal fun mapMicrophoneWsFailureCode(httpStatus: Int?): String = when (httpStatus) {
    null -> "ws-failed"
    503 -> "mic-busy"
    else -> "ws-$httpStatus"
}
