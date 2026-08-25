package com.boray.lanscreen.protocol

import java.nio.ByteBuffer
import java.nio.ByteOrder

object VideoPacketCodec {
    private val magic = byteArrayOf(0x4c, 0x53, 0x43, 0x31)
    private const val version = 1
    private const val headerLength = 24
    private const val keyFrameFlag = 0x01
    private const val codecConfigFlag = 0x02

    fun decode(encoded: ByteArray): VideoPacket {
        require(encoded.size >= headerLength) { "视频数据包短于协议头" }
        require(encoded.copyOfRange(0, magic.size).contentEquals(magic)) { "视频数据包标识无效" }

        val buffer = ByteBuffer.wrap(encoded).order(ByteOrder.BIG_ENDIAN)
        buffer.position(4)
        require(buffer.get().toInt() and 0xff == version) { "不支持的视频协议版本" }
        val flags = buffer.get().toInt() and 0xff
        require(buffer.short.toInt() and 0xffff == headerLength) { "视频协议头长度无效" }

        val width = buffer.short.toInt() and 0xffff
        val height = buffer.short.toInt() and 0xffff
        require(width > 0 && height > 0) { "视频分辨率必须大于零" }
        val presentationTimeUs = buffer.long
        val payloadLength = buffer.int.toLong() and 0xffff_ffffL
        require(payloadLength <= Int.MAX_VALUE) { "视频负载过大" }
        require(encoded.size.toLong() == headerLength.toLong() + payloadLength) {
            "视频负载长度与协议头不一致"
        }

        return VideoPacket(
            width = width,
            height = height,
            presentationTimeUs = presentationTimeUs,
            isKeyFrame = flags and keyFrameFlag != 0,
            containsCodecConfig = flags and codecConfigFlag != 0,
            payload = encoded.copyOfRange(headerLength, encoded.size),
        )
    }
}
