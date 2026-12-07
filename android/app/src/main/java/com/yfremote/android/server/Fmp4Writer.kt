package com.yfremote.android.server

import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer

// Kotlin-Portierung von Services/Fmp4Writer.cs: packt H.264 (Annex B, wie MediaCodec es liefert)
// in fragmentiertes MP4 fuer MediaSource im Browser (einmal ftyp+moov, danach je Bild moof+mdat).
class Fmp4Writer(
    private val width: Int,
    private val height: Int,
    private val timescale: Int,
    private val frameDuration: Int,
) {
    private var sps: ByteArray? = null
    private var pps: ByteArray? = null
    private var initWritten = false
    private var sequence: Int = 0
    private var decodeTime: Long = 0L

    // Codec-Angabe fuer MediaSource.addSourceBuffer, sobald das erste SPS gesehen wurde.
    val codec: String?
        get() {
            val s = sps ?: return null
            if (s.size < 4) return null
            return "avc1.%02x%02x%02x".format(s[1].toInt() and 0xFF, s[2].toInt() and 0xFF, s[3].toInt() and 0xFF)
        }

    // Liefert die zu sendenden Bytes; null, solange noch kein Schluesselbild mit SPS/PPS kam
    // oder der Puffer nur Konfiguration (SPS/PPS ohne Bilddaten) enthielt.
    fun writeFrame(annexB: ByteArray): ByteArray? {
        val sample = ByteArrayOutputStream()
        var keyframe = false
        for ((start, length) in splitNalUnits(annexB)) {
            val nalType = annexB[start].toInt() and 0x1F
            when (nalType) {
                7 -> {
                    sps = annexB.copyOfRange(start, start + length)
                    continue
                }
                8 -> {
                    pps = annexB.copyOfRange(start, start + length)
                    continue
                }
                9 -> continue
                5 -> keyframe = true
            }

            u32(sample, length)
            sample.write(annexB, start, length)
        }

        if (sample.size() == 0) return null
        if (!initWritten && (!keyframe || sps == null || pps == null)) return null

        val output = ByteArrayOutputStream()
        if (!initWritten) {
            writeInit(output)
            initWritten = true
        }

        writeFragment(output, sample.toByteArray(), keyframe)
        return output.toByteArray()
    }

    private fun writeInit(output: ByteArrayOutputStream) {
        box(output, "ftyp") { body ->
            body.write("isom".toByteArray(Charsets.US_ASCII))
            u32(body, 0x200)
            body.write("isomiso6avc1mp41".toByteArray(Charsets.US_ASCII))
        }
        box(output, "moov") { moov ->
            fullBox(moov, "mvhd", 0, 0) { body ->
                u32(body, 0)
                u32(body, 0)
                u32(body, timescale)
                u32(body, 0)
                u32(body, 0x00010000)
                u16(body, 0x0100)
                body.write(ByteArray(10))
                matrix(body)
                body.write(ByteArray(24))
                u32(body, TRACK_ID + 1)
            }
            box(moov, "trak") { trak ->
                fullBox(trak, "tkhd", 0, 3) { body ->
                    u32(body, 0)
                    u32(body, 0)
                    u32(body, TRACK_ID)
                    u32(body, 0)
                    u32(body, 0)
                    body.write(ByteArray(8))
                    u16(body, 0)
                    u16(body, 0)
                    u16(body, 0)
                    u16(body, 0)
                    matrix(body)
                    u32(body, width shl 16)
                    u32(body, height shl 16)
                }
                box(trak, "mdia") { mdia ->
                    fullBox(mdia, "mdhd", 0, 0) { body ->
                        u32(body, 0)
                        u32(body, 0)
                        u32(body, timescale)
                        u32(body, 0)
                        u16(body, 0x55C4)
                        u16(body, 0)
                    }
                    fullBox(mdia, "hdlr", 0, 0) { body ->
                        u32(body, 0)
                        body.write("vide".toByteArray(Charsets.US_ASCII))
                        body.write(ByteArray(12))
                        body.write("YFRemote\u0000".toByteArray(Charsets.US_ASCII))
                    }
                    box(mdia, "minf") { minf ->
                        fullBox(minf, "vmhd", 0, 1) { body -> body.write(ByteArray(8)) }
                        box(minf, "dinf") { dinf ->
                            fullBox(dinf, "dref", 0, 0) { body ->
                                u32(body, 1)
                                fullBox(body, "url ", 0, 1) {}
                            }
                        }
                        box(minf, "stbl") { stbl ->
                            fullBox(stbl, "stsd", 0, 0) { body ->
                                u32(body, 1)
                                box(body, "avc1", ::writeAvc1)
                            }
                            fullBox(stbl, "stts", 0, 0) { body -> u32(body, 0) }
                            fullBox(stbl, "stsc", 0, 0) { body -> u32(body, 0) }
                            fullBox(stbl, "stsz", 0, 0) { body ->
                                u32(body, 0)
                                u32(body, 0)
                            }
                            fullBox(stbl, "stco", 0, 0) { body -> u32(body, 0) }
                        }
                    }
                }
            }
            box(moov, "mvex") { mvex ->
                fullBox(mvex, "trex", 0, 0) { body ->
                    u32(body, TRACK_ID)
                    u32(body, 1)
                    u32(body, 0)
                    u32(body, 0)
                    u32(body, 0)
                }
            }
        }
    }

    private fun writeAvc1(body: ByteArrayOutputStream) {
        val spsBytes = sps!!
        val ppsBytes = pps!!
        body.write(ByteArray(6))
        u16(body, 1)
        body.write(ByteArray(16))
        u16(body, width)
        u16(body, height)
        u32(body, 0x00480000)
        u32(body, 0x00480000)
        u32(body, 0)
        u16(body, 1)
        body.write(ByteArray(32))
        u16(body, 0x0018)
        u16(body, 0xFFFF)
        box(body, "avcC") { avcC ->
            avcC.write(1)
            avcC.write(spsBytes[1].toInt() and 0xFF)
            avcC.write(spsBytes[2].toInt() and 0xFF)
            avcC.write(spsBytes[3].toInt() and 0xFF)
            avcC.write(0xFF)
            avcC.write(0xE1)
            u16(avcC, spsBytes.size)
            avcC.write(spsBytes)
            avcC.write(1)
            u16(avcC, ppsBytes.size)
            avcC.write(ppsBytes)
            // High-Profile verlangt Chroma-/Bittiefe-Angaben (4:2:0 mit 8 Bit).
            val profile = spsBytes[1].toInt() and 0xFF
            if (profile == 100 || profile == 110 || profile == 122 || profile == 144) {
                avcC.write(byteArrayOf(0xFD.toByte(), 0xF8.toByte(), 0xF8.toByte(), 0x00))
            }
        }
    }

    private fun writeFragment(output: ByteArrayOutputStream, sample: ByteArray, keyframe: Boolean) {
        val moofStream = ByteArrayOutputStream()
        box(moofStream, "moof") { moof ->
            fullBox(moof, "mfhd", 0, 0) { body -> u32(body, ++sequence) }
            box(moof, "traf") { traf ->
                // default-base-is-moof: data_offset zaehlt ab dem Anfang dieses moof.
                fullBox(traf, "tfhd", 0, 0x020000) { body -> u32(body, TRACK_ID) }
                fullBox(traf, "tfdt", 1, 0) { body -> u64(body, decodeTime) }
                fullBox(traf, "trun", 0, 0x000701) { body ->
                    u32(body, 1)
                    u32(body, 0) // Platzhalter fuer data_offset
                    u32(body, frameDuration)
                    u32(body, sample.size)
                    u32(body, if (keyframe) 0x02000000 else 0x01010000)
                }
            }
        }

        val moofBytes = moofStream.toByteArray()
        patchDataOffset(moofBytes, moofBytes.size + 8)
        output.write(moofBytes)
        box(output, "mdat") { body -> body.write(sample) }
        decodeTime += frameDuration.toLong()
    }

    companion object {
        private const val TRACK_ID = 1
        private val TRUN_TAG = "trun".toByteArray(Charsets.US_ASCII)

        private fun patchDataOffset(moof: ByteArray, dataOffset: Int) {
            val trun = indexOfBytes(moof, TRUN_TAG)
            if (trun < 0 || trun + 16 > moof.size) return
            ByteBuffer.wrap(moof, trun + 12, 4).putInt(dataOffset)
        }

        private fun indexOfBytes(haystack: ByteArray, needle: ByteArray): Int {
            outer@ for (i in 0..haystack.size - needle.size) {
                for (j in needle.indices) {
                    if (haystack[i + j] != needle[j]) continue@outer
                }
                return i
            }
            return -1
        }

        internal fun splitNalUnits(data: ByteArray): List<Pair<Int, Int>> {
            val units = mutableListOf<Pair<Int, Int>>()
            var start = -1
            var index = 0
            while (index + 2 < data.size) {
                if (data[index].toInt() == 0 && data[index + 1].toInt() == 0 && data[index + 2].toInt() == 1) {
                    if (start >= 0) {
                        val length = trimTrailingZeros(data, start, index)
                        if (length > 0) units.add(start to length)
                    }
                    start = index + 3
                    index += 3
                    continue
                }
                index++
            }
            if (start >= 0 && start < data.size) {
                val length = data.size - start
                if (length > 0) units.add(start to length)
            }
            return units
        }

        private fun trimTrailingZeros(data: ByteArray, start: Int, end: Int): Int {
            var e = end
            while (e > start && data[e - 1].toInt() == 0) e--
            return e - start
        }

        private fun box(output: ByteArrayOutputStream, type: String, writeBody: (ByteArrayOutputStream) -> Unit) {
            val body = ByteArrayOutputStream()
            writeBody(body)
            val bytes = body.toByteArray()
            u32(output, bytes.size + 8)
            output.write(type.toByteArray(Charsets.US_ASCII))
            output.write(bytes)
        }

        private fun fullBox(
            output: ByteArrayOutputStream,
            type: String,
            version: Int,
            flags: Int,
            writeBody: (ByteArrayOutputStream) -> Unit,
        ) = box(output, type) { body ->
            u32(body, (version shl 24) or (flags and 0x00FFFFFF))
            writeBody(body)
        }

        private fun matrix(body: ByteArrayOutputStream) {
            val values = intArrayOf(0x00010000, 0, 0, 0, 0x00010000, 0, 0, 0, 0x40000000)
            for (value in values) u32(body, value)
        }

        private fun u16(output: ByteArrayOutputStream, value: Int) {
            output.write((value ushr 8) and 0xFF)
            output.write(value and 0xFF)
        }

        private fun u32(output: ByteArrayOutputStream, value: Int) {
            output.write((value ushr 24) and 0xFF)
            output.write((value ushr 16) and 0xFF)
            output.write((value ushr 8) and 0xFF)
            output.write(value and 0xFF)
        }

        private fun u64(output: ByteArrayOutputStream, value: Long) {
            u32(output, (value ushr 32).toInt())
            u32(output, value.toInt())
        }
    }
}
