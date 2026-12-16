package com.yfremote.android.remote

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class WidgetStateStoreTest {

    @Test
    fun serializeAndParseStateRoundTrip() {
        val original = WidgetStateStore.DeviceState(
            status = WidgetStateStore.ConnectionStatus.CONNECTED,
            updatedAtMs = 1_700_000_000_000L,
            media = WidgetStateStore.MediaSnapshot(
                title = "Bohemian Rhapsody",
                artist = "Queen",
                playing = true,
                volume = 72,
                muted = false,
                updatedAtMs = 1_700_000_000_100L,
            ),
            stats = WidgetStateStore.StatsSnapshot(
                cpuLoad = 42,
                cpuTemp = 58,
                gpuLoad = 15,
                gpuTemp = 47,
                memUsedMb = 12_800,
                memTotalMb = 32_768,
                updatedAtMs = 1_700_000_000_200L,
            ),
        )

        val parsed = WidgetStateStore.parseState(WidgetStateStore.serializeState(original))
        assertEquals(original, parsed)
    }

    @Test
    fun parseStateReturnsDefaultOnInvalidJson() {
        val parsed = WidgetStateStore.parseState("{not-valid")
        assertEquals(WidgetStateStore.ConnectionStatus.UNKNOWN, parsed.status)
        assertNull(parsed.media)
        assertNull(parsed.stats)
    }

    @Test
    fun parseMediaAndStatsMessagesHandleNullFields() {
        val media = WidgetStateStore.parseMediaMessage(
            JSONObject("""{"type":"media","title":"Track","artist":null,"playing":true,"volume":65,"muted":false}"""),
            nowMs = 100L,
        )
        assertEquals("Track", media.title)
        assertNull(media.artist)
        assertEquals(65, media.volume)

        val stats = WidgetStateStore.parseStatsMessage(
            JSONObject("""{"type":"systemStats","cpuLoad":33,"cpuTemperature":null,"gpuLoad":12,"gpuTemperature":51,"memoryUsedMb":8192,"memoryTotalMb":16384}"""),
            nowMs = 200L,
        )
        assertEquals(33, stats.cpuLoad)
        assertNull(stats.cpuTemp)
        assertEquals(12, stats.gpuLoad)
        assertEquals(51, stats.gpuTemp)
        assertEquals(8192L, stats.memUsedMb)
        assertEquals(16384L, stats.memTotalMb)
    }

    @Test
    fun formatHelpersProduceGermanStrings() {
        assertEquals("42 % · 58 °C", WidgetStateStore.formatMetric(42, 58))
        assertEquals("42 %", WidgetStateStore.formatMetric(42, null))
        assertEquals("58 °C", WidgetStateStore.formatMetric(null, 58))
        assertEquals("–", WidgetStateStore.formatMetric(null, null))

        assertEquals("8,0 / 16 GB", WidgetStateStore.formatMemory(8192, 16384))
        assertEquals(50, WidgetStateStore.memoryPercent(8192, 16384))
        assertEquals("–", WidgetStateStore.formatMemory(0, 0))

        val media = WidgetStateStore.MediaSnapshot("Song", "Artist", true, 55, false, 0L)
        assertEquals("Artist – Song", WidgetStateStore.formatTrack(media))
        assertEquals("55 %", WidgetStateStore.formatVolume(media, "Stumm"))
        assertEquals("Stumm", WidgetStateStore.formatVolume(media.copy(muted = true), "Stumm"))
    }

    @Test
    fun statusFromResultMapsClientResults() {
        assertEquals(WidgetStateStore.ConnectionStatus.CONNECTED, WidgetStateStore.statusFromResult(RemoteClient.Result.Ok))
        assertEquals(WidgetStateStore.ConnectionStatus.DISCONNECTED, WidgetStateStore.statusFromResult(RemoteClient.Result.Unreachable))
        assertEquals(WidgetStateStore.ConnectionStatus.AUTH_REQUIRED, WidgetStateStore.statusFromResult(RemoteClient.Result.NotPaired))
        assertEquals(WidgetStateStore.ConnectionStatus.CONNECTED, WidgetStateStore.statusFromResult(RemoteClient.Result.MediaOnly))
    }
}
