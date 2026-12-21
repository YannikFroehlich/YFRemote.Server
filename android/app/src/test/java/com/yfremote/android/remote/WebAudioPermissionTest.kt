package com.yfremote.android.remote

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class WebAudioPermissionTest {

    @Test
    fun `allows audio capture for the exact paired HTTPS origin`() {
        assertTrue(
            shouldGrantWebAudioPermission(
                requestOrigin = "https://192.168.178.50:5443/",
                allowedOrigin = "https://192.168.178.50:5443",
                resources = arrayOf(WEB_AUDIO_RESOURCE),
            ),
        )
    }

    @Test
    fun `allows audio capture over the USB loopback bridge`() {
        assertTrue(
            shouldGrantWebAudioPermission(
                requestOrigin = "http://127.0.0.1:15050",
                allowedOrigin = "http://127.0.0.1:15050",
                resources = arrayOf(WEB_AUDIO_RESOURCE),
            ),
        )
    }

    @Test
    fun `denies audio capture for any other host or port`() {
        assertFalse(
            shouldGrantWebAudioPermission(
                requestOrigin = "https://192.168.178.99:5443/",
                allowedOrigin = "https://192.168.178.50:5443",
                resources = arrayOf(WEB_AUDIO_RESOURCE),
            ),
        )
        assertFalse(
            shouldGrantWebAudioPermission(
                requestOrigin = "http://192.168.178.50:5050/",
                allowedOrigin = "https://192.168.178.50:5443",
                resources = arrayOf(WEB_AUDIO_RESOURCE),
            ),
        )
    }

    @Test
    fun `denies requests without audio capture or with missing values`() {
        assertFalse(
            shouldGrantWebAudioPermission(
                requestOrigin = "https://192.168.178.50:5443/",
                allowedOrigin = "https://192.168.178.50:5443",
                resources = arrayOf("android.webkit.resource.VIDEO_CAPTURE"),
            ),
        )
        assertFalse(
            shouldGrantWebAudioPermission(
                requestOrigin = null,
                allowedOrigin = "https://192.168.178.50:5443",
                resources = arrayOf(WEB_AUDIO_RESOURCE),
            ),
        )
        assertFalse(
            shouldGrantWebAudioPermission(
                requestOrigin = "https://192.168.178.50:5443/",
                allowedOrigin = "https://192.168.178.50:5443",
                resources = emptyArray(),
            ),
        )
    }

    @Test
    fun `normalizes scheme case and strips path`() {
        assertEquals("https://192.168.178.50:5443", normalizeOrigin("HTTPS://192.168.178.50:5443/screen"))
        assertNull(normalizeOrigin("not a url"))
    }
}
