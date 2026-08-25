package com.boray.lanscreen.player

import com.boray.lanscreen.protocol.VideoPacket
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class AccessUnitQueueTest {
    @Test
    fun `queue drops backlog through the newest keyframe`() {
        val queue = AccessUnitQueue(maxDurationUs = 2_000_000)
        queue.offer(packet(pts = 0, key = true))
        queue.offer(packet(pts = 1_000_000, key = false))
        queue.offer(packet(pts = 2_500_000, key = true))
        queue.offer(packet(pts = 2_600_000, key = false))

        assertEquals(2_500_000, queue.poll()!!.presentationTimeUs)
        assertEquals(2_600_000, queue.poll()!!.presentationTimeUs)
        assertNull(queue.poll())
    }

    @Test
    fun `queue clears unsafe backlog when there is no newer keyframe`() {
        val queue = AccessUnitQueue(maxDurationUs = 2_000_000)
        queue.offer(packet(pts = 0, key = true))
        queue.offer(packet(pts = 2_500_000, key = false))

        assertNull(queue.poll())

        queue.offer(packet(pts = 2_600_000, key = false))
        queue.offer(packet(pts = 3_000_000, key = true))

        assertEquals(3_000_000, queue.poll()!!.presentationTimeUs)
        assertNull(queue.poll())
    }

    private fun packet(pts: Long, key: Boolean) = VideoPacket(
        width = 1920,
        height = 1080,
        presentationTimeUs = pts,
        isKeyFrame = key,
        containsCodecConfig = key,
        payload = byteArrayOf(0, 0, 0, 1),
    )
}
