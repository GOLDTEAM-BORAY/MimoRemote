package com.boray.lanscreen.player

import com.boray.lanscreen.protocol.VideoPacket
import java.util.ArrayDeque

class AccessUnitQueue(private val maxDurationUs: Long) {
    private val packets = ArrayDeque<VideoPacket>()
    private var waitingForKeyFrame = true

    @Synchronized
    fun offer(packet: VideoPacket) {
        if (waitingForKeyFrame) {
            if (!packet.isKeyFrame) return
            waitingForKeyFrame = false
        }
        packets.addLast(packet)
        trimBacklog()
        (this as java.lang.Object).notifyAll()
    }

    @Synchronized
    fun poll(): VideoPacket? = if (packets.isEmpty()) null else packets.removeFirst()

    @Synchronized
    fun take(timeoutMs: Long): VideoPacket? {
        if (packets.isEmpty()) {
            (this as java.lang.Object).wait(timeoutMs)
        }
        return poll()
    }

    @Synchronized
    fun clear() {
        packets.clear()
        waitingForKeyFrame = true
        (this as java.lang.Object).notifyAll()
    }

    private fun trimBacklog() {
        if (packets.size < 2) return
        val oldest = packets.first().presentationTimeUs
        val newest = packets.last().presentationTimeUs
        if (newest - oldest <= maxDurationUs) return

        var newestKeyFrameIndex = -1
        packets.forEachIndexed { index, packet ->
            if (packet.isKeyFrame) newestKeyFrameIndex = index
        }

        if (newestKeyFrameIndex <= 0) {
            packets.clear()
            waitingForKeyFrame = true
            return
        }

        repeat(newestKeyFrameIndex) { packets.removeFirst() }
    }
}
