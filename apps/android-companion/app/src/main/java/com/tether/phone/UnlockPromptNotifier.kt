package com.tether.phone

import android.content.Context
import androidx.core.app.NotificationManagerCompat

object UnlockPromptNotifier {

    const val UNLOCK_NOTIFICATION_ID = 2001

    /**
     * Instantly removes any active unlock prompt notification and power event notification when the TLS session drops
     * or when an unlock/dismiss action completes.
     */
    fun cancelUnlockPrompt(context: Context) {
        val nm = NotificationManagerCompat.from(context)
        nm.cancel(UNLOCK_NOTIFICATION_ID)
        nm.cancel(PowerEventActionReceiver.POWER_EVENT_NOTIFICATION_ID)
    }
}
