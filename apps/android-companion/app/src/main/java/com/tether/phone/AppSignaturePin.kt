package com.tether.phone

import java.security.MessageDigest
import java.util.Locale

/** Compares the installed app-signing public-key digest with the build-pinned release identity. */
internal object AppSignaturePin {
    fun matches(expected: String, actual: String): Boolean {
        val expectedBytes = normalize(expected) ?: return false
        val actualBytes = normalize(actual) ?: return false
        return MessageDigest.isEqual(expectedBytes, actualBytes)
    }

    private fun normalize(value: String): ByteArray? {
        val hex = value.replace(":", "").uppercase(Locale.ROOT)
        if (!hex.matches(Regex("[0-9A-F]{64}"))) return null
        return hex.toByteArray(Charsets.US_ASCII)
    }
}
