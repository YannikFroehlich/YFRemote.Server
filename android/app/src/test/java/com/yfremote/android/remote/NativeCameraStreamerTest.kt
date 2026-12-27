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
            cameraUrl("https://10.0.0.2:5443/x?y=1", CameraSettings(height = 1080, fps = 60)).toString(),
        )
        assertNull(cameraUrl("ftp://10.0.0.2", CameraSettings()))
    }

    @Test
    fun settings_fallBackToDefaults() {
        assertEquals(CameraSettings(), CameraSettings.parse("kaputt"))
        assertEquals(CameraSettings(whiteBalance = ""), CameraSettings.parse("{\"height\":4320,\"fps\":0}"))
        assertEquals(
            CameraSettings("2", 1080, 60, 95, 0.5f, true, -1.5f, "cloudy", true, true),
            CameraSettings.parse(
                "{\"lens\":\"2\",\"height\":1080,\"fps\":60,\"quality\":100,\"zoom\":0.5,\"torch\":true," +
                    "\"exposure\":-1.5,\"whiteBalance\":\"cloudy\",\"locked\":true,\"mirror\":true}",
            ),
        )
    }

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
