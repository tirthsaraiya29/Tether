package com.tether.phone

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.IOException
import java.net.SocketException
import java.nio.charset.StandardCharsets
import java.security.cert.X509Certificate

class PairingCommitAndProtocolTests {

    private class FakeTransport(
        private val frames: ArrayDeque<Result<ByteArray?>> = ArrayDeque(),
    ) : TetherTransport {
        override val generationId: Long = 1L
        var readCount: Int = 0
            private set

        fun enqueueJson(json: JSONObject) {
            frames.addLast(Result.success(json.toString().toByteArray(StandardCharsets.UTF_8)))
        }

        fun enqueueRaw(bytes: ByteArray?) {
            frames.addLast(Result.success(bytes))
        }

        fun enqueueError(ex: Exception) {
            frames.addLast(Result.failure(ex))
        }

        override fun connect(host: String, port: Int, timeoutMs: Int) {}
        override fun disconnect(reason: String) {}
        override fun isConnected(): Boolean = true
        override fun sendFrame(data: ByteArray) {}
        override fun getPeerCertificate(): X509Certificate? = null
        override fun getPeerIdentityFingerprint(): String? = null

        override fun readFrame(maxSizeBytes: Int): ByteArray? {
            readCount++
            if (frames.isEmpty()) {
                throw IllegalStateException("Unexpected readFrame() call #$readCount when no more frames were enqueued (would block on real socket!)")
            }
            return frames.removeFirst().getOrThrow()
        }
    }

    private fun commitResult(requestId: String, success: Boolean = true, reason: String = "OK") =
        JSONObject().apply {
            put("type", "PAIRING_COMMIT_RESULT")
            put("requestId", requestId)
            put("success", success)
            put("reason", reason)
        }

    private fun nonCommitFrame(type: String) =
        JSONObject().apply {
            put("type", type)
            put("timestamp", 123456789L)
        }

    // --- 1..5: Immediate commit result reads EXACTLY ONE frame (regression test for repeat/return@repeat bug) ---

    @Test fun test01_immediateCommitResult_readsOnlyOneFrame() {
        val transport = FakeTransport()
        transport.enqueueJson(commitResult("req-1"))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-1")
        assertNull(err)
        assertEquals(1, transport.readCount)
    }

