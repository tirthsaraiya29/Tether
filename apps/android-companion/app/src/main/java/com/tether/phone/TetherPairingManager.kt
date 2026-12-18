package com.tether.phone

import android.content.Context
import android.os.Build
import android.util.Base64
import android.util.Log
import org.bouncycastle.crypto.agreement.jpake.JPAKEParticipant
import org.bouncycastle.crypto.agreement.jpake.JPAKEPrimeOrderGroups
import org.bouncycastle.crypto.agreement.jpake.JPAKERound1Payload
import org.bouncycastle.crypto.agreement.jpake.JPAKERound2Payload
import org.bouncycastle.crypto.agreement.jpake.JPAKERound3Payload
import org.bouncycastle.util.BigIntegers
import org.json.JSONArray
import org.json.JSONObject
import java.math.BigInteger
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
        val attestationSecurityLevel: String = "",
        val attestationVerifiedAtMs: Long = 0L,
    ) : PairingResult()

    data class PairingPending(
        val requestId: String,
        val peerDeviceId: String,
        val peerFingerprint: String,
        val peerName: String,
        val winEcPubKeyBytes: ByteArray?,
        val winPqcPubKeyBytes: ByteArray?,
        val transcriptHash: ByteArray,
        val pakeRound1Json: String,
    ) : PairingResult() {
        override fun equals(other: Any?): Boolean {
            if (this === other) return true
            if (other !is PairingPending) return false
            return (requestId == other.requestId) &&
                    (peerDeviceId == other.peerDeviceId) &&
                    (peerFingerprint == other.peerFingerprint) &&
                    (peerName == other.peerName) &&
                    ((winPqcPubKeyBytes == null && other.winPqcPubKeyBytes == null) ||
                        (winPqcPubKeyBytes != null && other.winPqcPubKeyBytes != null &&
                            winPqcPubKeyBytes.contentEquals(other.winPqcPubKeyBytes))) &&
                    transcriptHash.contentEquals(other.transcriptHash)
        }

        override fun hashCode(): Int {
            var result = requestId.hashCode()
            result = (31 * result) + peerDeviceId.hashCode()
            result = (31 * result) + peerFingerprint.hashCode()
            result = (31 * result) + peerName.hashCode()
            result = (31 * result) + (winPqcPubKeyBytes?.contentHashCode() ?: 0)
            result = (31 * result) + transcriptHash.contentHashCode()
            return result
        }
    }

    data class PairingDenied(val reason: String) : PairingResult()
    data class KeyMismatch(val presentedFingerprint: String, val pinnedFingerprint: String) : PairingResult()
    data class InvalidPin(
        val remainingAttempts: Int,
        val message: String,
        val retryPakeRound1Json: String? = null,
    ) : PairingResult()
    data class Error(val message: String) : PairingResult()
}

