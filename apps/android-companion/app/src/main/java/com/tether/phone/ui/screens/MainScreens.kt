<<<<<<< HEAD
package com.tether.phone.ui.screens

import android.content.Context
import android.content.Intent
import android.graphics.RenderEffect
import android.graphics.Shader
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import android.util.Log
import androidx.compose.animation.*
import androidx.compose.animation.core.*
import androidx.compose.foundation.*
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material.icons.filled.ArrowForward
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material.icons.filled.QrCode
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.TouchApp
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.asComposeRenderEffect
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import kotlinx.coroutines.launch
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tether.phone.R
import com.tether.phone.*
import com.tether.phone.ui.components.*
import com.tether.phone.ui.theme.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

@Composable
fun TetherAppScreen(
    laptopTelemetry: LaptopTelemetry = LaptopTelemetry(),
    windowsFingerprint: String = "",
    statusText: String,
    statusColor: Color,
    connectionStatus: String,
    isConnected: Boolean,
    isPanicActive: Boolean,
    verificationStep: TrustVerificationStep,
    volumeLevel: Int = 50,
    brightnessLevel: Int = 50,
    isMuted: Boolean = false,
    grantedCapabilities: Set<String> = emptySet(),
    showPermissionsBanner: Boolean = false,
    missingPermissionsCount: Int = 0,
    onNavigateToPermissions: () -> Unit = {},
    onDismissPermissionsBanner: () -> Unit = {},
    onUnlockClick: () -> Unit,
    onLockClick: () -> Unit,
    onPanicClick: () -> Unit,
    onSideRestore: () -> Unit,
    onSelectLaptop: () -> Unit,
    onLaptopCardClick: () -> Unit = {},
    onTriggerStepVerification: (TrustVerificationStep) -> Unit,
    onLanActionRequested: (String) -> Unit,
) {
    val scrollState = rememberScrollState()
    var visible by remember { mutableStateOf(value = false) }
    LaunchedEffect(Unit) { visible = true }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(horizontal = 24.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        if (showPermissionsBanner) {
            PermissionsChecklistBanner(
                missingCount = missingPermissionsCount,
                onReviewClick = onNavigateToPermissions,
                onDismiss = onDismissPermissionsBanner
            )
        }
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 1000)) + 
                    expandVertically(animationSpec = tween(durationMillis = 800, easing = TetherEase)),
        ) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(vertical = 12.dp)
                    .graphicsLayer { translationY = -scrollState.value * 0.15f },
                contentAlignment = Alignment.Center,
            ) {
                LaptopScreenCard(
                    telemetry = laptopTelemetry,
                    windowsFingerprint = windowsFingerprint,
                    onClick = onLaptopCardClick,
                )
            }
        }

        Spacer(modifier = Modifier.height(16.dp))

        AnimatedContent(
            targetState = verificationStep,
            label = "SecurityActions",
        ) { step ->
            Column(verticalArrangement = Arrangement.spacedBy(16.dp)) {
                when (step) {
                    TrustVerificationStep.NOT_IN_PANIC -> {
                        if (isPanicActive) {
                            AnimatedVisibility(
                                visible = visible,
                                enter = fadeIn(animationSpec = tween(durationMillis = 800)) + scaleIn(initialScale = 0.9f),
                            ) {
                                PanicRestoreCard(onSideRestore = onSideRestore)
                            }
                        } else {
                            AnimatedVisibility(
                                visible = visible,
                                enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 200)) + 
                                        slideInVertically(animationSpec = tween(durationMillis = 800, delayMillis = 200)) { it / 2 },
                            ) {
                                Column(verticalArrangement = Arrangement.spacedBy(16.dp)) {
                                    Row(
                                        modifier = Modifier.fillMaxWidth(),
                                        horizontalArrangement = Arrangement.spacedBy(16.dp),
                                    ) {
                                        TacticalAction(
                                            label = stringResource(R.string.label_unlock),
                                            accentColor = IntegrityGreen,
                                            onClick = onUnlockClick,
                                            modifier = Modifier.weight(1f),
                                            enabled = isConnected,
                                        )
                                        TacticalAction(
                                            label = stringResource(R.string.label_lock),
                                            accentColor = LiquidCyan,
                                            onClick = onLockClick,
                                            modifier = Modifier.weight(1f),
                                            enabled = isConnected,
                                        )
                                    }
                                    Row(
                                        modifier = Modifier.fillMaxWidth(),
                                        horizontalArrangement = Arrangement.spacedBy(16.dp),
                                    ) {
                                        TacticalAction(
                                            label = stringResource(R.string.label_target),
                                            accentColor = TextSecondary,
                                            onClick = onSelectLaptop,
                                            modifier = Modifier.weight(1f),
                                        )
                                        TacticalAction(
                                            label = stringResource(R.string.label_panic),
                                            accentColor = AlertRed,
                                            onClick = onPanicClick,
                                            modifier = Modifier.weight(1f),
                                        )
                                    }
                                }
                            }
                        }
                    }
                    TrustVerificationStep.DEVICE_CREDENTIAL -> LoadingSecurityStep(msg = stringResource(R.string.status_verifying_security))
                    TrustVerificationStep.BIOMETRIC_FINGERPRINT -> BiometricVerificationStep { onTriggerStepVerification(step) }
                }
            }
        }

        Spacer(modifier = Modifier.height(20.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 300)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 800, delayMillis = 300)) { it / 2 },
        ) {
            Column(verticalArrangement = Arrangement.spacedBy(20.dp)) {
                LiquidGlassVolumeControl(
                    volumeLevel = volumeLevel,
                    isMuted = isMuted,
                    onVolumeChange = { level -> onLanActionRequested("volume_set:$level") },
                    onVolumeUp = { onLanActionRequested("VOL_UP") },
                    onVolumeDown = { onLanActionRequested("VOL_DOWN") },
                    onToggleMute = { onLanActionRequested("volume_mute") },
                    enabled = isConnected,
                )

                LiquidGlassBrightnessControl(
                    brightnessLevel = brightnessLevel,
                    onBrightnessChange = { level -> onLanActionRequested("brightness_set:$level") },
                    onBrightnessUp = { onLanActionRequested("BRIGHT_UP") },
                    onBrightnessDown = { onLanActionRequested("BRIGHT_DOWN") },
                    enabled = isConnected,
                )

                /* Discarded/Excluded: File Explorer & Sharing Quick Access Card
                ProfessionalGlassSurface(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable { onNavigateToFileTransfer() }
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(12.dp)
                        ) {
                            Box(
                                modifier = Modifier
                                    .size(40.dp)
                                    .background(LiquidCyan.copy(alpha = 0.15f), CircleShape),
                                contentAlignment = Alignment.Center
                            ) {
                                Icon(
                                    imageVector = Icons.Default.Folder,
                                    contentDescription = "File Explorer",
                                    tint = LiquidCyan,
                                    modifier = Modifier.size(22.dp)
                                )
                            }
                            Column {
                                Text(
                                    text = "TETHER FILES & EXPLORER",
                                    style = MaterialTheme.typography.titleSmall,
                                    fontWeight = FontWeight.Bold,
                                    color = TextPrimary
                                )
                                Text(
                                    text = "Browse PC & Phone Storage • QUIC / TLS 1.3",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = TextSecondary
                                )
                            }
                        }

                        Icon(
                            imageVector = Icons.Default.ArrowForward,
                            contentDescription = "Open File Explorer",
                            tint = LiquidCyan
                        )
                    }
                }
                */

                ProfessionalGlassSurface(modifier = Modifier.fillMaxWidth()) {
                    Text(
                        text = stringResource(R.string.header_hardware_directives),
                        style = MaterialTheme.typography.labelMedium,
                        color = LiquidCyan,
                    )
                    Spacer(modifier = Modifier.height(20.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(16.dp),
                    ) {
                        TacticalAction(
                            label = stringResource(R.string.label_sleep),
                            accentColor = MatrixGold,
                            onClick = { onLanActionRequested("PWR_SLEEP") },
                            modifier = Modifier.weight(1f),
                            enabled = isConnected,
                        )
                        TacticalAction(
                            label = stringResource(R.string.label_reboot),
                            accentColor = TextPrimary,
                            onClick = { onLanActionRequested("PWR_REBOOT") },
                            modifier = Modifier.weight(1f),
                            enabled = isConnected,
                        )
                    }
                    Spacer(modifier = Modifier.height(16.dp))
                    TacticalAction(
                        label = stringResource(R.string.label_halt_system),
                        accentColor = AlertRed,
                        onClick = { onLanActionRequested("PWR_SHUTDOWN") },
                        enabled = isConnected,
                    )
                }
            }
        }

        Spacer(modifier = Modifier.height(64.dp))
    }
}

@Composable
fun ScanningVisualizer(color: Color) {
    val density = LocalDensity.current
    val radiusTargetPx = remember(density) { with(density) { 160.dp.toPx() } }

    val infiniteTransition = rememberInfiniteTransition(label = "Scanning")
    val radius by infiniteTransition.animateFloat(
        initialValue = 0f,
        targetValue = radiusTargetPx,
        animationSpec = infiniteRepeatable(animation = tween(durationMillis = 3500, easing = LinearOutSlowInEasing)),
        label = "R",
    )
    val alpha by infiniteTransition.animateFloat(
        initialValue = 1f,
        targetValue = 0f,
        animationSpec = infiniteRepeatable(animation = tween(durationMillis = 3500, easing = LinearOutSlowInEasing)),
        label = "A",
    )
    val pulseScale by infiniteTransition.animateFloat(
        initialValue = 1f,
        targetValue = 1.1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 2000, easing = TetherEase),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "P",
    )

    Box(contentAlignment = Alignment.Center) {
        Canvas(
            modifier = Modifier
                .size(320.dp)
                .graphicsLayer {
                    scaleX = pulseScale
                    scaleY = pulseScale
                },
        ) {
            drawCircle(
                color = color.copy(alpha = alpha * 0.4f),
                radius = radius,
                style = Stroke(width = 2.5.dp.toPx()),
            )
            drawCircle(
                color = color.copy(alpha = alpha * 0.15f),
                radius = radius * 0.7f,
                style = Stroke(width = 1.5.dp.toPx()),
            )

            drawArc(
                color = Color.White.copy(alpha = alpha * 0.2f),
                startAngle = -45f,
                sweepAngle = 90f,
                useCenter = false,
                topLeft = Offset(x = center.x - radius, y = center.y - radius),
                size = androidx.compose.ui.geometry.Size(width = radius * 2, height = radius * 2),
                style = Stroke(width = 4.dp.toPx(), cap = StrokeCap.Round),
            )
        }
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text(
                text = stringResource(R.string.status_scanning),
                style = MaterialTheme.typography.labelMedium,
                color = color,
            )
            Spacer(modifier = Modifier.height(20.dp))
            Text(
                text = stringResource(R.string.label_no_host),
                style = MaterialTheme.typography.headlineMedium,
                color = TextPrimary,
                fontWeight = FontWeight.Bold,
            )
            Text(
                text = stringResource(R.string.label_broadcasting_mesh),
                style = MaterialTheme.typography.labelSmall,
                color = TextSecondary,
            )
        }
    }
}

