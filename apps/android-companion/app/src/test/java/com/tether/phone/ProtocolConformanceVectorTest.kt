package com.tether.phone

import org.json.JSONObject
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

    @Test
    fun messageVectors_matchProtocolVersionAndDiscoveryDefault() {
        val root = JSONObject(File(vectorsDir(), "messages.json").readText(StandardCharsets.UTF_8))
        val expectedVersion = root.getString("protocolVersion")

        assertEquals(expectedVersion, TetherPairingManager.PROTOCOL_VERSION)
        assertEquals(expectedVersion, DiscoveredDevice(deviceId = "d", name = "n", hostAddress = "127.0.0.1", port = 37123).protocolVersion)

        val rejected = root.getJSONArray("rejectedVersions")
        for (i in 0 until rejected.length()) {
            assertNotEquals(rejected.getString(i), TetherPairingManager.PROTOCOL_VERSION)
        }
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
    fun framingVectors_matchMaxFrameSize() {
        val root = JSONObject(File(vectorsDir(), "framing.json").readText(StandardCharsets.UTF_8))
        assertEquals(root.getInt("maxFrameBytes"), TetherTlsTransport.MAX_FRAME_SIZE)
    }
}