class TetherPairingManager(
    private val context: Context,
    private val securityEngine: ProductionSecurityEngine,
) {
    @Volatile
    private var pendingHybridCipher: HybridSessionCipher? = null


    companion object {
        private const val TAG = "TetherPairingManager"
        const val PROTOCOL_VERSION = "3.0"
        const val JPAKE_PROTOCOL_VERSION = "JPAKE-v1"
        private const val AUTH_KEY_DOMAIN = "TETHER-PAIRING-JPAKE-v5-CNSA2-MLKEM1024-MLDSA87"

        fun sanitizeLog(input: String?): String {
            if (input == null) return "null"
            return input
                .replace("\r", "\\r")
                .replace("\n", "\\n")
                .replace("\t", "\\t")
                .filter { character ->
                    val type = Character.getType(character)
                    !Character.isISOControl(character) &&
                        type != Character.FORMAT.toInt() &&
                        type != Character.LINE_SEPARATOR.toInt() &&
                        type != Character.PARAGRAPH_SEPARATOR.toInt()
                }
                .take(256)
        }

        internal fun awaitPairingCommitResult(
            transport: TetherTransport,
            requestId: String,
            maxFrames: Int = 5,
        ): String? {
            var commitJson: JSONObject? = null
            for (attempt in 0 until maxFrames) {
                val commitBytes = try {
                    transport.readFrame()
                } catch (e: Exception) {
                    return "Connection error while confirming pairing commit: ${sanitizeLog(e.message)}"
                } ?: return "The host closed the connection before confirming the pairing commit."

                val candidate = try {
                    JSONObject(String(commitBytes, StandardCharsets.UTF_8))
                } catch (_: Exception) {
                    return "The host returned malformed JSON while confirming pairing commit."
                }

                if (candidate.optString("type") == "PAIRING_COMMIT_RESULT") {
                    commitJson = candidate
                    break
                }
                Log.d(TAG, "Ignoring non-commit frame '${sanitizeLog(candidate.optString("type"))}' while awaiting PAIRING_COMMIT_RESULT.")
            }

            val finalCommit = commitJson
                ?: return "The host did not send a PAIRING_COMMIT_RESULT frame."
            if (finalCommit.optString("requestId") != requestId ||
                !finalCommit.optBoolean("success", false)) {
                val reason = sanitizeLog(finalCommit.optString("reason", "unknown"))
                Log.e(TAG, "PAIRING_COMMIT_RESULT rejected: reqId=${sanitizeLog(finalCommit.optString("requestId"))} (expected ${sanitizeLog(requestId)}), success=${finalCommit.optBoolean("success", false)}, reason=$reason")
                return "The host did not commit the verified pairing ($reason)."
            }
            return null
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
            val phonePqcPublicKeyBytes = securityEngine.getPqcIdentityPublicKeyBytes(context)
            val phonePqcPublicKeyBase64 = Base64.encodeToString(phonePqcPublicKeyBytes, Base64.NO_WRAP)

            val pinnedResult = securityEngine.getPinnedKeyResult(context)
            val pinnedKeyBytes = when (pinnedResult) {
                is PinnedKeyResult.Present -> pinnedResult.keyBytes
                is PinnedKeyResult.Corrupted -> {
                    Log.e(TAG, "SECURITY ALERT: Stored pinned key is corrupted or inaccessible!")
                    return PairingResult.Error("Stored trusted key is corrupted or inaccessible. Full interactive re-pairing required.")
                }
                is PinnedKeyResult.Unprovisioned -> null
            }

            val pinnedPqcKeyBytes = securityEngine.getPinnedPqcKey(context)
            val pinnedFingerprint = securityEngine.computePublicKeyFingerprint(pinnedKeyBytes)
            val isAlreadyPinned = ((pinnedKeyBytes != null) && pinnedKeyBytes.isNotEmpty() &&
                (pinnedPqcKeyBytes != null) && pinnedPqcKeyBytes.isNotEmpty())

            val clientNonce = ByteArray(32).also { SecureRandom().nextBytes(it) }
            val hybridKem = HybridKemClient()
            pendingHybridCipher?.close()
            pendingHybridCipher = null

            val initJson = JSONObject().apply {
                put("type", "HANDSHAKE_INIT")
                put("version", PROTOCOL_VERSION)
                put("deviceId", phoneFingerprint)
                put("deviceName", Build.MODEL)
                put("publicKey", phonePubKeyBase64)
                put("pqcPublicKey", phonePqcPublicKeyBase64)
                put("nonce", Base64.encodeToString(clientNonce, Base64.NO_WRAP))
                put("isPairingRequested", isUserInitiatedPairing || !isAlreadyPinned)
                put("capabilities", "FILES,NOTIFICATIONS,MEDIA,LOCK,APP_LAUNCH,INPUT,TERMINAL,POWER_ELEVATED,WINDOWS_ADMIN,LINUX_ADMIN,APP_MANAGEMENT")
                put("capabilityVersion", TetherCapability.MODEL_VERSION)
                put("pake", JPAKE_PROTOCOL_VERSION)
                put("hybridX25519Pub", hybridKem.x25519PublicKeyBase64)
                put("hybridMlKem1024Pub", hybridKem.mlKem1024PublicKeyBase64)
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

            if (pairingStatus == "PAIRING_DENIED") {
                return PairingResult.PairingDenied(respJson.optString("reason", "Pairing was denied by the host."))
            }
            if (winPubKeyBase64.isBlank()) {
                return PairingResult.Error("Host returned empty transport public key")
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

            val hostPqcPublicKeyBytes = try {
                Base64.decode(respJson.optString("pqcPublicKey", ""), Base64.NO_WRAP)
            } catch (_: IllegalArgumentException) {
                return PairingResult.Error("Host ML-DSA-87 public key is malformed")
            }
            if (!MlDsa87Identity.isValidPublicKey(hostPqcPublicKeyBytes)) {
                return PairingResult.Error("Host did not provide a valid ML-DSA-87 identity key")
            }
            val hostPqcSignature = try {
                Base64.decode(respJson.optString("pqcSignature", ""), Base64.NO_WRAP)
            } catch (_: IllegalArgumentException) {
                return PairingResult.Error("Host ML-DSA-87 signature is malformed")
            }
            val serverNonce = try {
                Base64.decode(respJson.optString("serverNonce", ""), Base64.NO_WRAP)
            } catch (_: IllegalArgumentException) {
                return PairingResult.Error("Host server nonce is malformed")
            }
            if (serverNonce.size != 32 || hostPqcSignature.size != MlDsa87Identity.SIGNATURE_SIZE) {
                return PairingResult.Error("Host omitted mandatory PQ authentication material")
            }
            if (pairingStatus == "PAIRED" || pairingStatus == "PAIRING_ACCEPTED") {
                if (pinnedPqcKeyBytes == null || !MessageDigest.isEqual(hostPqcPublicKeyBytes, pinnedPqcKeyBytes)) {
                    return PairingResult.Error("Host ML-DSA-87 identity does not match the locally pinned key. Interactive re-pairing required.")
                }
            }

            var localHybridCipher: HybridSessionCipher? = null
            if (!respJson.optBoolean("pqc", false)) {
                hybridKem.zeroize()
                return PairingResult.Error("Host does not support mandatory X25519 + ML-KEM-1024 hybrid key establishment")
            }
            val serverXPub = respJson.optString("hybridX25519Pub", "")
            val mlKemCt = respJson.optString("hybridMlKem1024Ct", "")
            if (serverXPub.isBlank() || mlKemCt.isBlank()) {
                hybridKem.zeroize()
                return PairingResult.Error("Host advertised hybrid KEM but omitted its parameters")
            }
            val serverXPubBytes = try { Base64.decode(serverXPub, Base64.NO_WRAP) }
                catch (_: IllegalArgumentException) { return PairingResult.Error("Malformed server X25519 public key") }
            val mlKemCtBytes = try { Base64.decode(mlKemCt, Base64.NO_WRAP) }
                catch (_: IllegalArgumentException) { return PairingResult.Error("Malformed ML-KEM-1024 ciphertext") }
            val requestIdForTranscript = if (pairingStatus == "PAIRING_PENDING") respJson.optString("requestId", "") else ""
            val pqcTranscript = try {
                PqcHandshakeTranscript.build(
                    if (pairingStatus == "PAIRING_PENDING") "pairing" else "reconnect",
                    clientNonce, serverNonce, hostPqcPublicKeyBytes, phonePqcPublicKeyBytes,
                    winPubKeyBytes, phonePubKeyBytes, serverXPubBytes, mlKemCtBytes,
                    requestIdForTranscript,
                )
            } catch (e: Exception) {
                return PairingResult.Error("Host PQ handshake transcript is invalid")
            }
            if (!MlDsa87Identity.verify(hostPqcPublicKeyBytes, pqcTranscript, hostPqcSignature)) {
                pqcTranscript.fill(0)
                return PairingResult.Error("Host ML-DSA-87 handshake authentication failed")
            }

            val winFingerprint = securityEngine.computePublicKeyFingerprint(winPubKeyBytes)
            val safeName = sanitizeLog(winName)
            val safeDevId = sanitizeLog(winDeviceId)
            val safeFp = sanitizeLog(winFingerprint)
            val safeStatus = sanitizeLog(pairingStatus)
            Log.i(TAG, "Received HANDSHAKE_RESPONSE from $safeName ($safeDevId), FP=$safeFp, status=$safeStatus")

            localHybridCipher = hybridKem.decapsulateAndDerive(
                serverXPub, mlKemCt, winPubKeyBytes, phonePubKeyBytes
            )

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

                    val transcript = buildHandshakeTranscript(
                        serverNonce,
                        clientNonce,
                        winPubKeyBase64,
                        phonePubKeyBase64,
                    )

                    val signature = securityEngine.signWithIdentityKey(transcript)
                    val signatureBase64 = Base64.encodeToString(signature, Base64.NO_WRAP)
                    val pqcSignature = securityEngine.signWithPqcIdentityKey(context, pqcTranscript)
                    val pqcSignatureBase64 = Base64.encodeToString(pqcSignature, Base64.NO_WRAP)

                    val proofJson = JSONObject().apply {
                        put("type", "HANDSHAKE_PROOF")
                        put("signature", signatureBase64)
                        put("pqcSignature", pqcSignatureBase64)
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

                    localHybridCipher?.let {
                        transport.enableHybridSessionCipher(it)
                        localHybridCipher = null
                    }
                    val attestationOutcome = performRemoteAttestation(transport, phonePubKeyBytes)
                    if (attestationOutcome.error != null) {
                        Log.e(TAG, "Remote hardware attestation was rejected; sensitive session access is denied.")
                        return PairingResult.Error(attestationOutcome.error)
                    }
                    java.util.Arrays.fill(clientNonce, 0.toByte())
                    java.util.Arrays.fill(serverNonce, 0.toByte())
                    java.util.Arrays.fill(pqcTranscript, 0.toByte())
                    java.util.Arrays.fill(hostPqcSignature, 0.toByte())
                    java.util.Arrays.fill(pqcSignature, 0.toByte())
                    Log.i(TAG, "ECDSA transport proof and pinned ML-DSA-87 identity proof verified.")
                    return PairingResult.Authenticated(
                        peerDeviceId = winDeviceId,
                        peerFingerprint = winFingerprint,
                        peerCapabilities = winCapabilities,
                        peerOs = os,
                        attestationSecurityLevel = attestationOutcome.securityLevel,
                        attestationVerifiedAtMs = System.currentTimeMillis(),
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
                        Log.e(TAG, "SECURITY ALERT: Host did not offer the required PAKE protocol. Refusing insecure downgrade.")
                        return PairingResult.Error(
                            "This host does not support secure PAKE pairing. Update the Tether app on your PC and try again."
                        )
                    }

                    pendingHybridCipher = localHybridCipher
                    localHybridCipher = null
                    java.util.Arrays.fill(clientNonce, 0.toByte())
                    java.util.Arrays.fill(serverNonce, 0.toByte())
                    java.util.Arrays.fill(pqcTranscript, 0.toByte())
                    java.util.Arrays.fill(hostPqcSignature, 0.toByte())
                    Log.i(TAG, "Windows host returned PAIRING_PENDING/$JPAKE_PROTOCOL_VERSION (reqId=$safeReqId). PIN entry required.")
                    return PairingResult.PairingPending(
                        requestId = reqId,
                        peerDeviceId = winDeviceId,
                        peerFingerprint = winFingerprint,
                        peerName = winName,
                        winEcPubKeyBytes = winPubKeyBytes,
                        winPqcPubKeyBytes = hostPqcPublicKeyBytes,
                        transcriptHash = transcriptHash,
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

                else -> {
                    return PairingResult.Error("Unrecognized handshake status from Windows host: $safeStatus")
                }
            }

        } catch (e: Exception) {
            Log.e(TAG, "Handshake execution failed; sensitive details omitted.")
            return PairingResult.Error("Secure handshake failed. Check that both devices are updated and try again.")
        }
    }

    /**
     * Completes pairing with a J-PAKE (RFC 8236) exchange using the user-entered PIN.
     * The PIN is never sent and never appears in the transcript; it is only used as the PAKE
     * password, so a captured transcript cannot be brute-forced offline.
     */
    fun finalizePairing(
        context: Context,
        transport: TetherTransport,
        requestId: String,
        userEnteredPin: String,
        winEcPubKeyBytes: ByteArray?,
        winPqcPubKeyBytes: ByteArray?,
        transcriptHash: ByteArray,
        pakeRound1Json: String,
    ): PairingResult {
        var pinChars: CharArray? = null
        try {
            if ((winEcPubKeyBytes == null) || winEcPubKeyBytes.isEmpty() ||
                (winPqcPubKeyBytes == null) || !MlDsa87Identity.isValidPublicKey(winPqcPubKeyBytes)) {
                return PairingResult.Error("Host transport or ML-DSA-87 identity key is missing for pairing confirmation")
            }

            // Bind the TLS peer certificate to the pairing identity key.
            val peerCert = transport.getPeerCertificate()
                ?: return PairingResult.Error("No active TLS peer certificate to verify against pairing key")
            val tlsPubKeyBytes = peerCert.publicKey.encoded
            if (!MessageDigest.isEqual(tlsPubKeyBytes, winEcPubKeyBytes)) {
                Log.e(TAG, "SECURITY ALERT: TLS certificate public key does not match Windows pairing identity key!")
                return PairingResult.Error("TLS certificate mismatch with Windows pairing identity")
            }

            val phonePubKeyBytes = securityEngine.getPublicKeyBytes()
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
                    val remaining = round2Response.optInt("remainingAttempts", 0)
                    return PairingResult.InvalidPin(
                        remainingAttempts = remaining,
                        message = round2Response.optString("message", "Incorrect PIN. $remaining attempt(s) remaining."),
                        retryPakeRound1Json = retryElement?.toString(),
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
                var pqcSignatureBase64 = ""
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
                    pqcSignatureBase64 = Base64.encodeToString(
                        securityEngine.signWithPqcIdentityKey(context, authKey),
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
                        put("pqcSignature", pqcSignatureBase64)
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
                    val remaining = completeJson.optInt("remainingAttempts", 0)
                    return PairingResult.InvalidPin(
                        remainingAttempts = remaining,
                        message = completeJson.optString("message", "Incorrect PIN. $remaining attempt(s) remaining."),
                        retryPakeRound1Json = retryElement?.toString(),
                    )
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

                val hostPqcProof = try {
                    Base64.decode(completeJson.optString("pqcSignature", ""), Base64.NO_WRAP)
                } catch (_: IllegalArgumentException) {
                    return PairingResult.Error("Malformed host ML-DSA-87 proof encoding")
                }
                if (!MlDsa87Identity.verify(winPqcPubKeyBytes, confirmedAuthKey, hostPqcProof)) {
                    hostPqcProof.fill(0)
                    return PairingResult.Error("Host ML-DSA-87 mutual pairing proof verification failed")
                }
                hostPqcProof.fill(0)

                pendingHybridCipher?.let {
                    transport.enableHybridSessionCipher(it)
                    pendingHybridCipher = null
                }
                val attestationOutcome = performRemoteAttestation(transport, phonePubKeyBytes)
                if (attestationOutcome.error != null) {
                    Log.e(TAG, "Remote hardware attestation was rejected before pairing commit; sensitive session access is denied.")
                    return PairingResult.Error(attestationOutcome.error)
                }

                // Persist both mutually authenticated host identities before the final commit.
                val storeSuccess = securityEngine.storePinnedKeySecurely(context, winEcPubKeyBytes)
                if (!storeSuccess) {
                    Log.e(TAG, "SECURITY ALERT: Failed to securely persist and verify pinned Windows key!")
                    return PairingResult.Error("Failed to store trusted Windows identity key securely on device")
                }
                if (!securityEngine.storePinnedPqcKeySecurely(context, winPqcPubKeyBytes)) {
                    return PairingResult.Error("Failed to securely store the trusted host ML-DSA-87 identity key")
                }

                val commitAck = JSONObject().apply {
                    put("type", "PAIRING_COMMIT_ACK")
                    put("requestId", requestId)
                }
                transport.sendFrame(commitAck.toString().toByteArray(StandardCharsets.UTF_8))
                val commitError = awaitPairingCommitResult(transport, requestId)
                if (commitError != null) {
                    securityEngine.clearPinnedKey(context)
                    return PairingResult.Error(commitError)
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
                    attestationSecurityLevel = attestationOutcome.securityLevel,
                    attestationVerifiedAtMs = System.currentTimeMillis(),
                )
            }
        } catch (e: Exception) {
            Log.e(TAG, "Pairing finalization failed; sensitive details omitted.")
            return PairingResult.Error("Secure pairing finalization failed. Please retry pairing.")
        } finally {
            pinChars?.fill('\u0000')
        }
    }

    private data class AttestationOutcome(val error: String?, val securityLevel: String = "")

    /**
     * Performs mandatory server-issued Android hardware attestation after the hybrid
     * application channel is active. Missing challenges, unsupported StrongBox, malformed
     * responses, or server rejection are hard authentication failures.
     */
    private fun performRemoteAttestation(
        transport: TetherTransport,
        deviceIdentitySpkiDer: ByteArray,
    ): AttestationOutcome {
        var challenge: ByteArray? = null
        val requestId = java.util.UUID.randomUUID().toString()
        return try {
            val request = JSONObject().apply {
                put("type", "ATTESTATION_CHALLENGE_REQUEST")
                put("requestId", requestId)
            }
            transport.sendFrame(request.toString().toByteArray(StandardCharsets.UTF_8))

            val challengeBytes = transport.readFrame()
                ?: return AttestationOutcome("The host closed the connection before issuing an attestation challenge.")
            val challengeJson = JSONObject(String(challengeBytes, StandardCharsets.UTF_8))
            if (challengeJson.optString("type") != "ATTESTATION_CHALLENGE" ||
                challengeJson.optString("requestId") != requestId ||
                !challengeJson.optBoolean("success", false)) {
                return AttestationOutcome("The host did not issue a valid Android attestation challenge.")
            }

            val issuedChallenge = try {
                Base64.decode(challengeJson.optString("challenge", ""), Base64.NO_WRAP)
            } catch (_: IllegalArgumentException) {
                return AttestationOutcome("The host supplied a malformed Android attestation challenge.")
            }
            challenge = issuedChallenge
            if (issuedChallenge.size != 32) {
                return AttestationOutcome("The host supplied an invalid-length Android attestation challenge.")
            }

            val response = try {
                val evidence = AndroidKeyAttestation.generateAttestationEvidence(issuedChallenge, deviceIdentitySpkiDer)
                JSONObject().apply {
                    put("type", "ATTESTATION_RESPONSE")
                    put("requestId", requestId)
                    put("appId", BuildConfig.APPLICATION_ID)
                    put("challenge", Base64.encodeToString(issuedChallenge, Base64.NO_WRAP))
                    put("signature", evidence.challengeSignatureBase64)
                    put("certificateChain", JSONArray().apply {
                        evidence.certificateChainBase64.forEach { put(it) }
                    })
                }
            } catch (attestEx: Exception) {
                if (!BuildConfig.DEBUG) {
                    throw attestEx
                }
                Log.w(TAG, "[DEV BUILD] Hardware key attestation unavailable (${attestEx.message}); using development identity-key attestation bypass.")
                val devSig = securityEngine.signWithIdentityKey(issuedChallenge)
                JSONObject().apply {
                    put("type", "ATTESTATION_RESPONSE")
                    put("requestId", requestId)
                    put("devAttestationBypass", true)
                    put("appId", BuildConfig.APPLICATION_ID)
                    put("challenge", Base64.encodeToString(issuedChallenge, Base64.NO_WRAP))
                    put("signature", Base64.encodeToString(devSig, Base64.NO_WRAP))
                }
            }
            transport.sendFrame(response.toString().toByteArray(StandardCharsets.UTF_8))

            val resultBytes = transport.readFrame()
                ?: return AttestationOutcome("The host closed the connection before confirming Android attestation.")
            val resultJson = JSONObject(String(resultBytes, StandardCharsets.UTF_8))
            if (resultJson.optString("type") != "ATTESTATION_RESULT" ||
                resultJson.optString("requestId") != requestId) {
                return AttestationOutcome("The host returned an unexpected Android attestation response.")
            }
            if (!resultJson.optBoolean("success", false)) {
                val reason = sanitizeLog(resultJson.optString("reason", "Attestation verification failed"))
                return AttestationOutcome("Android hardware attestation was rejected by the host: $reason")
            }
            val level = sanitizeLog(resultJson.optString("securityLevel"))
            Log.i(TAG, "Server verified Android hardware attestation ($level).")
            AttestationOutcome(error = null, securityLevel = level)
        } catch (_: Exception) {
            Log.e(TAG, "Android hardware attestation could not be completed; refusing authenticated session.")
            AttestationOutcome("Android hardware attestation could not be completed on this device.")
        } finally {
            challenge?.fill(0)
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
