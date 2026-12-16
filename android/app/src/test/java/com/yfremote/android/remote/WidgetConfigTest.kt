package com.yfremote.android.remote

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class WidgetConfigTest {

    private val pc1 = RemoteDevice("http://192.168.0.10:5050", "Desktop")
    private val pc2 = RemoteDevice("http://192.168.0.20:5050", "Laptop")

    @Test
    fun resolveDevicePrefersExplicitlyConfiguredDevice() {
        val resolved = WidgetConfig.resolveDevice(listOf(pc1, pc2), configuredUrl = pc2.url, lastUrl = pc1.url)
        assertEquals(pc2, resolved)
    }

    @Test
    fun resolveDeviceReturnsNullWhenConfiguredDeviceWasRemoved() {
        val resolved = WidgetConfig.resolveDevice(listOf(pc1), configuredUrl = pc2.url, lastUrl = pc1.url)
        assertNull(resolved)
    }

    @Test
    fun resolveDeviceFallsBackToLastOpenedThenFirstDevice() {
        assertEquals(pc2, WidgetConfig.resolveDevice(listOf(pc1, pc2), configuredUrl = null, lastUrl = pc2.url))
        assertEquals(pc1, WidgetConfig.resolveDevice(listOf(pc1, pc2), configuredUrl = null, lastUrl = null))
        assertNull(WidgetConfig.resolveDevice(emptyList(), configuredUrl = null, lastUrl = null))
    }

    @Test
    fun parseAndSerializeQuickActionsRoundTripAndDeduplicate() {
        val serialized = WidgetConfig.serializeQuickActions(
            listOf(QuickAction.LOCK, QuickAction.WAKE, QuickAction.LOCK, QuickAction.RESTART),
        )
        assertEquals("lock,wake,restart", serialized)
        assertEquals(listOf(QuickAction.LOCK, QuickAction.WAKE, QuickAction.RESTART), WidgetConfig.parseQuickActions(serialized))
    }

    @Test
    fun parseQuickActionsFallsBackToDefaultOnEmptyOrUnknownInput() {
        assertEquals(QuickAction.DEFAULT, WidgetConfig.parseQuickActions(null))
        assertEquals(QuickAction.DEFAULT, WidgetConfig.parseQuickActions(""))
        assertEquals(QuickAction.DEFAULT, WidgetConfig.parseQuickActions("unknown,invalid"))
    }

    @Test
    fun widgetThemeByIdAndOpacityAlphaClampCleanly() {
        assertEquals(WidgetTheme.SYSTEM, WidgetTheme.byId(null))
        assertEquals(WidgetTheme.SYSTEM, WidgetTheme.byId("unknown"))
        assertEquals(WidgetTheme.DARK, WidgetTheme.byId("dark"))
        assertEquals(WidgetTheme.LIGHT, WidgetTheme.byId("light"))
        assertEquals(WidgetTheme.AMOLED, WidgetTheme.byId("amoled"))

        assertEquals(255, WidgetAppearance(opacityPercent = 100).backgroundAlpha)
        assertEquals(127, WidgetAppearance(opacityPercent = 50).backgroundAlpha)
        assertEquals(76, WidgetAppearance(opacityPercent = 10).backgroundAlpha)
        assertEquals(255, WidgetAppearance(opacityPercent = 150).backgroundAlpha)
    }

    @Test
    fun mediaWidgetKeyActionUsesKeysArray() {
        val action = MediaWidgetService.keyAction("MEDIA_PLAY_PAUSE")
        assertEquals("key", action.getString("type"))
        val keys = action.getJSONArray("keys")
        assertEquals(1, keys.length())
        assertEquals("MEDIA_PLAY_PAUSE", keys.getString(0))
    }
}
