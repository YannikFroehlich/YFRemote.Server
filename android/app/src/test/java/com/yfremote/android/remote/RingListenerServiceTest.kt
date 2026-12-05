package com.yfremote.android.remote

import com.yfremote.android.remote.RingListenerService.ConnectionState
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class RingListenerServiceTest {

    private val desktop = RemoteDevice("https://desktop:5050", "Desktop-PC")
    private val laptop = RemoteDevice("https://laptop:5050", "Laptop")

    @Test
    fun `retry waits briefly after a dropped connection and backs off up to a minute`() {
        assertEquals(
            listOf(2_000L, 5_000L, 10_000L, 20_000L, 40_000L, 60_000L, 60_000L, 60_000L),
            (0..7).map { RingListenerService.retryDelayMs(it) },
        )
    }

    @Test
    fun `resolveTarget returns explicitly chosen PC even when multiple PCs have tokens`() {
        val resolved = RingListenerService.resolveTarget(
            devices = listOf(desktop, laptop),
            hasToken = { true },
            savedTargetUrl = laptop.url,
            allowFallback = true,
        )
        assertEquals(laptop, resolved)
    }

    @Test
    fun `resolveTarget returns null instead of jumping when chosen PC was removed`() {
        val resolved = RingListenerService.resolveTarget(
            devices = listOf(desktop),
            hasToken = { true },
            savedTargetUrl = laptop.url,
            allowFallback = true,
        )
        assertNull(resolved)
    }

    @Test
    fun `resolveTarget falls back to first PC with token only on initial migration`() {
        val migrated = RingListenerService.resolveTarget(
            devices = listOf(desktop, laptop),
            hasToken = { it == laptop.url },
            savedTargetUrl = null,
            allowFallback = true,
        )
        assertEquals(laptop, migrated)

        val explicitNone = RingListenerService.resolveTarget(
            devices = listOf(desktop, laptop),
            hasToken = { true },
            savedTargetUrl = null,
            allowFallback = false,
        )
        assertNull(explicitNone)
    }

    @Test
    fun `notificationSubtitle reflects connection state and active features`() {
        assertEquals(
            "Zwischenablage · Benachrichtigungen · Klingeln & Akku",
            RingListenerService.notificationSubtitle(ConnectionState.CONNECTED, forwardsNotifications = true, syncsClipboard = true),
        )
        assertEquals(
            "Klingeln & Akku",
            RingListenerService.notificationSubtitle(ConnectionState.CONNECTED, forwardsNotifications = false, syncsClipboard = false),
        )
        assertEquals(
            "Wartet auf Verbindung",
            RingListenerService.notificationSubtitle(ConnectionState.CONNECTING, forwardsNotifications = true, syncsClipboard = true),
        )
        assertEquals(
            "Gerät unter „Steuern“ einmal öffnen",
            RingListenerService.notificationSubtitle(ConnectionState.AUTH_REQUIRED, forwardsNotifications = true, syncsClipboard = true),
        )
        assertEquals(
            "Tippen, um einen PC auszuwählen",
            RingListenerService.notificationSubtitle(ConnectionState.NO_DEVICE, forwardsNotifications = false, syncsClipboard = false),
        )
    }
}
