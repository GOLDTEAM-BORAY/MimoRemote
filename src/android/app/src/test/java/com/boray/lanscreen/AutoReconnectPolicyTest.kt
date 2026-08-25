package com.boray.lanscreen

import com.boray.lanscreen.network.PairingSettings
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class AutoReconnectPolicyTest {
    private val settings = PairingSettings("192.168.43.20", 51900, "123456")

    @Test
    fun unexpectedDisconnectRetriesWithBoundedBackoff() {
        val policy = AutoReconnectPolicy()
        policy.start(settings)
        policy.markConnected()

        assertEquals(1_000L, policy.nextDelayAfterUnexpectedDisconnect())
        assertTrue(policy.isRetrying)
        assertEquals(2_000L, policy.nextDelayAfterFailedAttempt())
        assertEquals(3_000L, policy.nextDelayAfterFailedAttempt())
        assertEquals(4_000L, policy.nextDelayAfterFailedAttempt())
        assertEquals(5_000L, policy.nextDelayAfterFailedAttempt())
        assertEquals(5_000L, policy.nextDelayAfterFailedAttempt())
        assertEquals(settings, policy.settings)
    }

    @Test
    fun manualStopDisablesAllFurtherRetries() {
        val policy = AutoReconnectPolicy()
        policy.start(settings)
        policy.markConnected()
        policy.stop()

        assertFalse(policy.isRetrying)
        assertNull(policy.nextDelayAfterUnexpectedDisconnect())
        assertNull(policy.nextDelayAfterFailedAttempt())
        assertNull(policy.settings)
    }

    @Test
    fun initialConnectionFailureDoesNotRetryUntilAConnectionWasEstablished() {
        val policy = AutoReconnectPolicy()
        policy.start(settings)

        assertNull(policy.nextDelayAfterFailedAttempt())
    }
}
