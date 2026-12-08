package com.yfremote.android.server

import com.yfremote.android.server.DevicePermission.INPUT
import com.yfremote.android.server.DevicePermission.MEDIA
import com.yfremote.android.server.DevicePermission.SCREEN
import com.yfremote.android.server.DevicePermission.SYSTEM
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class RemoteActionRouterTest {

    // Jede Aktion geht mit genau dem einen Recht und ohne dieses auch mit allen anderen nicht.
    @Test
    fun `every action needs its own permission`() {
        val required = mapOf(
            ("key" to listOf("MEDIA_PLAY_PAUSE")) to MEDIA,
            ("key" to listOf("VOLUME_UP")) to MEDIA,
            ("volume" to emptyList<String>()) to MEDIA,
            ("mediaseek" to emptyList<String>()) to MEDIA,
            ("key" to listOf("ENTER")) to INPUT,
            ("key" to listOf("MEDIA_NEXT", "VOLUME_UP")) to INPUT,
            ("hotkey" to listOf("VOLUME_UP")) to INPUT,
            ("text" to emptyList<String>()) to INPUT,
            ("mousemove" to emptyList<String>()) to INPUT,
            ("mouseclick" to emptyList<String>()) to INPUT,
            ("mousedown" to emptyList<String>()) to INPUT,
            ("mouseup" to emptyList<String>()) to INPUT,
            ("mousescroll" to emptyList<String>()) to INPUT,
            ("screenclick" to emptyList<String>()) to INPUT,
            ("screenmove" to emptyList<String>()) to INPUT,
            ("screencursor" to emptyList<String>()) to SCREEN,
            ("sleep" to emptyList<String>()) to SYSTEM,
            ("launch" to emptyList<String>()) to SYSTEM,
        )
        for ((action, permission) in required) {
            val (type, keys) = action
            assertTrue("$type $keys", isAllowed(setOf(permission), type, keys))
            assertFalse("$type $keys", isAllowed(DevicePermission.ALL - permission, type, keys))
        }
    }

    @Test
    fun `ping always works, system stats with any permission, unknown actions only with all`() {
        assertTrue(isAllowed(emptySet(), "ping", emptyList()))
        assertFalse(isAllowed(emptySet(), "systemstats", emptyList(), enabled = true))
        assertTrue(isAllowed(emptySet(), "systemstats", emptyList(), enabled = false))
        assertTrue(isAllowed(setOf(SCREEN), "systemstats", emptyList(), enabled = true))
        for (type in listOf("neu", null)) {
            assertTrue(isAllowed(DevicePermission.ALL, type, emptyList()))
            assertFalse(isAllowed(DevicePermission.ALL - MEDIA, type, emptyList()))
        }
    }

    @Test
    fun `permissions are described and parsed by their name`() {
        assertEquals("Kein Zugriff", DevicePermission.describe(emptySet()))
        assertEquals("Nur Medien", DevicePermission.describe(setOf(MEDIA)))
        assertEquals("2 von 6 Rechten", DevicePermission.describe(setOf(MEDIA, INPUT)))
        assertEquals("Vollzugriff", DevicePermission.describe(DevicePermission.ALL))
        assertEquals(setOf(MEDIA, SYSTEM), DevicePermission.parse(listOf("system", "unbekannt", "media")))
    }
}
