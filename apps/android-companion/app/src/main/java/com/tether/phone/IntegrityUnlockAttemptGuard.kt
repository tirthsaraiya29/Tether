package com.tether.phone
internal object IntegrityUnlockAttemptGuard {
    fun canApply(attemptId: Long, currentAttemptId: Long, isAppLocked: Boolean): Boolean =
        attemptId == currentAttemptId && !isAppLocked
}
