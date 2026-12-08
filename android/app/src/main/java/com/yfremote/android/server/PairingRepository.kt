package com.yfremote.android.server

import com.yfremote.android.server.models.PairedDeviceInfo
import com.yfremote.android.server.models.PairResponse
import java.io.File
import java.io.FileOutputStream
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.MessageDigest
import java.security.SecureRandom
import java.time.Duration
import java.time.Instant
import java.util.Base64
import java.util.Locale
import java.util.UUID
import org.json.JSONArray
import org.json.JSONObject

// Android-Aequivalent zu Services/PairingService.cs: 6-stellige PIN, SHA-256-gehashte
// Device-Tokens, atomare Persistenz in filesDir/devices.json. Lockouts bleiben bewusst
// in-memory (siehe PLAN.md Stufe 1) - kein pairing-lockouts.json wie im .NET-Server.
// onPinChanged laeuft bei jedem PIN-Wechsel nach init, noch unter dem Lock - also nur kurz
// weiterreichen (die Benachrichtigung zeigt die PIN, siehe YFRemoteForegroundService).
// deviceExpiry wie PairingStorage:DeviceExpiry (90 Tage, Duration.ZERO schaltet es ab); ein Geraet,
// fuer das isConnected true liefert, laeuft nie ab.
class PairingRepository(
    private val filesDir: File,
    private val deviceExpiry: Duration = Duration.ofDays(90),
    private val isConnected: (String) -> Boolean = { false },
    private val clock: () -> Instant = Instant::now,
    private val onPinChanged: () -> Unit = {},
) {

    private data class PairedDevice(
        val id: String,
        val name: String,
        val tokenHash: String,
        val pairedAtUtc: Instant,
        var lastSeenUtc: Instant,
        var permissions: Set<DevicePermission> = DevicePermission.ALL,
    )

    private data class FailedAttemptState(var count: Int, var lockedUntilUtc: Instant)

    sealed class RemovalResult {
        data class Removed(val deviceId: String) : RemovalResult()
        object NotFound : RemovalResult()
        object PersistenceFailed : RemovalResult()
    }

    companion object {
        private const val PIN_LENGTH = 6
        private const val MAX_FAILED_ATTEMPTS = 5
        private const val MAX_DEVICE_NAME_LENGTH = 60
        private const val DEFAULT_DEVICE_NAME = "Unbekanntes Gerät"
        private val PIN_LIFETIME: Duration = Duration.ofMinutes(10)
        private val LOCKOUT_DURATION: Duration = Duration.ofSeconds(60)
        private val LAST_SEEN_PERSISTENCE_INTERVAL: Duration = Duration.ofMinutes(5)
    }

    private val devicesFile = File(filesDir, "devices.json")
    private val backupFile = File(filesDir, "devices.json.bak")
    private val lock = Any()
    private val random = SecureRandom()
    private val devices = mutableListOf<PairedDevice>()
    private val failedAttemptsByIp = mutableMapOf<String, FailedAttemptState>()

    private var pin: String
    private var pinExpiresAtUtc: Instant
    private var nextLastSeenPersistenceUtc: Instant

    init {
        loadDevices()
        val now = clock()
        removeExpiredDevices(now)
        val generated = generateNewPin(now)
        pin = generated.first
        pinExpiresAtUtc = generated.second
        nextLastSeenPersistenceUtc = now.plus(LAST_SEEN_PERSISTENCE_INTERVAL)
    }

    fun getCurrentPin(): Pair<String, Instant> = synchronized(lock) {
        ensurePinValid(clock())
        pin to pinExpiresAtUtc
    }

    fun regeneratePin(): Pair<String, Instant> = synchronized(lock) {
        val generated = generateNewPin(clock())
        pin = generated.first
        pinExpiresAtUtc = generated.second
        onPinChanged()
        pin to pinExpiresAtUtc
    }

    fun tryPair(requestedPin: String?, requestedDeviceName: String?, clientIp: String): PairResponse {
        val trimmedPin = requestedPin?.trim()
        if (trimmedPin.isNullOrEmpty() || trimmedPin.length != PIN_LENGTH || !trimmedPin.all { it in '0'..'9' }) {
            return PairResponse.fail("PIN muss aus 6 Ziffern bestehen.")
        }

        synchronized(lock) {
            val now = clock()
            val lockedUntil = failedAttemptsByIp[clientIp]?.takeIf {
                it.count >= MAX_FAILED_ATTEMPTS && now.isBefore(it.lockedUntilUtc)
            }?.lockedUntilUtc
            if (lockedUntil != null) {
                val remainingMillis = Duration.between(now, lockedUntil).toMillis()
                val secondsRemaining = maxOf(1L, (remainingMillis + 999) / 1000)
                return PairResponse.fail("Zu viele Fehlversuche. Erneut versuchen in ${secondsRemaining}s.")
            }

            ensurePinValid(now)

            if (trimmedPin != pin) {
                registerFailedAttempt(clientIp, now)
                return PairResponse.fail("PIN ungültig.")
            }

            failedAttemptsByIp.remove(clientIp)

            val token = generateDeviceToken()
            val deviceName = normalizeDeviceName(requestedDeviceName)
            val device = PairedDevice(
                id = UUID.randomUUID().toString(),
                name = deviceName,
                tokenHash = hashToken(token),
                pairedAtUtc = now,
                lastSeenUtc = now,
            )

            devices.add(device)
            if (!persistDevices()) {
                devices.remove(device)
                return PairResponse.fail("Kopplung konnte nicht dauerhaft gespeichert werden. Bitte erneut versuchen.")
            }

            // Eine erfolgreich verwendete PIN darf kein weiteres Geraet koppeln.
            val generated = generateNewPin(now)
            pin = generated.first
            pinExpiresAtUtc = generated.second
            nextLastSeenPersistenceUtc = now.plus(LAST_SEEN_PERSISTENCE_INTERVAL)
            onPinChanged()

            return PairResponse.ok(token)
        }
    }

    fun isValidToken(token: String?): Boolean = validateToken(token) != null

    /** Gibt das Geraet zurueck und aktualisiert lastSeenUtc, oder null bei ungueltigem Token. */
    fun validateToken(token: String?): PairedDeviceInfo? {
        if (token.isNullOrEmpty()) return null
        val tokenHash = hashToken(token)

        synchronized(lock) {
            val now = clock()
            removeExpiredDevices(now)
            val device = devices.firstOrNull { it.tokenHash == tokenHash } ?: return null
            markSeen(device, now)
            return device.toInfo()
        }
    }

    // Wie MarkSeen in PairingService.cs: beim Trennen einer /ws-Verbindung, damit die Ablaufzeit ab
    // dem Ende der Verbindung zaehlt.
    fun markSeen(deviceId: String) {
        synchronized(lock) {
            devices.firstOrNull { it.id == deviceId }?.let { markSeen(it, clock()) }
        }
    }

    private fun markSeen(device: PairedDevice, now: Instant) {
        device.lastSeenUtc = now
        if (!now.isBefore(nextLastSeenPersistenceUtc)) {
            persistDevices()
            nextLastSeenPersistenceUtc = now.plus(LAST_SEEN_PERSISTENCE_INTERVAL)
        }
    }

    fun getPairedDevices(): List<PairedDeviceInfo> = synchronized(lock) {
        removeExpiredDevices(clock())
        devices.map { it.toInfo() }
    }

    // false, wenn das Geraet fehlt oder nicht gespeichert werden konnte (dann bleibt das alte Recht).
    fun setPermissions(deviceId: String, permissions: Set<DevicePermission>): Boolean = synchronized(lock) {
        val device = devices.firstOrNull { it.id == deviceId } ?: return false
        val previous = device.permissions
        device.permissions = permissions
        if (!persistDevices()) {
            device.permissions = previous
            return false
        }
        true
    }

    fun removeDevice(deviceId: String): Boolean = synchronized(lock) {
        val index = devices.indexOfFirst { it.id == deviceId }
        removeDeviceAt(index) is RemovalResult.Removed
    }

    fun removeDeviceByToken(token: String?): RemovalResult {
        if (token.isNullOrEmpty()) return RemovalResult.NotFound
        val tokenHash = hashToken(token)

        synchronized(lock) {
            val index = devices.indexOfFirst { it.tokenHash == tokenHash }
            return removeDeviceAt(index)
        }
    }

    private fun removeDeviceAt(index: Int): RemovalResult {
        if (index < 0) return RemovalResult.NotFound

        val removed = devices.removeAt(index)
        if (!persistDevices()) {
            devices.add(index, removed)
            return RemovalResult.PersistenceFailed
        }

        // Neue PIN, damit ein gerade entferntes Geraet sich nicht mit der noch angezeigten
        // alten PIN sofort wieder koppeln kann - daher auch nie zufaellig dieselbe PIN.
        val now = clock()
        var generated: Pair<String, Instant>
        do generated = generateNewPin(now) while (generated.first == pin)
        pin = generated.first
        pinExpiresAtUtc = generated.second
        nextLastSeenPersistenceUtc = now.plus(LAST_SEEN_PERSISTENCE_INTERVAL)
        onPinChanged()
        return RemovalResult.Removed(removed.id)
    }

    // Wie RemoveExpiredDevices in PairingService.cs: ein abgelaufenes Geraet gilt sofort nicht mehr,
    // auch wenn das Speichern scheitert - beim naechsten Schreiben oder Start wird es nachgeholt.
    // Ein gerade verbundenes Geraet laeuft nie ab; beim Trennen setzt markSeen die Zeit neu.
    private fun removeExpiredDevices(now: Instant) {
        if (deviceExpiry.isZero) return
        if (devices.removeAll { !it.lastSeenUtc.plus(deviceExpiry).isAfter(now) && !isConnected(it.id) }) {
            persistDevices()
        }
    }

    private fun PairedDevice.toInfo() =
        PairedDeviceInfo(id, name, pairedAtUtc.toString(), lastSeenUtc.toString(), permissions)

    private fun ensurePinValid(now: Instant) {
        if (!now.isBefore(pinExpiresAtUtc)) {
            val generated = generateNewPin(now)
            pin = generated.first
            pinExpiresAtUtc = generated.second
            onPinChanged()
        }
    }

    private fun registerFailedAttempt(clientIp: String, now: Instant) {
        val state = failedAttemptsByIp.getOrPut(clientIp) { FailedAttemptState(0, Instant.MIN) }
        // Die Sperre ist hier schon abgelaufen (siehe tryPair): wieder von vorn zaehlen, sonst
        // sperrte jeder einzelne Tippfehler sofort erneut.
        if (state.count >= MAX_FAILED_ATTEMPTS) state.count = 0
        state.count++
        if (state.count >= MAX_FAILED_ATTEMPTS) {
            state.lockedUntilUtc = now.plus(LOCKOUT_DURATION)
        }
    }

    private fun generateNewPin(now: Instant): Pair<String, Instant> {
        val value = random.nextInt(1_000_000)
        // Locale.ROOT statt Default-Locale: manche Locales (z.B. arabisch/persisch) formatieren
        // %d mit anderen Ziffernglyphen - trimmedPin.all { it.isDigit() } bei tryPair() wuerde
        // die dann noch akzeptieren, aber ueber ein Standard-Zifferneingabefeld auf dem
        // koppelnden Geraet waeren sie nicht eintippbar.
        return String.format(Locale.ROOT, "%06d", value) to now.plus(PIN_LIFETIME)
    }

    private fun generateDeviceToken(): String {
        val bytes = ByteArray(32)
        random.nextBytes(bytes)
        return Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)
    }

    private fun hashToken(token: String): String {
        val hash = MessageDigest.getInstance("SHA-256").digest(token.toByteArray(StandardCharsets.UTF_8))
        return Base64.getEncoder().encodeToString(hash)
    }

    private fun normalizeDeviceName(name: String?): String {
        val trimmed = name?.trim()
        if (trimmed.isNullOrEmpty()) return DEFAULT_DEVICE_NAME
        return if (trimmed.length > MAX_DEVICE_NAME_LENGTH) trimmed.substring(0, MAX_DEVICE_NAME_LENGTH) else trimmed
    }

    // Ist devices.json beschaedigt oder weg, gilt die Kopie; sind es beide, faengt die Liste leer an.
    private fun loadDevices() {
        devices.addAll(readDevices(devicesFile) ?: readDevices(backupFile) ?: emptyList())
    }

    private fun readDevices(file: File): List<PairedDevice>? {
        if (!file.exists()) return null

        return try {
            val json = JSONObject(file.readText())
            val array = json.optJSONArray("devices") ?: JSONArray()
            List(array.length()) { i ->
                val entry = array.getJSONObject(i)
                PairedDevice(
                    id = entry.getString("id"),
                    name = entry.getString("name"),
                    tokenHash = entry.getString("tokenHash"),
                    pairedAtUtc = Instant.parse(entry.getString("pairedAtUtc")),
                    lastSeenUtc = Instant.parse(entry.getString("lastSeenUtc")),
                    permissions = readPermissions(entry),
                )
            }
        } catch (e: Exception) {
            null
        }
    }

    private fun persistDevices(): Boolean {
        return try {
            // Immer schon unter synchronized(lock) aufgerufen (siehe Aufrufer unten).
            val array = JSONArray()
            devices.forEach { device ->
                array.put(
                    JSONObject()
                        .put("id", device.id)
                        .put("name", device.name)
                        .put("tokenHash", device.tokenHash)
                        .put("pairedAtUtc", device.pairedAtUtc.toString())
                        .put("lastSeenUtc", device.lastSeenUtc.toString())
                        // Wie am PC: eine aeltere App liest nur mediaOnly und gibt so nie mehr frei. Bei
                        // Vollzugriff steht keine Liste da, damit spaetere Rechte automatisch dazugehoeren.
                        .put("mediaOnly", device.permissions != DevicePermission.ALL)
                        .put(
                            "permissions",
                            device.permissions.takeIf { it != DevicePermission.ALL }
                                ?.let { permissions -> JSONArray(permissions.map { it.wireName }) },
                        ),
                )
            }
            val json = JSONObject().put("devices", array).toString()

            filesDir.mkdirs()
            writeAtomically(devicesFile, json)
            // Die Kopie hat denselben Stand, nicht wie am PC den vorigen: sonst kaeme ein entkoppeltes
            // Geraet mit ihr zurueck. Deshalb auch lieber keine Kopie als eine veraltete.
            try {
                writeAtomically(backupFile, json)
            } catch (e: Exception) {
                backupFile.delete()
            }
            true
        } catch (e: Exception) {
            false
        }
    }

    // Ohne Liste gilt mediaOnly aus einer aelteren Datei, ohne beides Vollzugriff.
    private fun readPermissions(entry: JSONObject): Set<DevicePermission> {
        if (!entry.optBoolean("mediaOnly", false)) return DevicePermission.ALL
        val names = entry.optJSONArray("permissions") ?: return setOf(DevicePermission.MEDIA)
        return DevicePermission.parse(List(names.length()) { names.optString(it) })
    }

    private fun writeAtomically(file: File, text: String) {
        val tempFile = File(filesDir, ".${file.name}.${UUID.randomUUID()}.tmp")
        try {
            FileOutputStream(tempFile).use {
                it.write(text.toByteArray(StandardCharsets.UTF_8))
                // Erst auf den Speicher, dann umbenennen: sonst kann die Datei nach einem Absturz leer sein.
                it.fd.sync()
            }
            Files.move(
                tempFile.toPath(),
                file.toPath(),
                StandardCopyOption.ATOMIC_MOVE,
                StandardCopyOption.REPLACE_EXISTING,
            )
        } finally {
            tempFile.delete()
        }
    }
}
