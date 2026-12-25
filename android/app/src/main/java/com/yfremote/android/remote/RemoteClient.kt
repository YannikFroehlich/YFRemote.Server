package com.yfremote.android.remote

import android.util.Base64
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CountDownLatch
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock
import okhttp3.MediaType
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.MultipartBody
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.BufferedSink
import okio.source
import org.json.JSONObject

// Spricht ohne WebView mit einem gesteuerten Geraet, mit dem Pairing-Token, das RemoteWebActivity
// aus dem Web-Client uebernommen hat - fuer "Teilen" (ShareActivity) und das Medien-Widget. Dieselben
// Endpunkte wie der Web-Client, daher auch derselbe Origin-Header (RequestGuards.IsAllowedOrigin).
internal class RemoteClient(private val device: RemoteDevice, private val token: String) {

    private val http: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(4, TimeUnit.SECONDS)
        .apply {
            device.ca?.let { encoded ->
                val ca = PinnedCa.parse(Base64.decode(encoded, Base64.DEFAULT))
                sslSocketFactory(PinnedCa.sslContext(ca).socketFactory, PinnedCa.trustManager(ca))
            }
        }
        .build()

    /** POST /files - liest den Stream erst beim Senden, eine grosse Datei liegt nie ganz im Speicher. */
    fun uploadFile(name: String, mimeType: String?, open: () -> InputStream?): Result {
        val body = object : RequestBody() {
            override fun contentType(): MediaType? = mimeType?.toMediaTypeOrNull()

            override fun writeTo(sink: BufferedSink) {
                (open() ?: throw IOException("unreadable")).source().use { sink.writeAll(it) }
            }
        }
        val form = MultipartBody.Builder().setType(MultipartBody.FORM).addFormDataPart("file", name, body).build()
        return post("/files", form)
    }

    /** POST /clipboard/text - Text in die Zwischenablage des Geraets. */
    fun clipboardText(text: String): Result =
        post("/clipboard/text", JSONObject().put("text", text).toString().toRequestBody(JSON))

    /** GET /clipboard/image - aktuelles Bild der PC-Zwischenablage als PNG, null ohne Bild oder bei Fehler. */
    fun getClipboardImage(maxBytes: Int = MAX_CLIPBOARD_IMAGE_BYTES): ByteArray? {
        val request = Request.Builder()
            .url(device.url + "/clipboard/image")
            .header("Authorization", "Bearer $token")
            .header("Origin", device.url)
            .get()
            .build()
        return try {
            http.newCall(request).execute().use { response ->
                if (response.code != 200) return null
                val len = response.body?.contentLength() ?: -1L
                if (len > maxBytes) return null
                response.body?.byteStream()?.let { readBounded(it, maxBytes) }
            }
        } catch (e: IOException) {
            null
        }
    }

    /** POST /clipboard/image - Bild in die Zwischenablage des PCs; liefert Ergebnis + serverseitige imageId gegen Echo. */
    fun clipboardImage(bytes: ByteArray, mimeType: String = "image/png"): Pair<Result, String?> {
        val fileName = if (mimeType.equals("image/jpeg", ignoreCase = true)) "clipboard.jpg" else "clipboard.png"
        val form = MultipartBody.Builder()
            .setType(MultipartBody.FORM)
            .addFormDataPart("image", fileName, bytes.toRequestBody(mimeType.toMediaTypeOrNull()))
            .build()
        val request = Request.Builder()
            .url(device.url + "/clipboard/image")
            .header("Authorization", "Bearer $token")
            .header("Origin", device.url)
            .post(form)
            .build()
        return try {
            http.newCall(request).execute().use { response ->
                val body = response.body?.string()
                if (response.isSuccessful) {
                    val imageId = body?.let { runCatching { JSONObject(it).optString("imageId") }.getOrNull() }?.ifEmpty { null }
                    Result.Ok to imageId
                } else {
                    failure(response.code, body) to null
                }
            }
        } catch (e: IOException) {
            Result.Unreachable to null
        }
    }

    /**
     * Eine Aktion ueber /ws, wie ein Button im Web-Client. Wartet auf die Antwort mit derselben
     * requestId; die Meldungen, die der Server ungefragt schickt (access, media, ...), tragen keine.
     */
    fun send(action: JSONObject): Result = sendSteps(listOf(RemoteButton.Step(action, 0)))