@Composable
fun ActiveLinkVisualizer(color: Color, status: String, subStatus: String) {
    val infiniteTransition = rememberInfiniteTransition(label = "Active")
    val rotation by infiniteTransition.animateFloat(
        initialValue = 0f,
        targetValue = 360f,
        animationSpec = infiniteRepeatable(animation = tween(durationMillis = 25000, easing = LinearEasing)),
        label = "Rot",
    )
    val orbitRotation by infiniteTransition.animateFloat(
        initialValue = 360f,
        targetValue = 0f,
        animationSpec = infiniteRepeatable(animation = tween(durationMillis = 15000, easing = LinearEasing)),
        label = "Orbit",
    )
    val glowPulse by infiniteTransition.animateFloat(
        initialValue = 0.4f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 3000, easing = TetherEase),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "Glow",
    )

    Box(contentAlignment = Alignment.Center) {
        Canvas(
            modifier = Modifier
                .size(320.dp)
                .graphicsLayer { alpha = 0.8f },
        ) {
            drawCircle(
                brush = Brush.radialGradient(
                    colors = listOf(color.copy(alpha = 0.3f * glowPulse), Color.Transparent),
                    radius = size.width / 1.8f,
                ),
            )
        }

        Canvas(
            modifier = Modifier
                .size(280.dp)
                .graphicsLayer { rotationZ = rotation },
        ) {
            drawArc(
                color = color,
                startAngle = 0f,
                sweepAngle = 160f,
                useCenter = false,
                style = Stroke(width = 5.dp.toPx(), cap = StrokeCap.Round),
            )
            drawArc(
                color = color.copy(alpha = 0.3f),
                startAngle = 180f,
                sweepAngle = 90f,
                useCenter = false,
                style = Stroke(width = 2.dp.toPx(), cap = StrokeCap.Round),
            )
        }

        Canvas(
            modifier = Modifier
                .size(240.dp)
                .graphicsLayer { rotationZ = orbitRotation },
        ) {
            val nodeCenter = Offset(x = size.width, y = size.height / 2)
            drawCircle(
                color = color,
                radius = 7.dp.toPx(),
                center = nodeCenter,
            )
            drawCircle(
                color = color.copy(alpha = 0.4f),
                radius = 14.dp.toPx() * glowPulse,
                center = nodeCenter,
            )

            val mirrorCenter = Offset(x = 0f, y = size.height / 2)
            drawCircle(
                color = color.copy(alpha = 0.6f),
                radius = 5.dp.toPx(),
                center = mirrorCenter,
            )
            drawCircle(
                color = color.copy(alpha = 0.2f),
                radius = 10.dp.toPx() * glowPulse,
                center = mirrorCenter,
            )
        }

        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            modifier = Modifier
                .width(180.dp)
                .graphicsLayer {
                    scaleX = (glowPulse * 0.05f) + 0.95f
                    scaleY = (glowPulse * 0.05f) + 0.95f
                },
        ) {
            Text(
                text = status,
                style = MaterialTheme.typography.headlineSmall,
                color = color,
                textAlign = TextAlign.Center,
                fontWeight = FontWeight.ExtraBold,
                lineHeight = 28.sp,
            )
            Spacer(modifier = Modifier.height(8.dp))
            Text(
                text = subStatus,
                style = MaterialTheme.typography.labelMedium,
                color = TextSecondary,
            )
        }
    }
}

@Composable
fun PanicRestoreCard(onSideRestore: () -> Unit) {
    ProfessionalGlassSurface(tint = IntegrityGreen, alpha = 0.12f) {
        Text(
            text = stringResource(R.string.status_lockdown_active),
            style = MaterialTheme.typography.labelMedium,
            color = AlertRed,
        )
        Spacer(modifier = Modifier.height(12.dp))
        Text(
            text = stringResource(R.string.panic_message),
            style = MaterialTheme.typography.bodyMedium,
            color = TextSecondary,
        )
        Spacer(modifier = Modifier.height(28.dp))
        TacticalAction(
            label = stringResource(R.string.label_restore),
            accentColor = IntegrityGreen,
            onClick = onSideRestore,
        )
    }
}

@Composable
fun LoadingSecurityStep(msg: String) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(32.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        CircularProgressIndicator(
            color = LiquidCyan,
            strokeWidth = 1.5.dp,
            modifier = Modifier.size(48.dp),
        )
        Spacer(modifier = Modifier.height(20.dp))
        Text(
            text = msg,
            style = MaterialTheme.typography.labelMedium,
            color = TextSecondary,
        )
    }
}

@Composable
fun BiometricVerificationStep(onVerify: () -> Unit) {
    ProfessionalGlassSurface(tint = LiquidCyan, alpha = 0.12f) {
        Text(
            text = stringResource(R.string.header_identity_required),
            style = MaterialTheme.typography.labelMedium,
            color = LiquidCyan
        )
        Spacer(modifier = Modifier.height(12.dp))
        Text(
            text = stringResource(R.string.identity_message),
            style = MaterialTheme.typography.bodyMedium,
            color = TextSecondary
        )
        Spacer(modifier = Modifier.height(28.dp))
        TacticalAction(
            label = stringResource(R.string.btn_verify),
            accentColor = LiquidCyan,
            onClick = onVerify
        )
    }
}

@Composable
fun SettingsScreen(
    trustState: TrustState = TrustState.UNPAIRED,
    phoneFingerprint: String = "",
    windowsFingerprint: String = "",
    onRestartServer: () -> Unit,
    onForgetTrust: () -> Unit = {}
) {
    val context = LocalContext.current
    val powerManager = remember { context.getSystemService(Context.POWER_SERVICE) as PowerManager }
    var isBatteryOptimized by remember { mutableStateOf(value = !powerManager.isIgnoringBatteryOptimizations(context.packageName)) }

    val scrollState = rememberScrollState()
    var visible by remember { mutableStateOf(value = false) }
    LaunchedEffect(Unit) { visible = true }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(24.dp)
    ) {
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600)) { -it / 4 }
        ) {
            Text(
                text = stringResource(R.string.header_system_config),
                style = MaterialTheme.typography.labelLarge,
                color = LiquidCyan,
                letterSpacing = 4.sp
            )
        }
        Spacer(modifier = Modifier.height(28.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600, delayMillis = 150)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600, delayMillis = 150)) { it / 3 }
        ) {
            ProfessionalGlassSurface {
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text(
                        text = "TRUST & CRYPTOGRAPHIC IDENTITY",
                        style = MaterialTheme.typography.titleLarge,
                        color = TextPrimary
                    )
                    Text(
                        text = stringResource(R.string.label_phone_fingerprint),
                        style = MaterialTheme.typography.labelSmall,
                        color = LiquidCyan
                    )
                    Text(
                        text = phoneFingerprint.ifBlank { "COMPUTING..." },
                        style = MaterialTheme.typography.bodySmall,
                        color = TextPrimary,
                        fontSize = 11.sp
                    )
                    Spacer(modifier = Modifier.height(4.dp))
                    Text(
                        text = stringResource(R.string.label_windows_fingerprint),
                        style = MaterialTheme.typography.labelSmall,
                        color = LiquidCyan
                    )

                    val (fpText, fpColor) = when {
                        (trustState == TrustState.PAIRED) && windowsFingerprint.isNotBlank() && (windowsFingerprint != "NONE") ->
                            windowsFingerprint to IntegrityGreen
                        trustState == TrustState.PAIRED ->
                            "PAIRED & PINNED" to IntegrityGreen
                        else ->
                            "NOT PINNED" to AlertRed
                    }
                    Text(
                        text = fpText,
                        style = MaterialTheme.typography.bodySmall,
                        color = fpColor,
                        fontSize = 11.sp
                    )

                    if (trustState == TrustState.PAIRED) {
                        Spacer(modifier = Modifier.height(8.dp))
                        TacticalAction(
                            label = stringResource(R.string.label_forget_trust),
                            accentColor = AlertRed,
                            onClick = onForgetTrust
                        )
                    }
                }
            }
        }

        Spacer(modifier = Modifier.height(28.dp))
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600, delayMillis = 300)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600, delayMillis = 300)) { it / 3 }
        ) {
            ProfessionalGlassSurface {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(
                            text = stringResource(R.string.label_battery_persistence),
                            style = MaterialTheme.typography.titleLarge,
                            color = TextPrimary
                        )
                        Text(
                            text = if (isBatteryOptimized) stringResource(R.string.desc_battery_optimized) else stringResource(R.string.desc_battery_unrestricted),
                            style = MaterialTheme.typography.bodyMedium,
                            color = if (isBatteryOptimized) MatrixGold else IntegrityGreen
                        )
                    }
                    if (isBatteryOptimized) {
                        Button(
                            onClick = {
                                val intent = Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)
                                context.startActivity(intent)
                            },
                            colors = ButtonDefaults.buttonColors(containerColor = LiquidCyan.copy(alpha = 0.12f)),
                            border = BorderStroke(width = 0.5.dp, color = LiquidCyan),
                            shape = RoundedCornerShape(12.dp)
                        ) {
                            Text(text = stringResource(R.string.btn_fix), color = LiquidCyan)
                        }
                    } else {
                        Icon(
                            imageVector = Icons.Default.CheckCircle,
                            contentDescription = null,
                            tint = IntegrityGreen,
                            modifier = Modifier.size(32.dp)
                        )
                    }
                }
            }
        }

        Spacer(modifier = Modifier.height(28.dp))
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600, delayMillis = 400)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600, delayMillis = 400)) { it / 3 }
        ) {
            ProfessionalGlassSurface {
                Column(
                    modifier = Modifier.fillMaxWidth(),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    Text(
                        text = stringResource(R.string.label_service_control),
                        style = MaterialTheme.typography.titleLarge,
                        color = TextPrimary
                    )
                    Text(
                        text = stringResource(R.string.desc_restart_server),
                        style = MaterialTheme.typography.bodyMedium,
                        color = TextSecondary
                    )
                    Button(
                        onClick = onRestartServer,
                        modifier = Modifier.fillMaxWidth().height(48.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = LiquidCyan.copy(alpha = 0.12f)),
                        border = BorderStroke(width = 0.5.dp, color = LiquidCyan),
                        shape = RoundedCornerShape(14.dp)
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Icon(imageVector = Icons.Default.Refresh, contentDescription = null, modifier = Modifier.size(18.dp), tint = LiquidCyan)
                            Text(text = stringResource(R.string.label_restart_server), color = LiquidCyan, style = MaterialTheme.typography.labelLarge)
                        }
                    }
                }
            }
        }

        Spacer(modifier = Modifier.height(28.dp))
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600, delayMillis = 500)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600, delayMillis = 500)) { it / 3 }
        ) {
            DeviceAttestationCard(context = LocalContext.current)
        }
    }
}

