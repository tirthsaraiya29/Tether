package com.tether.phone

import android.content.Context
import android.os.Build
import android.util.Base64
import android.util.Log
import org.json.JSONObject
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

sealed class PairingResult {
    data class Authenticated(
        val peerDeviceId: String,
        val peerFingerprint: String,
        val peerCapabilities: String = "",
        val peerOs: String = "windows",
    ) : PairingResult()

    data class PairingPending(
        val requestId: String,
        val peerDeviceId: String,
        val peerFingerprint: String,
        val peerName: String,
        val winEcPubKeyBytes: ByteArray?,
        val transcriptHash: ByteArray,
    ) : PairingResult() {
        override fun equals(other: Any?): Boolean {
            if (this === other) return true
            if (other !is PairingPending) return false
            return (requestId == other.requestId) &&
                    (peerDeviceId == other.peerDeviceId) &&
                    (peerFingerprint == other.peerFingerprint) &&
                    (peerName == other.peerName) &&
                    transcriptHash.contentEquals(other.transcriptHash)
        }

        override fun hashCode(): Int {
            var result = requestId.hashCode()
            result = (31 * result) + peerDeviceId.hashCode()
            result = (31 * result) + peerFingerprint.hashCode()
            result = (31 * result) + peerName.hashCode()
            result = (31 * result) + transcriptHash.contentHashCode()
            return result
        }
    }

    data class PairingDenied(val reason: String) : PairingResult()
    data class KeyMismatch(val presentedFingerprint: String, val pinnedFingerprint: String) : PairingResult()
    data class InvalidPin(val remainingAttempts: Int, val message: String) : PairingResult()
    data class Error(val message: String) : PairingResult()
}

