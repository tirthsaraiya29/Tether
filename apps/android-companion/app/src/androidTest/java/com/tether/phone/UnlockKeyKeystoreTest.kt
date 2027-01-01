package com.tether.phone
import android.security.keystore.KeyPermanentlyInvalidatedException
import android.security.keystore.UserNotAuthenticatedException
import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import java.security.MessageDigest
@RunWith(AndroidJUnit4::class)
class UnlockKeyKeystoreTest {
    @Test
    fun unlockKeyIsDistinctFromTheIdentityKey() {
        val engine = ProductionSecurityEngine()
        val unlockPublic = engine.getUnlockPublicKeyBytes()
        val identityPublic = engine.getIdentityPublicKeyBytes()
        assertFalse(
            "unlock key must not be the ordinary identity key",
            MessageDigest.isEqual(unlockPublic, identityPublic),
        )
    }
    @Test
    fun unlockSignatureCannotBeProducedWithoutBiometricAuthorization() {
        val engine = ProductionSecurityEngine()
        val crypto = engine.createUnlockSignatureCryptoObject("test-challenge".toByteArray())
        assertNotNull("unlock CryptoObject must be available on a biometric-capable device", crypto)
        var rejected = false
        try {
            crypto!!.signature!!.sign()
        } catch (_: UserNotAuthenticatedException) {
            rejected = true
        } catch (_: KeyPermanentlyInvalidatedException) {
            rejected = true
        }
        assertTrue("signing the unlock transcript must require fresh biometric authentication", rejected)
    }
}
