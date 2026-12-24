package com.yfremote.android.remote

import java.nio.ByteBuffer
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class NativeCameraStreamerTest {
    @Test
    fun wsUrl_followsTheOrigin() {
        val url = buildCameraWsUrl("https://10.0.0.2:5443", "a_b-c")!!
        assertEquals("https://10.0.0.2:5443/camera/ws", url.newBuilder().query(null).build().toString())
        assertEquals("a_b-c", url.queryParameter("token"))
        assertNull(buildCameraWsUrl("http://10.0.0.2:5050", "t@evil.example"))
        assertNull(buildCameraWsUrl("http://10.0.0.2:5050", ""))
    }

    @Test
    fun size_prefers720p() {
        assertEquals(1280 to 720, chooseCameraSize(listOf(4000 to 3000, 1920 to 1080, 1280 to 960, 1280 to 720, 640 to 480)))
        assertEquals(1920 to 1080, chooseCameraSize(listOf(4000 to 3000, 1920 to 1080)))
        assertNull(chooseCameraSize(emptyList()))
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