class TetherPairingManager(
    private val context: Context,
    private val securityEngine: ProductionSecurityEngine,
) {

    companion object {
        private const val TAG = "TetherPairingManager"
        const val PROTOCOL_VERSION = "2.0"

        fun sanitizeLog(input: String?): String {
            if (input == null) return "null"
            return input
                .replace("\r", "\\r")
                .replace("\n", "\\n")
                .replace("\t", "\\t")
                .filter { (it.code in 0x20..0x7E) || (it.code > 0x7F) }
                .take(256)
        }

        fun computeSha512(vararg byteArrays: ByteArray): ByteArray {
            val digest = MessageDigest.getInstance("SHA-512")
            for (array in byteArrays) {
                digest.update(array)
            }
            return digest.digest()
        }

        fun buildHandshakeTranscript(
            serverNonce: ByteArray,
            clientNonce: ByteArray,
            winPubKeyBase64: String,
            phonePubKeyBase64: String,
        ): ByteArray {
            val winPubKeyBytes = winPubKeyBase64.toByteArray(StandardCharsets.UTF_8)
            val phonePubKeyBytes = phonePubKeyBase64.toByteArray(StandardCharsets.UTF_8)

            val totalSize = 4 + serverNonce.size +
                    4 + clientNonce.size +
                    4 + winPubKeyBytes.size +
                    4 + phonePubKeyBytes.size

            val buffer = ByteBuffer.allocate(totalSize).order(ByteOrder.BIG_ENDIAN)
            buffer.putInt(serverNonce.size)
            buffer.put(serverNonce)
            buffer.putInt(clientNonce.size)
            buffer.put(clientNonce)
            buffer.putInt(winPubKeyBytes.size)
            buffer.put(winPubKeyBytes)
            buffer.putInt(phonePubKeyBytes.size)
            buffer.put(phonePubKeyBytes)
            return buffer.array()
        }
    }

    fun executeHandshake(
        transport: TetherTransport,
        isUserInitiatedPairing: Boolean = false,
    ): PairingResult {
        try {
            val phonePubKeyBytes = securityEngine.getPublicKeyBytes()
            val phoneFingerprint = securityEngine.computePublicKeyFingerprint(phonePubKeyBytes)
            val phonePubKeyBase64 = Base64.encodeToString(phonePubKeyBytes, Base64.NO_WRAP)

            val pinnedResult = securityEngine.getPinnedKeyResult(context)
            val pinnedKeyBytes = when (pinnedResult) {
                is PinnedKeyResult.Present -> pinnedResult.keyBytes
                is PinnedKeyResult.Corrupted -> {
                    Log.e(TAG, "SECURITY ALERT: Stored pinned key is corrupted or inaccessible!")
                    return PairingResult.Error("Stored trusted key is corrupted or inaccessible. Full interactive re-pairing required.")
                }
                is PinnedKeyResult.Unprovisioned -> null
            }

            val pinnedFingerprint = securityEngine.computePublicKeyFingerprint(pinnedKeyBytes)
            val isAlreadyPinned = ((pinnedKeyBytes != null) && pinnedKeyBytes.isNotEmpty())

            val clientNonce = ByteArray(32).also { SecureRandom().nextBytes(it) }

            val initJson = JSONObject().apply {
                put("type", "HANDSHAKE_INIT")
                put("version", PROTOCOL_VERSION)
                put("deviceId", phoneFingerprint)
                put("deviceName", Build.MODEL)
                put("publicKey", phonePubKeyBase64)
                put("nonce", Base64.encodeToString(clientNonce, Base64.NO_WRAP))
                put("isPairingRequested", isUserInitiatedPairing || !isAlreadyPinned)
                put("capabilities", "FILES,NOTIFICATIONS,MEDIA,TERMINAL,POWER_ELEVATED,WINDOWS_ADMIN,APP_MANAGEMENT")
            }

            val initJsonStr = initJson.toString()
            Log.i(TAG, "Sending HANDSHAKE_INIT v2.0 over TLS 1.3 (isPairingRequested=${isUserInitiatedPairing || !isAlreadyPinned})...")
            transport.sendFrame(initJsonStr.toByteArray(StandardCharsets.UTF_8))

            val respBytes = transport.readFrame() ?: return PairingResult.Error("No response from Windows host")
            val respJsonStr = String(respBytes, StandardCharsets.UTF_8)
            val respJson = JSONObject(respJsonStr)

            val type = respJson.optString("type")
            if (type != "HANDSHAKE_RESPONSE") {
                return PairingResult.Error("Invalid handshake response type: $type")
            }

            val os = respJson.optString("os", "windows").lowercase(java.util.Locale.US)
            val defaultHostName = if (os == "linux") "Linux Host" else "Windows PC"
            val winDeviceId = respJson.optString("deviceId", if (os == "linux") "LINUX_HOST" else "WINDOWS_HOST")
            val winName = respJson.optString("deviceName", defaultHostName)
            val winPubKeyBase64 = respJson.optString("publicKey", "")
            val pairingStatus = respJson.optString("status", "UNPAIRED")
            val winCapabilities = respJson.optString("capabilities", "")

            if (winPubKeyBase64.isBlank()) {
                return PairingResult.Error("Windows host returned empty public key")
            }

            val winPubKeyBytes = try {
                Base64.decode(winPubKeyBase64, Base64.NO_WRAP)
            } catch (_: IllegalArgumentException) {
                return PairingResult.Error("Malformed Windows public key base64")
            }

            // TETH-003 FIX 1: Cryptographically bind TLS peer certificate to application-level SPKI
            val peerCert = transport.getPeerCertificate()
                ?: return PairingResult.Error("No TLS peer certificate available on transport")
            val tlsPubKeyBytes = peerCert.publicKey.encoded
            if (!MessageDigest.isEqual(tlsPubKeyBytes, winPubKeyBytes)) {
                Log.e(TAG, "SECURITY ALERT: TLS certificate public key does not match application-layer Windows public key!")
                return PairingResult.Error("TLS certificate identity mismatch with application handshake SPKI")
            }

            val winFingerprint = securityEngine.computePublicKeyFingerprint(winPubKeyBytes)
            val safeName = sanitizeLog(winName)
            val safeDevId = sanitizeLog(winDeviceId)
            val safeFp = sanitizeLog(winFingerprint)
            val safeStatus = sanitizeLog(pairingStatus)
            Log.i(TAG, "Received HANDSHAKE_RESPONSE from $safeName ($safeDevId), FP=$safeFp, status=$safeStatus")

            val transcriptHash = computeSha512(
                initJsonStr.toByteArray(StandardCharsets.UTF_8),
                respBytes,
            )

            when (pairingStatus) {
                "PAIRED", "PAIRING_ACCEPTED" -> {
                    // Fail closed if device has no pinned key locally (TETH-003 FIX 2)
                    if (pinnedKeyBytes == null) {
                        Log.e(TAG, "SECURITY ALERT: Windows host reported PAIRED status, but device has no pinned key locally. Refusing auto-pinning.")
                        return PairingResult.Error("Windows host claims paired status, but no trusted key is pinned locally. Full interactive pairing required.")
                    }

                    if (!MessageDigest.isEqual(winPubKeyBytes, pinnedKeyBytes)) {
                        Log.e(TAG, "SECURITY ALERT: Windows identity key mismatch! Presented: $winFingerprint, Pinned: $pinnedFingerprint")
                        return PairingResult.KeyMismatch(
                            presentedFingerprint = winFingerprint,
                            pinnedFingerprint = pinnedFingerprint,
                        )
                    }

                    val serverNonceB64 = respJson.optString("serverNonce", "")
                    if (serverNonceB64.isBlank()) {
                        return PairingResult.Error("Windows host did not provide serverNonce challenge")
                    }
                    val serverNonce = Base64.decode(serverNonceB64, Base64.NO_WRAP)

                    val transcript = buildHandshakeTranscript(
                        serverNonce,
                        clientNonce,
                        winPubKeyBase64,
                        phonePubKeyBase64,
                    )

                    val signature = securityEngine.signWithIdentityKey(transcript)
                    val signatureBase64 = Base64.encodeToString(signature, Base64.NO_WRAP)

                    val proofJson = JSONObject().apply {
                        put("type", "HANDSHAKE_PROOF")
                        put("signature", signatureBase64)
                        put("clientNonce", Base64.encodeToString(clientNonce, Base64.NO_WRAP))
                    }
                    Log.i(TAG, "Transmitting HANDSHAKE_PROOF cryptographic challenge response...")
                    transport.sendFrame(proofJson.toString().toByteArray(StandardCharsets.UTF_8))

                    val verifiedBytes = try { transport.readFrame() } catch (e: Exception) { null }
                    if (verifiedBytes == null) {
                        return PairingResult.Error("Windows host closed connection during HANDSHAKE_PROOF verification")
                    }
                    val verifiedJson = JSONObject(String(verifiedBytes, StandardCharsets.UTF_8))
                    if (verifiedJson.optString("type") != "HANDSHAKE_VERIFIED" ||
                        verifiedJson.optString("status") != "OK") {
                        return PairingResult.Error("Windows host rejected HANDSHAKE_PROOF")
                    }

                    Log.i(TAG, "Cryptographic proof-of-possession verified against pinned Windows key!")
                    return PairingResult.Authenticated(
                        peerDeviceId = winDeviceId,
                        peerFingerprint = winFingerprint,
                        peerCapabilities = winCapabilities,
                        peerOs = os,
                    )
                }

                "PAIRING_PENDING" -> {
                    val reqId = respJson.optString("requestId", "REQ_UNKNOWN")
                    val safeReqId = sanitizeLog(reqId)
                    Log.i(TAG, "Windows host returned PAIRING_PENDING (reqId=$safeReqId). PIN entry required.")
                    return PairingResult.PairingPending(
                        requestId = reqId,
                        peerDeviceId = winDeviceId,
                        peerFingerprint = winFingerprint,
                        peerName = winName,
                        winEcPubKeyBytes = winPubKeyBytes,
                        transcriptHash = transcriptHash,
                    )
                }

                "PAIRING_DENIED" -> {
                    Log.w(TAG, "Pairing request rejected by Windows host.")
                    return PairingResult.PairingDenied("Pairing request rejected on Windows PC")
                }

                else -> {
                    return PairingResult.Error("Unrecognized handshake status from Windows host: $safeStatus")
                }
            }

        } catch (e: Exception) {
            Log.e(TAG, "Handshake execution error: ${e.message}", e)
            return PairingResult.Error("Handshake error: ${e.message}")
        }
    }

    fun finalizePairing(
        transport: TetherTransport,
        requestId: String,
        userEnteredPin: String,
        winEcPubKeyBytes: ByteArray?,
        transcriptHash: ByteArray,
    ): PairingResult {
        try {
            if ((winEcPubKeyBytes == null) || winEcPubKeyBytes.isEmpty()) {
                return PairingResult.Error("Windows public key missing for pairing confirmation")
            }

            // TETH-003 FIX 3: Bind TLS certificate to pairing identity key during finalization
            val peerCert = transport.getPeerCertificate()
                ?: return PairingResult.Error("No active TLS peer certificate to verify against pairing key")
            val tlsPubKeyBytes = peerCert.publicKey.encoded
            if (!MessageDigest.isEqual(tlsPubKeyBytes, winEcPubKeyBytes)) {
                Log.e(TAG, "SECURITY ALERT: TLS certificate public key does not match Windows pairing identity key!")
                return PairingResult.Error("TLS certificate mismatch with Windows pairing identity")
            }

            val phonePubKeyBytes = securityEngine.getPublicKeyBytes()
            val reqIdBytes = requestId.toByteArray(StandardCharsets.UTF_8)

            // 1. Derive the PIN-bound authentication key with PBKDF2 so an offline
            // 6-digit PIN guess is expensive even if the pairing transcript leaks.
            val saltStream = java.io.ByteArrayOutputStream()
            saltStream.write("TETHER-PAIRING-v3".toByteArray(StandardCharsets.UTF_8))
            saltStream.write(transcriptHash)
            saltStream.write(reqIdBytes)
            saltStream.write(winEcPubKeyBytes)
            saltStream.write(phonePubKeyBytes)
            val pbkdfSpec = javax.crypto.spec.PBEKeySpec(
                userEnteredPin.trim().toCharArray(),
                saltStream.toByteArray(),
                200_000,
                256,
            )
            val authKey = try {
                javax.crypto.SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256")
                    .generateSecret(pbkdfSpec)
                    .encoded
            } finally {
                pbkdfSpec.clearPassword()
            }

            // 2. Sign authentication token using Android Keystore private key
            val signature = securityEngine.signWithIdentityKey(authKey)

            // 3. Package: len(authKey) || authKey || len(signature) || signature
            val proofBuffer = ByteBuffer.allocate(4 + authKey.size + 4 + signature.size).order(ByteOrder.BIG_ENDIAN)
            proofBuffer.putInt(authKey.size)
            proofBuffer.put(authKey)
            proofBuffer.putInt(signature.size)
            proofBuffer.put(signature)

            val phoneProofBase64 = Base64.encodeToString(proofBuffer.array(), Base64.NO_WRAP)

            val confirmedJson = JSONObject().apply {
                put("type", "PAIRING_CONFIRMED")
                put("requestId", requestId)
                put("proof", phoneProofBase64)
            }
            val safeReqId = sanitizeLog(requestId)
            Log.i(TAG, "Sending PAIRING_CONFIRMED frame for requestId=$safeReqId...")
            transport.sendFrame(confirmedJson.toString().toByteArray(StandardCharsets.UTF_8))

            val completeBytes = transport.readFrame() ?: return PairingResult.Error("No PAIRING_COMPLETE response from Windows")
            val completeJson = JSONObject(String(completeBytes, StandardCharsets.UTF_8))
            val type = completeJson.optString("type", "")
            val status = completeJson.optString("status", "")

            if (type == "PAIRING_INVALID_PIN" || status == "INVALID_PIN") {
                val remaining = completeJson.optInt("remainingAttempts", 0)
                val msg = completeJson.optString("message", "Incorrect PIN. $remaining attempt(s) remaining.")
                return PairingResult.InvalidPin(remaining, msg)
            }

            if (status != "OK" && status != "PAIRING_COMPLETE") {
                return PairingResult.Error("Pairing complete rejected by Windows with status: $status")
            }

            // TETH-003 FIX 4: Require mutual server proof and fail closed if missing or invalid
            val winProofBase64 = completeJson.optString("proof", "")
            if (winProofBase64.isBlank()) {
                Log.e(TAG, "SECURITY ALERT: Windows host omitted mutual pairing proof in PAIRING_COMPLETE frame!")
                return PairingResult.Error("Windows host did not provide required mutual pairing proof")
            }

            val serverMac = Mac.getInstance("HmacSHA256").apply {
                init(SecretKeySpec(authKey, "HmacSHA256"))
            }
            serverMac.update("SERVER-OK".toByteArray(StandardCharsets.UTF_8))
            serverMac.update(authKey)
            serverMac.update(winEcPubKeyBytes)
            serverMac.update(phonePubKeyBytes)
            val expectedWinProof = serverMac.doFinal()

            val presentedWinProof = try {
                Base64.decode(winProofBase64, Base64.NO_WRAP)
            } catch (_: IllegalArgumentException) {
                return PairingResult.Error("Malformed Windows proof encoding")
            }

            if (!MessageDigest.isEqual(expectedWinProof, presentedWinProof)) {
                Log.e(TAG, "SECURITY ALERT: Windows pairing proof mismatch. Possible MITM or incorrect PIN.")
                return PairingResult.Error("Windows proof verification failed: invalid server proof")
            }

            // TETH-003 FIX 5: Fail closed if persistent storage verification fails
            val storeSuccess = securityEngine.storePinnedKeySecurely(context, winEcPubKeyBytes)
            if (!storeSuccess) {
                Log.e(TAG, "SECURITY ALERT: Failed to securely persist and verify pinned Windows key!")
                return PairingResult.Error("Failed to store trusted Windows identity key securely on device")
            }

            Log.i(TAG, "Successfully pinned Windows public key after dual PIN + ECDSA confirmation!")

            val winFp = securityEngine.computePublicKeyFingerprint(winEcPubKeyBytes)
            val winCaps = completeJson.optString("capabilities", "")

            val hostOs = completeJson.optString("os", "windows").lowercase(java.util.Locale.US)
            val peerDevId = if (hostOs == "linux") "LINUX_HOST" else "WINDOWS_HOST"

            return PairingResult.Authenticated(
                peerDeviceId = peerDevId,
                peerFingerprint = winFp,
                peerCapabilities = winCaps,
                peerOs = hostOs,
            )

        } catch (e: Exception) {
            Log.e(TAG, "Error during finalizePairing: ${e.message}", e)
            return PairingResult.Error("Failed finalizing pairing: ${e.message}")
        }
    }
}