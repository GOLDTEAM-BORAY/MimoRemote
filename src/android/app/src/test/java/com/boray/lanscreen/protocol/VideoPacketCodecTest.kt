package com.boray.lanscreen.protocol

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class VideoPacketCodecTest {
    @Test
    fun `decode reads network byte order shared vector`() {
        val packet = VideoPacketCodec.decode(sharedPacketVector())

        assertEquals(1920, packet.width)
        assertEquals(1080, packet.height)
        assertEquals(123456L, packet.presentationTimeUs)
        assertTrue(packet.isKeyFrame)
        assertTrue(packet.containsCodecConfig)
        assertArrayEquals(byteArrayOf(0, 0, 0, 1, 0x67), packet.payload)
    }

    @Test
    fun `decode rejects payload length mismatch`() {
        val truncated = sharedPacketVector().copyOf(28)

        assertThrows(IllegalArgumentException::class.java) { VideoPacketCodec.decode(truncated) }
    }

    @Test
    fun `decode rejects zero video dimensions`() {
        val invalid = sharedPacketVector().also {
            it[8] = 0
            it[9] = 0
        }

        assertThrows(IllegalArgumentException::class.java) { VideoPacketCodec.decode(invalid) }
    }

    private fun sharedPacketVector(): ByteArray = byteArrayOf(
        0x4C, 0x53, 0x43, 0x31,
        0x01, 0x03,
        0x00, 0x18,
        0x07, 0x80.toByte(),
        0x04, 0x38,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0xE2.toByte(), 0x40,
        0x00, 0x00, 0x00, 0x05,
        0x00, 0x00, 0x00, 0x01, 0x67,
    )
}
