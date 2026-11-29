package com.tether.phone

import android.content.Intent
import android.os.Bundle
import android.util.Log
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricPrompt
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
<<<<<<< HEAD
=======
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Fingerprint
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.mutableIntStateOf
import kotlin.time.Duration.Companion.seconds
import kotlinx.coroutines.delay
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.core.content.edit
import androidx.fragment.app.FragmentActivity
import com.tether.phone.ui.components.DeepSpaceCanvasVisualizer
import com.tether.phone.ui.components.ProfessionalGlassSurface
import com.tether.phone.ui.components.TacticalAction
import com.tether.phone.ui.theme.AlertRed
import com.tether.phone.ui.theme.LiquidCyan
import com.tether.phone.ui.theme.TetherTheme
import com.tether.phone.ui.theme.TextPrimary
import com.tether.phone.ui.theme.TextSecondary

class PowerEventActivity : FragmentActivity() {

    companion object {
        const val TAG = "PowerEventActivity"
        const val EXTRA_POWER_EVENT_TYPE = "eventType"
        const val EXTRA_POWER_EVENT_TIMESTAMP = "eventTimestamp"
    }

    private var eventType: String = "LOCK"
    private var eventTimestamp: Long = 0L
    private var lockSessionId: String? = null

    @Suppress("DEPRECATION")
    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge()
        super.onCreate(savedInstanceState)
        window.addFlags(
            android.view.WindowManager.LayoutParams.FLAG_SECURE or
            android.view.WindowManager.LayoutParams.FLAG_SHOW_WHEN_LOCKED or
            android.view.WindowManager.LayoutParams.FLAG_TURN_SCREEN_ON or
            android.view.WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON
        )

        try {
            val pm = getSystemService(POWER_SERVICE) as android.os.PowerManager
            val screenWakeLock = pm.newWakeLock(
                android.os.PowerManager.FULL_WAKE_LOCK or
                android.os.PowerManager.ACQUIRE_CAUSES_WAKEUP or
                android.os.PowerManager.ON_AFTER_RELEASE,
                "Tether:PowerEventPromptWakeLock"
            )
            screenWakeLock.acquire(3000L)
        } catch (e: Exception) {
            Log.w(TAG, "Failed acquiring screen wakeup lock: ${e.message}")
        }