    /**
     * Makro eines eigenen Buttons ueber eine Verbindung, wie runSteps im Web-Client: jeder Schritt
     * erst nach der Bestaetigung des vorigen, Abbruch beim ersten abgelehnten. Zwei Makros zugleich
     * mischten ihre Tasten, daher wartet das zweite am selben Geraet; ein einzelner Schritt nicht.
     */
    fun sendSteps(steps: List<RemoteButton.Step>): Result =
        if (steps.size < 2) {
            executeSteps(steps)
        } else {
            macroLocks.getOrPut(device.url) { ReentrantLock(true) }.withLock { executeSteps(steps) }
        }

    private fun executeSteps(steps: List<RemoteButton.Step>): Result {
        val opened = CountDownLatch(1)
        val answers = LinkedBlockingQueue<Pair<String?, Result>>()
        val wsUrl = device.url.replaceFirst("http", "ws") + "/ws?token=" + java.net.URLEncoder.encode(token, "UTF-8")
        val request = Request.Builder().url(wsUrl).header("Origin", device.url).build()
        val socket = http.newWebSocket(
            request,
            object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) = opened.countDown()

                override fun onMessage(webSocket: WebSocket, text: String) {
                    val message = runCatching { JSONObject(text) }.getOrNull() ?: return
                    val requestId = message.optString("requestId").ifEmpty { return }
                    val error = message.optString("error").ifEmpty { null }
                    answers.put(
                        requestId to when {
                            message.optBoolean("success") -> Result.Ok
                            error == MEDIA_ONLY_ERROR -> Result.MediaOnly
                            else -> Result.Failed(error)
                        },
                    )
                }

                // Trennt der PC (entkoppelt, Neustart), nicht erst auf die Zeitgrenze des Schritts warten.
                override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                    answers.put(null to Result.Unreachable)
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    answers.put(null to (response?.let { failure(it.code, null) } ?: Result.Unreachable))
                    opened.countDown()
                }
            },
        )
        try {
            if (!opened.await(6, TimeUnit.SECONDS)) return Result.Unreachable
            for (step in steps) {
                if (step.delayMs > 0) Thread.sleep(step.delayMs)
                val requestId = UUID.randomUUID().toString()
                socket.send(JSONObject(step.action.toString()).put("requestId", requestId).toString())
                val timeoutMs = confirmationTimeoutMs(step.action)
                while (true) {
                    val (id, result) = answers.poll(timeoutMs, TimeUnit.MILLISECONDS) ?: return Result.Unreachable
                    // id == null: Verbindung weg; eine fremde id kann nicht vorkommen, nur ueberspringen.
                    if (id == null || id == requestId) {
                        if (result != Result.Ok) return result
                        break
                    }
                }
            }
            return Result.Ok
        } finally {
            socket.close(1000, null)
        }
    }

    /**
     * Kurzverbindung fuer Widgets: prueft Erreichbarkeit, liest den ersten "media"-Push und (wenn
     * angefordert) den ersten "systemStats"-Push. Schliesst den Socket direkt danach wieder.
     */
    data class SnapshotResult(
        val result: Result,
        val media: WidgetStateStore.MediaSnapshot? = null,
        val stats: WidgetStateStore.StatsSnapshot? = null,
    )

    fun fetchSnapshot(includeStats: Boolean): SnapshotResult {
        val opened = CountDownLatch(1)
        val mediaLatch = CountDownLatch(1)
        val statsLatch = CountDownLatch(if (includeStats) 1 else 0)
        var failureResult: Result? = null
        var media: WidgetStateStore.MediaSnapshot? = null
        var stats: WidgetStateStore.StatsSnapshot? = null
        val wsUrl = device.url.replaceFirst("http", "ws") + "/ws?token=" + java.net.URLEncoder.encode(token, "UTF-8")
        val request = Request.Builder().url(wsUrl).header("Origin", device.url).build()
        val socket = http.newWebSocket(
            request,
            object : WebSocketListener() {
                override fun onOpen(webSocket: WebSocket, response: Response) {
                    opened.countDown()
                    if (includeStats) {
                        webSocket.send(
                            JSONObject()
                                .put("type", "systemStats")
                                .put("enabled", true)
                                .put("requestId", UUID.randomUUID().toString())
                                .toString(),
                        )
                    }
                }

                override fun onMessage(webSocket: WebSocket, text: String) {
                    val message = runCatching { JSONObject(text) }.getOrNull() ?: return
                    when (message.optString("type")) {
                        "media" -> {
                            media = WidgetStateStore.parseMediaMessage(message)
                            mediaLatch.countDown()
                        }
                        "systemStats" -> {
                            stats = WidgetStateStore.parseStatsMessage(message)
                            statsLatch.countDown()
                        }
                    }
                }

                override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                    failureResult = response?.let { failure(it.code, null) } ?: Result.Unreachable
                    opened.countDown()
                    mediaLatch.countDown()
                    statsLatch.countDown()
                }
            },
        )
        return try {
            if (!opened.await(5, TimeUnit.SECONDS)) return SnapshotResult(Result.Unreachable)
            failureResult?.let { return SnapshotResult(it) }
            // Server schickt "media" direkt nach onOpen; bei includeStats warten wir kurz auf "systemStats".
            mediaLatch.await(1500, TimeUnit.MILLISECONDS)
            if (includeStats) statsLatch.await(3000, TimeUnit.MILLISECONDS)
            failureResult?.let { return SnapshotResult(it, media, stats) }
            SnapshotResult(Result.Ok, media, stats)
        } finally {
            socket.close(1000, null)
        }
    }

    /**
     * Dauerverbindung fuer RingListenerService: background=1, damit der PC keine Medien und Angebote
     * schickt. Der Ping alle 30 s merkt eine tote Verbindung (WLAN weg), die sonst nie onFailure meldet.
     */
    fun listen(listener: WebSocketListener): WebSocket {
        val wsUrl = device.url.replaceFirst("http", "ws") + "/ws?background=1&token=" + java.net.URLEncoder.encode(token, "UTF-8")
        val request = Request.Builder().url(wsUrl).header("Origin", device.url).build()
        return http.newBuilder().pingInterval(30, TimeUnit.SECONDS).build().newWebSocket(request, listener)
    }

    private fun post(path: String, body: RequestBody): Result {
        val request = Request.Builder()
            .url(device.url + path)
            .header("Authorization", "Bearer $token")
            .header("Origin", device.url)
            .post(body)
            .build()
        return try {
            http.newCall(request).execute().use { response ->
                if (response.isSuccessful) Result.Ok else failure(response.code, response.body?.string())
            }
        } catch (e: IOException) {
            Result.Unreachable
        }
    }

    sealed class Result {
        data object Ok : Result()
        data object Unreachable : Result()
        data object NotPaired : Result()
        data object MediaOnly : Result()
        data object TooLarge : Result()
        data class Failed(val error: String?) : Result()

        /** Hinweis fuer einen Toast, null bei Erfolg. */
        fun message(deviceName: String): String? = when (this) {
            Ok -> null
            Unreachable -> "$deviceName ist nicht erreichbar."
            NotPaired -> "Nicht mehr mit $deviceName gekoppelt - bitte in der App neu koppeln."
            MediaOnly -> "$deviceName erlaubt das diesem Gerät nicht. Berechtigungen dort unter \"Gekoppelte Geräte\" ändern."
            TooLarge -> "Die Datei ist für $deviceName zu groß."
            is Failed -> "$deviceName hat abgelehnt" + (error?.let { ": $it" } ?: ".")
        }
    }

    internal companion object {
        const val MAX_CLIPBOARD_IMAGE_BYTES = 20 * 1024 * 1024
        private val macroLocks = ConcurrentHashMap<String, ReentrantLock>()
        private val JSON = "application/json".toMediaTypeOrNull()

        /** Liest hoechstens [maxBytes] aus [input]; bei mehr Bytes wird abgebrochen und null geliefert. */
        fun readBounded(input: InputStream, maxBytes: Int): ByteArray? {
            val out = ByteArrayOutputStream()
            val buf = ByteArray(16 * 1024)
            var total = 0
            while (true) {
                val n = input.read(buf)
                if (n < 0) return out.toByteArray()
                total += n
                if (total > maxBytes) return null
                out.write(buf, 0, n)
            }
        }

        /**
         * Frist bis zur Bestaetigung eines Schritts: Text tippt der PC mit 30 ms je Zeichen (auf langsamen
         * PCs mehr) und bestaetigt erst danach - wie ACTION_CONFIRMATION_TIMEOUT_MS im Web-Client.
         */
        fun confirmationTimeoutMs(action: JSONObject): Long =
            6_000L + if (action.optString("type") == "text") action.optString("text").length * 100L else 0L

        // RemoteActionHandler.NotAllowedError - dieselbe Ablehnung bei /ws und den Bearer-Endpunkten.
        private const val MEDIA_ONLY_ERROR = "Not allowed for this device."

        /** Statuscode einer abgelehnten Anfrage -> Ergebnis; der Text von 403 unterscheidet ein fehlendes Recht. */
        fun failure(code: Int, body: String?): Result = when {
            code == 401 -> Result.NotPaired
            code == 413 -> Result.TooLarge
            code == 403 && body?.contains(MEDIA_ONLY_ERROR) == true -> Result.MediaOnly
            else -> Result.Failed(body?.let { runCatching { JSONObject(it).optString("error") }.getOrNull() }?.ifEmpty { null })
        }
    }
}
