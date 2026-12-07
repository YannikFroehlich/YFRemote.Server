package com.yfremote.android.server

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.ByteBuffer

class Fmp4WriterTest {

    // Beispiel-SPS (Baseline-Profil 0x42, 0x00, Level 0x1F) + PPS + IDR + P-Frame.
    private val sps = byteArrayOf(0x00, 0x00, 0x00, 0x01, 0x67, 0x42, 0x00, 0x1F, 0xAA.toByte())
    private val pps = byteArrayOf(0x00, 0x00, 0x00, 0x01, 0x68, 0xCE.toByte(), 0x3C, 0x80.toByte())
    private val idr = byteArrayOf(0x00, 0x00, 0x00, 0x01, 0x65, 0x88.toByte(), 0x84.toByte(), 0x21)
    private val pFrame = byteArrayOf(0x00, 0x00, 0x00, 0x01, 0x41, 0x9A.toByte(), 0x22, 0x11)

    @Test
    fun `wartet auf Konfigurations-Puffer und liefert Init plus Fragment beim ersten Schluesselbild`() {
        val writer = Fmp4Writer(width = 1280, height = 720, timescale = 90_000, frameDuration = 3000)

        // P-Frame vor SPS/PPS wird verworfen.
        assertNull(writer.writeFrame(pFrame))
        assertNull(writer.codec)

        // Separater MediaCodec-Config-Puffer (nur SPS + PPS) merkt sich den Codec, liefert aber kein Fragment.
        assertNull(writer.writeFrame(sps + pps))
        assertEquals("avc1.42001f", writer.codec)

        // Erstes Schluesselbild liefert ftyp + moov + moof + mdat.
        val first = writer.writeFrame(idr)
        assertNotNull(first)
        val ascii = String(first!!, Charsets.ISO_8859_1)
        assertTrue(ascii.contains("ftyp"))
        assertTrue(ascii.contains("moov"))
        assertTrue(ascii.contains("avcC"))
        assertTrue(ascii.contains("moof"))
        assertTrue(ascii.contains("mdat"))

        // Nachfolgendes P-Frame liefert nur noch moof + mdat ohne erneutes ftyp/moov.
        val second = writer.writeFrame(pFrame)
        assertNotNull(second)
        val secondAscii = String(second!!, Charsets.ISO_8859_1)
        assertTrue(!secondAscii.contains("ftyp"))
        assertTrue(secondAscii.contains("moof"))
        assertTrue(secondAscii.contains("mdat"))

        // data_offset im trun zeigt genau auf den Beginn der mdat-Nutzdaten (moofSize + 8).
        val moofSize = ByteBuffer.wrap(second, 0, 4).int
        val trunIndex = secondAscii.indexOf("trun")
        assertTrue(trunIndex > 0)
        val dataOffset = ByteBuffer.wrap(second, trunIndex + 12, 4).int
        assertEquals(moofSize + 8, dataOffset)
    }

    @Test
    fun `skaliert und richtet Zielgroessen fuer JPEG und H264 sauber aus`() {
        assertEquals(1280 to 800, computeScaledDimensions(2560, 1600, maxWidth = 1280, align = 16))
        assertEquals(1280 to 576, computeScaledDimensions(2400, 1080, maxWidth = 1280, align = 16))
        assertEquals(720 to 1280, computeScaledDimensions(720, 1280, maxWidth = 1280, align = 16))
        assertEquals(1080 to 2400, computeScaledDimensions(1080, 2400, maxWidth = 1280, align = 2))
    }
}
