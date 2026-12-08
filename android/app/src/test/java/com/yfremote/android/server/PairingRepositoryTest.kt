package com.yfremote.android.server

import java.io.File
import java.time.Duration
import java.time.Instant
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test

// Reiner JVM-Test ohne Android-Geraet/Emulator (siehe PLAN.md, "Testing") - PairingRepository
// braucht nur org.json + java.time/java.util, keine Android-Framework-Klasse.
class PairingRepositoryTest {

    private lateinit var tempDir: File
    private lateinit var repository: PairingRepository

    @Before
    fun setUp() {
        tempDir = File.createTempFile("yfremote-pairing-test", "").apply {
            delete()
            mkdirs()
        }
        repository = PairingRepository(tempDir)
    }

    @After
    fun tearDown() {
        tempDir.deleteRecursively()
    }

    @Test
    fun `generated PIN is six ASCII digits`() {
        val pin = repository.getCurrentPin().first
        assertEquals(6, pin.length)
        assertTrue(pin.all { it in '0'..'9' })
    }

    @Test
    fun `correct PIN pairs and returns a validatable token`() {
        val pin = repository.getCurrentPin().first
        val response = repository.tryPair(pin, "Test-Handy", "127.0.0.1")

        assertTrue(response.success)
        val token = requireNotNull(response.token)
        assertTrue(repository.isValidToken(token))
    }

    @Test
    fun `wrong PIN is rejected and does not pair`() {
        val response = repository.tryPair("000000", "Test-Handy", "127.0.0.1")

        assertFalse(response.success)
        assertNotNull(response.error)
        assertTrue(repository.getPairedDevices().isEmpty())
    }

    @Test
    fun `used PIN cannot pair a second device`() {
        val pin = repository.getCurrentPin().first
        repository.tryPair(pin, "Erstes Geraet", "127.0.0.1")

        val second = repository.tryPair(pin, "Zweites Geraet", "127.0.0.1")
        assertFalse(second.success)
        assertEquals(1, repository.getPairedDevices().size)
    }

    @Test
    fun `five failed attempts lock out the client IP`() {
        repeat(5) { repository.tryPair("000000", "x", "10.0.0.5") }

        val pin = repository.getCurrentPin().first
        val response = repository.tryPair(pin, "x", "10.0.0.5")

        assertFalse(response.success)
        assertTrue(response.error.orEmpty().contains("Fehlversuche"))
    }

    @Test
    fun `an expired lockout starts counting from zero`() {
        var now = Instant.parse("2026-01-01T00:00:00Z")
        val repository = PairingRepository(tempDir, clock = { now })
        val pin = repository.getCurrentPin().first
        val wrongPin = if (pin == "000000") "000001" else "000000"
        repeat(5) { repository.tryPair(wrongPin, "x", "10.0.0.5") }
        assertFalse(repository.tryPair(pin, "x", "10.0.0.5").success)

        now = now.plusSeconds(61)
        repository.tryPair(wrongPin, "x", "10.0.0.5")

        assertTrue(repository.tryPair(pin, "x", "10.0.0.5").success)
    }

    @Test
    fun `damaged or missing device list is restored from the copy`() {
        val token = requireNotNull(repository.tryPair(repository.getCurrentPin().first, "Test-Handy", "127.0.0.1").token)
        val file = File(tempDir, "devices.json")

        file.writeText("{ kaputt")
        assertTrue(PairingRepository(tempDir).isValidToken(token))

        file.delete()
        assertTrue(PairingRepository(tempDir).isValidToken(token))
    }

    @Test
    fun `an unpaired device does not come back with the copy`() {
        val token = requireNotNull(repository.tryPair(repository.getCurrentPin().first, "Test-Handy", "127.0.0.1").token)
        assertTrue(repository.removeDevice(repository.getPairedDevices().single().id))

        File(tempDir, "devices.json").writeText("")

        assertFalse(PairingRepository(tempDir).isValidToken(token))
    }

    @Test
    fun `removing a device invalidates its token`() {
        val pin = repository.getCurrentPin().first
        val token = requireNotNull(repository.tryPair(pin, "Test-Handy", "127.0.0.1").token)
        val deviceId = repository.getPairedDevices().single().id

        assertTrue(repository.removeDevice(deviceId))
        assertFalse(repository.isValidToken(token))
    }

