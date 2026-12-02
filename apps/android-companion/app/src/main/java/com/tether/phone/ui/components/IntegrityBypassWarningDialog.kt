package com.tether.phone.ui.components

import android.os.SystemClock
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.gestures.FlingBehavior
import androidx.compose.foundation.gestures.ScrollScope
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.input.nestedscroll.NestedScrollConnection
import androidx.compose.ui.input.nestedscroll.NestedScrollSource
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.tether.phone.ui.theme.*
import kotlinx.coroutines.delay
import kotlin.math.abs

private object NoFlingBehavior : FlingBehavior {
    override suspend fun ScrollScope.performFling(initialVelocity: Float): Float = 0f
}

/**
 * Release-build developer override consent. The timer uses monotonic elapsed realtime,
 * and reading progress is counted only from slow, direct user scroll gestures.
 */
@Composable
fun IntegrityBypassWarningDialog(
    onCancel: () -> Unit,
    onContinue: () -> Unit,
) {
    val scrollState = rememberScrollState()
    val density = LocalDensity.current
    val remainingSeconds = remember { mutableIntStateOf(20) }
    val manuallyReadPixels = remember { mutableFloatStateOf(0f) }
    val lastUserScrollAt = remember { mutableLongStateOf(0L) }
    val fastScrollGeneration = remember { mutableIntStateOf(0) }
    var accepted by remember { mutableStateOf(false) }

    LaunchedEffect(Unit) {
        val deadline = SystemClock.elapsedRealtime() + 20_000L
        while (true) {
            val remaining = deadline - SystemClock.elapsedRealtime()
            remainingSeconds.intValue = if (remaining > 0L) ((remaining + 999L) / 1000L).toInt() else 0
            if (remaining <= 0L) break
            delay(100L)
        }
    }

    val scrollConnection = remember(scrollState, density) {
        object : NestedScrollConnection {
            override fun onPostScroll(
                consumed: Offset,
                available: Offset,
                source: NestedScrollSource,
            ): Offset {
                if (source != NestedScrollSource.UserInput || consumed.y == 0f) return Offset.Zero

                val now = SystemClock.elapsedRealtime()
                val stepDp = with(density) { consumed.y.toDp().value }
                val previous = lastUserScrollAt.longValue
                val gap = if (previous == 0L) Long.MAX_VALUE else now - previous
                val newGesture = gap > 250L
                val elapsed = if (newGesture) 100L else gap.coerceAtLeast(1L)
                val speedDpPerSecond = abs(stepDp) * 1000f / elapsed.toFloat()
                lastUserScrollAt.longValue = now

                // Track net position, not cumulative movement, so repeatedly moving
                // over the same paragraph cannot fake a complete read. Treat the
                // first movement after a pause as a new gesture and reject fast swipes.
                val tooFast = if (newGesture) {
                    abs(stepDp) > 8f
                } else {
                    abs(stepDp) > 28f || speedDpPerSecond > 450f
                }
                if (tooFast) {
                    manuallyReadPixels.floatValue = 0f
                    fastScrollGeneration.intValue += 1
                } else {
                    manuallyReadPixels.floatValue =
                        (manuallyReadPixels.floatValue + consumed.y).coerceAtLeast(0f)
                }
                return Offset.Zero
            }
        }
    }

    LaunchedEffect(fastScrollGeneration.intValue) {
        if (fastScrollGeneration.intValue > 0) {
            scrollState.scrollTo(0)
            manuallyReadPixels.floatValue = 0f
        }
    }

    val manualReadComplete by remember {
        derivedStateOf {
            scrollState.maxValue > 0 &&
                scrollState.value >= scrollState.maxValue &&
                manuallyReadPixels.floatValue >= (scrollState.maxValue - 1).coerceAtLeast(0)
        }
    }
    val timerComplete = remainingSeconds.intValue == 0
    val mayAcknowledge = timerComplete && manualReadComplete

    Dialog(
        onDismissRequest = {},
        properties = DialogProperties(
            dismissOnBackPress = false,
            dismissOnClickOutside = false,
            usePlatformDefaultWidth = false,
        ),
    ) {
        Surface(
            modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp),
            color = Obsidian,
            shape = RoundedCornerShape(24.dp),
            border = BorderStroke(1.dp, AlertRed.copy(alpha = 0.72f)),
            tonalElevation = 12.dp,
        ) {
            Column(
                modifier = Modifier.fillMaxWidth().heightIn(max = 720.dp).padding(20.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Text(
                    text = "DEVELOPER SECURITY OVERRIDE",
                    style = MaterialTheme.typography.titleLarge,
                    color = AlertRed,
                    fontWeight = FontWeight.ExtraBold,
                )
                Text(
                    text = "READ THIS ENTIRE NOTICE BEFORE CONTINUING",
                    style = MaterialTheme.typography.labelSmall,
                    color = LiquidCyan,
                    fontWeight = FontWeight.Bold,
                    letterSpacing = 1.4.sp,
                )

                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .heightIn(min = 160.dp, max = 390.dp)
                        .nestedScroll(scrollConnection)
                        .verticalScroll(scrollState, flingBehavior = NoFlingBehavior)
                        .padding(end = 6.dp),
                    verticalArrangement = Arrangement.spacedBy(14.dp),
                ) {
                    WarningSection(
                        "1. WHAT THIS OVERRIDE DOES",
                        "Tether's device-integrity gate normally restricts access when the Android environment does not meet its configured trust threshold. Enabling this developer override allows this installation to continue into the app despite that restriction. It does not repair the device, make the environment trustworthy, or restore a failed integrity check."
                    )
                    WarningSection(
                        "2. SECURITY CHECKS ARE STILL FAILED",
                        "Root status, bootloader state, developer-options and debugging signals, application-signature validation, and other integrity results remain real assessment results. Tether must not report a failed check as passed merely because this override is enabled. The security screen will continue to show the actual assessment and will record that access was overridden."
                    )
                    WarningSection(
                        "3. MATERIAL RISKS",
                        "A rooted, modified, compromised, or otherwise untrusted Android environment may expose app data and active sessions to software or people with control of the device. They may be able to observe, alter, or interfere with information and actions handled by Tether. This can include sensitive connection metadata, commands, transferred files, and remote-control activity."
                    )
                    WarningSection(
                        "4. REMOTE COMPUTER CONSEQUENCES",
                        "Tether can control sensitive functions on a paired computer, including remote input, terminal operations, file transfer, and workstation actions. If this phone or its operating system is compromised, an attacker may be able to misuse an active Tether session or information available to the app. The local network is not a substitute for device integrity or endpoint security."
                    )
                    WarningSection(
                        "5. YOUR RESPONSIBILITIES",
                        "Enable this override only on a device you own or are explicitly authorized to administer, and only when you understand why the integrity gate is restricting access. Use a trusted network, keep the paired computer protected, and do not use the override on a shared, public, or untrusted device. Do not proceed if you suspect active compromise or cannot protect the device."
                    )
                    WarningSection(
                        "6. NO SECURITY GUARANTEE",
                        "The override deliberately removes one protective access restriction. It does not guarantee confidentiality, integrity, availability, or safe operation. You accept the risks of continuing in the assessed environment, including unauthorized access, interception, data exposure, data loss, device damage, and damage to a paired computer."
                    )
                    WarningSection(
                        "7. DEVELOPER NOTICE",
                        "To the maximum extent permitted by applicable law, developer Tirth Saraiya (@tirthsaraiya29) shall not be held responsible for attacks, unauthorized access, loss, or damage arising from use of Tether while this developer override is enabled. This notice does not exclude or limit any responsibility or rights that cannot legally be excluded or limited under applicable law."
                    )
                    WarningSection(
                        "8. PERSISTENCE AND AUDIT",
                        "After the two system-authentication steps succeed, the override remains enabled for this installation until the app's data is cleared or the app is reinstalled. The Security screen and integrity report will identify the override and retain the recorded reason and trust score from activation. Integrity checks continue to run; the override changes the access decision only."
                    )
                    Text(
                        text = "END OF NOTICE — THE ACKNOWLEDGEMENT IS BELOW",
                        style = MaterialTheme.typography.labelSmall,
                        color = AlertRed,
                        fontWeight = FontWeight.Bold,
                        letterSpacing = 1.1.sp,
                    )
                }

                Text(
                    text = when {
                        !timerComplete -> "MANDATORY READING PERIOD: ${remainingSeconds.intValue}s remaining"
                        !manualReadComplete -> "SCROLL SLOWLY TO THE VERY BOTTOM TO CONTINUE"
                        else -> "READING PERIOD COMPLETE — ACKNOWLEDGEMENT AVAILABLE"
                    },
                    style = MaterialTheme.typography.labelSmall,
                    color = if (mayAcknowledge) IntegrityGreen else MatrixGold,
                    fontWeight = FontWeight.Bold,
                )
                LinearProgressIndicator(
                    progress = {
                        if (scrollState.maxValue > 0) {
                            (manuallyReadPixels.floatValue / scrollState.maxValue.toFloat()).coerceIn(0f, 1f)
                        } else 0f
                    },
                    modifier = Modifier.fillMaxWidth(),
                    color = LiquidCyan,
                    trackColor = SurfaceVeneer,
                )
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.Start,
                ) {
                    Checkbox(
                        checked = accepted,
                        enabled = mayAcknowledge,
                        onCheckedChange = { accepted = it },
                        colors = CheckboxDefaults.colors(
                            checkedColor = IntegrityGreen,
                            uncheckedColor = TextSecondary,
                            checkmarkColor = DeepSpace,
                        ),
                    )
                    Text(
                        text = "I confirm that I have read the entire notice, understand the risks and conditions, and agree to proceed with this override.",
                        modifier = Modifier.padding(top = 10.dp),
                        color = if (mayAcknowledge) TextPrimary else TextSecondary,
                        style = MaterialTheme.typography.bodySmall,
                    )
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    OutlinedButton(
                        onClick = onCancel,
                        modifier = Modifier.weight(1f),
                        border = BorderStroke(1.dp, GlassBorder),
                    ) {
                        Text("CANCEL", color = TextSecondary)
                    }
                    Button(
                        onClick = onContinue,
                        enabled = mayAcknowledge && accepted,
                        modifier = Modifier.weight(1f),
                        colors = ButtonDefaults.buttonColors(
                            containerColor = AlertRed,
                            disabledContainerColor = SurfaceVeneer,
                        ),
                    ) {
                        Text("DEVICE AUTHENTICATION", color = TextPrimary)
                    }
                }
            }
        }
    }
}

@Composable
private fun WarningSection(title: String, body: String) {
    Column(verticalArrangement = Arrangement.spacedBy(5.dp)) {
        Text(
            text = title,
            style = MaterialTheme.typography.labelLarge,
            color = LiquidCyan,
            fontWeight = FontWeight.Bold,
        )
        Text(
            text = body,
            style = MaterialTheme.typography.bodySmall,
            color = TextPrimary,
        )
    }
}
