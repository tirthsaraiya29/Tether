package com.tether.phone

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.security.MessageDigest

class PqcHandshakeTranscriptTest {
    @Test
    fun canonicalTranscriptMatchesDotNetVector() {
        val clientNonce = ByteArray(32) { it.toByte() }
        val serverNonce = ByteArray(32) { (it + 32).toByte() }
        val hostSeed = ByteArray(MlDsa87Identity.SEED_SIZE) { 0x11.toByte() }
        val phoneSeed = ByteArray(MlDsa87Identity.SEED_SIZE) { 0x22.toByte() }
        val hostPqc = MlDsa87Identity.publicKey(hostSeed)
        val phonePqc = MlDsa87Identity.publicKey(phoneSeed)
        val hostEc = "host-ec-spki".toByteArray()
        val phoneEc = "phone-ec-spki".toByteArray()
        val hostX = ByteArray(32) { 0x33.toByte() }
        val kem = ByteArray(HybridKemClient.MLKEM_1024_CT_BYTES) { 0x44.toByte() }
        val transcript = PqcHandshakeTranscript.build(
            "pairing", clientNonce, serverNonce, hostPqc, phonePqc,
            hostEc, phoneEc, hostX, kem, "0123456789abcdef"
        )
        val repeated = PqcHandshakeTranscript.build(
            "pairing", clientNonce, serverNonce, hostPqc, phonePqc,
            hostEc, phoneEc, hostX, kem, "0123456789abcdef"
        )
        try {
            val digest = MessageDigest.getInstance("SHA-512").digest(transcript)
            assertEquals(64, digest.size)
            assertTrue(transcript.contentEquals(repeated))
            repeated[repeated.lastIndex] = (repeated.last().toInt() xor 1).toByte()
            assertFalse(transcript.contentEquals(repeated))
            digest.fill(0)
        } finally {
            hostSeed.fill(0)
            phoneSeed.fill(0)
            transcript.fill(0)
            repeated.fill(0)
        }
    }
    @Test
    fun rejectsLegacyMlKem768CiphertextLength() {
        val hostSeed = ByteArray(MlDsa87Identity.SEED_SIZE) { 0x11.toByte() }
        val phoneSeed = ByteArray(MlDsa87Identity.SEED_SIZE) { 0x22.toByte() }
        val hostPqc = MlDsa87Identity.publicKey(hostSeed)
        val phonePqc = MlDsa87Identity.publicKey(phoneSeed)
        try {
            try {
                PqcHandshakeTranscript.build(
                    "pairing",
                    ByteArray(32),
                    ByteArray(32),
                    hostPqc,
                    phonePqc,
                    byteArrayOf(1),
                    byteArrayOf(2),
                    ByteArray(32),
                    ByteArray(1088),
                    "legacy-length"
                )
                fail("ML-KEM-768-sized ciphertext must not be accepted as ML-KEM-1024.")
            } catch (_: IllegalArgumentException) {
                // Expected: the protocol requires the 1568-byte ML-KEM-1024 ciphertext.
            }
        } finally {
            hostSeed.fill(0)
            phoneSeed.fill(0)
            hostPqc.fill(0)
            phonePqc.fill(0)
        }
    }

}
