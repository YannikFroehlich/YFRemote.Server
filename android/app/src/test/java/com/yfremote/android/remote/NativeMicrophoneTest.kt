package com.yfremote.android.remote

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class NativeMicrophoneTest {

    @Test
    fun `builds microphone websocket URL for HTTPS and HTTP origins`() {
        assertEquals(
            "wss://192.168.178.50:5443/microphone/ws?token=abc%2B123&sampleRate=48000&channels=1",
            buildMicrophoneWsUrl("https://192.168.178.50:5443", "abc+123", 48000, 1),
        )
        assertEquals(
            "ws://127.0.0.1:15050/microphone/ws?token=tok&sampleRate=44100&channels=1",
            buildMicrophoneWsUrl("http://127.0.0.1:15050/screen", "tok", 44100, 1),
        )
    }

    @Test
    fun `rejects invalid origins or blank tokens for microphone websocket URL`() {
        assertNull(buildMicrophoneWsUrl("not-a-url", "tok", 48000))
        assertNull(buildMicrophoneWsUrl("ftp://192.168.178.50:21", "tok", 48000))
        assertNull(buildMicrophoneWsUrl("https://192.168.178.50:5443", "   ", 48000))
    }

    @Test
    fun `encodes signed 16-bit PCM samples as little-endian bytes`() {
        val bytes = pcm16ToLittleEndianBytes(shortArrayOf(0, 1, -1, 32767, -32768))
        assertArrayEquals(
            byteArrayOf(
                0x00, 0x00,
                0x01, 0x00,
                0xFF.toByte(), 0xFF.toByte(),
                0xFF.toByte(), 0x7F,
                0x00, 0x80.toByte(),
            ),
            bytes,
        )
    }

    @Test
    fun `computes bounded RMS audio level from PCM16 samples`() {
        assertEquals(0.0, computePcm16AudioLevel(shortArrayOf(0, 0, 0, 0)), 0.0001)
        assertEquals(0.5, computePcm16AudioLevel(shortArrayOf(4096, -4096, 4096, -4096)), 0.001)
        assertEquals(1.0, computePcm16AudioLevel(shortArrayOf(32767, -32768)), 0.0001)
    }

    @Test
    fun `orders candidate sample rates with requested first and deduplicates`() {
        assertEquals(listOf(48000, 44100, 16000), microphoneCandidateRates(48000))
        assertEquals(listOf(32000, 48000, 44100, 16000), microphoneCandidateRates(32000))
    }

    @Test
    fun `maps websocket handshake HTTP failures to client error codes`() {
        assertEquals("ws-failed", mapMicrophoneWsFailureCode(null))
        assertEquals("mic-busy", mapMicrophoneWsFailureCode(503))
        assertEquals("ws-401", mapMicrophoneWsFailureCode(401))
        assertEquals("ws-403", mapMicrophoneWsFailureCode(403))
    }
}
