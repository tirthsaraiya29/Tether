package com.tether.phone

import org.junit.Assert.assertEquals
import org.junit.Test
import java.security.MessageDigest

class PqcHandshakeTranscriptTest {
    @Test
    fun canonicalTranscriptMatchesDotNetVector() {
        val clientNonce = ByteArray(32) { it.toByte() }
        val serverNonce = ByteArray(32) { (it + 32).toByte() }
        val hostPqc = ByteArray(MlDsa65Identity.PUBLIC_KEY_SIZE) { 0x11.toByte() }
        val phonePqc = ByteArray(MlDsa65Identity.PUBLIC_KEY_SIZE) { 0x22.toByte() }
        val hostEc = "host-ec-spki".toByteArray()
        val phoneEc = "phone-ec-spki".toByteArray()
        val hostX = ByteArray(32) { 0x33.toByte() }
        val kem = ByteArray(1088) { 0x44.toByte() }
        val transcript = PqcHandshakeTranscript.build(
            "pairing", clientNonce, serverNonce, hostPqc, phonePqc,
            hostEc, phoneEc, hostX, kem, "0123456789abcdef"
        )
        val hash = MessageDigest.getInstance("SHA-512").digest(transcript)
            .joinToString("") { "%02x".format(it) }
        assertEquals(
            "32db6ea512c26e532b485bc1dae9cec337a1df835b47aff953a92bee97b64b127006ffddd10fc7dfc4063cd6cd7a8ca86cef69c0ff2525c8e17d3b0c1a71446f",
            hash
        )
        transcript.fill(0)
    }
}
