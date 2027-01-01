package com.tether.phone

import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Test
import java.io.File
import java.nio.charset.StandardCharsets

class ProtocolConformanceVectorTest {
    private fun vectorsDir(): File {
        var dir: File? = File(System.getProperty("user.dir") ?: ".").absoluteFile
        while (dir != null) {
            val candidate = File(dir, "protocol/test-vectors")
            if (candidate.isDirectory) return candidate
            dir = dir.parentFile
        }
        throw IllegalStateException("Could not locate protocol/test-vectors directory.")
    }

    private fun hexToBytes(hex: String): ByteArray {
        if (hex.isEmpty()) return ByteArray(0)
        return ByteArray(hex.length / 2) { i ->
            hex.substring(i * 2, i * 2 + 2).toInt(16).toByte()
        }
    }

    private fun bytesToHex(bytes: ByteArray): String =
        bytes.joinToString("") { "%02x".format(it) }

    @Test
    fun messageVectors_matchProtocolVersionAndDiscoveryDefault() {
        val root = JSONObject(File(vectorsDir(), "messages.json").readText(StandardCharsets.UTF_8))
        val expectedVersion = root.getString("protocolVersion")

        assertEquals(expectedVersion, TetherPairingManager.PROTOCOL_VERSION)
        assertEquals(
            expectedVersion,
            DiscoveredDevice(deviceId = "d", name = "n", hostAddress = "127.0.0.1", port = 37123).protocolVersion
        )

        val rejected = root.getJSONArray("rejectedVersions")
        for (i in 0 until rejected.length()) {
            assertNotEquals(rejected.getString(i), TetherPairingManager.PROTOCOL_VERSION)
        }

        val init = root.getJSONObject("handshakeInit")
        assertEquals("HANDSHAKE_INIT", init.getString("type"))
        assertEquals(expectedVersion, init.getString("version"))
        assertEquals(1, init.getInt("capabilityVersion"))

        val unlock = root.getJSONObject("commandExecuteUnlock")
        assertEquals("COMMAND_EXECUTE", unlock.getString("type"))
        assertEquals("chal-01", unlock.getString("unlockChallenge"))
        assertEquals("proof-01", unlock.getString("unlockProof"))
        assertEquals("pqc-proof-01", unlock.getString("pqcUnlockProof"))
    }

    @Test
    fun handshakeTranscriptVector_matchesCanonicalByteEncoding() {
        val root = JSONObject(File(vectorsDir(), "messages.json").readText(StandardCharsets.UTF_8))
        val tv = root.getJSONObject("handshakeTranscript")

        val serverNonce = hexToBytes(tv.getString("serverNonceHex"))
        val clientNonce = hexToBytes(tv.getString("clientNonceHex"))
        val hostSpki = tv.getString("hostSpkiBase64")
        val phoneSpki = tv.getString("phoneSpkiBase64")
        val expectedHex = tv.getString("expectedTranscriptHex")

        val actual = TetherPairingManager.buildHandshakeTranscript(
            serverNonce = serverNonce,
            clientNonce = clientNonce,
            winPubKeyBase64 = hostSpki,
            phonePubKeyBase64 = phoneSpki,
        )
        assertEquals(expectedHex, bytesToHex(actual))

        val encoded = PqcHandshakeTranscript.encodeCanonicalFields(
            listOf(
                serverNonce,
                clientNonce,
                hostSpki.toByteArray(StandardCharsets.UTF_8),
                phoneSpki.toByteArray(StandardCharsets.UTF_8),
            )
        )
        assertArrayEquals(actual, encoded)
    }

    @Test
    fun pakeVectors_matchCanonicalConstantsAndParticipantIds() {
        val root = JSONObject(File(vectorsDir(), "pake.json").readText(StandardCharsets.UTF_8))

        assertEquals(root.getString("version"), TetherPairingManager.JPAKE_PROTOCOL_VERSION)
        assertEquals(root.getString("authKeyDomain"), TetherPairingManager.AUTH_KEY_DOMAIN)
        assertEquals(
            root.getString("expectedHostParticipantId"),
            "TETHER-HOST:" + root.getString("hostFingerprint")
        )
        assertEquals(
            root.getString("expectedPhoneParticipantId"),
            "TETHER-PHONE:" + root.getString("phoneFingerprint")
        )
    }

    @Test
    fun framingVectors_matchMaxFrameSizeAndLengthPrefixEncoding() {
        val root = JSONObject(File(vectorsDir(), "framing.json").readText(StandardCharsets.UTF_8))
        assertEquals(root.getInt("maxFrameBytes"), TetherTlsTransport.MAX_FRAME_SIZE)

        val vectors = root.getJSONArray("vectors")
        for (i in 0 until vectors.length()) {
            val v = vectors.getJSONObject(i)
            val bytes = hexToBytes(v.getString("frameHex"))
            if (!v.getBoolean("expectNull")) {
                val len = ((bytes[0].toInt() and 0xff) shl 24) or
                    ((bytes[1].toInt() and 0xff) shl 16) or
                    ((bytes[2].toInt() and 0xff) shl 8) or
                    (bytes[3].toInt() and 0xff)
                assertEquals(v.getString("expectedUtf8"), String(bytes, 4, len, StandardCharsets.UTF_8))
            }
        }
    }
}