        if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.O_MR1) {
            setShowWhenLocked(true)
            setTurnScreenOn(true)
        }

        eventType = intent.getStringExtra(EXTRA_POWER_EVENT_TYPE) ?: "LOCK"
        eventTimestamp = intent.getLongExtra(EXTRA_POWER_EVENT_TIMESTAMP, 0L)
        lockSessionId = intent.getStringExtra(PowerEventActionReceiver.EXTRA_LOCK_SESSION_ID)

        setContent {
            TetherTheme {
                PowerEventScreen(
                    eventType = eventType,
                    onAccept = { triggerBiometricUnlock() },
                    onReject = { dismissAndFinish() },
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        eventType = intent.getStringExtra(EXTRA_POWER_EVENT_TYPE) ?: "LOCK"
        eventTimestamp = intent.getLongExtra(EXTRA_POWER_EVENT_TIMESTAMP, 0L)
        lockSessionId = intent.getStringExtra(PowerEventActionReceiver.EXTRA_LOCK_SESSION_ID)
    }

<<<<<<< HEAD
    private fun triggerBiometricUnlock() {
        val executor = ContextCompat.getMainExecutor(this)
        val securityEngine = ProductionSecurityEngine()
        val cryptoObject = securityEngine.createCryptoObjectForAuthentication()

        val biometricPrompt = BiometricPrompt(
            this,
            executor,
            object : BiometricPrompt.AuthenticationCallback() {
                override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                    super.onAuthenticationSucceeded(result)
                    val authenticatedCrypto = result.cryptoObject
                    val cipher = authenticatedCrypto?.cipher
                    Log.i(TAG, "Biometric authentication succeeded (cryptoCipher=${cipher != null})")

                    val prefs = getSharedPreferences("tether_secure_prefs", MODE_PRIVATE)
                    prefs.edit {
                        putString("last_answered_power_event_type", eventType)
                        putLong("last_answered_power_event_timestamp_ms", eventTimestamp)
                        putBoolean("is_unlock_prompt_dismissed", false)
                    }
                    val serviceIntent = Intent(this@PowerEventActivity, TetherLanService::class.java).apply {
                        action = "unlock"
                    }
                    startService(serviceIntent)
                    val nm = NotificationManagerCompat.from(this@PowerEventActivity)
                    nm.cancel(PowerEventActionReceiver.POWER_EVENT_NOTIFICATION_ID)
                    nm.cancel(UnlockPromptNotifier.UNLOCK_NOTIFICATION_ID)
                    finish()
                }

                override fun onAuthenticationError(errorCode: Int, errString: CharSequence) {
                    super.onAuthenticationError(errorCode, errString)
                    Log.w(TAG, "Biometric authentication error ($errorCode): $errString")
                }

                override fun onAuthenticationFailed() {
                    super.onAuthenticationFailed()
                    Log.w(TAG, "Biometric authentication failed")
                }
            },
        )

        val promptBuilder = BiometricPrompt.PromptInfo.Builder()
            .setTitle("Unlock PC")
            .setSubtitle("Confirm biometric authentication to unlock your PC")
            .setAllowedAuthenticators(BiometricManager.Authenticators.BIOMETRIC_STRONG or BiometricManager.Authenticators.DEVICE_CREDENTIAL)

        try {
            val promptInfo = promptBuilder.build()
            if (cryptoObject != null) {
                biometricPrompt.authenticate(promptInfo, cryptoObject)
            } else {
                biometricPrompt.authenticate(promptInfo)
            }
        } catch (e: Exception) {
            Log.e(TAG, "Failed launching BiometricPrompt: ${e.message}")
        }
=======
    /**
     * Unlock from the power-event prompt uses the same biometric-bound unlock key and
     * server-issued challenge as the in-app unlock button. The identity key never signs an
     * unlock proof.
     */
    private fun triggerBiometricUnlock() {
        if (BiometricManager.from(this)
                .canAuthenticate(BiometricManager.Authenticators.BIOMETRIC_STRONG) !=
            BiometricManager.BIOMETRIC_SUCCESS
        ) {
            Log.w(TAG, "Unlock refused: strong biometric authentication is unavailable.")
            finish()
            return
        }

        val service = TetherLanService.instance
        if (service == null) {
            Log.w(TAG, "Unlock refused: LAN service is not running.")
            finish()
            return
        }

        val securityEngine = ProductionSecurityEngine()

        lifecycleScope.launch {
            val prepared = withContext(Dispatchers.IO) { service.prepareUnlockChallenge() }.getOrNull()
            if (prepared == null) {
                Log.w(TAG, "Unlock aborted: server challenge unavailable.")
                finish()
                return@launch
            }

            val cryptoObject = withContext(Dispatchers.IO) {
                securityEngine.createUnlockSignatureCryptoObject(prepared.transcript)
            }
            if (cryptoObject == null) {
                Log.e(TAG, "Unlock aborted: biometric unlock key unavailable (fail-closed).")
                finish()
                return@launch
            }

            val biometricPrompt = BiometricPrompt(
                this@PowerEventActivity,
                ContextCompat.getMainExecutor(this@PowerEventActivity),
                object : BiometricPrompt.AuthenticationCallback() {
                    override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                        val signature = result.cryptoObject?.signature
                        if (signature == null) {
                            Log.w(TAG, "Authentication succeeded without a CryptoObject signature (fail-closed).")
                            finish()
                            return
                        }

                        lifecycleScope.launch {
                            val proof = withContext(Dispatchers.IO) {
                                securityEngine.completeUnlockSignature(signature)
                            }
                            if (proof == null) {
                                finish()
                                return@launch
                            }
                            withContext(Dispatchers.IO) {
                                service.sendUnlockCommand(prepared, proof)
                            }
                            recordAnswered()
                            withContext(Dispatchers.Main) { finish() }
                        }
                    }

                    override fun onAuthenticationError(errorCode: Int, errString: CharSequence) {
                        Log.w(TAG, "Biometric authentication error ($errorCode): $errString")
                    }

                    override fun onAuthenticationFailed() {
                        Log.w(TAG, "Biometric authentication failed")
                    }
                },
            )

            val promptInfo = BiometricPrompt.PromptInfo.Builder()
                .setTitle("Unlock PC")
                .setSubtitle("Confirm biometric authentication to unlock your PC")
                .setAllowedAuthenticators(BiometricManager.Authenticators.BIOMETRIC_STRONG)
                .setNegativeButtonText(getString(R.string.btn_abort))
                .build()

            try {
                biometricPrompt.authenticate(promptInfo, cryptoObject)
            } catch (e: Exception) {
                Log.e(TAG, "Failed launching BiometricPrompt: ${e.message}")
                finish()
            }
        }
    }

    private fun recordAnswered() {
        val prefs = getSharedPreferences("tether_secure_prefs", MODE_PRIVATE)
        prefs.edit {
            putString("last_answered_power_event_type", eventType)
            putLong("last_answered_power_event_timestamp_ms", eventTimestamp)
            putBoolean("is_unlock_prompt_dismissed", false)
        }
        val nm = NotificationManagerCompat.from(this)
        nm.cancel(PowerEventActionReceiver.POWER_EVENT_NOTIFICATION_ID)
        nm.cancel(UnlockPromptNotifier.UNLOCK_NOTIFICATION_ID)
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
    }

    private fun dismissAndFinish() {
        val prefs = getSharedPreferences("tether_secure_prefs", MODE_PRIVATE)
        prefs.edit {
            putString("last_answered_power_event_type", eventType)
            putLong("last_answered_power_event_timestamp_ms", eventTimestamp)
            remove("is_unlock_prompt_dismissed")
        }
        val dismissIntent = Intent(this, TetherLanService::class.java).apply {
            this.action = TetherLanService.ACTION_DISMISS_LOCK_SESSION
            putExtra(TetherLanService.EXTRA_LOCK_SESSION_ID, lockSessionId)
        }
        startService(dismissIntent)
        val nm = NotificationManagerCompat.from(this)
        nm.cancel(PowerEventActionReceiver.POWER_EVENT_NOTIFICATION_ID)
        nm.cancel(UnlockPromptNotifier.UNLOCK_NOTIFICATION_ID)
        finish()
    }
}

