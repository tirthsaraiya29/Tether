package com.tether.phone

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AppSignaturePinTest {
    private val validDigest = "0123456789ABCDEF".repeat(4)

    @Test
    fun matchesEquivalentColonSeparatedAndUnseparatedDigests() {
        val colonSeparated = validDigest.chunked(2).joinToString(":")
        assertTrue(AppSignaturePin.matches(colonSeparated, validDigest.lowercase()))
    }

    @Test
    fun rejectsDifferentSigningIdentities() {
        val differentDigest = "FEDCBA9876543210".repeat(4)
        assertFalse(AppSignaturePin.matches(validDigest, differentDigest))
    }

    @Test
    fun rejectsMissingOrMalformedPins() {
        assertFalse(AppSignaturePin.matches("", validDigest))
        assertFalse(AppSignaturePin.matches("not-a-digest", validDigest))
        assertFalse(AppSignaturePin.matches(validDigest, "ABC"))
    }
}