@Composable
fun DeviceAttestationCard(context: Context) {
    val evaluator = remember { DeviceIntegrityRegistry(context = context) }
    val report by produceState(
        initialValue = IntegrityReport(
            score = 100,
            tier = TrustTier.TRUSTED,
            isBootloaderLocked = true,
            isNotRooted = true,
            isDevOptionsDisabled = true,
            isUsbDebuggingDisabled = true,
            isAppIntegrityValid = true,
            isSecureLockscreenEnabled = true,
        ),
    ) {
        withContext(Dispatchers.IO) { value = evaluator.runAttestationPipeline() }
    }

    ProfessionalGlassSurface(tint = if (report.score >= 85) IntegrityGreen else AlertRed, blur = 20f) {
        Row(
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier.fillMaxWidth()
        ) {
            Column {
                Text(
                    text = stringResource(R.string.header_integrity_core),
                    style = MaterialTheme.typography.labelLarge,
                    color = LiquidCyan,
                    letterSpacing = 2.sp
                )
                Text(
                    text = stringResource(report.tier.labelRes),
                    color = report.tier.color,
                    style = MaterialTheme.typography.labelMedium
                )
            }
            Text(
                text = report.score.toString(),
                style = MaterialTheme.typography.headlineLarge,
                color = report.tier.color
            )
        }
        Spacer(modifier = Modifier.height(24.dp))
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            MetricRow(label = stringResource(R.string.label_bootloader), pass = report.isBootloaderLocked)
            MetricRow(label = stringResource(R.string.label_root), pass = report.isNotRooted)
            MetricRow(label = stringResource(R.string.label_dev_module), pass = report.isDevOptionsDisabled)
            MetricRow(label = stringResource(R.string.label_adb), pass = report.isUsbDebuggingDisabled)
        }
    }
}

@Composable
fun MetricRow(label: String, pass: Boolean) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Text(
            text = label,
            color = TextSecondary,
            style = MaterialTheme.typography.bodyMedium
        )
        Text(
            text = if (pass) stringResource(R.string.label_secure) else stringResource(R.string.label_fail),
            color = if (pass) IntegrityGreen else AlertRed,
            fontWeight = FontWeight.Bold,
            style = MaterialTheme.typography.bodyMedium
        )
    }
}

@Composable
fun PairingScreen(
    trustState: TrustState = TrustState.UNPAIRED,
    phoneFingerprint: String = "",
    windowsFingerprint: String = "",
    onInitiatePairing: () -> Unit = {},
    onCancelPairing: () -> Unit = {},
    onConfirmPairing: (String) -> Unit = {},
    onForgetTrust: () -> Unit = {}
) {
    var visible by remember { mutableStateOf(value = false) }
    LaunchedEffect(Unit) { visible = true }

    val scrollState = rememberScrollState()

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(24.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800)) + 
                    scaleIn(initialScale = 0.85f)
        ) {
            Text(
                text = stringResource(R.string.header_device_pairing),
                style = MaterialTheme.typography.headlineSmall,
                color = LiquidCyan,
                fontWeight = FontWeight.Bold,
                letterSpacing = 4.sp
            )
        }
        Spacer(modifier = Modifier.height(20.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 200))
        ) {
            ProfessionalGlassSurface(modifier = Modifier.fillMaxWidth()) {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text(
                        text = "PAIRING STATUS",
                        style = MaterialTheme.typography.labelSmall,
                        color = LiquidCyan
                    )
                    val (statusMsg, statusColor) = when (trustState) {
                        TrustState.UNPAIRED, TrustState.REPAIRING -> stringResource(R.string.desc_unpaired_status) to TextSecondary
                        TrustState.PAIRING_REQUESTED -> stringResource(R.string.desc_pairing_requested_status) to MatrixGold
                        TrustState.PAIRED -> stringResource(R.string.desc_paired_status) to IntegrityGreen
                        TrustState.PAIRING_DENIED -> stringResource(R.string.desc_pairing_denied_status) to AlertRed
                        TrustState.KEY_MISMATCH -> stringResource(R.string.desc_key_mismatch_status) to AlertRed
                    }
                    Text(
                        text = statusMsg,
                        style = MaterialTheme.typography.bodyMedium,
                        color = statusColor,
                        fontWeight = FontWeight.Bold
                    )
                }
            }
        }

        Spacer(modifier = Modifier.height(24.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 300))
        ) {
            ProfessionalGlassSurface(modifier = Modifier.fillMaxWidth()) {
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text(
                        text = "CRYPTOGRAPHIC IDENTITY",
                        style = MaterialTheme.typography.labelSmall,
                        color = LiquidCyan
                    )
                    Text(
                        text = stringResource(R.string.label_phone_fingerprint),
                        style = MaterialTheme.typography.labelSmall,
                        color = TextSecondary
                    )
                    Text(
                        text = phoneFingerprint.ifBlank { "COMPUTING..." },
                        style = MaterialTheme.typography.bodySmall,
                        color = TextPrimary,
                        fontSize = 11.sp
                    )
                    Spacer(modifier = Modifier.height(4.dp))
                    Text(
                        text = stringResource(R.string.label_windows_fingerprint),
                        style = MaterialTheme.typography.labelSmall,
                        color = TextSecondary
                    )
                    val (fpText, fpColor) = when {
                        trustState == TrustState.PAIRED && windowsFingerprint.isNotBlank() && windowsFingerprint != "NONE" ->
                            windowsFingerprint to IntegrityGreen
                        trustState == TrustState.PAIRED ->
                            "PAIRED & PINNED" to IntegrityGreen
                        else ->
                            "NOT PINNED" to AlertRed
                    }
                    Text(
                        text = fpText,
                        style = MaterialTheme.typography.bodySmall,
                        color = fpColor,
                        fontSize = 11.sp
                    )
                }
            }
        }

        Spacer(modifier = Modifier.height(32.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 400)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 800, delayMillis = 400)) { it / 2 }
        ) {
            Column(
                modifier = Modifier.fillMaxWidth(),
                verticalArrangement = Arrangement.spacedBy(16.dp)
            ) {
                when (trustState) {
                    TrustState.UNPAIRED, TrustState.REPAIRING, TrustState.PAIRING_DENIED -> {
                        TacticalAction(
                            label = stringResource(R.string.label_initiate_pairing),
                            accentColor = LiquidCyan,
                            onClick = onInitiatePairing
                        )
                    }
                    TrustState.PAIRING_REQUESTED -> {
                        var pinInput by remember { mutableStateOf("") }
                        ProfessionalGlassSurface(
                            modifier = Modifier.fillMaxWidth(),
                            tint = LiquidCyan,
                            alpha = 0.18f,
                        ) {
                            Column(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalAlignment = Alignment.CenterHorizontally,
                            ) {
                                Text(
                                    text = "ENTER 6-DIGIT PIN DISPLAYED ON PC",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = LiquidCyan,
                                    letterSpacing = 1.5.sp,
                                )
                                Spacer(modifier = Modifier.height(12.dp))
                                OutlinedTextField(
                                    value = pinInput,
                                    onValueChange = { input ->
                                        if ((input.length <= 6) && input.all { it.isDigit() }) {
                                            pinInput = input
                                        }
                                    },
                                    modifier = Modifier.fillMaxWidth(),
                                    textStyle = androidx.compose.ui.text.TextStyle(
                                        color = LiquidCyan,
                                        fontSize = 28.sp,
                                        fontWeight = FontWeight.Bold,
                                        fontFamily = androidx.compose.ui.text.font.FontFamily.Monospace,
                                        textAlign = TextAlign.Center,
                                        letterSpacing = 6.sp,
                                    ),
                                    singleLine = true,
                                    keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(
                                        keyboardType = androidx.compose.ui.text.input.KeyboardType.Number
                                    ),
                                    colors = OutlinedTextFieldDefaults.colors(
                                        focusedBorderColor = LiquidCyan,
                                        unfocusedBorderColor = TextSecondary.copy(alpha = 0.5f),
                                        focusedContainerColor = Color.Black.copy(alpha = 0.45f),
                                        unfocusedContainerColor = Color.Black.copy(alpha = 0.3f),
                                    ),
                                    shape = RoundedCornerShape(12.dp),
                                )
                                Spacer(modifier = Modifier.height(16.dp))
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                                ) {
                                    TacticalAction(
                                        label = stringResource(R.string.label_cancel_pairing),
                                        accentColor = AlertRed,
                                        onClick = onCancelPairing,
                                        modifier = Modifier.weight(1f),
                                    )
                                    TacticalAction(
                                        label = stringResource(R.string.btn_accept),
                                        accentColor = IntegrityGreen,
                                        onClick = { onConfirmPairing(pinInput) },
                                        modifier = Modifier.weight(1f),
                                        enabled = pinInput.length == 6,
                                    )
                                }
                            }
                        }
                    }
                    TrustState.PAIRED -> {
                        TacticalAction(
                            label = stringResource(R.string.label_forget_trust),
                            accentColor = AlertRed,
                            onClick = onForgetTrust
                        )
                    }
                    TrustState.KEY_MISMATCH -> {
                        TacticalAction(
                            label = stringResource(R.string.label_forget_trust),
                            accentColor = AlertRed,
                            onClick = onForgetTrust
                        )
                    }
                }
            }
        }
    }
}

@Composable
fun LaptopControlScreen(
    isConnected: Boolean,
    volumeLevel: Int = 50,
    brightnessLevel: Int = 50,
    isMuted: Boolean = false,
    onLanActionRequested: (String) -> Unit
) {
    val scrollState = rememberScrollState()
    var visible by remember { mutableStateOf(value = false) }
    LaunchedEffect(Unit) { visible = true }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(24.dp)
    ) {
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(600)) + slideInVertically(animationSpec = tween(600)) { -it / 4 }
        ) {
            Text(
                text = "WINDOWS REMOTE CONTROL",
                style = MaterialTheme.typography.labelLarge,
                color = LiquidCyan,
                letterSpacing = 4.sp
            )
        }

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(600, delayMillis = 100)) + slideInVertically(animationSpec = tween(600, delayMillis = 100)) { it / 3 }
        ) {
            Column(verticalArrangement = Arrangement.spacedBy(20.dp)) {
                LiquidGlassVolumeControl(
                    volumeLevel = volumeLevel,
                    isMuted = isMuted,
                    onVolumeChange = { level -> onLanActionRequested("volume_set:$level") },
                    onVolumeUp = { onLanActionRequested("VOL_UP") },
                    onVolumeDown = { onLanActionRequested("VOL_DOWN") },
                    onToggleMute = { onLanActionRequested("volume_mute") },
                    enabled = isConnected
                )

                LiquidGlassBrightnessControl(
                    brightnessLevel = brightnessLevel,
                    onBrightnessChange = { level -> onLanActionRequested("brightness_set:$level") },
                    onBrightnessUp = { onLanActionRequested("BRIGHT_UP") },
                    onBrightnessDown = { onLanActionRequested("BRIGHT_DOWN") },
                    enabled = isConnected
                )
            }
        }
    }
}

