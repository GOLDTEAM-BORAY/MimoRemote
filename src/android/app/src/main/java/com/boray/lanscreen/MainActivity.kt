package com.boray.lanscreen

import android.app.Activity
import android.content.Context
import android.content.res.Configuration
import android.os.Build
import android.os.Bundle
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
    private var pairingCall: Call? = null
    @Volatile private var decoder: H264Decoder? = null
    @Volatile private var pendingSyncPacket: VideoPacket? = null
    private var streamMetadata: StreamMetadata? = null
    private var surfaceReady = false
    private var streamActive = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        bindViews()
        restoreAddress()

        videoSurface.holder.addCallback(this)
        connectButton.setOnClickListener { connect() }
        findViewById<Button>(R.id.disconnectButton).setOnClickListener {
            disconnect("已断开")
        }
        playerView.setOnClickListener {
            controls.visibility = if (controls.visibility == View.VISIBLE) View.GONE else View.VISIBLE
        }
        showConnection("")
    }

    override fun onStop() {
        super.onStop()
        if (!isChangingConfigurations &&
            (streamActive || pairingCall != null)
        ) {
            disconnect("应用进入后台，投屏已断开")
        }
    }

    override fun onDestroy() {
        pairingCall?.cancel()
        screenWebSocket.disconnect()
        decoder?.stop()
        decoder = null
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

        pairingCall?.cancel()
        screenWebSocket.disconnect()
        connectButton.isEnabled = false
        statusText.text = "正在连接电脑…"
        val settings = PairingSettings(host, portText.toInt(), code)
        pairingCall = pairingClient.pair(settings) { result ->
            runOnUiThread {
                pairingCall = null
                when (result) {
                    is PairResult.Failure -> {
                        connectButton.isEnabled = true
                        statusText.text = result.message
                    }
                    is PairResult.Success -> {
                        saveAddress(settings)
                        statusText.text = "配对成功，正在建立视频连接…"
                        openStream(settings, result.token)
                    }
                }
            }
        }
    }

    private fun openStream(settings: PairingSettings, token: String) {
        streamActive = true
        screenWebSocket.connect(settings.host, settings.port, token, object : ScreenStreamListener {
            override fun onConnected(metadata: StreamMetadata) {
                runOnUiThread {
                    streamMetadata = metadata
                    videoSurface.setVideoSize(metadata.width, metadata.height)
                    playerStatus.text = getString(R.string.player_status, metadata.width, metadata.height)
                    connectionView.visibility = View.GONE
                    playerView.visibility = View.VISIBLE
                    controls.visibility = View.VISIBLE
                    connectButton.isEnabled = true
                    codeInput.text.clear()
                    startDecoderIfReady()
                    applySystemBars()
                }
            }

            override fun onPacket(packet: VideoPacket) {
                val currentDecoder = decoder
                if (currentDecoder != null) {
                    currentDecoder.queue(packet)
                } else if (packet.isKeyFrame && packet.containsCodecConfig) {
                    pendingSyncPacket = packet
                }
            }

            override fun onDisconnected(message: String) {
                runOnUiThread { disconnect(message) }
            }
        })
    }

    private fun startDecoderIfReady() {
        if (!surfaceReady || streamMetadata == null || decoder != null) return
        val newDecoder = H264Decoder { message ->
            runOnUiThread { disconnect(message) }
        }
        newDecoder.start(videoSurface.holder.surface)
        decoder = newDecoder
        pendingSyncPacket?.let(newDecoder::queue)
        pendingSyncPacket = null
    }

    private fun disconnect(message: String) {
        pairingCall?.cancel()
        pairingCall = null
        streamActive = false
        screenWebSocket.disconnect()
        decoder?.stop()
        decoder = null
        pendingSyncPacket = null
        streamMetadata = null
        connectButton.isEnabled = true
        showConnection(message)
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
