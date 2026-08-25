package com.boray.lanscreen

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ConnectionSettingsTest {
    @Test
    fun `connection input requires private IPv4 port and six digit code`() {
        assertTrue(ConnectionSettings.validate("192.168.43.20", "51900", "123456").isValid)
        assertTrue(ConnectionSettings.validate("10.0.0.8", "1", "000000").isValid)
        assertFalse(ConnectionSettings.validate("example.com", "51900", "123456").isValid)
        assertFalse(ConnectionSettings.validate("8.8.8.8", "51900", "123456").isValid)
        assertFalse(ConnectionSettings.validate("192.168.43.20", "0", "123456").isValid)
        assertFalse(ConnectionSettings.validate("192.168.43.20", "51900", "12345").isValid)
    }
}