@Composable
fun SystemAppsScreen(
    isConnected: Boolean,
    onLanActionRequested: (String) -> Unit
) {
    val scrollState = rememberScrollState()
    var visible by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { visible = true }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(24.dp)
    ) {
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(600)) + slideInVertically(animationSpec = tween(600)) { -it / 4 }
        ) {
            Text(
                text = stringResource(R.string.nav_apps),
                style = MaterialTheme.typography.labelLarge,
                color = LiquidCyan,
                letterSpacing = 4.sp
            )
        }

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(600, delayMillis = 100)) + slideInVertically(animationSpec = tween(600, delayMillis = 100)) { it / 3 }
        ) {
            LiquidGlassAppLauncher(
                onLaunchApp = onLanActionRequested,
                enabled = isConnected
            )
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TetherNavigationShell(
    laptopTelemetry: LaptopTelemetry = LaptopTelemetry(),
    onLaptopCardClick: () -> Unit = {},
    statusText: String,
    statusColor: Color,
    connectionStatus: String,
    isConnected: Boolean,
    isPanicActive: Boolean,
    verificationStep: TrustVerificationStep,
    trustState: TrustState = TrustState.UNPAIRED,
    phoneFingerprint: String = "",
    windowsFingerprint: String = "",
    volumeLevel: Int = 50,
    brightnessLevel: Int = 50,
    isMuted: Boolean = false,
    grantedCapabilities: Set<String> = emptySet(),
    onUnlockClick: () -> Unit,
    onLockClick: () -> Unit,
    onPanicClick: () -> Unit,
    onSideRestore: () -> Unit,
    onSelectLaptop: () -> Unit,
    onTriggerStepVerification: (TrustVerificationStep) -> Unit,
    onLaptopActionClick: (String) -> Unit,
    onRestartServer: () -> Unit,
    onInitiatePairing: () -> Unit = {},
    onCancelPairing: () -> Unit = {},
    onConfirmPairing: (String) -> Unit = {},
    onForgetTrust: () -> Unit = {},
    permissionItems: List<PermissionItemState> = emptyList(),
    showPermissionsBanner: Boolean = false,
    missingPermissionsCount: Int = 0,
    onOpenAppSettings: () -> Unit = {},
    onGrantAllMissingPermissions: () -> Unit = {},
    onDismissPermissionsBanner: () -> Unit = {},
) {
    val drawerState = rememberDrawerState(initialValue = DrawerValue.Closed)
    val scope = rememberCoroutineScope()
    var currentScreen by remember { mutableStateOf(AppScreen.TELEMETRY_DASHBOARD) }
    var showLinkControlDialog by remember { mutableStateOf(false) }

    if (showLinkControlDialog) {
        LinkServiceDialog(
            onRestartService = onRestartServer,
            onConfigureHost = onSelectLaptop,
            onDismiss = { showLinkControlDialog = false }
        )
    }

    ModalNavigationDrawer(
        drawerState = drawerState,
        drawerContent = {
            ModalDrawerSheet(
                drawerContainerColor = Color.Transparent,
                drawerContentColor = TextSecondary,
                modifier = Modifier.width(320.dp).fillMaxHeight()
            ) {
                Box(modifier = Modifier.fillMaxSize()) {
                    Box(
                        modifier = Modifier
                            .fillMaxSize()
                            .background(DeepSpace.copy(alpha = 0.85f))
                            .graphicsLayer {
                                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                                    renderEffect = RenderEffect
                                        .createBlurEffect(40f, 40f, Shader.TileMode.CLAMP)
                                        .asComposeRenderEffect()
                                }
                            }
                    )
                    Column(modifier = Modifier.fillMaxSize().padding(horizontal = 24.dp).verticalScroll(rememberScrollState())) {
                        Spacer(modifier = Modifier.height(64.dp))
                        Text(
                            text = stringResource(R.string.nav_command_interface),
                            style = MaterialTheme.typography.labelMedium,
                            color = LiquidCyan
                        )
                        Spacer(modifier = Modifier.height(48.dp))

                        val navItems = listOf(
                            Triple(stringResource(R.string.nav_dashboard), Icons.Default.Home, AppScreen.TELEMETRY_DASHBOARD),
                            Triple("REMOTE DESKTOP", Icons.Default.DesktopWindows, AppScreen.REMOTE_DESKTOP),
                            Triple("ADVANCED AUDIO", Icons.Default.VolumeUp, AppScreen.ADVANCED_AUDIO),
                            Triple("REMOTE TERMINAL", Icons.Default.Terminal, AppScreen.REMOTE_TERMINAL),
                            Triple("CLIPBOARD SYNC", Icons.Default.ContentPaste, AppScreen.CLIPBOARD),
                            Triple("NOTIFICATIONS", Icons.Default.Notifications, AppScreen.NOTIFICATIONS),
                            Triple("WINDOWS ADMIN", Icons.Default.AdminPanelSettings, AppScreen.WINDOWS_ADMIN),
                            Triple("APP MANAGER", Icons.Default.Apps, AppScreen.APP_MANAGEMENT),
                            Triple("AUTOMATION", Icons.Default.AutoFixHigh, AppScreen.AUTOMATION),
                            Triple("FILE SHARING", Icons.Default.Folder, AppScreen.FILE_TRANSFER),
                            Triple("REMOTE INPUT", Icons.Default.TouchApp, AppScreen.REMOTE_INPUT),
                            Triple("PERMISSIONS", Icons.Default.CheckCircle, AppScreen.PERMISSIONS),
                            Triple(stringResource(R.string.nav_apps), Icons.Default.Refresh, AppScreen.SYSTEM_APPS),
                            Triple(stringResource(R.string.nav_security), Icons.Default.Settings, AppScreen.SECURITY_SETTINGS),
                            Triple(stringResource(R.string.nav_pair), Icons.Default.QrCode, AppScreen.PAIRING),
                        )

                        navItems.forEach { (label, icon, screen) ->
                            NavigationDrawerItem(
                                label = { Text(label, style = MaterialTheme.typography.labelLarge) },
                                selected = currentScreen == screen,
                                icon = { Icon(icon, contentDescription = null) },
                                colors = NavigationDrawerItemDefaults.colors(
                                    selectedContainerColor = LiquidCyan.copy(alpha = 0.12f),
                                    unselectedContainerColor = Color.Transparent,
                                    selectedIconColor = LiquidCyan,
                                    unselectedIconColor = TextSecondary,
                                    selectedTextColor = LiquidCyan,
                                    unselectedTextColor = TextSecondary
                                ),
                                shape = RoundedCornerShape(20.dp),
                                onClick = {
                                    currentScreen = screen
                                    scope.launch { drawerState.close() }
                                }
                            )
                            Spacer(modifier = Modifier.height(8.dp))
                        }
                    }
                }
            }
        }
    ) {
        Scaffold(
            topBar = {
                CenterAlignedTopAppBar(
                    title = {
                        Text(
                            text = stringResource(R.string.app_title),
                            style = MaterialTheme.typography.headlineSmall,
                            color = TextPrimary
                        )
                    },
                    navigationIcon = {
                        IconButton(onClick = { scope.launch { drawerState.open() } }) {
                            Icon(Icons.Default.Menu, contentDescription = null, tint = LiquidCyan)
                        }
                    },
                    actions = {
                        IconButton(onClick = { showLinkControlDialog = true }) {
                            Icon(Icons.Default.Settings, contentDescription = null, tint = LiquidCyan)
                        }
                    },
                    colors = TopAppBarDefaults.topAppBarColors(containerColor = Color.Transparent)
                )
            },
            containerColor = Color.Transparent
        ) { paddingValues ->
            Box(modifier = Modifier.fillMaxSize().padding(paddingValues)) {
                AnimatedContent(
                    targetState = currentScreen,
                    transitionSpec = {
                        (fadeIn(animationSpec = spring(stiffness = Spring.StiffnessLow)) + 
                         scaleIn(initialScale = 0.96f, animationSpec = spring(stiffness = Spring.StiffnessLow)))
                            .togetherWith(
                                fadeOut(animationSpec = spring(stiffness = Spring.StiffnessLow)) + 
                                scaleOut(targetScale = 1.04f, animationSpec = spring(stiffness = Spring.StiffnessLow)),
                            )
                    },
                    label = "ScreenTransition"
                ) { screen ->
                    when (screen) {
                        AppScreen.TELEMETRY_DASHBOARD -> TetherAppScreen(
                            laptopTelemetry = laptopTelemetry,
                            windowsFingerprint = windowsFingerprint,
                            onLaptopCardClick = onLaptopCardClick,
                            statusText = statusText,
                            statusColor = statusColor,
                            connectionStatus = connectionStatus,
                            isConnected = isConnected,
                            isPanicActive = isPanicActive,
                            verificationStep = verificationStep,
                            volumeLevel = volumeLevel,
                            brightnessLevel = brightnessLevel,
                            isMuted = isMuted,
                            grantedCapabilities = grantedCapabilities,
                            showPermissionsBanner = showPermissionsBanner,
                            missingPermissionsCount = missingPermissionsCount,
                            onNavigateToPermissions = { currentScreen = AppScreen.PERMISSIONS },
                            onDismissPermissionsBanner = onDismissPermissionsBanner,
                            onUnlockClick = onUnlockClick,
                            onLockClick = onLockClick,
                            onPanicClick = onPanicClick,
                            onSideRestore = onSideRestore,
                            onSelectLaptop = onSelectLaptop,
                            onTriggerStepVerification = onTriggerStepVerification,
                            onLanActionRequested = onLaptopActionClick
                        )
                        AppScreen.FILE_TRANSFER -> FileTransferScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.SECURITY_SETTINGS -> SettingsScreen(
                            trustState = trustState,
                            phoneFingerprint = phoneFingerprint,
                            windowsFingerprint = windowsFingerprint,
                            onRestartServer = onRestartServer,
                            onForgetTrust = onForgetTrust
                        )
                        AppScreen.LAPTOP_CONTROL -> LaptopControlScreen(
                            isConnected = isConnected,
                            volumeLevel = volumeLevel,
                            brightnessLevel = brightnessLevel,
                            isMuted = isMuted,
                            onLanActionRequested = onLaptopActionClick
                        )
                        AppScreen.SYSTEM_APPS -> SystemAppsScreen(
                            isConnected = isConnected,
                            onLanActionRequested = onLaptopActionClick
                        )
                        AppScreen.PAIRING -> PairingScreen(
                            trustState = trustState,
                            phoneFingerprint = phoneFingerprint,
                            windowsFingerprint = windowsFingerprint,
                            onInitiatePairing = onInitiatePairing,
                            onCancelPairing = onCancelPairing,
                            onConfirmPairing = onConfirmPairing,
                            onForgetTrust = onForgetTrust
                        )
                        AppScreen.REMOTE_INPUT -> RemoteInputScreen(
                            transportState = TetherLanService.instance?.currentState ?: TransportState.DISCONNECTED
                        )
                        AppScreen.PERMISSIONS -> PermissionsScreen(
                            items = permissionItems,
                            onOpenAppSettings = onOpenAppSettings,
                            onGrantAllMissing = onGrantAllMissingPermissions
                        )
                        AppScreen.REMOTE_DESKTOP -> RemoteDesktopScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.ADVANCED_AUDIO -> AdvancedAudioScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.REMOTE_TERMINAL -> RemoteTerminalScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.CLIPBOARD -> ClipboardScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.NOTIFICATIONS -> NotificationSyncScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.WINDOWS_ADMIN -> WindowsAdminScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.APP_MANAGEMENT -> ApplicationManagementScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.AUTOMATION -> AutomationScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                    }
                }
            }
        }
    }
=======
package com.tether.phone.ui.screens

import android.content.Context
import androidx.activity.compose.BackHandler
import android.content.Intent
import android.graphics.RenderEffect
import android.graphics.Shader
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import android.util.Log
import androidx.compose.animation.*
import androidx.compose.animation.core.*
import androidx.compose.foundation.*
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.VolumeUp
import androidx.compose.material.icons.filled.*
import androidx.compose.material.icons.filled.ArrowForward
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material.icons.filled.QrCode
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.TouchApp
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.asComposeRenderEffect
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import kotlinx.coroutines.launch
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tether.phone.R
import com.tether.phone.*
import com.tether.phone.ui.components.*
import com.tether.phone.ui.theme.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

@Composable
fun TetherAppScreen(
    laptopTelemetry: LaptopTelemetry = LaptopTelemetry(),
    windowsFingerprint: String = "",
    statusText: String,
    statusColor: Color,
    connectionStatus: String,
    isConnected: Boolean,
    isPanicActive: Boolean,
    verificationStep: TrustVerificationStep,
    volumeLevel: Int = 50,
    brightnessLevel: Int = 50,
    isMuted: Boolean = false,
    grantedCapabilities: Set<String> = emptySet(),
    showPermissionsBanner: Boolean = false,
    missingPermissionsCount: Int = 0,
    onNavigateToPermissions: () -> Unit = {},
    onDismissPermissionsBanner: () -> Unit = {},
    onUnlockClick: () -> Unit,
    onLockClick: () -> Unit,
    onPanicClick: () -> Unit,
    onSideRestore: () -> Unit,
    onSelectLaptop: () -> Unit,
    onLaptopCardClick: () -> Unit = {},
    onTriggerStepVerification: (TrustVerificationStep) -> Unit,
    onLanActionRequested: (String) -> Unit,
) {
    val scrollState = rememberScrollState()
    var visible by remember { mutableStateOf(value = false) }
    var showPanicConfirm by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { visible = true }

    if (showPanicConfirm) {
        AlertDialog(
            onDismissRequest = { showPanicConfirm = false },
            title = {
                Text(
                    text = "Activate Emergency Panic Mode?",
                    color = AlertRed,
                    fontWeight = FontWeight.Bold
                )
            },
            text = {
                Text(
                    text = "This will immediately terminate all active remote sessions, enforce workstation lockdown, and alert security logs.",
                    color = TextPrimary
                )
            },
            confirmButton = {
                Button(
                    onClick = {
                        showPanicConfirm = false
                        onPanicClick()
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = AlertRed)
                ) {
                    Text("ACTIVATE PANIC", color = Color.White, fontWeight = FontWeight.Bold)
                }
            },
            dismissButton = {
                OutlinedButton(
                    onClick = { showPanicConfirm = false },
                    colors = ButtonDefaults.outlinedButtonColors(contentColor = TextSecondary)
                ) {
                    Text("Cancel")
                }
            },
            containerColor = DeepSpace,
            tonalElevation = 8.dp
        )
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(horizontal = 24.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        if (showPermissionsBanner) {
            PermissionsChecklistBanner(
                missingCount = missingPermissionsCount,
                onReviewClick = onNavigateToPermissions,
                onDismiss = onDismissPermissionsBanner
            )
        }
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 1000)) + 
                    expandVertically(animationSpec = tween(durationMillis = 800, easing = TetherEase)),
        ) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(vertical = 12.dp)
                    .graphicsLayer { translationY = -scrollState.value * 0.15f },
                contentAlignment = Alignment.Center,
            ) {
                LaptopScreenCard(
                    telemetry = laptopTelemetry,
                    windowsFingerprint = windowsFingerprint,
                    onClick = onLaptopCardClick,
                )
            }
        }

        Spacer(modifier = Modifier.height(16.dp))

        AnimatedContent(
            targetState = verificationStep,
            label = "SecurityActions",
        ) { step ->
            Column(verticalArrangement = Arrangement.spacedBy(16.dp)) {
                when (step) {
                    TrustVerificationStep.NOT_IN_PANIC -> {
                        if (isPanicActive) {
                            AnimatedVisibility(
                                visible = visible,
                                enter = fadeIn(animationSpec = tween(durationMillis = 800)) + scaleIn(initialScale = 0.9f),
                            ) {
                                PanicRestoreCard(onSideRestore = onSideRestore)
                            }
                        } else {
                            AnimatedVisibility(
                                visible = visible,
                                enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 200)) + 
                                        slideInVertically(animationSpec = tween(durationMillis = 800, delayMillis = 200)) { it / 2 },
                            ) {
                                Column(verticalArrangement = Arrangement.spacedBy(16.dp)) {
                                    Row(
                                        modifier = Modifier.fillMaxWidth(),
                                        horizontalArrangement = Arrangement.spacedBy(16.dp),
                                    ) {
                                        TacticalAction(
                                            label = stringResource(R.string.label_unlock),
                                            accentColor = IntegrityGreen,
                                            onClick = onUnlockClick,
                                            modifier = Modifier.weight(1f),
                                            enabled = isConnected,
                                        )
                                        TacticalAction(
                                            label = stringResource(R.string.label_lock),
                                            accentColor = LiquidCyan,
                                            onClick = onLockClick,
                                            modifier = Modifier.weight(1f),
                                            enabled = isConnected,
                                        )
                                    }
                                    Row(
                                        modifier = Modifier.fillMaxWidth(),
                                        horizontalArrangement = Arrangement.spacedBy(16.dp),
                                    ) {
                                        TacticalAction(
                                            label = stringResource(R.string.label_target),
                                            accentColor = TextSecondary,
                                            onClick = onSelectLaptop,
                                            modifier = Modifier.weight(1f),
                                        )
                                        TacticalAction(
                                            label = stringResource(R.string.label_panic),
                                            accentColor = AlertRed,
                                            onClick = { showPanicConfirm = true },
                                            modifier = Modifier.weight(1f),
                                        )
                                    }
                                }
                            }
                        }
                    }
                    TrustVerificationStep.DEVICE_CREDENTIAL -> LoadingSecurityStep(msg = stringResource(R.string.status_verifying_security))
                    TrustVerificationStep.BIOMETRIC_FINGERPRINT -> BiometricVerificationStep { onTriggerStepVerification(step) }
                }
            }
        }

        Spacer(modifier = Modifier.height(20.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 300)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 800, delayMillis = 300)) { it / 2 },
        ) {
            Column(verticalArrangement = Arrangement.spacedBy(20.dp)) {
                LiquidGlassVolumeControl(
                    volumeLevel = volumeLevel,
                    isMuted = isMuted,
                    onVolumeChange = { level -> onLanActionRequested("volume_set:$level") },
                    onVolumeUp = { onLanActionRequested("VOL_UP") },
                    onVolumeDown = { onLanActionRequested("VOL_DOWN") },
                    onToggleMute = { onLanActionRequested("volume_mute") },
                    enabled = isConnected,
                )

                LiquidGlassBrightnessControl(
                    brightnessLevel = brightnessLevel,
                    onBrightnessChange = { level -> onLanActionRequested("brightness_set:$level") },
                    onBrightnessUp = { onLanActionRequested("BRIGHT_UP") },
                    onBrightnessDown = { onLanActionRequested("BRIGHT_DOWN") },
                    enabled = isConnected,
                )

                /* Discarded/Excluded: File Explorer & Sharing Quick Access Card
                ProfessionalGlassSurface(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable { onNavigateToFileTransfer() }
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(12.dp)
                        ) {
                            Box(
                                modifier = Modifier
                                    .size(40.dp)
                                    .background(LiquidCyan.copy(alpha = 0.15f), CircleShape),
                                contentAlignment = Alignment.Center
                            ) {
                                Icon(
                                    imageVector = Icons.Default.Folder,
                                    contentDescription = "File Explorer",
                                    tint = LiquidCyan,
                                    modifier = Modifier.size(22.dp)
                                )
                            }
                            Column {
                                Text(
                                    text = "TETHER FILES & EXPLORER",
                                    style = MaterialTheme.typography.titleSmall,
                                    fontWeight = FontWeight.Bold,
                                    color = TextPrimary
                                )
                                Text(
                                    text = "Browse PC & Phone Storage • QUIC / TLS 1.3",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = TextSecondary
                                )
                            }
                        }

                        Icon(
                            imageVector = Icons.Default.ArrowForward,
                            contentDescription = "Open File Explorer",
                            tint = LiquidCyan
                        )
                    }
                }
                */

                ProfessionalGlassSurface(modifier = Modifier.fillMaxWidth()) {
                    Text(
                        text = stringResource(R.string.header_hardware_directives),
                        style = MaterialTheme.typography.labelMedium,
                        color = LiquidCyan,
                    )
                    Spacer(modifier = Modifier.height(20.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(16.dp),
                    ) {
                        TacticalAction(
                            label = stringResource(R.string.label_sleep),
                            accentColor = MatrixGold,
                            onClick = { onLanActionRequested("PWR_SLEEP") },
                            modifier = Modifier.weight(1f),
                            enabled = isConnected,
                        )
                        TacticalAction(
                            label = stringResource(R.string.label_reboot),
                            accentColor = TextPrimary,
                            onClick = { onLanActionRequested("PWR_REBOOT") },
                            modifier = Modifier.weight(1f),
                            enabled = isConnected,
                        )
                    }
                    Spacer(modifier = Modifier.height(16.dp))
                    TacticalAction(
                        label = stringResource(R.string.label_halt_system),
                        accentColor = AlertRed,
                        onClick = { onLanActionRequested("PWR_SHUTDOWN") },
                        enabled = isConnected,
                    )
                }
            }
        }

        Spacer(modifier = Modifier.height(64.dp))
    }
}

