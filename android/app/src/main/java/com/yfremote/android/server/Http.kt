package com.yfremote.android.server

import com.yfremote.android.server.models.PairedDeviceInfo
import io.ktor.http.HttpHeaders
import io.ktor.http.HttpStatusCode
import io.ktor.server.application.ApplicationCall
import io.ktor.server.plugins.origin
import io.ktor.server.response.respond
import io.ktor.server.response.respondText

// WebSocket-Handshakes und schreibende HTTP-Endpunkte unterliegen nicht der Same-Origin-Policy
// des Browsers - der Origin-Header muss deshalb selbst geprueft werden. Direkte Spiegelung von
// RequestGuards.IsAllowedOrigin (Endpoints/RequestGuards.cs): reiner String-Vergleich Scheme+Host-Header gegen Origin-Header,
// keine feste Allowlist.
// originOptional wie RequestGuards.cs: Browser senden bei einem Same-Origin-GET per fetch() keinen
// Origin - dort traegt das Bearer-Token den Schutz, abgelehnt wird nur ein fremder Origin.
fun ApplicationCall.isAllowedOrigin(originOptional: Boolean = false): Boolean {
    val origin = request.headers[HttpHeaders.Origin]
    if (origin.isNullOrEmpty()) return originOptional
    val hostHeader = request.headers[HttpHeaders.Host]
    if (hostHeader.isNullOrEmpty()) return false

    val expected = "${request.origin.scheme}://$hostHeader"
    return origin.equals(expected, ignoreCase = true)
}

fun ApplicationCall.bearerToken(): String? {
    val header = request.headers[HttpHeaders.Authorization] ?: return null
    val prefix = "Bearer "
    if (!header.startsWith(prefix, ignoreCase = true)) return null
    val token = header.substring(prefix.length).trim()
    return token.ifEmpty { null }
}

fun ApplicationCall.clientIp(): String = request.origin.remoteHost

// Wie RequestGuards.AuthorizePairedDeviceAsync: 401 ohne gueltiges Token, 403 fuer ein Geraet mit
// "Nur Medien", ausser bei mediaOnlyAllowed (nur GET /media/cover).
suspend fun ApplicationCall.authorizePairedDevice(pairing: PairingRepository, mediaOnlyAllowed: Boolean = false): Boolean =
    authorizedDevice(pairing, mediaOnlyAllowed) != null

suspend fun ApplicationCall.authorizedDevice(pairing: PairingRepository, mediaOnlyAllowed: Boolean = false): PairedDeviceInfo? {
    val device = pairing.validateToken(bearerToken())
    when {
        device == null -> respond(HttpStatusCode.Unauthorized)
        device.mediaOnly && !mediaOnlyAllowed -> respondText(MEDIA_ONLY_ERROR, status = HttpStatusCode.Forbidden)
        else -> return device
    }
    return null
}

// Ein Zaehler pro Verbindung genuegt (siehe YFRemoteWebSocketHandler.cs): eine WebSocket-
// Verbindung verarbeitet ihre Nachrichten ohnehin seriell.
class FixedWindowRateLimiter(private val limit: Int, private val windowMillis: Long) {
    private var windowStart = System.currentTimeMillis()
    private var messagesInWindow = 0

    fun tryAcquire(): Boolean {
        val now = System.currentTimeMillis()
        if (now - windowStart >= windowMillis) {
            windowStart = now
            messagesInWindow = 0
        }
        messagesInWindow++
        return messagesInWindow <= limit
    }
}
