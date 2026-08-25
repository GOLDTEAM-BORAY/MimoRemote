package com.boray.lanscreen.network

import com.boray.lanscreen.protocol.VideoPacket
import com.boray.lanscreen.protocol.VideoPacketCodec
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import org.json.JSONObject

data class StreamMetadata(val width: Int, val height: Int)

interface ScreenStreamListener {
    fun onConnected(metadata: StreamMetadata)
    fun onPacket(packet: VideoPacket)
    fun onDisconnected(message: String)
}

class ScreenWebSocket(private val client: OkHttpClient = OkHttpClient()) {
    @Volatile private var socket: WebSocket? = null
    @Volatile private var generation = 0

    fun connect(host: String, port: Int, token: String, listener: ScreenStreamListener) {
        disconnect()
        val connectionGeneration = generation
        val request = Request.Builder()
            .url("ws://$host:$port/stream")
            .header("Authorization", "Bearer $token")
            .build()
        socket = client.newWebSocket(request, object : WebSocketListener() {
            override fun onMessage(webSocket: WebSocket, text: String) {
                if (connectionGeneration != generation) return
                val message = runCatching { JSONObject(text) }.getOrNull() ?: return
                when (message.optString("type")) {
                    "ping" -> webSocket.send(JSONObject().put("type", "pong").toString())
                    "metadata" -> listener.onConnected(
                        StreamMetadata(message.optInt("width"), message.optInt("height")),
                    )
                }
            }

            override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                if (connectionGeneration != generation) return
                runCatching { VideoPacketCodec.decode(bytes.toByteArray()) }
                    .onSuccess(listener::onPacket)
                    .onFailure {
                        webSocket.close(1002, "invalid video packet")
                        listener.onDisconnected("收到无效的视频数据")
                    }
            }

            override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                webSocket.close(code, reason)
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                if (connectionGeneration == generation) listener.onDisconnected("投屏连接已断开")
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                if (connectionGeneration != generation) return
                val message = when (response?.code) {
                    401 -> "会话已失效，请重新输入配对码"
                    409 -> "已有其他手机正在观看"
                    else -> "无法建立视频连接"
                }
                listener.onDisconnected(message)
            }
        })
    }

    fun disconnect() {
        generation++
        socket?.close(1000, "user disconnected")
        socket = null
    }
}