@Composable
fun ScanningVisualizer(color: Color) {
    val density = LocalDensity.current
    val radiusTargetPx = remember(density) { with(density) { 160.dp.toPx() } }

    val infiniteTransition = rememberInfiniteTransition(label = "Scanning")
    val radius by infiniteTransition.animateFloat(
        initialValue = 0f,
        targetValue = radiusTargetPx,
        animationSpec = infiniteRepeatable(animation = tween(durationMillis = 3500, easing = LinearOutSlowInEasing)),
        label = "R",
    )
    val alpha by infiniteTransition.animateFloat(
        initialValue = 1f,
        targetValue = 0f,
        animationSpec = infiniteRepeatable(animation = tween(durationMillis = 3500, easing = LinearOutSlowInEasing)),
        label = "A",
    )
    val pulseScale by infiniteTransition.animateFloat(
        initialValue = 1f,
        targetValue = 1.1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 2000, easing = TetherEase),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "P",
    )

    Box(contentAlignment = Alignment.Center) {
        Canvas(
            modifier = Modifier
                .size(320.dp)
                .graphicsLayer {
                    scaleX = pulseScale
                    scaleY = pulseScale
                },
        ) {
            drawCircle(
                color = color.copy(alpha = alpha * 0.4f),
                radius = radius,
                style = Stroke(width = 2.5.dp.toPx()),
            )
            drawCircle(
                color = color.copy(alpha = alpha * 0.15f),
                radius = radius * 0.7f,
                style = Stroke(width = 1.5.dp.toPx()),
            )

            drawArc(
                color = Color.White.copy(alpha = alpha * 0.2f),
                startAngle = -45f,
                sweepAngle = 90f,
                useCenter = false,
                topLeft = Offset(x = center.x - radius, y = center.y - radius),
                size = androidx.compose.ui.geometry.Size(width = radius * 2, height = radius * 2),
                style = Stroke(width = 4.dp.toPx(), cap = StrokeCap.Round),
            )
        }
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text(
                text = stringResource(R.string.status_scanning),
                style = MaterialTheme.typography.labelMedium,
                color = color,
            )
            Spacer(modifier = Modifier.height(20.dp))
            Text(
                text = stringResource(R.string.label_no_host),
                style = MaterialTheme.typography.headlineMedium,
                color = TextPrimary,
                fontWeight = FontWeight.Bold,
            )
            Text(
                text = stringResource(R.string.label_broadcasting_mesh),
                style = MaterialTheme.typography.labelSmall,
                color = TextSecondary,
            )
        }
    }
}

