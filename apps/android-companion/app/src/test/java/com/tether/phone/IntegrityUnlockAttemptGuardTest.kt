package com.tether.phone

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class IntegrityUnlockAttemptGuardTest {

    @Test
    fun acceptsOnlyTheCurrentUnlockedAttempt() {
        assertTrue(
            IntegrityUnlockAttemptGuard.canApply(
                attemptId = 12L,
                currentAttemptId = 12L,
                isAppLocked = false,
            ),
        )
    }

    @Test
    fun rejectsAnOlderAttemptAfterANewerAttemptStarts() {
        assertFalse(
            IntegrityUnlockAttemptGuard.canApply(
                attemptId = 11L,
                currentAttemptId = 12L,
                isAppLocked = false,
            ),
        )
    }

    @Test
    fun rejectsAResultAfterTheAppHasRelocked() {
        assertFalse(
            IntegrityUnlockAttemptGuard.canApply(
                attemptId = 12L,
                currentAttemptId = 12L,
                isAppLocked = true,
            ),
        )
    }
}
