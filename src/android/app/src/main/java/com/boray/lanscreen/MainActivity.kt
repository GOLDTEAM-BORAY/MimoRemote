package com.boray.lanscreen

import android.app.Activity
import android.content.Context
import android.content.res.Configuration
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.SurfaceHolder
import android.view.View
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.widget.Button
import android.widget.EditText
import android.widget.TextView
import com.boray.lanscreen.network.PairResult
import com.boray.lanscreen.network.PairingClient
import com.boray.lanscreen.network.PairingSettings
import com.boray.lanscreen.network.ScreenStreamListener
import com.boray.lanscreen.network.ScreenWebSocket
import com.boray.lanscreen.network.StreamMetadata
import com.boray.lanscreen.player.AspectRatioSurfaceView
import com.boray.lanscreen.player.H264Decoder
import com.boray.lanscreen.protocol.VideoPacket
import okhttp3.Call

class MainActivity : Activity(), SurfaceHolder.Callback {
    private lateinit var connectionView: View
    private lateinit var playerView: View
    private lateinit var controls: View
    private lateinit var hostInput: EditText
    private lateinit var portInput: EditText
    private lateinit var codeInput: EditText
    private lateinit var statusText: TextView
    private lateinit var playerStatus: TextView
    private lateinit var connectButton: Button
    private lateinit var videoSurface: AspectRatioSurfaceView

    private val pairingClient = PairingClient()
    private val screenWebSocket = ScreenWebSocket()
    private val reconnectPolicy = AutoReconnectPolicy()
    private val mainHandler = Handler(Looper.getMainLooper())
    private var pairingCall: Call? = null
    private var reconnectRunnable: Runnable? = null
    @Volatile private var decoder: H264Decoder? = null
    @Volatile private var pendingSyncPacket: VideoPacket? = null
    private var streamMetadata: StreamMetadata? = null
    private var surfaceReady = false
    private var streamActive = false
    private var connectionGeneration = 0

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        bindViews()
        restoreAddress()