@Composable
fun ActiveLinkVisualizer(color: Color, status: String, subStatus: String) {
    val infiniteTransition = rememberInfiniteTransition(label = "Active")
    val rotation by infiniteTransition.animateFloat(
        initialValue = 0f,
        targetValue = 360f,
        animationSpec = infiniteRepeatable(animation = tween(durationMillis = 25000, easing = LinearEasing)),
        label = "Rot",
    )
    val orbitRotation by infiniteTransition.animateFloat(
        initialValue = 360f,
        targetValue = 0f,
        animationSpec = infiniteRepeatable(animation = tween(durationMillis = 15000, easing = LinearEasing)),
        label = "Orbit",
    )
    val glowPulse by infiniteTransition.animateFloat(
        initialValue = 0.4f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 3000, easing = TetherEase),
            repeatMode = RepeatMode.Reverse,
        ),
        label = "Glow",
    )

    Box(contentAlignment = Alignment.Center) {
        Canvas(
            modifier = Modifier
                .size(320.dp)
                .graphicsLayer { alpha = 0.8f },
        ) {
            drawCircle(
                brush = Brush.radialGradient(
                    colors = listOf(color.copy(alpha = 0.3f * glowPulse), Color.Transparent),
                    radius = size.width / 1.8f,
                ),
            )
        }

        Canvas(
            modifier = Modifier
                .size(280.dp)
                .graphicsLayer { rotationZ = rotation },
        ) {
            drawArc(
                color = color,
                startAngle = 0f,
                sweepAngle = 160f,
                useCenter = false,
                style = Stroke(width = 5.dp.toPx(), cap = StrokeCap.Round),
            )
            drawArc(
                color = color.copy(alpha = 0.3f),
                startAngle = 180f,
                sweepAngle = 90f,
                useCenter = false,
                style = Stroke(width = 2.dp.toPx(), cap = StrokeCap.Round),
            )
        }

        Canvas(
            modifier = Modifier
                .size(240.dp)
                .graphicsLayer { rotationZ = orbitRotation },
        ) {
            val nodeCenter = Offset(x = size.width, y = size.height / 2)
            drawCircle(
                color = color,
                radius = 7.dp.toPx(),
                center = nodeCenter,
            )
            drawCircle(
                color = color.copy(alpha = 0.4f),
                radius = 14.dp.toPx() * glowPulse,
                center = nodeCenter,
            )

            val mirrorCenter = Offset(x = 0f, y = size.height / 2)
            drawCircle(
                color = color.copy(alpha = 0.6f),
                radius = 5.dp.toPx(),
                center = mirrorCenter,
            )
            drawCircle(
                color = color.copy(alpha = 0.2f),
                radius = 10.dp.toPx() * glowPulse,
                center = mirrorCenter,
            )
        }

        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            modifier = Modifier
                .width(180.dp)
                .graphicsLayer {
                    scaleX = (glowPulse * 0.05f) + 0.95f
                    scaleY = (glowPulse * 0.05f) + 0.95f
                },
        ) {
            Text(
                text = status,
                style = MaterialTheme.typography.headlineSmall,
                color = color,
                textAlign = TextAlign.Center,
                fontWeight = FontWeight.ExtraBold,
                lineHeight = 28.sp,
            )
            Spacer(modifier = Modifier.height(8.dp))
            Text(
                text = subStatus,
                style = MaterialTheme.typography.labelMedium,
                color = TextSecondary,
            )
        }
    }
}

@Composable
fun PanicRestoreCard(onSideRestore: () -> Unit) {
    ProfessionalGlassSurface(tint = IntegrityGreen, alpha = 0.12f) {
        Text(
            text = stringResource(R.string.status_lockdown_active),
            style = MaterialTheme.typography.labelMedium,
            color = AlertRed,
        )
        Spacer(modifier = Modifier.height(12.dp))
        Text(
            text = stringResource(R.string.panic_message),
            style = MaterialTheme.typography.bodyMedium,
            color = TextSecondary,
        )
        Spacer(modifier = Modifier.height(28.dp))
        TacticalAction(
            label = stringResource(R.string.label_restore),
            accentColor = IntegrityGreen,
            onClick = onSideRestore,
        )
    }
}

@Composable
fun LoadingSecurityStep(msg: String) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(32.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        CircularProgressIndicator(
            color = LiquidCyan,
            strokeWidth = 1.5.dp,
            modifier = Modifier.size(48.dp),
        )
        Spacer(modifier = Modifier.height(20.dp))
        Text(
            text = msg,
            style = MaterialTheme.typography.labelMedium,
            color = TextSecondary,
        )
    }
}

@Composable
fun BiometricVerificationStep(onVerify: () -> Unit) {
    ProfessionalGlassSurface(tint = LiquidCyan, alpha = 0.12f) {
        Text(
            text = stringResource(R.string.header_identity_required),
            style = MaterialTheme.typography.labelMedium,
            color = LiquidCyan
        )
        Spacer(modifier = Modifier.height(12.dp))
        Text(
            text = stringResource(R.string.identity_message),
            style = MaterialTheme.typography.bodyMedium,
            color = TextSecondary
        )
        Spacer(modifier = Modifier.height(28.dp))
        TacticalAction(
            label = stringResource(R.string.btn_verify),
            accentColor = LiquidCyan,
            onClick = onVerify
        )
    }
}

@Composable
fun SettingsScreen(
    trustState: TrustState = TrustState.UNPAIRED,
    phoneFingerprint: String = "",
    windowsFingerprint: String = "",
    onRestartServer: () -> Unit,
    onForgetTrust: () -> Unit = {},
    onCheckForUpdates: () -> Unit = {}
) {
    val context = LocalContext.current
    val powerManager = remember { context.getSystemService(Context.POWER_SERVICE) as PowerManager }
    var isBatteryOptimized by remember { mutableStateOf(value = !powerManager.isIgnoringBatteryOptimizations(context.packageName)) }

    val scrollState = rememberScrollState()
    var visible by remember { mutableStateOf(value = false) }
    LaunchedEffect(Unit) { visible = true }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(24.dp)
    ) {
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600)) { -it / 4 }
        ) {
            Text(
                text = stringResource(R.string.header_system_config),
                style = MaterialTheme.typography.labelLarge,
                color = LiquidCyan,
                letterSpacing = 4.sp
            )
        }
        Spacer(modifier = Modifier.height(28.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600, delayMillis = 150)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600, delayMillis = 150)) { it / 3 }
        ) {
            ProfessionalGlassSurface {
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text(
                        text = "TRUST & CRYPTOGRAPHIC IDENTITY",
                        style = MaterialTheme.typography.titleLarge,
                        color = TextPrimary
                    )
                    Text(
                        text = stringResource(R.string.label_phone_fingerprint),
                        style = MaterialTheme.typography.labelSmall,
                        color = LiquidCyan
                    )
                    Text(
                        text = phoneFingerprint.ifBlank { "COMPUTING..." },
                        style = MaterialTheme.typography.bodySmall,
                        color = TextPrimary,
                        fontSize = 11.sp
                    )
                    Spacer(modifier = Modifier.height(4.dp))
                    Text(
                        text = stringResource(R.string.label_windows_fingerprint),
                        style = MaterialTheme.typography.labelSmall,
                        color = LiquidCyan
                    )

                    val (fpText, fpColor) = when {
                        (trustState == TrustState.PAIRED) && windowsFingerprint.isNotBlank() && (windowsFingerprint != "NONE") ->
                            windowsFingerprint to IntegrityGreen
                        trustState == TrustState.PAIRED ->
                            "PAIRED & PINNED" to IntegrityGreen
                        else ->
                            "NOT PINNED" to AlertRed
                    }
                    Text(
                        text = fpText,
                        style = MaterialTheme.typography.bodySmall,
                        color = fpColor,
                        fontSize = 11.sp
                    )

                    if (trustState == TrustState.PAIRED) {
                        Spacer(modifier = Modifier.height(8.dp))
                        TacticalAction(
                            label = stringResource(R.string.label_forget_trust),
                            accentColor = AlertRed,
                            onClick = onForgetTrust
                        )
                    }
                }
            }
        }

        Spacer(modifier = Modifier.height(28.dp))
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600, delayMillis = 300)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600, delayMillis = 300)) { it / 3 }
        ) {
            ProfessionalGlassSurface {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(
                            text = stringResource(R.string.label_battery_persistence),
                            style = MaterialTheme.typography.titleLarge,
                            color = TextPrimary
                        )
                        Text(
                            text = if (isBatteryOptimized) stringResource(R.string.desc_battery_optimized) else stringResource(R.string.desc_battery_unrestricted),
                            style = MaterialTheme.typography.bodyMedium,
                            color = if (isBatteryOptimized) MatrixGold else IntegrityGreen
                        )
                    }
                    if (isBatteryOptimized) {
                        Button(
                            onClick = {
                                val intent = Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)
                                context.startActivity(intent)
                            },
                            colors = ButtonDefaults.buttonColors(containerColor = LiquidCyan.copy(alpha = 0.12f)),
                            border = BorderStroke(width = 0.5.dp, color = LiquidCyan),
                            shape = RoundedCornerShape(12.dp)
                        ) {
                            Text(text = stringResource(R.string.btn_fix), color = LiquidCyan)
                        }
                    } else {
                        Icon(
                            imageVector = Icons.Default.CheckCircle,
                            contentDescription = null,
                            tint = IntegrityGreen,
                            modifier = Modifier.size(32.dp)
                        )
                    }
                }
            }
        }

        Spacer(modifier = Modifier.height(28.dp))
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600, delayMillis = 400)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600, delayMillis = 400)) { it / 3 }
        ) {
            ProfessionalGlassSurface {
                Column(
                    modifier = Modifier.fillMaxWidth(),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    Text(
                        text = stringResource(R.string.label_service_control),
                        style = MaterialTheme.typography.titleLarge,
                        color = TextPrimary
                    )
                    Text(
                        text = stringResource(R.string.desc_restart_server),
                        style = MaterialTheme.typography.bodyMedium,
                        color = TextSecondary
                    )
                    Button(
                        onClick = onRestartServer,
                        modifier = Modifier.fillMaxWidth().height(48.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = LiquidCyan.copy(alpha = 0.12f)),
                        border = BorderStroke(width = 0.5.dp, color = LiquidCyan),
                        shape = RoundedCornerShape(14.dp)
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Icon(imageVector = Icons.Default.Refresh, contentDescription = null, modifier = Modifier.size(18.dp), tint = LiquidCyan)
                            Text(text = stringResource(R.string.label_restart_server), color = LiquidCyan, style = MaterialTheme.typography.labelLarge)
                        }
                    }
                }
            }
        }

        Spacer(modifier = Modifier.height(28.dp))
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600, delayMillis = 450)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600, delayMillis = 450)) { it / 3 }
        ) {
            ProfessionalGlassSurface {
                Column(
                    modifier = Modifier.fillMaxWidth(),
                    verticalArrangement = Arrangement.spacedBy(12.dp)
                ) {
                    Text(
                        text = "SECURITY & SOFTWARE UPDATES",
                        style = MaterialTheme.typography.titleLarge,
                        color = TextPrimary
                    )
                    Text(
                        text = "Installed version: v${BuildConfig.VERSION_NAME}",
                        style = MaterialTheme.typography.bodyMedium,
                        color = TextSecondary
                    )
                    Button(
                        onClick = onCheckForUpdates,
                        modifier = Modifier.fillMaxWidth().height(48.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = LiquidCyan.copy(alpha = 0.12f)),
                        border = BorderStroke(width = 0.5.dp, color = LiquidCyan),
                        shape = RoundedCornerShape(14.dp)
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Icon(imageVector = Icons.Default.SystemUpdate, contentDescription = null, modifier = Modifier.size(18.dp), tint = LiquidCyan)
                            Text(text = "CHECK FOR UPDATES", color = LiquidCyan, style = MaterialTheme.typography.labelLarge)
                        }
                    }
                }
            }
        }

        Spacer(modifier = Modifier.height(28.dp))
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 600, delayMillis = 500)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 600, delayMillis = 500)) { it / 3 }
        ) {
            DeviceAttestationCard(context = LocalContext.current)
        }
    }
}

