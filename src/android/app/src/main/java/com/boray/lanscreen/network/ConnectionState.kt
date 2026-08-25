package com.boray.lanscreen.network

sealed interface ConnectionState {
    data class ConnectionScreen(val message: String) : ConnectionState
    data object Connecting : ConnectionState
    data object Playing : ConnectionState
}

class ConnectionStateMachine {
    var current: ConnectionState = ConnectionState.ConnectionScreen("")
        private set

    fun connect() {
        current = ConnectionState.Connecting
    }

    fun connected() {
        current = ConnectionState.Playing
    }

    fun authenticationFailed() {
        current = ConnectionState.ConnectionScreen("配对码错误")
    }

    fun disconnect(message: String) {
        current = ConnectionState.ConnectionScreen(message)
    }
}
