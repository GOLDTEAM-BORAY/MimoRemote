package com.boray.lanscreen.network

import okhttp3.Call
import okhttp3.Callback
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import org.json.JSONObject
import java.io.IOException
import java.util.concurrent.TimeUnit

data class PairingSettings(val host: String, val port: Int, val code: String)

sealed interface PairResult {
    data class Success(val token: String) : PairResult
    data class Failure(val message: String) : PairResult
}

class PairingClient(baseClient: OkHttpClient = OkHttpClient()) {
    private val client = baseClient.newBuilder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(10, TimeUnit.SECONDS)
        .callTimeout(12, TimeUnit.SECONDS)
        .build()

    fun pair(settings: PairingSettings, callback: (PairResult) -> Unit): Call {
        val json = JSONObject().put("code", settings.code).toString()
        val request = Request.Builder()
            .url("http://${settings.host}:${settings.port}/api/pair")
            .post(json.toRequestBody("application/json; charset=utf-8".toMediaType()))
            .build()
        val call = client.newCall(request)
        call.enqueue(object : Callback {
            override fun onFailure(call: Call, e: IOException) {
                if (!call.isCanceled()) callback(PairResult.Failure("无法连接电脑，请检查热点、IP 和防火墙"))
            }

            override fun onResponse(call: Call, response: Response) {
                response.use {
                    if (call.isCanceled()) return
                    when (response.code) {
                        200 -> {
                            val token = runCatching {
                                JSONObject(response.body?.string().orEmpty()).getString("token")
                            }.getOrNull()
                            if (token.isNullOrBlank()) {
                                callback(PairResult.Failure("电脑返回了无效的配对响应"))
                            } else {
                                callback(PairResult.Success(token))
                            }
                        }
                        401 -> callback(PairResult.Failure("配对码错误"))
                        429 -> callback(PairResult.Failure("尝试次数过多，请等待 60 秒"))
                        else -> callback(PairResult.Failure("电脑服务返回错误 ${response.code}"))
                    }
                }
            }
        })
        return call
    }
}