    @Test fun test02_immediateCommitResult_uuidRequestId() {
        val reqId = "df7423f39edc401294a579d482b44018"
        val transport = FakeTransport()
        transport.enqueueJson(commitResult(reqId))
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, reqId))
        assertEquals(1, transport.readCount)
    }

    @Test fun test03_immediateCommitResult_hyphenatedUuidRequestId() {
        val reqId = "550e8400-e29b-41d4-a716-446655440000"
        val transport = FakeTransport()
        transport.enqueueJson(commitResult(reqId))
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, reqId))
        assertEquals(1, transport.readCount)
    }

    @Test fun test04_immediateCommitResult_extraFieldsIgnoredSafely() {
        val transport = FakeTransport()
        val json = commitResult("req-4").apply { put("extra", "value"); put("os", "linux") }
        transport.enqueueJson(json)
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, "req-4"))
        assertEquals(1, transport.readCount)
    }

    @Test fun test05_immediateCommitResult_doesNotConsumeTrailingTelemetryFrame() {
        val transport = FakeTransport()
        transport.enqueueJson(commitResult("req-5"))
        transport.enqueueJson(nonCommitFrame("LAPTOP_STATE"))
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, "req-5"))
        assertEquals(1, transport.readCount)
    }

    // --- 6..12: Skipping interleaved non-commit frames ---

    @Test fun test06_skipsOneLaptopStateFrameThenCommits() {
        val transport = FakeTransport()
        transport.enqueueJson(nonCommitFrame("LAPTOP_STATE"))
        transport.enqueueJson(commitResult("req-6"))
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, "req-6"))
        assertEquals(2, transport.readCount)
    }

    @Test fun test07_skipsOnePongFrameThenCommits() {
        val transport = FakeTransport()
        transport.enqueueJson(nonCommitFrame("PONG"))
        transport.enqueueJson(commitResult("req-7"))
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, "req-7"))
        assertEquals(2, transport.readCount)
    }

    @Test fun test08_skipsTwoInterleavedFramesThenCommits() {
        val transport = FakeTransport()
        transport.enqueueJson(nonCommitFrame("LAPTOP_STATE"))
        transport.enqueueJson(nonCommitFrame("PONG"))
        transport.enqueueJson(commitResult("req-8"))
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, "req-8"))
        assertEquals(3, transport.readCount)
    }

    @Test fun test09_skipsThreeInterleavedFramesThenCommits() {
        val transport = FakeTransport()
        repeat(3) { transport.enqueueJson(nonCommitFrame("LAPTOP_STATE")) }
        transport.enqueueJson(commitResult("req-9"))
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, "req-9"))
        assertEquals(4, transport.readCount)
    }

    @Test fun test10_skipsFourInterleavedFramesThenCommitsOnFifth() {
        val transport = FakeTransport()
        repeat(4) { transport.enqueueJson(nonCommitFrame("HEARTBEAT")) }
        transport.enqueueJson(commitResult("req-10"))
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, "req-10"))
        assertEquals(5, transport.readCount)
    }

    @Test fun test11_failsAfterFiveNonCommitFramesWithoutCommitResult() {
        val transport = FakeTransport()
        repeat(5) { transport.enqueueJson(nonCommitFrame("LAPTOP_STATE")) }
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-11")
        assertNotNull(err)
        assertTrue(err!!.contains("PAIRING_COMMIT_RESULT"))
        assertEquals(5, transport.readCount)
    }

    @Test fun test12_respectsCustomMaxFramesLimit() {
        val transport = FakeTransport()
        repeat(2) { transport.enqueueJson(nonCommitFrame("PONG")) }
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-12", maxFrames = 2)
        assertNotNull(err)
        assertEquals(2, transport.readCount)
    }

    // --- 13..22: Request ID mismatch & rejection ---

    @Test fun test13_rejectsMismatchedRequestId() {
        val transport = FakeTransport()
        transport.enqueueJson(commitResult("other-req"))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "expected-req")
        assertNotNull(err)
        assertTrue(err!!.contains("did not commit"))
    }

    @Test fun test14_rejectsEmptyRequestIdInResponse() {
        val transport = FakeTransport()
        transport.enqueueJson(commitResult(""))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "expected-req")
        assertNotNull(err)
    }

    @Test fun test15_rejectsMissingRequestIdInResponse() {
        val transport = FakeTransport()
        transport.enqueueJson(JSONObject().apply {
            put("type", "PAIRING_COMMIT_RESULT")
            put("success", true)
        })
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "expected-req")
        assertNotNull(err)
    }

    @Test fun test16_rejectsCaseMismatchedRequestId() {
        val transport = FakeTransport()
        transport.enqueueJson(commitResult("REQ-ABC"))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-abc")
        assertNotNull(err)
    }

    @Test fun test17_rejectsPrefixRequestId() {
        val transport = FakeTransport()
        transport.enqueueJson(commitResult("req-123"))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-1234")
        assertNotNull(err)
    }

    @Test fun test18_rejectsSuccessFalseWithReason() {
        val transport = FakeTransport()
        transport.enqueueJson(commitResult("req-18", success = false, reason = "missing attestation"))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-18")
        assertNotNull(err)
        assertTrue(err!!.contains("missing attestation"))
    }

    @Test fun test19_rejectsMissingSuccessField() {
        val transport = FakeTransport()
        transport.enqueueJson(JSONObject().apply {
            put("type", "PAIRING_COMMIT_RESULT")
            put("requestId", "req-19")
        })
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-19")
        assertNotNull(err)
    }

    @Test fun test20_rejectsSuccessStringTrue() {
        val transport = FakeTransport()
        transport.enqueueJson(JSONObject().apply {
            put("type", "PAIRING_COMMIT_RESULT")
            put("requestId", "req-20")
            put("success", "invalid")
        })
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-20")
        assertNotNull(err)
    }

    @Test fun test21_sanitizesControlCharsInRejectionReason() {
        val transport = FakeTransport()
        transport.enqueueJson(commitResult("req-21", success = false, reason = "bad\nreason\r\t"))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-21")
        assertNotNull(err)
        assertTrue(!err!!.contains("\n"))
        assertTrue(!err.contains("\r"))
    }

    @Test fun test22_skipsTelemetryThenRejectsSuccessFalse() {
        val transport = FakeTransport()
        transport.enqueueJson(nonCommitFrame("LAPTOP_STATE"))
        transport.enqueueJson(commitResult("req-22", success = false, reason = "revoked"))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-22")
        assertNotNull(err)
        assertTrue(err!!.contains("revoked"))
        assertEquals(2, transport.readCount)
    }

    // --- 23..32: Transport closure, exceptions, and malformed frames ---

    @Test fun test23_failsCleanlyWhenSocketClosesImmediately() {
        val transport = FakeTransport()
        transport.enqueueRaw(null)
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-23")
        assertNotNull(err)
        assertTrue(err!!.contains("closed the connection"))
    }

    @Test fun test24_failsCleanlyWhenSocketClosesAfterTelemetryFrame() {
        val transport = FakeTransport()
        transport.enqueueJson(nonCommitFrame("LAPTOP_STATE"))
        transport.enqueueRaw(null)
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-24")
        assertNotNull(err)
        assertTrue(err!!.contains("closed the connection"))
        assertEquals(2, transport.readCount)
    }

    @Test fun test25_failsCleanlyOnSocketException() {
        val transport = FakeTransport()
        transport.enqueueError(SocketException("Socket closed"))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-25")
        assertNotNull(err)
        assertTrue(err!!.contains("Socket closed"))
    }

    @Test fun test26_failsCleanlyOnIoException() {
        val transport = FakeTransport()
        transport.enqueueError(IOException("Broken pipe"))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-26")
        assertNotNull(err)
        assertTrue(err!!.contains("Broken pipe"))
    }

    @Test fun test27_failsCleanlyOnMalformedJson() {
        val transport = FakeTransport()
        transport.enqueueRaw("{not-valid-json".toByteArray(StandardCharsets.UTF_8))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-27")
        assertNotNull(err)
        assertTrue(err!!.contains("malformed JSON"))
    }

    @Test fun test28_failsCleanlyOnEmptyBytes() {
        val transport = FakeTransport()
        transport.enqueueRaw(ByteArray(0))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-28")
        assertNotNull(err)
        assertTrue(err!!.contains("malformed JSON"))
    }

    @Test fun test29_failsCleanlyOnBinaryGarbage() {
        val transport = FakeTransport()
        transport.enqueueRaw(byteArrayOf(0x05, 0x01, 0x02, 0x03))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-29")
        assertNotNull(err)
        assertTrue(err!!.contains("malformed JSON"))
    }

    @Test fun test30_failsCleanlyOnJsonArray() {
        val transport = FakeTransport()
        transport.enqueueRaw("[1,2,3]".toByteArray(StandardCharsets.UTF_8))
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-30")
        assertNotNull(err)
        assertTrue(err!!.contains("malformed JSON"))
    }

    @Test fun test31_failsCleanlyOnJsonWithoutTypeField() {
        val transport = FakeTransport()
        transport.enqueueJson(JSONObject().apply { put("foo", "bar") })
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-31", maxFrames = 1)
        assertNotNull(err)
    }

    @Test fun test32_skipsInvalidTypeFrameAndReadsNextCommitResult() {
        val transport = FakeTransport()
        transport.enqueueJson(JSONObject().apply { put("foo", "bar") })
        transport.enqueueJson(commitResult("req-32"))
        assertNull(TetherPairingManager.awaitPairingCommitResult(transport, "req-32"))
        assertEquals(2, transport.readCount)
    }

    // --- 33..40: Log sanitization & build profile invariants ---

    @Test fun test33_sanitizeLogHandlesNull() {
        assertEquals("null", TetherPairingManager.sanitizeLog(null))
    }

    @Test fun test34_sanitizeLogEscapesNewlinesAndTabs() {
        assertEquals("a\\nb\\rc\\td", TetherPairingManager.sanitizeLog("a\nb\rc\td"))
    }

    @Test fun test35_sanitizeLogStripsControlChars() {
        assertEquals("ab", TetherPairingManager.sanitizeLog("a\u0000\u0007b"))
    }

    @Test fun test36_sanitizeLogTruncatesAt256() {
        val longStr = "x".repeat(400)
        assertEquals(256, TetherPairingManager.sanitizeLog(longStr).length)
    }

    @Test fun test37_debugBuildHasDevApplicationIdSuffix() {
        if (BuildConfig.DEBUG) {
            assertTrue(BuildConfig.APPLICATION_ID.endsWith(".dev"))
        }
    }

    @Test fun test38_protocolVersionIs30() {
        assertEquals("3.0", TetherPairingManager.PROTOCOL_VERSION)
    }

    @Test fun test39_jpakeProtocolVersionIsV1() {
        assertEquals("JPAKE-v1", TetherPairingManager.JPAKE_PROTOCOL_VERSION)
    }

    @Test fun test40_maxFramesZeroReturnsMissingCommitErrorWithoutReading() {
        val transport = FakeTransport()
        val err = TetherPairingManager.awaitPairingCommitResult(transport, "req-40", maxFrames = 0)
        assertNotNull(err)
        assertEquals(0, transport.readCount)
    }
}
