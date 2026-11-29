package com.tether.phone

import android.content.Context
import android.os.Build
import android.util.Base64
import android.util.Log
<<<<<<< HEAD
import org.json.JSONObject
=======
import org.bouncycastle.crypto.agreement.jpake.JPAKEParticipant
import org.bouncycastle.crypto.agreement.jpake.JPAKEPrimeOrderGroups
import org.bouncycastle.crypto.agreement.jpake.JPAKERound1Payload
import org.bouncycastle.crypto.agreement.jpake.JPAKERound2Payload
import org.bouncycastle.crypto.agreement.jpake.JPAKERound3Payload
import org.bouncycastle.util.BigIntegers
import org.json.JSONArray
import org.json.JSONObject
import java.math.BigInteger
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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
<<<<<<< HEAD
=======
        val peerOs: String = "windows",
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    ) : PairingResult()

    data class PairingPending(
        val requestId: String,
        val peerDeviceId: String,
        val peerFingerprint: String,
        val peerName: String,
        val winEcPubKeyBytes: ByteArray?,
        val transcriptHash: ByteArray,
<<<<<<< HEAD
=======
        val pakeRound1Json: String,
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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
<<<<<<< HEAD
=======
        const val JPAKE_PROTOCOL_VERSION = "JPAKE-v1"
        private const val AUTH_KEY_DOMAIN = "TETHER-PAIRING-JPAKE-v4"
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4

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

<<<<<<< HEAD
            val pinnedKeyBytes = securityEngine.getPinnedKeyDecrypted(context)
=======
            val pinnedResult = securityEngine.getPinnedKeyResult(context)
            val pinnedKeyBytes = when (pinnedResult) {
                is PinnedKeyResult.Present -> pinnedResult.keyBytes
                is PinnedKeyResult.Corrupted -> {
                    Log.e(TAG, "SECURITY ALERT: Stored pinned key is corrupted or inaccessible!")
                    return PairingResult.Error("Stored trusted key is corrupted or inaccessible. Full interactive re-pairing required.")
                }
                is PinnedKeyResult.Unprovisioned -> null
            }

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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
<<<<<<< HEAD
                put("capabilities", "CLIPBOARD,FILES,NOTIFICATIONS,MEDIA,TERMINAL,POWER_ELEVATED,WINDOWS_ADMIN,APP_MANAGEMENT,AUTOMATION")
=======
                put("capabilities", "FILES,NOTIFICATIONS,MEDIA,APP_LAUNCH,INPUT,TERMINAL,POWER_ELEVATED,WINDOWS_ADMIN,LINUX_ADMIN,APP_MANAGEMENT")
                put("pake", JPAKE_PROTOCOL_VERSION)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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

<<<<<<< HEAD
            val winDeviceId = respJson.optString("deviceId", "UNKNOWN_WIN")
            val winName = respJson.optString("deviceName", "Windows PC")
=======
            val os = respJson.optString("os", "windows").lowercase(java.util.Locale.US)
            val defaultHostName = if (os == "linux") "Linux Host" else "Windows PC"
            val winDeviceId = respJson.optString("deviceId", if (os == "linux") "LINUX_HOST" else "WINDOWS_HOST")
            val winName = respJson.optString("deviceName", defaultHostName)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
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

<<<<<<< HEAD
            // =========================================================================
            // PATH 1: KNOWN PAIRED DEVICE RECONNECT
            // =========================================================================
            if (isAlreadyPinned) {
                if (!MessageDigest.isEqual(winPubKeyBytes, pinnedKeyBytes)) {
                    Log.e(TAG, "SECURITY ALERT: Windows identity key mismatch! Presented: $winFingerprint, Pinned: $pinnedFingerprint")
                    return PairingResult.KeyMismatch(
                        presentedFingerprint = winFingerprint,
                        pinnedFingerprint = pinnedFingerprint,
                    )
                }

                if (pairingStatus != "PAIRED") {
                    Log.w(TAG, "Windows host returned unexpected status '$safeStatus' for pinned device")
                    return PairingResult.Error("Unexpected status '$safeStatus' from pinned Windows host")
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
                )
            }

            // =========================================================================
            // PATH 2: UNPINNED FIRST-CONTACT / NEW PAIRING (FAIL-CLOSED)
            // =========================================================================
            // TETH-003 FIX 2: Never allow an unpinned device to auto-authenticate on PAIRED status
            if (pairingStatus == "PAIRED" || pairingStatus == "PAIRING_ACCEPTED") {
                Log.e(TAG, "SECURITY ALERT: Windows host reported PAIRED status, but device has no pinned key locally. Refusing auto-pinning.")
                return PairingResult.Error("Windows host claims paired status, but no trusted key is pinned locally. Full interactive pairing required.")
            }

            when (pairingStatus) {
                "PAIRING_PENDING" -> {
                    val reqId = respJson.optString("requestId", "REQ_UNKNOWN")
                    val safeReqId = sanitizeLog(reqId)
                    Log.i(TAG, "Windows host returned PAIRING_PENDING (reqId=$safeReqId). PIN entry required.")
=======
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

                    // A pairing response without the PAKE exchange would expose an
                    // offline-verifiable PIN proof. Refuse the downgrade.
                    val protocol = respJson.optString("pairingProtocol", "")
                    val pakeRound1 = respJson.optJSONObject("pakeRound1")
                    if (protocol != JPAKE_PROTOCOL_VERSION || pakeRound1 == null) {
                        Log.e(TAG, "SECURITY ALERT: Host did not offer $JPAKE_PROTOCOL_VERSION PAKE (got '$protocol'). Refusing insecure downgrade.")
                        return PairingResult.Error(
                            "This host does not support secure PAKE pairing. Update the Tether app on your PC and try again."
                        )
                    }

                    Log.i(TAG, "Windows host returned PAIRING_PENDING/$JPAKE_PROTOCOL_VERSION (reqId=$safeReqId). PIN entry required.")
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                    return PairingResult.PairingPending(
                        requestId = reqId,
                        peerDeviceId = winDeviceId,
                        peerFingerprint = winFingerprint,
                        peerName = winName,
                        winEcPubKeyBytes = winPubKeyBytes,
                        transcriptHash = transcriptHash,
<<<<<<< HEAD
                    )
                }
                "PAIRING_DENIED" -> {
                    Log.w(TAG, "Pairing request rejected by Windows host.")
                    return PairingResult.PairingDenied("Pairing request rejected on Windows PC")
                }
=======
                        pakeRound1Json = pakeRound1.toString(),
                    )
                }

                "PAIRING_DENIED" -> {
                    val reason = respJson.optString("reason", "")
                    Log.w(TAG, "Pairing request rejected by Windows host: ${sanitizeLog(reason)}")
                    return PairingResult.PairingDenied(
                        reason.ifBlank { "Pairing request rejected on Windows PC" }
                    )
                }

