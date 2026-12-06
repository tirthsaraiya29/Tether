package com.tether.phone

import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.StandardCharsets

/**
 * Canonical length-prefixed application authentication transcript shared with .NET.
 * Do not sign serialized JSON: JSON whitespace and property ordering are not protocol state.
 */
object PqcHandshakeTranscript {
    private val domain = "TETHER-PQC-HANDSHAKE-CNSA2-MLKEM1024-MLDSA87-v4".toByteArray(StandardCharsets.UTF_8)

    fun build(
        purpose: String,
        clientNonce: ByteArray,
        serverNonce: ByteArray,
        hostPqcPublicKey: ByteArray,
        phonePqcPublicKey: ByteArray,
        hostEcSpki: ByteArray,
        phoneEcSpki: ByteArray,
        serverX25519PublicKey: ByteArray,
        mlKem1024Ciphertext: ByteArray,
        requestId: String,
    ): ByteArray {
        require(purpose == "pairing" || purpose == "reconnect") { "Unsupported PQ handshake purpose." }
        require(clientNonce.size == 32 && serverNonce.size == 32) { "PQ handshake nonces must be 32 bytes." }
        require(MlDsa87Identity.isValidPublicKey(hostPqcPublicKey) &&
            MlDsa87Identity.isValidPublicKey(phonePqcPublicKey)) { "Invalid ML-DSA-87 public key." }
        require(hostEcSpki.isNotEmpty() && hostEcSpki.size <= 4096 &&
            phoneEcSpki.isNotEmpty() && phoneEcSpki.size <= 4096) { "Invalid classical identity length." }
        require(serverX25519PublicKey.size == 32 && mlKem1024Ciphertext.size == HybridKemClient.MLKEM_1024_CT_BYTES) {
            "Invalid hybrid KEM parameter lengths."
        }
        require(requestId.length <= 128) { "PQ handshake request ID exceeds protocol limits." }

        return encodeCanonicalFields(
            listOf(
                domain,
                purpose.toByteArray(StandardCharsets.UTF_8),
                clientNonce,
                serverNonce,
                hostPqcPublicKey,
                phonePqcPublicKey,
                hostEcSpki,
                phoneEcSpki,
                serverX25519PublicKey,
                mlKem1024Ciphertext,
                requestId.toByteArray(StandardCharsets.UTF_8),
            )
        )
    }

    // Shared byte-level encoder used by production and fixed cross-platform golden tests.
    internal fun encodeCanonicalFields(fields: List<ByteArray>): ByteArray {
        val output = ByteArrayOutputStream()
        fields.forEach { field ->
            output.write(ByteBuffer.allocate(4).order(ByteOrder.BIG_ENDIAN).putInt(field.size).array())
            output.write(field)
        }
        return output.toByteArray()
    }
}
