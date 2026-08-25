package com.boray.lanscreen

import com.boray.lanscreen.network.PairingSettings
import kotlin.math.min

class AutoReconnectPolicy {
    var settings: PairingSettings? = null
        private set

    var isRetrying = false
        private set

    private var enabled = false
    private var hasConnected = false
    private var attempt = 0

    fun start(settings: PairingSettings) {
        this.settings = settings
        enabled = true
        hasConnected = false
        attempt = 0
        isRetrying = false
    }

    fun markConnected() {
        if (!enabled) return
        hasConnected = true
        attempt = 0
        isRetrying = false
    }

    fun nextDelayAfterUnexpectedDisconnect(): Long? = nextDelay()

    fun nextDelayAfterFailedAttempt(): Long? = nextDelay()

    fun stop() {
        enabled = false
        hasConnected = false
        attempt = 0
        settings = null
        isRetrying = false
    }

    private fun nextDelay(): Long? {
        if (!enabled || !hasConnected || settings == null) return null
        isRetrying = true
        attempt++
        return min(attempt, MAX_DELAY_SECONDS) * 1_000L
    }

    private companion object {
        const val MAX_DELAY_SECONDS = 5
    }
}