        videoSurface.holder.addCallback(this)
        connectButton.setOnClickListener {
            if (reconnectPolicy.isRetrying) {
                disconnectManually("已停止自动重连")
            } else {
                connect()
            }
        }
        findViewById<Button>(R.id.disconnectButton).setOnClickListener {
            disconnectManually("已断开")
        }
        playerView.setOnClickListener {
            controls.visibility = if (controls.visibility == View.VISIBLE) View.GONE else View.VISIBLE
        }
        showConnection("")
    }

    override fun onStop() {
        super.onStop()
        if (!isChangingConfigurations &&
            (streamActive || pairingCall != null || reconnectRunnable != null)
        ) {
            disconnectManually("应用进入后台，投屏已断开")
        }
    }

    override fun onDestroy() {
        reconnectPolicy.stop()
        cancelPendingReconnect()
        connectionGeneration++
        stopTransport()
        super.onDestroy()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        applySystemBars()
    }

    override fun surfaceCreated(holder: SurfaceHolder) {
        surfaceReady = true
        startDecoderIfReady()
    }

    override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) = Unit

    override fun surfaceDestroyed(holder: SurfaceHolder) {
        surfaceReady = false
        decoder?.stop()
        decoder = null
    }

    private fun bindViews() {
        connectionView = findViewById(R.id.connectionView)
        playerView = findViewById(R.id.playerView)
        controls = findViewById(R.id.playerControls)
        hostInput = findViewById(R.id.hostInput)
        portInput = findViewById(R.id.portInput)
        codeInput = findViewById(R.id.codeInput)
        statusText = findViewById(R.id.statusText)
        playerStatus = findViewById(R.id.playerStatus)
        connectButton = findViewById(R.id.connectButton)
        videoSurface = findViewById(R.id.videoSurface)
    }

    private fun restoreAddress() {
        val preferences = getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE)
        hostInput.setText(preferences.getString(KEY_HOST, "") ?: "")
        portInput.setText(getString(R.string.port_value, preferences.getInt(KEY_PORT, DEFAULT_PORT)))
    }

    private fun connect() {
        val host = hostInput.text.toString().trim()
        val portText = portInput.text.toString().trim()
        val code = codeInput.text.toString()
        val validation = ConnectionSettings.validate(host, portText, code)
        if (!validation.isValid) {
            statusText.text = validation.message
            return
        }

        val settings = PairingSettings(host, portText.toInt(), code)
        reconnectPolicy.stop()
        reconnectPolicy.start(settings)
        cancelPendingReconnect()
        connectionGeneration++
        stopTransport()
        beginConnect(settings)
    }

    private fun beginConnect(settings: PairingSettings) {
        val generation = ++connectionGeneration
        if (reconnectPolicy.isRetrying) {
            showReconnectCancelButton()
        } else {
            showNormalConnectButton(enabled = false)
        }
        statusText.text = "正在连接电脑…"
        pairingCall = pairingClient.pair(settings) { result ->
            runOnUiThread {
                if (generation != connectionGeneration) return@runOnUiThread
                pairingCall = null
                when (result) {
                    is PairResult.Failure -> {
                        scheduleReconnect(result.message, reconnectPolicy.nextDelayAfterFailedAttempt())
                    }
                    is PairResult.Success -> {
                        saveAddress(settings)
                        statusText.text = "配对成功，正在建立视频连接…"
                        openStream(settings, result.token, generation)
                    }
                }
            }
        }
    }

    private fun openStream(settings: PairingSettings, token: String, generation: Int) {
        streamActive = true
        screenWebSocket.connect(settings.host, settings.port, token, object : ScreenStreamListener {
            override fun onConnected(metadata: StreamMetadata) {
                runOnUiThread {
                    if (generation != connectionGeneration) return@runOnUiThread
                    reconnectPolicy.markConnected()
                    showNormalConnectButton(enabled = true)
                    streamMetadata = metadata
                    videoSurface.setVideoSize(metadata.width, metadata.height)
                    playerStatus.text = getString(R.string.player_status, metadata.width, metadata.height)
                    connectionView.visibility = View.GONE
                    playerView.visibility = View.VISIBLE
                    controls.visibility = View.VISIBLE
                    codeInput.text.clear()
                    startDecoderIfReady()
                    applySystemBars()
                }
            }

            override fun onPacket(packet: VideoPacket) {
                if (generation != connectionGeneration) return
                val currentDecoder = decoder
                if (currentDecoder != null) {
                    currentDecoder.queue(packet)
                } else if (packet.isKeyFrame && packet.containsCodecConfig) {
                    pendingSyncPacket = packet
                }
            }

            override fun onDisconnected(message: String) {
                runOnUiThread {
                    if (generation == connectionGeneration) {
                        handleUnexpectedDisconnect(message)
                    }
                }
            }
        })
    }

    private fun startDecoderIfReady() {
        if (!surfaceReady || streamMetadata == null || decoder != null) return
        val generation = connectionGeneration
        val newDecoder = H264Decoder { message ->
            runOnUiThread {
                if (generation == connectionGeneration) {
                    handleUnexpectedDisconnect(message)
                }
            }
        }
        newDecoder.start(videoSurface.holder.surface)
        decoder = newDecoder
        pendingSyncPacket?.let(newDecoder::queue)
        pendingSyncPacket = null
    }

    private fun handleUnexpectedDisconnect(message: String) {
        val delay = reconnectPolicy.nextDelayAfterUnexpectedDisconnect()
        connectionGeneration++
        stopTransport()
        scheduleReconnect(message, delay)
    }

    private fun scheduleReconnect(message: String, delayMs: Long?) {
        cancelPendingReconnect()
        if (delayMs == null) {
            showNormalConnectButton(enabled = true)
            showConnection(message)
            return
        }

        val settings = reconnectPolicy.settings ?: return
        showReconnectCancelButton()
        showConnection("$message，${delayMs / 1_000} 秒后自动重连…")
        reconnectRunnable = Runnable {
            reconnectRunnable = null
            beginConnect(settings)
        }.also { mainHandler.postDelayed(it, delayMs) }
    }

    private fun disconnectManually(message: String) {
        reconnectPolicy.stop()
        cancelPendingReconnect()
        connectionGeneration++
        stopTransport()
        showNormalConnectButton(enabled = true)
        showConnection(message)
    }

    private fun showReconnectCancelButton() {
        connectButton.isEnabled = true
        connectButton.setText(R.string.cancel_reconnect)
    }

    private fun showNormalConnectButton(enabled: Boolean) {
        connectButton.isEnabled = enabled
        connectButton.setText(R.string.connect)
    }

    private fun cancelPendingReconnect() {
        reconnectRunnable?.let(mainHandler::removeCallbacks)
        reconnectRunnable = null
    }

    private fun stopTransport() {
        pairingCall?.cancel()
        pairingCall = null
        streamActive = false
        screenWebSocket.disconnect()
        decoder?.stop()
        decoder = null
        pendingSyncPacket = null
        streamMetadata = null
    }

    private fun showConnection(message: String) {
        playerView.visibility = View.GONE
        connectionView.visibility = View.VISIBLE
        statusText.text = message
        applySystemBars()
    }

    private fun saveAddress(settings: PairingSettings) {
        getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE).edit()
            .putString(KEY_HOST, settings.host)
            .putInt(KEY_PORT, settings.port)
            .apply()
    }

    private fun applySystemBars() {
        val immersive = playerView.visibility == View.VISIBLE &&
            resources.configuration.orientation == Configuration.ORIENTATION_LANDSCAPE
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            window.insetsController?.let { controller ->
                if (immersive) {
                    controller.hide(WindowInsets.Type.systemBars())
                    controller.systemBarsBehavior =
                        WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
                } else {
                    controller.show(WindowInsets.Type.systemBars())
                }
            }
        } else {
            @Suppress("DEPRECATION")
            window.decorView.systemUiVisibility = if (immersive) {
                View.SYSTEM_UI_FLAG_FULLSCREEN or View.SYSTEM_UI_FLAG_HIDE_NAVIGATION or
                    View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN or
                    View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION or View.SYSTEM_UI_FLAG_LAYOUT_STABLE
            } else {
                View.SYSTEM_UI_FLAG_LAYOUT_STABLE
            }
        }
    }

    companion object {
        private const val DEFAULT_PORT = 51900
        private const val PREFERENCES = "connection"
        private const val KEY_HOST = "host"
        private const val KEY_PORT = "port"
    }
}