@Composable
fun DeviceAttestationCard(context: Context) {
    val evaluator = remember { DeviceIntegrityRegistry(context = context) }
    val report by produceState(
        initialValue = IntegrityReport(
            score = 100,
            tier = TrustTier.TRUSTED,
            isBootloaderLocked = true,
            isNotRooted = true,
            isDevOptionsDisabled = true,
            isUsbDebuggingDisabled = true,
            isAppIntegrityValid = true,
            isSecureLockscreenEnabled = true,
        ),
    ) {
        withContext(Dispatchers.IO) { value = evaluator.runAttestationPipeline() }
    }

    ProfessionalGlassSurface(tint = if (report.score >= 85) IntegrityGreen else AlertRed, blur = 20f) {
        Row(
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier.fillMaxWidth()
        ) {
            Column {
                Text(
                    text = stringResource(R.string.header_integrity_core),
                    style = MaterialTheme.typography.labelLarge,
                    color = LiquidCyan,
                    letterSpacing = 2.sp
                )
                Text(
                    text = stringResource(report.tier.labelRes),
                    color = report.tier.color,
                    style = MaterialTheme.typography.labelMedium
                )
            }
            Text(
                text = report.score.toString(),
                style = MaterialTheme.typography.headlineLarge,
                color = report.tier.color
            )
        }
        Spacer(modifier = Modifier.height(24.dp))
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            MetricRow(label = stringResource(R.string.label_bootloader), pass = report.isBootloaderLocked)
            MetricRow(label = stringResource(R.string.label_root), pass = report.isNotRooted)
            MetricRow(label = stringResource(R.string.label_dev_module), pass = report.isDevOptionsDisabled)
            MetricRow(label = stringResource(R.string.label_adb), pass = report.isUsbDebuggingDisabled)
        }
    }
}

@Composable
fun MetricRow(label: String, pass: Boolean) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Text(
            text = label,
            color = TextSecondary,
            style = MaterialTheme.typography.bodyMedium
        )
        Text(
            text = if (pass) stringResource(R.string.label_secure) else stringResource(R.string.label_fail),
            color = if (pass) IntegrityGreen else AlertRed,
            fontWeight = FontWeight.Bold,
            style = MaterialTheme.typography.bodyMedium
        )
    }
}

@Composable
fun PairingScreen(
    trustState: TrustState = TrustState.UNPAIRED,
    phoneFingerprint: String = "",
    windowsFingerprint: String = "",
    onInitiatePairing: () -> Unit = {},
    onCancelPairing: () -> Unit = {},
    onConfirmPairing: (String) -> Unit = {},
    onForgetTrust: () -> Unit = {}
) {
    var visible by remember { mutableStateOf(value = false) }
    LaunchedEffect(Unit) { visible = true }

    val scrollState = rememberScrollState()

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(24.dp),
        horizontalAlignment = Alignment.CenterHorizontally
    ) {
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800)) + 
                    scaleIn(initialScale = 0.85f)
        ) {
            Text(
                text = stringResource(R.string.header_device_pairing),
                style = MaterialTheme.typography.headlineSmall,
                color = LiquidCyan,
                fontWeight = FontWeight.Bold,
                letterSpacing = 4.sp
            )
        }
        Spacer(modifier = Modifier.height(20.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 200))
        ) {
            ProfessionalGlassSurface(modifier = Modifier.fillMaxWidth()) {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text(
                        text = "PAIRING STATUS",
                        style = MaterialTheme.typography.labelSmall,
                        color = LiquidCyan
                    )
                    val (statusMsg, statusColor) = when (trustState) {
                        TrustState.UNPAIRED, TrustState.REPAIRING -> stringResource(R.string.desc_unpaired_status) to TextSecondary
                        TrustState.PAIRING_REQUESTED -> stringResource(R.string.desc_pairing_requested_status) to MatrixGold
                        TrustState.PAIRED -> stringResource(R.string.desc_paired_status) to IntegrityGreen
                        TrustState.PAIRING_DENIED -> stringResource(R.string.desc_pairing_denied_status) to AlertRed
                        TrustState.KEY_MISMATCH -> stringResource(R.string.desc_key_mismatch_status) to AlertRed
                    }
                    Text(
                        text = statusMsg,
                        style = MaterialTheme.typography.bodyMedium,
                        color = statusColor,
                        fontWeight = FontWeight.Bold
                    )
                }
            }
        }

        Spacer(modifier = Modifier.height(24.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 300))
        ) {
            ProfessionalGlassSurface(modifier = Modifier.fillMaxWidth()) {
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text(
                        text = "CRYPTOGRAPHIC IDENTITY",
                        style = MaterialTheme.typography.labelSmall,
                        color = LiquidCyan
                    )
                    Text(
                        text = stringResource(R.string.label_phone_fingerprint),
                        style = MaterialTheme.typography.labelSmall,
                        color = TextSecondary
                    )
                    Text(
                        text = phoneFingerprint.ifBlank { "COMPUTING..." },
                        style = MaterialTheme.typography.bodySmall,
                        color = TextPrimary,
                        fontSize = 11.sp
                    )
                    Spacer(modifier = Modifier.height(4.dp))
                    Text(
                        text = stringResource(R.string.label_windows_fingerprint),
                        style = MaterialTheme.typography.labelSmall,
                        color = TextSecondary
                    )
                    val (fpText, fpColor) = when {
                        trustState == TrustState.PAIRED && windowsFingerprint.isNotBlank() && windowsFingerprint != "NONE" ->
                            windowsFingerprint to IntegrityGreen
                        trustState == TrustState.PAIRED ->
                            "PAIRED & PINNED" to IntegrityGreen
                        else ->
                            "NOT PINNED" to AlertRed
                    }
                    Text(
                        text = fpText,
                        style = MaterialTheme.typography.bodySmall,
                        color = fpColor,
                        fontSize = 11.sp
                    )
                }
            }
        }

        Spacer(modifier = Modifier.height(32.dp))

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(durationMillis = 800, delayMillis = 400)) + 
                    slideInVertically(animationSpec = tween(durationMillis = 800, delayMillis = 400)) { it / 2 }
        ) {
            Column(
                modifier = Modifier.fillMaxWidth(),
                verticalArrangement = Arrangement.spacedBy(16.dp)
            ) {
                when (trustState) {
                    TrustState.UNPAIRED, TrustState.REPAIRING, TrustState.PAIRING_DENIED -> {
                        TacticalAction(
                            label = stringResource(R.string.label_initiate_pairing),
                            accentColor = LiquidCyan,
                            onClick = onInitiatePairing
                        )
                    }
                    TrustState.PAIRING_REQUESTED -> {
                        var pinInput by remember { mutableStateOf("") }
                        ProfessionalGlassSurface(
                            modifier = Modifier.fillMaxWidth(),
                            tint = LiquidCyan,
                            alpha = 0.18f,
                        ) {
                            Column(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalAlignment = Alignment.CenterHorizontally,
                            ) {
                                Text(
                                    text = "ENTER 6-DIGIT PIN DISPLAYED ON PC",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = LiquidCyan,
                                    letterSpacing = 1.5.sp,
                                )
                                Spacer(modifier = Modifier.height(12.dp))
                                OutlinedTextField(
                                    value = pinInput,
                                    onValueChange = { input ->
                                        val digitsOnly = input.filter { it.isDigit() }.take(6)
                                        pinInput = digitsOnly
                                    },
                                    modifier = Modifier.fillMaxWidth(),
                                    textStyle = androidx.compose.ui.text.TextStyle(
                                        color = LiquidCyan,
                                        fontSize = 28.sp,
                                        fontWeight = FontWeight.Bold,
                                        fontFamily = androidx.compose.ui.text.font.FontFamily.Monospace,
                                        textAlign = TextAlign.Center,
                                        letterSpacing = 6.sp,
                                    ),
                                    singleLine = true,
                                    keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(
                                        keyboardType = androidx.compose.ui.text.input.KeyboardType.Number
                                    ),
                                    colors = OutlinedTextFieldDefaults.colors(
                                        focusedBorderColor = LiquidCyan,
                                        unfocusedBorderColor = TextSecondary.copy(alpha = 0.5f),
                                        focusedContainerColor = Color.Black.copy(alpha = 0.45f),
                                        unfocusedContainerColor = Color.Black.copy(alpha = 0.3f),
                                    ),
                                    shape = RoundedCornerShape(12.dp),
                                )
                                Spacer(modifier = Modifier.height(16.dp))
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                                ) {
                                    TacticalAction(
                                        label = stringResource(R.string.label_cancel_pairing),
                                        accentColor = AlertRed,
                                        onClick = onCancelPairing,
                                        modifier = Modifier.weight(1f),
                                    )
                                    TacticalAction(
                                        label = stringResource(R.string.btn_accept),
                                        accentColor = IntegrityGreen,
                                        onClick = { onConfirmPairing(pinInput) },
                                        modifier = Modifier.weight(1f),
                                        enabled = pinInput.length == 6,
                                    )
                                }
                            }
                        }
                    }
                    TrustState.PAIRED -> {
                        TacticalAction(
                            label = stringResource(R.string.label_forget_trust),
                            accentColor = AlertRed,
                            onClick = onForgetTrust
                        )
                    }
                    TrustState.KEY_MISMATCH -> {
                        TacticalAction(
                            label = stringResource(R.string.label_forget_trust),
                            accentColor = AlertRed,
                            onClick = onForgetTrust
                        )
                    }
                }
            }
        }
    }
}

