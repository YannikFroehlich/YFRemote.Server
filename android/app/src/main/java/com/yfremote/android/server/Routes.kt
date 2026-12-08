package com.yfremote.android.server

import android.content.Context
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.widget.Toast
import com.yfremote.android.media.MediaStatusReader
import com.yfremote.android.server.models.AccessMessage
import com.yfremote.android.server.models.ClipboardResponse
import com.yfremote.android.server.models.ClipboardTextRequest
import com.yfremote.android.server.models.FileOfferMessage
import com.yfremote.android.server.models.FileUploadResponse
import com.yfremote.android.server.models.MediaStatusMessage
import com.yfremote.android.server.models.HealthResponse
import com.yfremote.android.server.models.LaunchAppsResponse
import com.yfremote.android.server.models.PairRequest
import com.yfremote.android.server.models.PairResponse
import com.yfremote.android.server.models.PairStatusResponse
import com.yfremote.android.server.models.RemoteActionRequest
import com.yfremote.android.server.models.RemoteActionResponse
import com.yfremote.android.server.models.ScreenMonitorsResponse
import com.yfremote.android.server.models.SystemStatsMessage
import io.ktor.http.ContentDisposition
import io.ktor.http.ContentType
import io.ktor.http.HttpHeaders
import io.ktor.http.HttpStatusCode
import io.ktor.http.content.PartData
import io.ktor.http.content.forEachPart
import io.ktor.http.defaultForFilePath
import io.ktor.utils.io.core.readBytes
import io.ktor.server.application.ApplicationCall
import io.ktor.server.application.call
import io.ktor.server.request.path
import io.ktor.server.request.receive
import io.ktor.server.request.receiveMultipart
import io.ktor.server.response.header
import io.ktor.server.response.respond
import io.ktor.server.response.respondFile
import io.ktor.server.response.respondBytes
import io.ktor.server.response.respondOutputStream
import io.ktor.server.response.respondText
import io.ktor.server.routing.Route
import io.ktor.server.routing.delete
import io.ktor.server.routing.get
import io.ktor.server.routing.post
import io.ktor.server.routing.route
import io.ktor.server.websocket.webSocket
import io.ktor.websocket.CloseReason
import io.ktor.websocket.Frame
import io.ktor.websocket.close
import io.ktor.websocket.readText
import java.io.IOException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json

