package com.boray.lanscreen.protocol

data class VideoPacket(
    val width: Int,
    val height: Int,
    val presentationTimeUs: Long,
    val isKeyFrame: Boolean,
    val containsCodecConfig: Boolean,
    val payload: ByteArray,
)
