package com.tether.phone

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.security.SecureRandom

class MlDsa65IdentityTest {
    @Test
    fun mlDsa65SignsAndVerifiesAndRejectsTampering() {
        val seed = ByteArray(MlDsa65Identity.SEED_SIZE).also { SecureRandom().nextBytes(it) }
        val message = "TETHER-PQC-ANDROID-TEST-v1".toByteArray()
        val publicKey = MlDsa65Identity.publicKey(seed)
        val signature = MlDsa65Identity.sign(seed, message)
        try {
            assertTrue(MlDsa65Identity.verify(publicKey, message, signature))
            val changed = message.clone().also { it[0] = (it[0].toInt() xor 1).toByte() }
            assertFalse(MlDsa65Identity.verify(publicKey, changed, signature))
            val changedSignature = signature.clone().also { it[it.lastIndex] = (it.last().toInt() xor 1).toByte() }
            assertFalse(MlDsa65Identity.verify(publicKey, message, changedSignature))
            assertFalse(MlDsa65Identity.verify(publicKey.copyOf(publicKey.size - 1), message, signature))
            changed.fill(0)
            changedSignature.fill(0)
        } finally {
            seed.fill(0)
            message.fill(0)
            publicKey.fill(0)
            signature.fill(0)
        }
    }
}
