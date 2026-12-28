package com.yfremote.android.remote

import java.nio.ByteBuffer
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class NativeCameraStreamerTest {
    @Test
    fun url_keepsOnlyTheOrigin() {
        assertEquals(
            "https://10.0.0.2:5443/camera/ws?height=1080&fps=60",
            cameraUrl("https://10.0.0.2:5443/x?y=1", 1080, 60, null).toString(),
        )
        assertEquals(
            "http://localhost:5050/camera/ws?height=4320&fps=24&codec=hevc",
            cameraUrl("http://localhost:5050", 4320, 24, "hevc").toString(),
        )
        assertNull(cameraUrl("ftp://10.0.0.2", 720, 30, null))
    }

    @Test
    fun settings_fallBackToDefaults() {
        assertEquals(CameraSettings(), CameraSettings.parse("kaputt"))
        assertEquals(CameraSettings(whiteBalance = ""), CameraSettings.parse("{\"height\":4000,\"fps\":0,\"focus\":\"x\"}"))
        assertEquals(
            CameraSettings(
                "2", 4320, 60, 95, 0.5f, true, -1.5f, "cloudy", true, true, 100, -20, 5, 40, true, "50", listOf("h264"),
            ),
            CameraSettings.parse(
                "{\"lens\":\"2\",\"height\":4320,\"fps\":60,\"quality\":100,\"zoom\":0.5,\"torch\":true," +
                    "\"exposure\":-1.5,\"whiteBalance\":\"cloudy\",\"locked\":true,\"mirror\":true," +
                    "\"brightness\":400,\"contrast\":-20,\"saturation\":5,\"focus\":40,\"stabilize\":true," +
                    "\"antiFlicker\":\"50\",\"codecs\":[\"h264\"]}",
            ),
        )
    }

    @Test
    fun header_carriesPoseAndSliders() {
        assertArrayEquals(byteArrayOf(3), pictureHeader(3, CameraSettings(), keyFrame = false))
        assertArrayEquals(byteArrayOf(21), pictureHeader(1, CameraSettings(mirror = true), keyFrame = true))
        assertArrayEquals(
            byteArrayOf(8, 100, -50, 0),
            pictureHeader(0, CameraSettings(brightness = 100, contrast = -50), keyFrame = false),
        )
    }

    @Test
    fun codec_isHevcOnlyWhereH264Ends() {
        val everything = { _: String, _: Int, _: Int -> true }
        assertEquals("h264", chooseCodec(1920 to 1080, listOf("hevc", "h264"), everything))
        assertEquals("h264", chooseCodec(3840 to 2160, listOf("h264", "hevc"), everything))
        assertEquals("hevc", chooseCodec(7680 to 4320, listOf("h264", "hevc"), everything))
        // Ohne die HEVC-Erweiterung am PC ist bei 4K Schluss.
        assertNull(chooseCodec(7680 to 4320, listOf("h264"), everything))
        assertNull(chooseCodec(1920 to 1080, emptyList(), everything))
        assertEquals("hevc", chooseCodec(1920 to 1080, listOf("h264", "hevc")) { codec, _, _ -> codec == "hevc" })
    }

    @Test
    fun bitrate_growsSlowerThanThePicture() {
        assertEquals(16_000_000, videoBitrate("h264", 1920, 1080, 30, 80))
        assertEquals(24_251_465, videoBitrate("h264", 1920, 1080, 60, 80), 1000)
        assertEquals(45_254_833, videoBitrate("h264", 3840, 2160, 30, 80), 1000)
        assertEquals(100_000_000, videoBitrate("hevc", 7680, 4320, 30, 92))
    }

    @Test
    fun flow_savesBeforeItDrops() {
        val second = 1_000_000_000L
        val flow = CameraFlow(8_000_000)
        assertEquals(CameraFlow.Step.SEND, flow.next(0, false, 10 * second))
        assertEquals(8_000_000, flow.bitrate)
        // 0,2 s Rueckstau: weniger Bitrate, aber hoechstens alle 0,4 s.
        assertEquals(CameraFlow.Step.SEND, flow.next(200_000, false, 11 * second))
        assertEquals(6_000_000, flow.bitrate)
        flow.next(200_000, false, 11 * second + 1)
        assertEquals(6_000_000, flow.bitrate)
        // Kommt das Netz gar nicht nach, faellt alles bis zum naechsten Schluesselbild weg.
        assertEquals(CameraFlow.Step.DROP, flow.next(1_000_000, false, 12 * second))
        assertEquals(3_000_000, flow.bitrate)
        assertEquals(CameraFlow.Step.DROP, flow.next(500_000, true, 13 * second))
        assertEquals(CameraFlow.Step.DROP_AND_REQUEST_KEY, flow.next(0, false, 14 * second))
        assertEquals(CameraFlow.Step.DROP, flow.next(0, false, 14 * second + 1))
        assertEquals(CameraFlow.Step.SEND, flow.next(0, true, 14 * second + 2))
        assertEquals(CameraFlow.Step.SEND, flow.next(0, false, 14 * second + 3))
        // Nach drei ruhigen Sekunden geht es wieder hoch, nie ueber das Ziel.
        for (step in 1..100) flow.next(0, false, (14 + step) * second)
        assertEquals(8_000_000, flow.bitrate)
    }

    private fun assertEquals(expected: Int, actual: Int, tolerance: Int) =
        assertEquals(expected.toDouble(), actual.toDouble(), tolerance.toDouble())

    // Galaxy S: hinten Haupt/Ultraweitwinkel, vorn beschnitten und voll.
    @Test
    fun lens_isNamedByItsAngle() {
        assertEquals(83, viewDegrees(5.4f, 7.68f, 5.76f))
        assertEquals("main", lensKind(84, 84))
        assertEquals("wide", lensKind(120, 84))
        assertEquals("wide", lensKind(80, 68))
        assertEquals("tele", lensKind(35, 84))
        assertEquals("main", lensKind(0, 84))
    }

    @Test
    fun lens_fallsBackWhenItIsGone() {
        val lenses = listOf(
            CameraLens("0", false, 84, "main"),
            CameraLens("1", true, 80, "main"),
            CameraLens("2", false, 120, "wide"),
        )
        assertEquals("2", chooseLens(lenses, "2")?.id)
        assertEquals("1", chooseLens(lenses, LENS_FRONT)?.id)
        assertEquals("0", chooseLens(lenses, LENS_BACK)?.id)
        assertEquals("1", chooseLens(lenses, "9")?.id)
        assertEquals("0", chooseLens(lenses.take(1), LENS_FRONT)?.id)
        assertNull(chooseLens(emptyList(), LENS_FRONT))
    }

    @Test
    fun fps_prefersASteadyRange() {
        val ranges = listOf(15 to 15, 15 to 30, 30 to 30, 60 to 60)
        assertEquals(30 to 30, chooseFpsRange(ranges, 30))
        assertEquals(15 to 15, chooseFpsRange(ranges, 15))
        assertEquals(30 to 30, chooseFpsRange(ranges, 24))
        assertEquals(60 to 60, chooseFpsRange(ranges, 60))
        assertEquals(30 to 30, chooseFpsRange(listOf(30 to 30, 15 to 30), 60))
        assertNull(chooseFpsRange(emptyList(), 30))
    }

    @Test
    fun size_isTheNearestIn16To9() {
        val sizes = listOf(4000 to 3000, 1920 to 1080, 1280 to 960, 1280 to 720, 640 to 480)
        assertEquals(1280 to 720, chooseCameraSize(sizes, 720))
        assertEquals(1920 to 1080, chooseCameraSize(sizes, 1080))
        assertEquals(1280 to 720, chooseCameraSize(sizes, 540))
        assertEquals(1920 to 1080, chooseCameraSize(listOf(4000 to 3000, 1920 to 1080), 720))
        // Eine kleinere Linse: lieber weniger Pixel als schwarze Raender.
        assertEquals(1920 to 1080, chooseCameraSize(listOf(3264 to 2448, 1920 to 1080), 2160))
        assertEquals(1280 to 960, chooseCameraSize(listOf(640 to 480, 1280 to 960), 720))
        assertNull(chooseCameraSize(emptyList(), 720))
    }

    // Uebliche Sensoren: hinten 90, vorn 270 Grad.
    @Test
    fun turns_followSensorAndDevice() {
        assertEquals(1, cameraQuarterTurns(90, 0, front = false))
        assertEquals(3, cameraQuarterTurns(270, 0, front = true))
        assertEquals(0, cameraQuarterTurns(90, 270, front = false))
        assertEquals(0, cameraQuarterTurns(270, 270, front = true))
        assertEquals(2, cameraQuarterTurns(90, 90, front = false))
    }

    // Halbplanar mit Polsterung am Zeilenende, wie es die meisten Handys liefern.
    @Test
    fun yuv_isPackedWithoutStrides() {
        val y = Yuv420Plane(ByteBuffer.wrap(byteArrayOf(1, 2, 3, 4, 0, 5, 6, 7, 8)), 5, 1)
        val u = Yuv420Plane(ByteBuffer.wrap(byteArrayOf(10, 20, 11)), 4, 2)
        val v = Yuv420Plane(ByteBuffer.wrap(byteArrayOf(20, 11, 21)), 4, 2)
        assertArrayEquals(
            byteArrayOf(1, 2, 3, 4, 5, 6, 7, 8, 20, 10, 21, 11),
            yuvToNv21(4, 2, listOf(y, u, v)),
        )
    }
}