>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
                else -> {
                    return PairingResult.Error("Unrecognized handshake status from Windows host: $safeStatus")
                }
            }

        } catch (e: Exception) {
            Log.e(TAG, "Handshake execution error: ${e.message}", e)
            return PairingResult.Error("Handshake error: ${e.message}")
        }
    }

<<<<<<< HEAD
=======
    /**
     * Completes pairing with a J-PAKE (RFC 8236) exchange using the user-entered PIN.
     * The PIN is never sent and never appears in the transcript; it is only used as the PAKE
     * password, so a captured transcript cannot be brute-forced offline.
     */
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    fun finalizePairing(
        transport: TetherTransport,
        requestId: String,
        userEnteredPin: String,
        winEcPubKeyBytes: ByteArray?,
        transcriptHash: ByteArray,
<<<<<<< HEAD
    ): PairingResult {
=======
        pakeRound1Json: String,
    ): PairingResult {
        var pinChars: CharArray? = null
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
        try {
            if ((winEcPubKeyBytes == null) || winEcPubKeyBytes.isEmpty()) {
                return PairingResult.Error("Windows public key missing for pairing confirmation")
            }

<<<<<<< HEAD
            // TETH-003 FIX 3: Bind TLS certificate to pairing identity key during finalization
=======
            // Bind the TLS peer certificate to the pairing identity key.
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
            val peerCert = transport.getPeerCertificate()
                ?: return PairingResult.Error("No active TLS peer certificate to verify against pairing key")
            val tlsPubKeyBytes = peerCert.publicKey.encoded
            if (!MessageDigest.isEqual(tlsPubKeyBytes, winEcPubKeyBytes)) {
                Log.e(TAG, "SECURITY ALERT: TLS certificate public key does not match Windows pairing identity key!")
                return PairingResult.Error("TLS certificate mismatch with Windows pairing identity")
            }

            val phonePubKeyBytes = securityEngine.getPublicKeyBytes()
<<<<<<< HEAD
            val reqIdBytes = requestId.toByteArray(StandardCharsets.UTF_8)
            val pinBytes = userEnteredPin.trim().toByteArray(StandardCharsets.UTF_8)

            // 1. Compute PIN-bound authentication token
            val mac = Mac.getInstance("HmacSHA256").apply {
                init(SecretKeySpec(pinBytes, "HmacSHA256"))
            }
            mac.update("TETHER-PAIRING-v2".toByteArray(StandardCharsets.UTF_8))
            mac.update(transcriptHash)
            mac.update(reqIdBytes)
            mac.update(winEcPubKeyBytes)
            mac.update(phonePubKeyBytes)
            val authKey = mac.doFinal()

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
                init(SecretKeySpec(pinBytes, "HmacSHA256"))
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

            return PairingResult.Authenticated(
                peerDeviceId = "WINDOWS_HOST",
                peerFingerprint = winFp,
                peerCapabilities = winCaps,
            )

        } catch (e: Exception) {
            Log.e(TAG, "Error during finalizePairing: ${e.message}", e)
            return PairingResult.Error("Failed finalizing pairing: ${e.message}")
        }
    }
}
=======
            val phoneFingerprint = securityEngine.computePublicKeyFingerprint(phonePubKeyBytes)
            val phoneParticipantId = "TETHER-PHONE:$phoneFingerprint"

            pinChars = userEnteredPin.trim().toCharArray()
            if (pinChars.isEmpty()) {
                return PairingResult.Error("Pairing PIN is empty")
            }

            var serverRound1Json = pakeRound1Json
            var pakeAttempts = 0

            while (true) {
                pakeAttempts++
                if (pakeAttempts > 4) {
                    Log.w(TAG, "Pairing PAKE retry limit reached.")
                    return PairingResult.Error("Pairing failed after repeated PIN attempts")
                }

                val participant = JPAKEParticipant(
                    phoneParticipantId,
                    pinChars.copyOf(),
                    JPAKEPrimeOrderGroups.NIST_3072,
                )

                val serverRound1 = round1FromJson(JSONObject(serverRound1Json))
                val expectedServerId = "TETHER-WINDOWS:" +
                    securityEngine.computePublicKeyFingerprint(winEcPubKeyBytes)
                if (serverRound1.participantId != expectedServerId) {
                    Log.e(TAG, "SECURITY ALERT: PAKE server participant id does not match the pairing identity.")
                    return PairingResult.Error("PAKE participant identity mismatch")
                }
                val clientRound1 = participant.createRound1PayloadToSend()

                // Send round 1 before validating the server's round 1: the server detects a wrong
                // PIN from our round 1 zero-knowledge proof and answers with a retry challenge.
                val round1Frame = JSONObject().apply {
                    put("type", "PAIRING_PAKE_ROUND1")
                    put("requestId", requestId)
                    put("payload", round1ToJson(clientRound1))
                }
                transport.sendFrame(round1Frame.toString().toByteArray(StandardCharsets.UTF_8))

                val round2Bytes = transport.readFrame()
                    ?: return PairingResult.Error("No PAKE round 2 response from Windows host")
                val round2Response = JSONObject(String(round2Bytes, StandardCharsets.UTF_8))
                val round2Type = round2Response.optString("type", "")

                if (round2Type == "PAIRING_INVALID_PIN") {
                    val retryElement = round2Response.optJSONObject("pakeRound1")
                    if (retryElement != null) {
                        serverRound1Json = retryElement.toString()
                        continue
                    }
                    val remaining = round2Response.optInt("remainingAttempts", 0)
                    return PairingResult.InvalidPin(
                        remaining,
                        round2Response.optString("message", "Incorrect PIN. $remaining attempt(s) remaining."),
                    )
                }

                if (round2Type != "PAIRING_PAKE_ROUND2") {
                    return PairingResult.Error("Unexpected PAKE response: ${sanitizeLog(round2Type)}")
                }

                participant.validateRound1PayloadReceived(serverRound1)
                val clientRound2 = participant.createRound2PayloadToSend()

                val serverRound2 = round2FromJson(round2Response.getJSONObject("payload"))

                // Round 2 binds the PIN. If it does not validate, the PIN is wrong; still send
                // our round 2 so Windows can account the failed attempt and issue a retry.
                var keyingMaterial: BigInteger? = null
                var clientRound3: JPAKERound3Payload? = null
                var authKey: ByteArray? = null
                var signatureBase64 = ""
                try {
                    participant.validateRound2PayloadReceived(serverRound2)
                    val km = participant.calculateKeyingMaterial()
                    keyingMaterial = km
                    clientRound3 = participant.createRound3PayloadToSend(km)
                    authKey = deriveAuthKey(
                        km,
                        transcriptHash,
                        requestId,
                        winEcPubKeyBytes,
                        phonePubKeyBytes,
                    )
                    signatureBase64 = Base64.encodeToString(
                        securityEngine.signWithIdentityKey(authKey),
                        Base64.NO_WRAP,
                    )
                } catch (e: Exception) {
                    Log.w(TAG, "PAKE round 2 did not validate (likely incorrect PIN).")
                }

                val finalFrame = JSONObject().apply {
                    put("type", "PAIRING_PAKE_FINAL")
                    put("requestId", requestId)
                    put("round2", round2ToJson(clientRound2))
                    if (clientRound3 != null) {
                        put("round3", round3ToJson(clientRound3))
                        put("signature", signatureBase64)
                    }
                }
                transport.sendFrame(finalFrame.toString().toByteArray(StandardCharsets.UTF_8))

                val completeBytes = transport.readFrame()
                    ?: return PairingResult.Error("No PAIRING_COMPLETE response from Windows")
                val completeJson = JSONObject(String(completeBytes, StandardCharsets.UTF_8))
                val type = completeJson.optString("type", "")
                val status = completeJson.optString("status", "")

                if (type == "PAIRING_INVALID_PIN" || status == "INVALID_PIN") {
                    val retryElement = completeJson.optJSONObject("pakeRound1")
                    if (retryElement == null) {
                        val remaining = completeJson.optInt("remainingAttempts", 0)
                        return PairingResult.InvalidPin(
                            remaining,
                            completeJson.optString("message", "Incorrect PIN. $remaining attempt(s) remaining."),
                        )
                    }
                    // Same PIN, fresh PAKE exchange: no new PC prompt and no attempt reset.
                    serverRound1Json = retryElement.toString()
                    continue
                }

                if (status != "OK" && status != "PAIRING_COMPLETE") {
                    return PairingResult.Error("Pairing complete rejected by Windows with status: $status")
                }

                val serverRound3Json = completeJson.optJSONObject("round3")
                    ?: return PairingResult.Error("Windows host omitted PAKE key confirmation")
                val confirmedKeyMaterial = keyingMaterial
                    ?: return PairingResult.Error("PAKE key confirmation was not completed")
                val confirmedAuthKey = authKey
                    ?: return PairingResult.Error("PAKE authentication key was not derived")
                participant.validateRound3PayloadReceived(round3FromJson(serverRound3Json), confirmedKeyMaterial)

                // Require the mutual server proof.
                val winProofBase64 = completeJson.optString("proof", "")
                if (winProofBase64.isBlank()) {
                    Log.e(TAG, "SECURITY ALERT: Windows host omitted mutual pairing proof in PAIRING_COMPLETE frame!")
                    return PairingResult.Error("Windows host did not provide required mutual pairing proof")
                }

                val serverMac = Mac.getInstance("HmacSHA256").apply {
                    init(SecretKeySpec(confirmedAuthKey, "HmacSHA256"))
                }
                serverMac.update("SERVER-OK".toByteArray(StandardCharsets.UTF_8))
                serverMac.update(confirmedAuthKey)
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

                val storeSuccess = securityEngine.storePinnedKeySecurely(context, winEcPubKeyBytes)
                if (!storeSuccess) {
                    Log.e(TAG, "SECURITY ALERT: Failed to securely persist and verify pinned Windows key!")
                    return PairingResult.Error("Failed to store trusted Windows identity key securely on device")
                }

                Log.i(TAG, "Successfully pinned Windows public key after $JPAKE_PROTOCOL_VERSION confirmation!")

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
            }
        } catch (e: Exception) {
            Log.e(TAG, "Error during finalizePairing: ${sanitizeLog(e.message)}", e)
            return PairingResult.Error("Failed finalizing pairing: ${e.message}")
        } finally {
            pinChars?.fill('\u0000')
        }
    }

    private fun deriveAuthKey(
        keyingMaterial: BigInteger,
        transcriptHash: ByteArray,
        requestId: String,
        winSpkiDer: ByteArray,
        phoneSpkiDer: ByteArray,
    ): ByteArray {
        val fullKm = BigIntegers.asUnsignedByteArray(keyingMaterial)
        val kmBytes = MessageDigest.getInstance("SHA-256").digest(fullKm)
        val mac = Mac.getInstance("HmacSHA256").apply {
            init(SecretKeySpec(kmBytes, "HmacSHA256"))
        }
        mac.update(AUTH_KEY_DOMAIN.toByteArray(StandardCharsets.UTF_8))
        mac.update(transcriptHash)
        mac.update(requestId.toByteArray(StandardCharsets.UTF_8))
        mac.update(winSpkiDer)
        mac.update(phoneSpkiDer)
        return mac.doFinal()
    }

    private fun encodeBigInteger(value: BigInteger): String =
        Base64.encodeToString(BigIntegers.asUnsignedByteArray(value), Base64.NO_WRAP)

    private fun decodeBigInteger(value: String): BigInteger =
        BigInteger(1, Base64.decode(value, Base64.NO_WRAP))

    private fun encodeProof(proof: Array<BigInteger>): JSONArray =
        JSONArray().apply { for (value in proof) put(encodeBigInteger(value)) }

    private fun decodeProof(array: JSONArray): Array<BigInteger> =
        Array(array.length()) { index -> decodeBigInteger(array.getString(index)) }

    private fun round1ToJson(payload: JPAKERound1Payload): JSONObject = JSONObject().apply {
        put("participantId", payload.participantId)
        put("gx1", encodeBigInteger(payload.gx1))
        put("gx2", encodeBigInteger(payload.gx2))
        put("zkp1", encodeProof(payload.knowledgeProofForX1))
        put("zkp2", encodeProof(payload.knowledgeProofForX2))
    }

    private fun round1FromJson(json: JSONObject): JPAKERound1Payload = JPAKERound1Payload(
        json.getString("participantId"),
        decodeBigInteger(json.getString("gx1")),
        decodeBigInteger(json.getString("gx2")),
        decodeProof(json.getJSONArray("zkp1")),
        decodeProof(json.getJSONArray("zkp2")),
    )

    private fun round2ToJson(payload: JPAKERound2Payload): JSONObject = JSONObject().apply {
        put("participantId", payload.participantId)
        put("a", encodeBigInteger(payload.a))
        put("zkpX2s", encodeProof(payload.knowledgeProofForX2s))
    }

    private fun round2FromJson(json: JSONObject): JPAKERound2Payload = JPAKERound2Payload(
        json.getString("participantId"),
        decodeBigInteger(json.getString("a")),
        decodeProof(json.getJSONArray("zkpX2s")),
    )

    private fun round3ToJson(payload: JPAKERound3Payload): JSONObject = JSONObject().apply {
        put("participantId", payload.participantId)
        // The MAC tag is a signed BigInteger; preserve the two's-complement bytes exactly.
        put("macTag", Base64.encodeToString(payload.macTag.toByteArray(), Base64.NO_WRAP))
    }

    private fun round3FromJson(json: JSONObject): JPAKERound3Payload = JPAKERound3Payload(
        json.getString("participantId"),
        BigInteger(Base64.decode(json.getString("macTag"), Base64.NO_WRAP)),
    )
}
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
