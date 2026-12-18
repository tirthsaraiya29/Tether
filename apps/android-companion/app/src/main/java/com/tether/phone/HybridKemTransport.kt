package com.tether.phone

import org.bouncycastle.crypto.agreement.X25519Agreement
import org.bouncycastle.crypto.digests.SHA512Digest
import org.bouncycastle.crypto.generators.HKDFBytesGenerator
import org.bouncycastle.crypto.generators.MLKEMKeyPairGenerator
import org.bouncycastle.crypto.generators.X25519KeyPairGenerator
import org.bouncycastle.crypto.kems.MLKEMExtractor
import org.bouncycastle.crypto.params.HKDFParameters
import org.bouncycastle.crypto.params.MLKEMKeyGenerationParameters
import org.bouncycastle.crypto.params.MLKEMParameters
import org.bouncycastle.crypto.params.MLKEMPrivateKeyParameters
import org.bouncycastle.crypto.params.MLKEMPublicKeyParameters
import org.bouncycastle.crypto.params.X25519KeyGenerationParameters
import org.bouncycastle.crypto.params.X25519PrivateKeyParameters
import org.bouncycastle.crypto.params.X25519PublicKeyParameters
import android.util.Base64
import java.nio.ByteBuffer
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Arrays
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

class HybridKemClient {
    companion object {
        private const val X25519_KEY_BYTES = 32
        const val MLKEM_1024_CT_BYTES = 1568
        private val SALT_DOMAIN = "Tether-Hybrid-X25519-MLKEM1024-SHA512-v2".toByteArray(StandardCharsets.UTF_8)
        private val INFO_BYTES = "Tether-Hybrid-Session-Keys-SHA512-v3".toByteArray(StandardCharsets.UTF_8)
    }

    private val x25519Priv: X25519PrivateKeyParameters
    private val x25519PubBytes: ByteArray
    private val mlKemPriv: MLKEMPrivateKeyParameters
    private val mlKemPubBytes: ByteArray
    private var zeroized = false

    val x25519PublicKeyBase64: String
    val mlKem1024PublicKeyBase64: String

    init {
        val rng = SecureRandom()
        val xGen = X25519KeyPairGenerator()
        xGen.init(X25519KeyGenerationParameters(rng))
        val xPair = xGen.generateKeyPair()
        x25519Priv = xPair.private as X25519PrivateKeyParameters
        x25519PubBytes = (xPair.public as X25519PublicKeyParameters).encoded
        x25519PublicKeyBase64 = Base64.encodeToString(x25519PubBytes, Base64.NO_WRAP)

        val kGen = MLKEMKeyPairGenerator()
        kGen.init(MLKEMKeyGenerationParameters(rng, MLKEMParameters.ml_kem_1024))
        val kPair = kGen.generateKeyPair()
        mlKemPriv = kPair.private as MLKEMPrivateKeyParameters
        mlKemPubBytes = (kPair.public as MLKEMPublicKeyParameters).encoded
        mlKem1024PublicKeyBase64 = Base64.encodeToString(mlKemPubBytes, Base64.NO_WRAP)
    }

    fun decapsulateAndDerive(
        serverX25519PubB64: String,
        mlKemCtB64: String,
        hostSpkiDer: ByteArray,
        phoneSpkiDer: ByteArray,
    ): HybridSessionCipher {
        check(!zeroized) { "HybridKemClient already zeroized" }
        val serverXBytes = Base64.decode(serverX25519PubB64, Base64.NO_WRAP)
        val mlKemCtBytes = Base64.decode(mlKemCtB64, Base64.NO_WRAP)
        require(serverXBytes.size == X25519_KEY_BYTES) { "Invalid server X25519 key length" }
        require(mlKemCtBytes.size == MLKEM_1024_CT_BYTES) { "Invalid ML-KEM-1024 ciphertext length" }

        val x25519Shared = ByteArray(X25519_KEY_BYTES)
        var mlKemShared = ByteArray(0)
        val ikm = ByteArray(64)
        var salt = ByteArray(0)
        val okm = ByteArray(64)
        val c2sKey = ByteArray(32)
        val s2cKey = ByteArray(32)

        return try {
            val agreement = X25519Agreement()
            agreement.init(x25519Priv)
            try {
                agreement.calculateAgreement(X25519PublicKeyParameters(serverXBytes, 0), x25519Shared, 0)
            } catch (e: IllegalStateException) {
                throw SecurityException("X25519 agreement rejected an invalid or low-order public key", e)
            }
            // RFC 7748 requires rejecting an all-zero X25519 shared secret.
            if (MessageDigest.isEqual(x25519Shared, ByteArray(X25519_KEY_BYTES))) {
                throw SecurityException("X25519 produced an all-zero shared secret")
            }

            val extractor = MLKEMExtractor(mlKemPriv)
            mlKemShared = extractor.extractSecret(mlKemCtBytes)

            System.arraycopy(x25519Shared, 0, ikm, 0, 32)
            System.arraycopy(mlKemShared, 0, ikm, 32, 32)

            val sha = MessageDigest.getInstance("SHA-512")
            appendLengthPrefixed(sha, SALT_DOMAIN)
            appendLengthPrefixed(sha, hostSpkiDer)
            appendLengthPrefixed(sha, phoneSpkiDer)
            salt = sha.digest()

            val hkdf = HKDFBytesGenerator(SHA512Digest())
            hkdf.init(HKDFParameters(ikm, salt, INFO_BYTES))
            hkdf.generateBytes(okm, 0, 64)

            System.arraycopy(okm, 0, c2sKey, 0, 32)
            System.arraycopy(okm, 32, s2cKey, 0, 32)
            HybridSessionCipher(sendKey = c2sKey, recvKey = s2cKey)
        } finally {
            Arrays.fill(x25519Shared, 0.toByte())
            Arrays.fill(mlKemShared, 0.toByte())
            Arrays.fill(ikm, 0.toByte())
            Arrays.fill(salt, 0.toByte())
            Arrays.fill(okm, 0.toByte())
            Arrays.fill(c2sKey, 0.toByte())
            Arrays.fill(s2cKey, 0.toByte())
            zeroize()
        }
    }

