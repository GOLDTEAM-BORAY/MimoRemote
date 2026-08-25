package com.boray.lanscreen

data class ValidationResult(
    val isValid: Boolean,
    val message: String? = null,
)

object ConnectionSettings {
    private val sixDigitCode = Regex("^[0-9]{6}$")

    fun validate(host: String, portText: String, pairingCode: String): ValidationResult {
        if (!isPrivateIpv4(host.trim())) {
            return ValidationResult(false, "请输入局域网 IPv4 地址")
        }

        val port = portText.toIntOrNull()
        if (port == null || port !in 1..65535) {
            return ValidationResult(false, "端口必须在 1 到 65535 之间")
        }

        if (!sixDigitCode.matches(pairingCode)) {
            return ValidationResult(false, "配对码必须是 6 位数字")
        }

        return ValidationResult(true)
    }

    private fun isPrivateIpv4(value: String): Boolean {
        val octets = value.split('.')
        if (octets.size != 4) return false

        val numbers = octets.map { part ->
            if (part.isEmpty() || part.length > 3 || part.any { !it.isDigit() }) return false
            if (part.length > 1 && part.startsWith('0')) return false
            part.toIntOrNull()?.takeIf { it in 0..255 } ?: return false
        }

        return numbers[0] == 10 ||
            (numbers[0] == 172 && numbers[1] in 16..31) ||
            (numbers[0] == 192 && numbers[1] == 168)
    }
}
