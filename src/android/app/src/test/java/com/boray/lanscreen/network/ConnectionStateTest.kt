package com.boray.lanscreen.network

import org.junit.Assert.assertEquals
import org.junit.Test

class ConnectionStateTest {
    @Test
    fun `authentication failure returns to connection screen with message`() {
        val state = ConnectionStateMachine()

        state.connect()
        state.authenticationFailed()

        assertEquals(ConnectionState.ConnectionScreen("配对码错误"), state.current)
    }

    @Test
    fun `disconnect returns from player to connection screen`() {
        val state = ConnectionStateMachine()

        state.connect()
        state.connected()
        state.disconnect("连接已断开")

        assertEquals(ConnectionState.ConnectionScreen("连接已断开"), state.current)
    }
}