    @Test
    fun `every PIN change is reported`() {
        var changes = 0
        val repository = PairingRepository(tempDir) { changes++ }

        repository.getCurrentPin()
        assertEquals(0, changes)
        repository.regeneratePin()
        assertEquals(1, changes)
        repository.tryPair("000000", "Test-Handy", "127.0.0.1")
        assertEquals(1, changes)
        repository.tryPair(repository.getCurrentPin().first, "Test-Handy", "127.0.0.1")
        assertEquals(2, changes)
        repository.removeDevice(repository.getPairedDevices().single().id)
        assertEquals(3, changes)
    }

    @Test
    fun `removing a device rotates the PIN`() {
        repository.tryPair(repository.getCurrentPin().first, "Test-Handy", "127.0.0.1")
        val pinBeforeRemoval = repository.getCurrentPin().first

        assertTrue(repository.removeDevice(repository.getPairedDevices().single().id))
        assertNotEquals(pinBeforeRemoval, repository.getCurrentPin().first)
    }

    @Test
    fun `devices persist across repository instances`() {
        val pin = repository.getCurrentPin().first
        val token = requireNotNull(repository.tryPair(pin, "Test-Handy", "127.0.0.1").token)

        val reloaded = PairingRepository(tempDir)
        assertTrue(reloaded.isValidToken(token))
    }

    @Test
    fun `permissions are persisted and reported with the token`() {
        val token = requireNotNull(repository.tryPair(repository.getCurrentPin().first, "Test-Handy", "127.0.0.1").token)
        val deviceId = repository.getPairedDevices().single().id
        assertEquals(DevicePermission.ALL, repository.validateToken(token)!!.permissions)

        for (permissions in listOf(setOf(DevicePermission.FILES, DevicePermission.SCREEN), emptySet(), DevicePermission.ALL)) {
            assertTrue(repository.setPermissions(deviceId, permissions))
            assertEquals(permissions, repository.validateToken(token)!!.permissions)
            assertEquals(permissions, PairingRepository(tempDir).validateToken(token)!!.permissions)
        }
        assertFalse(repository.setPermissions("unknown", emptySet()))
    }

    @Test
    fun `device lists of older versions keep their access`() {
        val token = requireNotNull(repository.tryPair(repository.getCurrentPin().first, "Test-Handy", "127.0.0.1").token)
        val file = File(tempDir, "devices.json")
        val current = file.readText()
        assertTrue(current.contains("\"mediaOnly\":false"))

        file.writeText(current.replace("\"mediaOnly\":false", "\"mediaOnly\":true"))
        assertEquals(setOf(DevicePermission.MEDIA), PairingRepository(tempDir).validateToken(token)!!.permissions)

        file.writeText(current.replace(Regex(",?\"mediaOnly\":false"), "").replace("{,", "{"))
        assertEquals(DevicePermission.ALL, PairingRepository(tempDir).validateToken(token)!!.permissions)
    }

    @Test
    fun `device without connection for the expiry is dropped on load`() {
        val token = requireNotNull(repository.tryPair(repository.getCurrentPin().first, "Test-Handy", "127.0.0.1").token)
        val devicesFile = File(tempDir, "devices.json")
        val old = Instant.now().minus(Duration.ofDays(91)).toString()
        devicesFile.writeText(devicesFile.readText().replace(Regex("\"lastSeenUtc\":\"[^\"]+\""), "\"lastSeenUtc\":\"$old\""))

        assertTrue(PairingRepository(tempDir, deviceExpiry = Duration.ZERO).isValidToken(token))

        val reloaded = PairingRepository(tempDir)
        assertFalse(reloaded.isValidToken(token))
        assertTrue(reloaded.getPairedDevices().isEmpty())
        assertFalse(devicesFile.readText().contains("Test-Handy"))
    }

    @Test
    fun `connected device does not expire and counts from the disconnect`() {
        val token = requireNotNull(repository.tryPair(repository.getCurrentPin().first, "Wandtablet", "127.0.0.1").token)
        val devicesFile = File(tempDir, "devices.json")
        val old = Instant.now().minus(Duration.ofDays(91)).toString()
        devicesFile.writeText(devicesFile.readText().replace(Regex("\"lastSeenUtc\":\"[^\"]+\""), "\"lastSeenUtc\":\"$old\""))

        var connected = true
        val reloaded = PairingRepository(tempDir, isConnected = { connected })
        val deviceId = reloaded.getPairedDevices().single().id

        connected = false
        reloaded.markSeen(deviceId)
        assertTrue(reloaded.isValidToken(token))
    }

    @Test
    fun `invalid or missing token is never valid`() {
        assertFalse(repository.isValidToken(null))
        assertFalse(repository.isValidToken(""))
        assertFalse(repository.isValidToken("not-a-real-token"))
        assertNull(repository.validateToken(null))
    }
}