@Composable
fun PowerEventScreen(
    eventType: String,
    onAccept: () -> Unit,
    onReject: () -> Unit
) {
    var isVisible by remember { mutableStateOf(false) }
    var secondsLeft by remember { mutableIntStateOf(30) }

    LaunchedEffect(Unit) {
        isVisible = true
        while (secondsLeft > 0) {
            delay(1.seconds)
            secondsLeft -= 1
        }
        onReject()
    }

    val alphaAnim by animateFloatAsState(
        targetValue = if (isVisible) 1f else 0f,
        animationSpec = tween(400, easing = FastOutSlowInEasing),
        label = "Alpha"
    )

    val scaleAnim by animateFloatAsState(
        targetValue = if (isVisible) 1f else 0.92f,
        animationSpec = tween(400, easing = FastOutSlowInEasing),
        label = "Scale"
    )

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black.copy(alpha = 0.75f * alphaAnim))
            .clickable(
                interactionSource = remember { MutableInteractionSource() },
                indication = null,
                onClick = onReject
            ),
        contentAlignment = Alignment.Center
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .graphicsLayer { alpha = 0.35f * alphaAnim }
        ) {
            DeepSpaceCanvasVisualizer()
        }

        ProfessionalGlassSurface(
            modifier = Modifier
                .fillMaxWidth(0.88f)
                .graphicsLayer {
                    scaleX = scaleAnim
                    scaleY = scaleAnim
                    alpha = alphaAnim
                }
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null,
                    onClick = {} // Prevent dismissal on clicking dialog body
                ),
            tint = LiquidCyan,
            alpha = 0.16f,
            blur = 32f
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(24.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.Center
            ) {
                // Header Badge
                Text(
                    text = "AUTHENTICATION DIRECTIVE",
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.Bold,
                    fontSize = 10.sp,
                    letterSpacing = 3.sp,
                    color = LiquidCyan
                )

                Spacer(modifier = Modifier.height(20.dp))

                // Cyan Icon Container
                Box(
                    modifier = Modifier
                        .size(64.dp)
                        .clip(CircleShape)
                        .background(LiquidCyan.copy(alpha = 0.12f))
                        .border(1.dp, LiquidCyan.copy(alpha = 0.4f), CircleShape),
                    contentAlignment = Alignment.Center
                ) {
                    Icon(
                        imageVector = Icons.Default.Fingerprint,
                        contentDescription = "Fingerprint Authorization",
                        modifier = Modifier.size(36.dp),
                        tint = LiquidCyan
                    )
                }

                Spacer(modifier = Modifier.height(20.dp))

                Text(
                    text = "UNLOCK PC?",
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.Bold,
                    fontSize = 20.sp,
                    letterSpacing = 2.sp,
                    color = TextPrimary
                )

                Spacer(modifier = Modifier.height(10.dp))

                Text(
                    text = "Your PC generated a ${eventType.uppercase()} directive.\nAuthorize unlock payload dispatch?",
                    fontFamily = FontFamily.SansSerif,
                    fontWeight = FontWeight.Normal,
                    fontSize = 14.sp,
                    lineHeight = 20.sp,
                    color = TextSecondary,
                    textAlign = TextAlign.Center
                )

                Spacer(modifier = Modifier.height(10.dp))

                Text(
                    text = "Auto-dismissing in ${secondsLeft}s",
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.Normal,
                    fontSize = 11.sp,
                    color = LiquidCyan.copy(alpha = 0.7f),
                    textAlign = TextAlign.Center
                )

                Spacer(modifier = Modifier.height(20.dp))

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    TacticalAction(
                        label = "DISMISS",
                        subLabel = "ABORT",
                        accentColor = AlertRed,
                        onClick = onReject,
                        modifier = Modifier.weight(1f)
                    )

                    TacticalAction(
                        label = "AUTHORIZE",
                        subLabel = "BIOMETRIC",
                        accentColor = LiquidCyan,
                        onClick = onAccept,
                        modifier = Modifier.weight(1f)
                    )
                }
            }
        }
    }
}