    private fun appendLengthPrefixed(digest: MessageDigest, value: ByteArray) {
        digest.update(ByteBuffer.allocate(4).putInt(value.size).array())
        digest.update(value)
    }

    fun zeroize() {
        if (zeroized) return
        zeroized = true
        try { Arrays.fill(x25519Priv.encoded, 0.toByte()) } catch (_: Exception) {}
        try { Arrays.fill(mlKemPriv.encoded, 0.toByte()) } catch (_: Exception) {}
    }
}

class HybridSessionCipher(sendKey: ByteArray, recvKey: ByteArray) {
    companion object {
        private const val NONCE_SIZE = 12
        private const val TAG_BITS = 128
        private const val TAG_BYTES = 16
    }

    private val sendKeyBytes = sendKey.copyOf()
    private val recvKeyBytes = recvKey.copyOf()
    private val sendCipher: Cipher = Cipher.getInstance("AES/GCM/NoPadding")
    private val recvCipher: Cipher = Cipher.getInstance("AES/GCM/NoPadding")
    private val sendLock = Any()
    private val recvLock = Any()
    private var sendSeq: ULong = 0uL
    private var recvSeq: ULong = 0uL

    @Volatile
    private var closed = false

    fun encryptFrame(plaintext: ByteArray): ByteArray {
        synchronized(sendLock) {
            check(!closed) { "HybridSessionCipher is closed" }
            // Never wrap a nonce counter while the same AES-GCM key is active.
            check(sendSeq != ULong.MAX_VALUE) { "Hybrid send sequence exhausted; establish a new session." }
            val seq = sendSeq
            val seqBits = seq.toLong()
            val nonce = ByteArray(NONCE_SIZE)
            ByteBuffer.wrap(nonce).putInt(0, 0).putLong(4, seqBits)
            val aad = ByteBuffer.allocate(8).putLong(seqBits).array()

            sendCipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(sendKeyBytes, "AES"), GCMParameterSpec(TAG_BITS, nonce))
            sendCipher.updateAAD(aad)
            val cipherAndTag = sendCipher.doFinal(plaintext)

            val output = ByteArray(NONCE_SIZE + cipherAndTag.size)
            System.arraycopy(nonce, 0, output, 0, NONCE_SIZE)
            System.arraycopy(cipherAndTag, 0, output, NONCE_SIZE, cipherAndTag.size)
            sendSeq = seq + 1uL
            return output
        }
    }

    fun decryptFrame(encrypted: ByteArray): ByteArray {
        require(encrypted.size >= NONCE_SIZE + TAG_BYTES) { "Encrypted frame too short" }
        synchronized(recvLock) {
            check(!closed) { "HybridSessionCipher is closed" }
            check(recvSeq != ULong.MAX_VALUE) { "Hybrid receive sequence exhausted; establish a new session." }
            val expectedSeq = recvSeq
            val expectedBits = expectedSeq.toLong()
            val nonce = encrypted.copyOfRange(0, NONCE_SIZE)
            val wireSeq = ByteBuffer.wrap(nonce, 4, 8).long.toULong()
            if (wireSeq != expectedSeq) {
                throw SecurityException("Hybrid frame sequence mismatch (expected=$expectedSeq, got=$wireSeq)")
            }
            val aad = ByteBuffer.allocate(8).putLong(expectedBits).array()

            recvCipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(recvKeyBytes, "AES"), GCMParameterSpec(TAG_BITS, nonce))
            recvCipher.updateAAD(aad)
            val plaintext = recvCipher.doFinal(encrypted, NONCE_SIZE, encrypted.size - NONCE_SIZE)
            // Consume the sequence only after AES-GCM authentication succeeds.
            recvSeq = expectedSeq + 1uL
            return plaintext
        }
    }

    fun close() {
        synchronized(sendLock) {
            synchronized(recvLock) {
                if (closed) return
                closed = true
                Arrays.fill(sendKeyBytes, 0.toByte())
                Arrays.fill(recvKeyBytes, 0.toByte())
            }
        }
    }
}
