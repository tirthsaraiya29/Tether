package com.tether.phone

import android.os.Build
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.Signature
import javax.security.auth.x500.X500Principal

data class KeyAttestationEvidence(
    val certificateChainBase64: List<String>,
    val challengeSignatureBase64: String,
)

/**
 * Generates an ephemeral StrongBox-backed EC P-256 key bound to a server-issued
 * attestation challenge, exports its hardware attestation certificate chain, and
 * signs the challenge + device identity binding before deleting the ephemeral alias.
 */
object AndroidKeyAttestation {
    private const val ANDROID_KEYSTORE = "AndroidKeyStore"
    private const val ATTESTATION_ALIAS_PREFIX = "TetherAttestation_"

    fun generateAttestationEvidence(
        challenge: ByteArray,
        deviceIdentitySpkiDer: ByteArray,
    ): KeyAttestationEvidence {
        require(Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            "Hardware key attestation requires Android 9 or later with StrongBox."
        }
        require(challenge.size >= 16) { "Attestation challenge must be at least 16 bytes." }

        val alias = ATTESTATION_ALIAS_PREFIX + System.nanoTime()
        val keyStore = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        try {
            val kpg = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, ANDROID_KEYSTORE)
            fun buildSpec(strongBox: Boolean): KeyGenParameterSpec {
                val builder = KeyGenParameterSpec.Builder(
                    alias,
                    KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY,
                )
                    .setCertificateSubject(X500Principal("CN=TetherAndroidAttestation, O=Tether, OU=Mobile"))
                    .setDigests(KeyProperties.DIGEST_SHA256)
                    .setKeySize(256)
                    .setAttestationChallenge(challenge)
                if (strongBox) {
                    builder.setIsStrongBoxBacked(true)
                }
                return builder.build()
            }
            val keyPair = try {
                kpg.initialize(buildSpec(strongBox = true))
                kpg.generateKeyPair()
            } catch (e: Exception) {
                // Some devices/emulators do not expose StrongBox. Generate a TEE-backed
                // attestation key so the host policy can evaluate its actual security level.
                if (e is java.security.ProviderException ||
                    e is java.security.InvalidAlgorithmParameterException ||
                    e is IllegalStateException) {
                    if (keyStore.containsAlias(alias)) {
                        try { keyStore.deleteEntry(alias) } catch (_: Exception) {}
                    }
                    kpg.initialize(buildSpec(strongBox = false))
                    kpg.generateKeyPair()
                } else {
                    throw e
                }
            }

            val chain = keyStore.getCertificateChain(alias)
                ?: throw SecurityException("AndroidKeyStore did not return an attestation certificate chain.")
            if (chain.size < 2) {
                throw SecurityException("Attestation certificate chain is incomplete.")
            }

            val signature = Signature.getInstance("SHA256withECDSA").apply {
                initSign(keyPair.private)
                update(challenge)
                update(deviceIdentitySpkiDer)
            }.sign()

            return KeyAttestationEvidence(
                certificateChainBase64 = chain.map { Base64.encodeToString(it.encoded, Base64.NO_WRAP) },
                challengeSignatureBase64 = Base64.encodeToString(signature, Base64.NO_WRAP),
            )
        } finally {
            try {
                if (keyStore.containsAlias(alias)) keyStore.deleteEntry(alias)
            } catch (_: Exception) {
            }
        }
    }
}