@Composable
fun LaptopControlScreen(
    isConnected: Boolean,
    volumeLevel: Int = 50,
    brightnessLevel: Int = 50,
    isMuted: Boolean = false,
    onLanActionRequested: (String) -> Unit
) {
    val scrollState = rememberScrollState()
    var visible by remember { mutableStateOf(value = false) }
    LaunchedEffect(Unit) { visible = true }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(scrollState)
            .padding(24.dp),
        verticalArrangement = Arrangement.spacedBy(24.dp)
    ) {
        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(600)) + slideInVertically(animationSpec = tween(600)) { -it / 4 }
        ) {
            Text(
                text = "WINDOWS REMOTE CONTROL",
                style = MaterialTheme.typography.labelLarge,
                color = LiquidCyan,
                letterSpacing = 4.sp
            )
        }

        AnimatedVisibility(
            visible = visible,
            enter = fadeIn(animationSpec = tween(600, delayMillis = 100)) + slideInVertically(animationSpec = tween(600, delayMillis = 100)) { it / 3 }
        ) {
            Column(verticalArrangement = Arrangement.spacedBy(20.dp)) {
                LiquidGlassVolumeControl(
                    volumeLevel = volumeLevel,
                    isMuted = isMuted,
                    onVolumeChange = { level -> onLanActionRequested("volume_set:$level") },
                    onVolumeUp = { onLanActionRequested("VOL_UP") },
                    onVolumeDown = { onLanActionRequested("VOL_DOWN") },
                    onToggleMute = { onLanActionRequested("volume_mute") },
                    enabled = isConnected
                )

                LiquidGlassBrightnessControl(
                    brightnessLevel = brightnessLevel,
                    onBrightnessChange = { level -> onLanActionRequested("brightness_set:$level") },
                    onBrightnessUp = { onLanActionRequested("BRIGHT_UP") },
                    onBrightnessDown = { onLanActionRequested("BRIGHT_DOWN") },
                    enabled = isConnected
                )
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TetherNavigationShell(
    laptopTelemetry: LaptopTelemetry = LaptopTelemetry(),
    onLaptopCardClick: () -> Unit = {},
    statusText: String,
    statusColor: Color,
    connectionStatus: String,
    isConnected: Boolean,
    isPanicActive: Boolean,
    verificationStep: TrustVerificationStep,
    trustState: TrustState = TrustState.UNPAIRED,
    phoneFingerprint: String = "",
    windowsFingerprint: String = "",
    volumeLevel: Int = 50,
    brightnessLevel: Int = 50,
    isMuted: Boolean = false,
    grantedCapabilities: Set<String> = emptySet(),
    onUnlockClick: () -> Unit,
    onLockClick: () -> Unit,
    onPanicClick: () -> Unit,
    onSideRestore: () -> Unit,
    onSelectLaptop: () -> Unit,
    onTriggerStepVerification: (TrustVerificationStep) -> Unit,
    onLaptopActionClick: (String) -> Unit,
    onRestartServer: () -> Unit,
    onInitiatePairing: () -> Unit = {},
    onCancelPairing: () -> Unit = {},
    onConfirmPairing: (String) -> Unit = {},
    onForgetTrust: () -> Unit = {},
    onCheckForUpdates: () -> Unit = {},
    permissionItems: List<PermissionItemState> = emptyList(),
    showPermissionsBanner: Boolean = false,
    missingPermissionsCount: Int = 0,
    onOpenAppSettings: () -> Unit = {},
    onGrantAllMissingPermissions: () -> Unit = {},
    onDismissPermissionsBanner: () -> Unit = {},
) {
    val drawerState = rememberDrawerState(initialValue = DrawerValue.Closed)
    val scope = rememberCoroutineScope()
    var currentScreen by remember { mutableStateOf(AppScreen.TELEMETRY_DASHBOARD) }
    var showLinkControlDialog by remember { mutableStateOf(false) }

    BackHandler(enabled = drawerState.isOpen) {
        scope.launch { drawerState.close() }
    }

    BackHandler(enabled = !drawerState.isOpen && currentScreen != AppScreen.TELEMETRY_DASHBOARD) {
        currentScreen = AppScreen.TELEMETRY_DASHBOARD
    }

    if (showLinkControlDialog) {
        LinkServiceDialog(
            onRestartService = onRestartServer,
            onConfigureHost = onSelectLaptop,
            onDismiss = { showLinkControlDialog = false }
        )
    }

    ModalNavigationDrawer(
        drawerState = drawerState,
        drawerContent = {
            ModalDrawerSheet(
                drawerContainerColor = Color.Transparent,
                drawerContentColor = TextSecondary,
                modifier = Modifier.width(320.dp).fillMaxHeight()
            ) {
                Box(modifier = Modifier.fillMaxSize()) {
                    Box(
                        modifier = Modifier
                            .fillMaxSize()
                            .background(DeepSpace.copy(alpha = 0.94f))
                    )
                    Column(modifier = Modifier.fillMaxSize().padding(horizontal = 24.dp).verticalScroll(rememberScrollState())) {
                        Spacer(modifier = Modifier.height(64.dp))
                        Text(
                            text = stringResource(R.string.nav_command_interface),
                            style = MaterialTheme.typography.labelMedium,
                            color = LiquidCyan
                        )
                        Spacer(modifier = Modifier.height(48.dp))

                        val navItems = listOf(
                            Triple(stringResource(R.string.nav_dashboard), Icons.Default.Home, AppScreen.TELEMETRY_DASHBOARD),
                            Triple("REMOTE DESKTOP", Icons.Default.DesktopWindows, AppScreen.REMOTE_DESKTOP),
                            Triple("ADVANCED AUDIO", Icons.AutoMirrored.Filled.VolumeUp, AppScreen.ADVANCED_AUDIO),
                            Triple("REMOTE TERMINAL", Icons.Default.Terminal, AppScreen.REMOTE_TERMINAL),
                            Triple("NOTIFICATIONS", Icons.Default.Notifications, AppScreen.NOTIFICATIONS),
                            Triple("SYSTEM ADMIN", Icons.Default.AdminPanelSettings, AppScreen.WINDOWS_ADMIN),
                            Triple("APP MANAGER", Icons.Default.Apps, AppScreen.APP_MANAGEMENT),
                            Triple("FILE SHARING", Icons.Default.Folder, AppScreen.FILE_TRANSFER),
                            Triple("REMOTE INPUT", Icons.Default.TouchApp, AppScreen.REMOTE_INPUT),
                            Triple("PERMISSIONS", Icons.Default.CheckCircle, AppScreen.PERMISSIONS),
                            Triple(stringResource(R.string.nav_security), Icons.Default.Settings, AppScreen.SECURITY_SETTINGS),
                            Triple(stringResource(R.string.nav_pair), Icons.Default.QrCode, AppScreen.PAIRING),
                        )

                        navItems.forEach { (label, icon, screen) ->
                            NavigationDrawerItem(
                                label = { Text(label, style = MaterialTheme.typography.labelLarge) },
                                selected = currentScreen == screen,
                                icon = { Icon(icon, contentDescription = null) },
                                colors = NavigationDrawerItemDefaults.colors(
                                    selectedContainerColor = LiquidCyan.copy(alpha = 0.12f),
                                    unselectedContainerColor = Color.Transparent,
                                    selectedIconColor = LiquidCyan,
                                    unselectedIconColor = TextSecondary,
                                    selectedTextColor = LiquidCyan,
                                    unselectedTextColor = TextSecondary
                                ),
                                shape = RoundedCornerShape(20.dp),
                                onClick = {
                                    currentScreen = screen
                                    scope.launch { drawerState.close() }
                                }
                            )
                            Spacer(modifier = Modifier.height(8.dp))
                        }
                    }
                }
            }
        }
    ) {
        Scaffold(
            topBar = {
                CenterAlignedTopAppBar(
                    title = {
                        Text(
                            text = stringResource(R.string.app_title),
                            style = MaterialTheme.typography.headlineSmall,
                            color = TextPrimary
                        )
                    },
                    navigationIcon = {
                        IconButton(onClick = { scope.launch { drawerState.open() } }) {
                            Icon(Icons.Default.Menu, contentDescription = null, tint = LiquidCyan)
                        }
                    },
                    actions = {
                        IconButton(onClick = { showLinkControlDialog = true }) {
                            Icon(Icons.Default.Settings, contentDescription = null, tint = LiquidCyan)
                        }
                    },
                    colors = TopAppBarDefaults.topAppBarColors(containerColor = Color.Transparent)
                )
            },
            containerColor = Color.Transparent
        ) { paddingValues ->
            Box(modifier = Modifier.fillMaxSize().padding(paddingValues)) {
                AnimatedContent(
                    targetState = currentScreen,
                    transitionSpec = {
                        (fadeIn(animationSpec = spring(stiffness = Spring.StiffnessLow)) + 
                         scaleIn(initialScale = 0.96f, animationSpec = spring(stiffness = Spring.StiffnessLow)))
                            .togetherWith(
                                fadeOut(animationSpec = spring(stiffness = Spring.StiffnessLow)) + 
                                scaleOut(targetScale = 1.04f, animationSpec = spring(stiffness = Spring.StiffnessLow)),
                            )
                    },
                    label = "ScreenTransition"
                ) { screen ->
                    when (screen) {
                        AppScreen.TELEMETRY_DASHBOARD -> TetherAppScreen(
                            laptopTelemetry = laptopTelemetry,
                            windowsFingerprint = windowsFingerprint,
                            onLaptopCardClick = onLaptopCardClick,
                            statusText = statusText,
                            statusColor = statusColor,
                            connectionStatus = connectionStatus,
                            isConnected = isConnected,
                            isPanicActive = isPanicActive,
                            verificationStep = verificationStep,
                            volumeLevel = volumeLevel,
                            brightnessLevel = brightnessLevel,
                            isMuted = isMuted,
                            grantedCapabilities = grantedCapabilities,
                            showPermissionsBanner = showPermissionsBanner,
                            missingPermissionsCount = missingPermissionsCount,
                            onNavigateToPermissions = { currentScreen = AppScreen.PERMISSIONS },
                            onDismissPermissionsBanner = onDismissPermissionsBanner,
                            onUnlockClick = onUnlockClick,
                            onLockClick = onLockClick,
                            onPanicClick = onPanicClick,
                            onSideRestore = onSideRestore,
                            onSelectLaptop = onSelectLaptop,
                            onTriggerStepVerification = onTriggerStepVerification,
                            onLanActionRequested = onLaptopActionClick
                        )
                        AppScreen.FILE_TRANSFER -> FileTransferScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.SECURITY_SETTINGS -> SettingsScreen(
                            trustState = trustState,
                            phoneFingerprint = phoneFingerprint,
                            windowsFingerprint = windowsFingerprint,
                            onRestartServer = onRestartServer,
                            onForgetTrust = onForgetTrust,
                            onCheckForUpdates = onCheckForUpdates
                        )
                        AppScreen.LAPTOP_CONTROL -> LaptopControlScreen(
                            isConnected = isConnected,
                            volumeLevel = volumeLevel,
                            brightnessLevel = brightnessLevel,
                            isMuted = isMuted,
                            onLanActionRequested = onLaptopActionClick
                        )
                        AppScreen.PAIRING -> PairingScreen(
                            trustState = trustState,
                            phoneFingerprint = phoneFingerprint,
                            windowsFingerprint = windowsFingerprint,
                            onInitiatePairing = onInitiatePairing,
                            onCancelPairing = onCancelPairing,
                            onConfirmPairing = onConfirmPairing,
                            onForgetTrust = onForgetTrust
                        )
                        AppScreen.REMOTE_INPUT -> RemoteInputScreen(
                            transportState = TetherLanService.instance?.currentState ?: TransportState.DISCONNECTED
                        )
                        AppScreen.PERMISSIONS -> PermissionsScreen(
                            items = permissionItems,
                            onOpenAppSettings = onOpenAppSettings,
                            onGrantAllMissing = onGrantAllMissingPermissions
                        )
                        AppScreen.REMOTE_DESKTOP -> RemoteDesktopScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.ADVANCED_AUDIO -> AdvancedAudioScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.REMOTE_TERMINAL -> RemoteTerminalScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.NOTIFICATIONS -> NotificationSyncScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.WINDOWS_ADMIN -> WindowsAdminScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                        AppScreen.APP_MANAGEMENT -> ApplicationManagementScreen(
                            onBack = { currentScreen = AppScreen.TELEMETRY_DASHBOARD }
                        )
                    }
                }
            }
        }
    }
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
}