// Bewusst als eine Datei fuer alle Endpunkte - ein RemoteActionRouter/eine PairingRepository-
// Instanz pro Prozess, keine eigene Klasse pro Route.
fun Route.installRoutes(
    context: Context,
    pairing: PairingRepository,
    router: RemoteActionRouter,
    connectionRegistry: ConnectionRegistry,
    fileTransferBridge: FileTransferBridge,
    clipboardBridge: ClipboardBridge,
    clipboardOptions: ClipboardOptions,
    fileTransferOptions: FileTransferOptions,
    fileOffers: FileOfferRepository,
    media: MediaStatusReader,
    appLauncher: AppLauncher,
    screenCapture: AndroidScreenCapture,
    json: Json,
) {
    val systemStats = SystemStatsReader(context)
    fileOffers.onOffered = { offer ->
        connectionRegistry.broadcast(json.encodeToString(FileOfferMessage.serializer(), offer), DevicePermission.FILES)
    }

    get("/health") {
        val name = Settings.Global.getString(context.contentResolver, Settings.Global.DEVICE_NAME) ?: Build.MODEL
        call.respond(HealthResponse("ok", "YFRemote.Android", "android", name, screen = true))
    }

    webSocket("/ws") {
        if (!call.isAllowedOrigin()) {
            close(CloseReason(CloseReason.Codes.VIOLATED_POLICY, "Origin not allowed."))
            return@webSocket
        }

        val token = call.request.queryParameters["token"]
        val device = pairing.validateToken(token)
        if (device == null) {
            close(CloseReason(CloseReason.Codes.VIOLATED_POLICY, "Pairing required."))
            return@webSocket
        }

        // Ein gepairtes Geraet gilt bereits als vertrauenswuerdig; das Limit schuetzt nur vor
        // einer durchgehenden Flut (siehe YFRemoteWebSocketHandler.cs).
        val rateLimiter = FixedWindowRateLimiter(limit = 300, windowMillis = 1000)
        val registration = connectionRegistry.register(device.id, this, device.permissions)
        val session = RemoteActionSession(device.permissions)
        // Ktor schliesst den Socket erst, wenn auch die Push-Schleifen enden; finally bricht sie ab.
        val pushes = Job(coroutineContext[Job])

        try {
            // Wie YFRemoteWebSocketHandler.cs: zuerst die Rechte, damit der Client gesperrte Tabs
            // ausblendet, dann das noch gueltige Datei-Angebot.
            val access = AccessMessage(
                "access",
                mediaOnly = device.permissions != DevicePermission.ALL,
                permissions = device.permissions.map { it.wireName },
            )
            send(Frame.Text(json.encodeToString(AccessMessage.serializer(), access)))
            if (DevicePermission.FILES in device.permissions) {
                fileOffers.currentOffer?.let {
                    send(Frame.Text(json.encodeToString(FileOfferMessage.serializer(), it)))
                }
            }

            // Wie der media-Push von PollingBroadcaster<T>: sekuendlich lesen, nur Aenderungen senden.
            launch(pushes) {
                var last: MediaStatusMessage? = null
                while (isActive && DevicePermission.MEDIA in session.permissions) {
                    val status = media.read()
                    if (status != last) {
                        send(Frame.Text(json.encodeToString(MediaStatusMessage.serializer(), status)))
                        last = status
                    }
                    delay(1000)
                }
            }

            // Systemanzeige nur, solange der Client sie eingeschaltet hat; nach dem Einschalten kommt
            // der erste Wert sofort, danach nur Aenderungen.
            launch(pushes) {
                var last: SystemStatsMessage? = null
                while (isActive) {
                    if (session.systemStats) {
                        val stats = systemStats.read()
                        if (stats != last) {
                            send(Frame.Text(json.encodeToString(SystemStatsMessage.serializer(), stats)))
                            last = stats
                        }
                    } else {
                        last = null
                    }
                    delay(1000)
                }
            }

            for (frame in incoming) {
                if (frame !is Frame.Text) continue

                // Pro Nachricht statt nur beim Handshake: closeConnections() schickt nur einen
                // Close-Frame, den ein Client ignorieren kann, und eine zwischen Token-Pruefung und
                // register() entkoppelte Verbindung sieht es gar nicht.
                // Dasselbe gilt fuer entzogene Rechte.
                val current = pairing.validateToken(token)
                if (current == null) {
                    close(CloseReason(CloseReason.Codes.VIOLATED_POLICY, "Pairing required."))
                    return@webSocket
                }
                session.permissions = current.permissions

                val response = handleActionMessage(
                    frame.readText(),
                    router,
                    json,
                    rateLimited = !rateLimiter.tryAcquire(),
                    session = session,
                )

                send(Frame.Text(json.encodeToString(RemoteActionResponse.serializer(), response)))
            }
        } finally {
            pushes.cancel()
            registration.close()
            pairing.markSeen(device.id)
        }
    }

    post("/pair") {
        if (!call.isAllowedOrigin()) {
            call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
            return@post
        }

        val request = try {
            call.receive<PairRequest>()
        } catch (e: Exception) {
            call.respond(PairResponse.fail("Invalid JSON."))
            return@post
        }

        call.respond(pairing.tryPair(request.pin, request.deviceName, call.clientIp()))
    }

    get("/pair/status") {
        // Keine Origin-Pruefung: ein Same-Origin-GET-fetch() sendet ueblicherweise keinen
        // Origin-Header, und der Endpoint liefert ohnehin nur ein Ja/Nein zu einem Token, das
        // der Aufrufer bereits kennen muss (siehe Endpoints/PairingEndpoints.cs).
        val token = call.request.queryParameters["token"]
        call.respond(PairStatusResponse(pairing.isValidToken(token)))
    }

    delete("/pair") {
        if (!call.isAllowedOrigin()) {
            call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
            return@delete
        }

        when (val result = pairing.removeDeviceByToken(call.bearerToken())) {
            is PairingRepository.RemovalResult.Removed -> {
                connectionRegistry.closeConnections(result.deviceId)
                call.respond(HttpStatusCode.NoContent)
            }

            PairingRepository.RemovalResult.NotFound -> call.respond(HttpStatusCode.Unauthorized)

            PairingRepository.RemovalResult.PersistenceFailed -> call.respond(
                HttpStatusCode.InternalServerError,
                PairResponse.fail("Entkopplung konnte nicht dauerhaft gespeichert werden. Bitte erneut versuchen."),
            )
        }
    }

    post("/files") {
        if (!call.isAllowedOrigin()) {
            call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
            return@post
        }
        if (!call.authorizePairedDevice(pairing, DevicePermission.FILES)) return@post

        val contentLength = call.contentLengthOrNull()
        if (contentLength != null && contentLength > fileTransferOptions.maxFileSizeBytes) {
            call.respond(HttpStatusCode.PayloadTooLarge, FileUploadResponse.fail("File is too large."))
            return@post
        }

        var savedFileName: String? = null
        var tooLarge = false
        var sawFile = false

        call.receiveMultipart().forEachPart { part ->
            if (part is PartData.FileItem && savedFileName == null) {
                sawFile = true
                fileTransferBridge.saveFile(part.originalFileName ?: "Datei", part.provider())
                    .onSuccess { savedFileName = it }
                    .onFailure { error -> if (error is FileTooLargeException) tooLarge = true }
            }
            part.dispose()
        }

        when {
            tooLarge -> call.respond(HttpStatusCode.PayloadTooLarge, FileUploadResponse.fail("File is too large."))
            !sawFile || savedFileName == null -> call.respond(HttpStatusCode.BadRequest, FileUploadResponse.fail("No file was sent."))
            else -> call.respond(FileUploadResponse.ok(savedFileName!!))
        }
    }

    // Wie GET /files/{id} in FileEndpoints.cs: kein Origin bei einem Same-Origin-GET per fetch(),
    // das Bearer-Token ist der eigentliche Schutz.
    get("/files/{id}") {
        if (!call.isAllowedOrigin(originOptional = true)) {
            call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
            return@get
        }
        if (!call.authorizePairedDevice(pairing, DevicePermission.FILES)) return@get

        val file = call.parameters["id"]?.let(fileOffers::fileFor)
        if (file == null || !file.exists()) {
            call.respond(HttpStatusCode.NotFound)
            return@get
        }

        call.response.header(HttpHeaders.CacheControl, "no-store")
        call.response.header(
            HttpHeaders.ContentDisposition,
            ContentDisposition.Attachment.withParameter(ContentDisposition.Parameters.FileName, file.name).toString(),
        )
        call.respondFile(file)
        showToast(context, "Datei gesendet: ${file.name}")
    }

    // Wie GET /media/cover in MediaEndpoints.cs: Origin optional, nie cachen.
    get("/media/cover") {
        if (!call.isAllowedOrigin(originOptional = true)) {
            call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
            return@get
        }
        if (!call.authorizePairedDevice(pairing, DevicePermission.MEDIA)) return@get

        call.response.header(HttpHeaders.CacheControl, "no-store")
        val cover = media.cover
        if (cover == null) call.respond(HttpStatusCode.NoContent) else call.respondBytes(cover, ContentType.Image.JPEG)
    }

    // Wie GET /launch/apps in LaunchEndpoints.cs: Vorschlaege fuer den Button-Editor, Origin optional.
    get("/launch/apps") {
        if (!call.isAllowedOrigin(originOptional = true)) {
            call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
            return@get
        }
        if (!call.authorizePairedDevice(pairing, DevicePermission.SYSTEM)) return@get

        call.response.header(HttpHeaders.CacheControl, "no-store")
        call.respond(LaunchAppsResponse(appLauncher.listApps()))
    }

    // Bildschirmuebertragung fuer den Tab "Bildschirm" (analog zu Endpoints/ScreenEndpoints.cs):
    // 503 solange die MediaProjection-Freigabe auf dem Android-Geraet nicht aktiv ist.
    get("/screen/monitors") {
        if (!call.isAllowedOrigin(originOptional = true)) {
            call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
            return@get
        }
        if (!call.authorizePairedDevice(pairing, DevicePermission.SCREEN)) return@get

        call.response.header(HttpHeaders.CacheControl, "no-store")
        call.respond(ScreenMonitorsResponse(screenCapture.listMonitors()))
    }

    get("/screen") {
        if (!call.isAllowedOrigin(originOptional = true)) {
            call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
            return@get
        }
        val device = call.authorizedDevice(pairing, DevicePermission.SCREEN) ?: return@get

        call.response.header(HttpHeaders.CacheControl, "no-store")
        val width = (call.request.queryParameters["width"]?.toIntOrNull() ?: 1280).coerceIn(320, 3840)
        val quality = (call.request.queryParameters["quality"]?.toIntOrNull() ?: 70).coerceIn(30, 95)
        val jpeg = withContext(Dispatchers.IO) { screenCapture.captureJpeg(width, quality, device.id) }
        if (jpeg == null) {
            call.respond(HttpStatusCode.ServiceUnavailable)
        } else {
            call.respondBytes(jpeg, ContentType.Image.JPEG)
        }
    }

    get("/screen/video") {
        if (!call.isAllowedOrigin(originOptional = true)) {
            call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
            return@get
        }
        val device = call.authorizedDevice(pairing, DevicePermission.SCREEN) ?: return@get

        call.response.header(HttpHeaders.CacheControl, "no-store")
        val width = (call.request.queryParameters["width"]?.toIntOrNull() ?: 1280).coerceIn(320, 3840)
        val bitrate = (call.request.queryParameters["bitrate"]?.toIntOrNull() ?: 8000).coerceIn(1000, 64000)
        val fps = (call.request.queryParameters["fps"]?.toIntOrNull() ?: 30).coerceIn(15, 60)

        val stream = try {
            withContext(Dispatchers.IO) { screenCapture.openVideoStream(width, bitrate, fps, device.id) }
        } catch (_: ScreenCaptureInactiveException) {
            call.respond(HttpStatusCode.ServiceUnavailable)
            return@get
        } catch (_: Exception) {
            // Kein Hardware-H.264-Encoder verfuegbar: der Client wechselt automatisch auf JPEG.
            call.respond(HttpStatusCode.NotImplemented)
            return@get
        }

        try {
            call.response.header("X-Codec", stream.codec)
            call.respondOutputStream(ContentType.Video.MP4) {
                write(stream.firstFragment)
                flush()
                // Pro Bild wie pro /ws-Nachricht: Entkoppeln oder Entziehen des Rechts beendet auch das laufende Video.
                while (pairing.validateToken(call.bearerToken())?.permissions?.contains(DevicePermission.SCREEN) == true) {
                    val fragment = stream.nextFragment() ?: break
                    write(fragment)
                    flush()
                }
            }
        } catch (_: IOException) {
            // Client hat die Verbindung getrennt.
        } finally {
            stream.close()
        }
    }

    route("/clipboard") {
        // Origin nur pruefen, wenn einer mitkommt - siehe GET /clipboard/text in ClipboardEndpoints.cs.
        get("/text") {
            if (!call.isAllowedOrigin(originOptional = true)) {
                call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
                return@get
            }
            if (!call.authorizePairedDevice(pairing, DevicePermission.CLIPBOARD)) return@get

            // Kann Passwoerter enthalten - nie cachen.
            call.response.header(HttpHeaders.CacheControl, "no-store")

            if (!clipboardBridge.canReadText()) {
                call.respond(
                    HttpStatusCode.Conflict,
                    ClipboardResponse.fail("Die Zwischenablage ist nur lesbar, solange die YFRemote-Tastatur ausgewählt ist."),
                )
                return@get
            }

            val text = try {
                clipboardBridge.getText()
            } catch (e: Exception) {
                call.respond(HttpStatusCode.InternalServerError, ClipboardResponse.fail("Zwischenablage konnte nicht gelesen werden."))
                return@get
            }

            if (text.isNullOrEmpty()) {
                call.respond(ClipboardResponse.withText(null))
                return@get
            }
            if (text.length > clipboardOptions.maxTextLength) {
                call.respond(
                    HttpStatusCode.UnprocessableEntity,
                    ClipboardResponse.fail("Clipboard text is longer than ${clipboardOptions.maxTextLength} characters."),
                )
                return@get
            }

            // Ab Android 12 blendet das System beim Lesen selbst einen Hinweis ein - das entspricht
            // der Sprechblase "Zwischenablage gesendet" des Windows-Trays.
            call.respond(ClipboardResponse.withText(text))
        }

        post("/text") {
            if (!call.isAllowedOrigin()) {
                call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
                return@post
            }
            if (!call.authorizePairedDevice(pairing, DevicePermission.CLIPBOARD)) return@post

            val request = try {
                call.receive<ClipboardTextRequest>()
            } catch (e: Exception) {
                call.respond(ClipboardResponse.fail("Invalid JSON."))
                return@post
            }

            val text = request.text
            if (text.isNullOrEmpty()) {
                call.respond(HttpStatusCode.BadRequest, ClipboardResponse.fail("Text must not be empty."))
                return@post
            }
            if (text.length > clipboardOptions.maxTextLength) {
                call.respond(HttpStatusCode.BadRequest, ClipboardResponse.fail("Text must be at most ${clipboardOptions.maxTextLength} characters."))
                return@post
            }

            try {
                clipboardBridge.setText(text)
                call.respond(ClipboardResponse.ok())
            } catch (e: SecurityException) {
                call.respond(
                    HttpStatusCode.InternalServerError,
                    ClipboardResponse.fail("Zwischenablage-Zugriff verweigert - Android erlaubt das nur der fokussierten App oder aktiven Tastatur."),
                )
            }
        }

        post("/image") {
            if (!call.isAllowedOrigin()) {
                call.respondText("Origin not allowed.", status = HttpStatusCode.Forbidden)
                return@post
            }
            if (!call.authorizePairedDevice(pairing, DevicePermission.CLIPBOARD)) return@post

            val contentLength = call.contentLengthOrNull()
            if (contentLength != null && contentLength > clipboardOptions.maxImageSizeBytes) {
                call.respond(HttpStatusCode.PayloadTooLarge, ClipboardResponse.fail("Image is too large."))
                return@post
            }

            var bytes: ByteArray? = null
            call.receiveMultipart().forEachPart { part ->
                if (part is PartData.FileItem && bytes == null) {
                    bytes = part.provider().readBytes()
                }
                part.dispose()
            }

            val imageBytes = bytes
            if (imageBytes == null || imageBytes.isEmpty()) {
                call.respond(HttpStatusCode.BadRequest, ClipboardResponse.fail("No image was sent."))
                return@post
            }
            if (imageBytes.size > clipboardOptions.maxImageSizeBytes) {
                call.respond(HttpStatusCode.PayloadTooLarge, ClipboardResponse.fail("Image is too large."))
                return@post
            }

            clipboardBridge.setImage(imageBytes).fold(
                onSuccess = { call.respond(ClipboardResponse.ok()) },
                onFailure = {
                    call.respond(
                        HttpStatusCode.InternalServerError,
                        ClipboardResponse.fail("Zwischenablage-Zugriff verweigert - Android erlaubt das nur der fokussierten App oder aktiven Tastatur."),
                    )
                },
            )
        }
    }

    // SPA-Fallback wie app.MapFallbackToFile("index.html") in Program.cs - faengt jeden sonst
    // unbehandelten GET ab und liefert aus den APK-Assets statt einem echten Dateisystempfad
    // (client/dist wird in assets/www hineinkopiert, siehe app/build.gradle.kts).
    get("/{...}") { serveWebClientAsset(call, context) }
}

