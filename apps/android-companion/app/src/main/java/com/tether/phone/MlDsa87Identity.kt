package com.tether.phone

import java.security.SecureRandom
import org.bouncycastle.crypto.params.MLDSAParameters
import org.bouncycastle.crypto.params.MLDSAPrivateKeyParameters
import org.bouncycastle.crypto.params.MLDSAPublicKeyParameters
import org.bouncycastle.crypto.params.ParametersWithRandom
import org.bouncycastle.crypto.signers.MLDSASigner

/**
 * FIPS 204 ML-DSA-87 primitives. Private seed persistence is deliberately owned by
 * ProductionSecurityEngine so every stored seed is wrapped by the StrongBox AES key.
 */
object MlDsa87Identity {
    const val SEED_SIZE = 32
    const val PUBLIC_KEY_SIZE = 2592
    const val SIGNATURE_SIZE = 4627
    private val parameters = MLDSAParameters.ml_dsa_87

    fun publicKey(seed: ByteArray): ByteArray {
        require(seed.size == SEED_SIZE) { "ML-DSA-87 seed must be 32 bytes." }
        return MLDSAPrivateKeyParameters(parameters, seed).publicKeyParameters.encoded
    }

    fun sign(seed: ByteArray, message: ByteArray): ByteArray {
        require(seed.size == SEED_SIZE) { "ML-DSA-87 seed must be 32 bytes." }
        val privateKey = MLDSAPrivateKeyParameters(parameters, seed)
        val signer = MLDSASigner()
        signer.init(true, ParametersWithRandom(privateKey, SecureRandom()))
        signer.update(message, 0, message.size)
        return signer.generateSignature().also {
            check(it.size == SIGNATURE_SIZE) { "Unexpected ML-DSA-87 signature length." }
        }
    }

    fun isValidPublicKey(publicKey: ByteArray): Boolean {
        if (publicKey.size != PUBLIC_KEY_SIZE) return false
        return try {
            MLDSAPublicKeyParameters(parameters, publicKey)
            true
        } catch (_: Exception) {
            false
        }
    }

    fun verify(publicKey: ByteArray, message: ByteArray, signature: ByteArray): Boolean {
        if (publicKey.size != PUBLIC_KEY_SIZE || signature.size != SIGNATURE_SIZE) return false
        return try {
            val verifier = MLDSASigner()
            verifier.init(false, MLDSAPublicKeyParameters(parameters, publicKey))
            verifier.update(message, 0, message.size)
            verifier.verifySignature(signature)
        } catch (_: Exception) {
            false
        }
    }
}
