package com.tether.phone

/**
 * Prevents an asynchronous integrity assessment from applying after a newer
 * authentication attempt or a subsequent app relock has superseded it.
 */
internal object IntegrityUnlockAttemptGuard {
    fun canApply(attemptId: Long, currentAttemptId: Long, isAppLocked: Boolean): Boolean =
        attemptId == currentAttemptId && !isAppLocked
}