// Auch die Ablehnung wegen Rate-Limit traegt die requestId, sonst wartet der Client auf die Antwort
// zu einem Makro-Schritt, die nie kommt (wie YFRemoteWebSocketHandler.cs).
private suspend fun handleActionMessage(
    text: String,
    router: RemoteActionRouter,
    json: Json,
    rateLimited: Boolean,
    session: RemoteActionSession,
): RemoteActionResponse {
    return try {
        val request = json.decodeFromString(RemoteActionRequest.serializer(), text)
        // Loslassen gilt auch ueber dem Limit, sonst zoege die Geste endlos weiter.
        val isRelease = request.type?.trim().equals("mouseUp", ignoreCase = true)
        if (rateLimited && !isRelease) {
            RemoteActionResponse.fail(RATE_LIMIT_ERROR).copy(requestId = request.requestId)
        } else {
            router.handle(request, session)
        }
    } catch (e: SerializationException) {
        RemoteActionResponse.fail(if (rateLimited) RATE_LIMIT_ERROR else "Invalid JSON.")
    }
}

private const val RATE_LIMIT_ERROR = "Rate limit exceeded."

private fun ApplicationCall.contentLengthOrNull(): Long? =
    request.headers["Content-Length"]?.toLongOrNull()

private suspend fun serveWebClientAsset(call: ApplicationCall, context: Context) {
    val requestPath = call.request.path().trimStart('/').ifEmpty { "index.html" }
    val assets = context.assets

    // Servierter Pfad kann vom angefragten abweichen (SPA-Fallback) - Content-Type muss zum
    // tatsaechlich gesendeten Pfad passen, sonst zeigt der Browser bei z.B. "/settings" einen
    // Download-Dialog statt index.html zu rendern (defaultForFilePath faellt sonst auf
    // octet-stream zurueck).
    var servedPath = requestPath
    var bytes = readAsset(assets, "www/$requestPath")
    if (bytes == null) {
        servedPath = "index.html"
        bytes = readAsset(assets, "www/index.html")
    }

    if (bytes == null) {
        call.respond(HttpStatusCode.NotFound)
        return
    }

    call.respondBytes(bytes, ContentType.defaultForFilePath(servedPath))
}

private fun readAsset(assets: android.content.res.AssetManager, path: String): ByteArray? = try {
    assets.open(path).use { it.readBytes() }
} catch (e: IOException) {
    null
}

// Wie die Tray-Sprechblase "Datei gesendet" am PC - Ktor-Handler laufen nicht auf dem Main-Thread.
private fun showToast(context: Context, text: String) {
    Handler(Looper.getMainLooper()).post { Toast.makeText(context, text, Toast.LENGTH_SHORT).show() }
}
