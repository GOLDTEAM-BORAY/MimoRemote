package com.boray.lanscreen.player

import android.media.MediaCodec
import android.media.MediaFormat
import android.view.Surface
import com.boray.lanscreen.protocol.VideoPacket
import java.util.concurrent.atomic.AtomicBoolean

class H264Decoder(
    private val onError: (String) -> Unit,
) {
    private val queue = AccessUnitQueue(maxDurationUs = 2_000_000)
    private val running = AtomicBoolean(false)
    private var worker: Thread? = null

    fun start(surface: Surface) {
        stop()
        running.set(true)
        worker = Thread({ decodeLoop(surface) }, "LanScreen-H264Decoder").apply {
            isDaemon = true
            start()
        }
    }

    fun queue(packet: VideoPacket) {
        if (running.get()) queue.offer(packet)
    }

    fun stop() {
        running.set(false)
        queue.clear()
        worker?.interrupt()
        worker?.takeIf { it !== Thread.currentThread() }?.join(1_500)
        worker = null
    }

    private fun decodeLoop(surface: Surface) {
        var codec: MediaCodec? = null
        var width = 0
        var height = 0
        var waitingForSync = true
        try {
            while (running.get()) {
                val packet = try {
                    queue.take(250)
                } catch (_: InterruptedException) {
                    continue
                } ?: continue

                val dimensionsChanged = packet.width != width || packet.height != height
                if (dimensionsChanged) {
                    releaseCodec(codec)
                    codec = null
                    width = packet.width
                    height = packet.height
                    waitingForSync = true
                }

                if (waitingForSync && (!packet.isKeyFrame || !packet.containsCodecConfig)) continue
                if (codec == null) {
                    codec = createCodec(surface, width, height)
                    waitingForSync = false
                }

                queueAccessUnit(codec, packet)
                drainOutput(codec)
            }
        } catch (exception: Exception) {
            if (running.get()) onError("视频解码失败：${exception.message ?: exception.javaClass.simpleName}")
        } finally {
            releaseCodec(codec)
        }
    }

    private fun createCodec(surface: Surface, width: Int, height: Int): MediaCodec {
        require(width > 0 && height > 0) { "无效的视频分辨率" }
        val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, width, height)
        return MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC).apply {
            configure(format, surface, null, 0)
            start()
        }
    }

    private fun queueAccessUnit(codec: MediaCodec, packet: VideoPacket) {
        var offset = 0
        while (offset < packet.payload.size && running.get()) {
            val inputIndex = codec.dequeueInputBuffer(10_000)
            if (inputIndex < 0) {
                drainOutput(codec)
                continue
            }

            val input = codec.getInputBuffer(inputIndex) ?: error("解码器输入缓冲区不可用")
            input.clear()
            val length = minOf(input.remaining(), packet.payload.size - offset)
            require(length > 0) { "解码器输入缓冲区过小" }
            input.put(packet.payload, offset, length)
            offset += length
            val flags = if (offset < packet.payload.size) MediaCodec.BUFFER_FLAG_PARTIAL_FRAME else 0
            codec.queueInputBuffer(inputIndex, 0, length, packet.presentationTimeUs, flags)
        }
    }

    private fun drainOutput(codec: MediaCodec) {
        val info = MediaCodec.BufferInfo()
        while (true) {
            val outputIndex = codec.dequeueOutputBuffer(info, 0)
            when {
                outputIndex >= 0 -> codec.releaseOutputBuffer(outputIndex, true)
                outputIndex == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> Unit
                else -> return
            }
        }
    }

    private fun releaseCodec(codec: MediaCodec?) {
        if (codec == null) return
        runCatching { codec.stop() }
        runCatching { codec.release() }
    }
}
