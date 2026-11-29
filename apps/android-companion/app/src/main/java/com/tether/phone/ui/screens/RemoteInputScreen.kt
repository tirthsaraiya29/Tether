<<<<<<< HEAD
package com.tether.phone.ui.screens

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Keyboard
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Sensors
import androidx.compose.material.icons.filled.TouchApp
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tether.phone.BUTTON_STATE_DOWN
import com.tether.phone.BUTTON_STATE_UP
import com.tether.phone.InputEvent
import com.tether.phone.MOUSE_BUTTON_LEFT
import com.tether.phone.MOUSE_BUTTON_MIDDLE
import com.tether.phone.MOUSE_BUTTON_RIGHT
import com.tether.phone.RemoteInputEngine
import com.tether.phone.TetherLanService
import com.tether.phone.TransportState
import com.tether.phone.VK_BACK
import com.tether.phone.VK_CONTROL
import com.tether.phone.VK_DELETE
import com.tether.phone.VK_DOWN
import com.tether.phone.VK_ESCAPE
import com.tether.phone.VK_LEFT
import com.tether.phone.VK_LWIN
import com.tether.phone.VK_MENU
import com.tether.phone.VK_RETURN
import com.tether.phone.VK_RIGHT
import com.tether.phone.VK_SHIFT
import com.tether.phone.VK_TAB
import com.tether.phone.VK_UP
import com.tether.phone.ui.components.DeepSpaceCanvasVisualizer
import com.tether.phone.ui.components.ProfessionalGlassSurface
import com.tether.phone.ui.theme.AlertRed
import com.tether.phone.ui.theme.GlassBorder
import com.tether.phone.ui.theme.IntegrityGreen
import com.tether.phone.ui.theme.LiquidCyan
import com.tether.phone.ui.theme.MatrixGold
import com.tether.phone.ui.theme.SurfaceElevated
import com.tether.phone.ui.theme.TextMuted
import com.tether.phone.ui.theme.TextPrimary
import com.tether.phone.ui.theme.TextSecondary
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

data class TouchPoint(val id: Long, val position: Offset)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RemoteInputScreen(
    transportState: TransportState = TetherLanService.instance?.currentState ?: TransportState.DISCONNECTED,
    onBackClick: () -> Unit = {}
) {
    val context = LocalContext.current
    val haptic = LocalHapticFeedback.current
    val keyboardController = LocalSoftwareKeyboardController.current
    val focusRequester = remember { FocusRequester() }

    val inputEngine = remember { RemoteInputEngine(context) }
    val isConnected = transportState == TransportState.READY || transportState == TransportState.AUTHENTICATED

    var isKeyboardVisible by remember { mutableStateOf(false) }
    var textBuffer by remember { mutableStateOf(TextFieldValue("\u200B", androidx.compose.ui.text.TextRange(1))) }
    var showSensitivitySheet by remember { mutableStateOf(false) }

    val activeTouchPoints = remember { mutableStateListOf<TouchPoint>() }

    DisposableEffect(Unit) {
        val s = TetherLanService.instance
        s?.isHeavyTaskActive = true
        s?.currentActiveScreen = "RemoteInput"
        onDispose {
            s?.isHeavyTaskActive = false
            s?.currentActiveScreen = null
            s?.triggerFullSyncIfNeeded()
            inputEngine.stopAirMouse()
            inputEngine.releaseAllModifiers()
        }
    }

    // On link loss the host auto-releases held keys/buttons (InputInjector
    // pipe teardown), so local latches must re-sync or they desync on reconnect.
    LaunchedEffect(isConnected) {
        if (!isConnected) inputEngine.releaseAllModifiers()
    }

    Box(modifier = Modifier.fillMaxSize()) {
        DeepSpaceCanvasVisualizer()

        // Hidden BasicTextField for Soft Keyboard IME Capture
        BasicTextField(
            value = textBuffer,
            onValueChange = { newValue ->
                val newText = newValue.text
                if (newText.isEmpty()) {
                    // Backspace deleted the sentinel: reliably fires for soft keyboards (Gboard, Samsung, etc.)
                    inputEngine.triggerKeyTap(VK_BACK)
                    textBuffer = TextFieldValue("\u200B", androidx.compose.ui.text.TextRange(1))
                } else {
                    val typed = newText.replace("\u200B", "")
                    if (typed.isNotEmpty()) {
                        inputEngine.sendUnicodeText(typed)
                    }
                    textBuffer = TextFieldValue("\u200B", androidx.compose.ui.text.TextRange(1))
                }
            },
            keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(
                keyboardType = androidx.compose.ui.text.input.KeyboardType.Password,
                autoCorrectEnabled = false
            ),
            modifier = Modifier
                .size(1.dp)
                .focusRequester(focusRequester)
                .onPreviewKeyEvent { keyEvent ->
                    val isDown = keyEvent.nativeKeyEvent.action == android.view.KeyEvent.ACTION_DOWN
                    if (isDown) {
                        when (keyEvent.key) {
                            Key.Backspace -> {
                                inputEngine.triggerKeyTap(VK_BACK)
                                true
                            }
                            Key.Enter -> {
                                inputEngine.triggerKeyTap(VK_RETURN)
                                true
                            }
                            Key.Escape -> {
                                inputEngine.triggerKeyTap(VK_ESCAPE)
                                true
                            }
                            Key.Tab -> {
                                inputEngine.triggerKeyTap(VK_TAB)
                                true
                            }
                            Key.DirectionLeft -> {
                                inputEngine.triggerKeyTap(VK_LEFT, isExtended = true)
                                true
                            }
                            Key.DirectionRight -> {
                                inputEngine.triggerKeyTap(VK_RIGHT, isExtended = true)
                                true
                            }
                            Key.DirectionUp -> {
                                inputEngine.triggerKeyTap(VK_UP, isExtended = true)
                                true
                            }
                            Key.DirectionDown -> {
                                inputEngine.triggerKeyTap(VK_DOWN, isExtended = true)
                                true
                            }
                            Key.Delete -> {
                                inputEngine.triggerKeyTap(VK_DELETE, isExtended = true)
                                true
                            }
                            else -> false
                        }
                    } else false
                }
        )

        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(16.dp)
        ) {
            // Top Bar
            RemoteInputTopBar(
                transportState = transportState,
                isAirMouseActive = inputEngine.isAirMouseActive,
                isKeyboardVisible = isKeyboardVisible,
                onToggleAirMouse = {
                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                    inputEngine.toggleAirMouse()
                },
                onToggleKeyboard = {
                    haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                    isKeyboardVisible = !isKeyboardVisible
                    if (isKeyboardVisible) {
                        focusRequester.requestFocus()
                        keyboardController?.show()
                    } else {
                        keyboardController?.hide()
                    }
                },
                onOpenSensitivity = {
                    haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                    showSensitivitySheet = true
                }
            )

            Spacer(modifier = Modifier.height(12.dp))

            // Quick Modifier Key Strip
            QuickModifierStrip(
                inputEngine = inputEngine,
                onKeyClick = { vkCode ->
                    haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                    inputEngine.toggleModifier(vkCode)
                }
            )

            Spacer(modifier = Modifier.height(12.dp))

            // Main Trackpad Touch Canvas Area
            Box(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxWidth()
            ) {
                ProfessionalGlassSurface(
                    modifier = Modifier.fillMaxSize(),
                    alpha = 0.15f
                ) {
                    Box(
                        modifier = Modifier
                            .fillMaxSize()
                            .clip(RoundedCornerShape(28.dp))
                            .pointerInput(isConnected) {
                                if (!isConnected) return@pointerInput

                                awaitPointerEventScope {
                                    var touchStartTime = 0L
                                    var totalDragDistance = 0f
                                    var maxPointers = 0
                                    var isDragging = false
                                    var lastTapUpTime = 0L
                                    val touchSlopPx = viewConfiguration.touchSlop

                                    while (true) {
                                        val event = awaitPointerEvent(PointerEventPass.Main)
                                        val changes = event.changes
                                        val pressed = changes.filter { it.pressed }
                                        val pointerCount = pressed.size

                                        activeTouchPoints.clear()
                                        pressed.forEach {
                                            activeTouchPoints.add(TouchPoint(it.id.value, it.position))
                                        }

                                        if (pointerCount > 0) {
                                            if (maxPointers == 0) {
                                                touchStartTime = System.currentTimeMillis()
                                                totalDragDistance = 0f
                                                isDragging = inputEngine.isTapAndHoldActive
                                            }
                                            if (pointerCount > maxPointers) {
                                                maxPointers = pointerCount
                                            }

                                            if (pointerCount == 1) {
                                                val change = pressed[0]
                                                val dragDelta = change.position - change.previousPosition
                                                val dist = kotlin.math.hypot(dragDelta.x, dragDelta.y)
                                                totalDragDistance += dist

                                                if (isDragging || totalDragDistance > touchSlopPx) {
                                                    isDragging = true
                                                    if (dragDelta.x != 0f || dragDelta.y != 0f) {
                                                        inputEngine.processPointerDrag(dragDelta.x, dragDelta.y)
                                                        change.consume()
                                                    }
                                                }
                                            } else if (pointerCount == 2) {
                                                val drag1 = pressed.getOrNull(0)?.let { it.position - it.previousPosition }
                                                val drag2 = pressed.getOrNull(1)?.let { it.position - it.previousPosition }
                                                val dySum = listOfNotNull(drag1?.y, drag2?.y).sum()
                                                val avgDy = dySum / maxOf(pressed.size, 1)
                                                totalDragDistance += kotlin.math.abs(avgDy)

                                                if (isDragging || totalDragDistance > touchSlopPx) {
                                                    isDragging = true
                                                    if (kotlin.math.abs(avgDy) > 0.5f) {
                                                        inputEngine.processScrollDrag(avgDy)
                                                        pressed.forEach { it.consume() }
                                                    }
                                                }
                                            }
                                        }

                                        if (changes.all { !it.pressed }) {
                                            activeTouchPoints.clear()
                                            inputEngine.resetAccumulators()
                                            val now = System.currentTimeMillis()
                                            val duration = now - touchStartTime

                                            if (!isDragging && totalDragDistance <= touchSlopPx && duration < 350L) {
                                                if (maxPointers == 2) {
                                                    // Two-finger tap -> Right Click
                                                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                                                    inputEngine.triggerTwoFingerTapClick()
                                                    lastTapUpTime = 0L
                                                } else if (maxPointers == 1) {
                                                    if (now - lastTapUpTime < 300L) {
                                                        // Double tap -> Left Click
                                                        haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                                                        inputEngine.triggerSingleTapClick()
                                                        lastTapUpTime = 0L
                                                    } else {
                                                        // Single tap -> Left Click
                                                        haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                                                        inputEngine.triggerSingleTapClick()
                                                        lastTapUpTime = now
                                                    }
                                                }
                                            }

                                            if (inputEngine.isTapAndHoldActive) {
                                                inputEngine.stopTapAndHoldDrag()
                                            }

                                            maxPointers = 0
                                            isDragging = false
                                            totalDragDistance = 0f
                                        }
                                    }
                                }
                            }
                    ) {
                        // Canvas visualizer for touch contact ripples & feedback
                        Canvas(modifier = Modifier.fillMaxSize()) {
                            for (point in activeTouchPoints) {
                                drawCircle(
                                    brush = Brush.radialGradient(
                                        0.0f to LiquidCyan.copy(alpha = 0.5f),
                                        0.6f to LiquidCyan.copy(alpha = 0.15f),
                                        1.0f to Color.Transparent,
                                        center = point.position,
                                        radius = 60.dp.toPx()
                                    ),
                                    center = point.position,
                                    radius = 60.dp.toPx()
                                )
                                drawCircle(
                                    color = LiquidCyan,
                                    radius = 8.dp.toPx(),
                                    center = point.position
                                )
                            }
                        }

                        // Air Mouse Active Badge Indicator
                        if (inputEngine.isAirMouseActive) {
                            Box(
                                modifier = Modifier
                                    .padding(16.dp)
                                    .align(Alignment.TopEnd)
                                    .clip(RoundedCornerShape(12.dp))
                                    .background(LiquidCyan.copy(alpha = 0.2f))
                                    .border(1.dp, LiquidCyan, RoundedCornerShape(12.dp))
                                    .padding(horizontal = 12.dp, vertical = 6.dp)
                            ) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Icon(
                                        imageVector = Icons.Default.Sensors,
                                        contentDescription = null,
                                        tint = LiquidCyan,
                                        modifier = Modifier.size(16.dp)
                                    )
                                    Spacer(modifier = Modifier.width(6.dp))
                                    Text(
                                        text = "AIR MOUSE ACTIVE",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = LiquidCyan,
                                        fontWeight = FontWeight.Bold
                                    )
                                }
                            }
                        }

                        // Disconnected / Offline Overlay
                        if (!isConnected) {
                            Box(
                                modifier = Modifier
                                    .fillMaxSize()
                                    .background(Color.Black.copy(alpha = 0.75f)),
                                contentAlignment = Alignment.Center
                            ) {
                                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                    Icon(
                                        imageVector = Icons.Default.Refresh,
                                        contentDescription = null,
                                        tint = AlertRed,
                                        modifier = Modifier.size(48.dp)
                                    )
                                    Spacer(modifier = Modifier.height(12.dp))
                                    Text(
                                        text = "RECONNECTING TO PC...",
                                        style = MaterialTheme.typography.titleMedium,
                                        color = TextPrimary,
                                        fontWeight = FontWeight.Bold
                                    )
                                    Spacer(modifier = Modifier.height(4.dp))
                                    Text(
                                        text = "Trackpad input suspended while link is offline",
                                        style = MaterialTheme.typography.bodySmall,
                                        color = TextMuted
                                    )
                                }
                            }
                        }
                    }
                }
            }

            Spacer(modifier = Modifier.height(16.dp))

            // Lower Control Deck (Tactile Physical Target Buttons)
            LowerControlDeck(
                inputEngine = inputEngine,
                isEnabled = isConnected,
                onHaptic = { haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove) }
            )
        }

        // Sensitivity Settings Bottom Sheet
        if (showSensitivitySheet) {
            SensitivityBottomSheet(
                inputEngine = inputEngine,
                onDismiss = { showSensitivitySheet = false }
            )
        }
    }
}

@Composable
fun RemoteInputTopBar(
    transportState: TransportState,
    isAirMouseActive: Boolean,
    isKeyboardVisible: Boolean,
    onToggleAirMouse: () -> Unit,
    onToggleKeyboard: () -> Unit,
    onOpenSensitivity: () -> Unit
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        // Connection State Badge
        val (badgeColor, statusLabel) = when (transportState) {
            TransportState.READY, TransportState.AUTHENTICATED -> IntegrityGreen to "CONNECTED"
            TransportState.CONNECTING, TransportState.TLS_HANDSHAKE, TransportState.AUTHENTICATING -> MatrixGold to "CONNECTING..."
            else -> AlertRed to "DISCONNECTED"
        }

        Box(
            modifier = Modifier
                .clip(RoundedCornerShape(16.dp))
                .background(badgeColor.copy(alpha = 0.15f))
                .border(1.dp, badgeColor.copy(alpha = 0.5f), RoundedCornerShape(16.dp))
                .padding(horizontal = 12.dp, vertical = 6.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(
                    modifier = Modifier
                        .size(8.dp)
                        .clip(CircleShape)
                        .background(badgeColor)
                )
                Spacer(modifier = Modifier.width(8.dp))
                Text(
                    text = statusLabel,
                    style = MaterialTheme.typography.labelSmall,
                    color = badgeColor,
                    fontWeight = FontWeight.Bold
                )
            }
        }

        // Action Buttons Row
        Row {
            // Air Mouse Toggle Button
            IconButton(
                onClick = onToggleAirMouse,
                modifier = Modifier
                    .clip(CircleShape)
                    .background(if (isAirMouseActive) LiquidCyan.copy(alpha = 0.25f) else SurfaceElevated)
                    .border(1.dp, if (isAirMouseActive) LiquidCyan else GlassBorder, CircleShape)
            ) {
                Icon(
                    imageVector = Icons.Default.Sensors,
                    contentDescription = "Air Mouse",
                    tint = if (isAirMouseActive) LiquidCyan else TextSecondary
                )
            }

            Spacer(modifier = Modifier.width(8.dp))

            // Soft Keyboard Toggle Button
            IconButton(
                onClick = onToggleKeyboard,
                modifier = Modifier
                    .clip(CircleShape)
                    .background(if (isKeyboardVisible) LiquidCyan.copy(alpha = 0.25f) else SurfaceElevated)
                    .border(1.dp, if (isKeyboardVisible) LiquidCyan else GlassBorder, CircleShape)
            ) {
                Icon(
                    imageVector = Icons.Default.Keyboard,
                    contentDescription = "Toggle Keyboard",
                    tint = if (isKeyboardVisible) LiquidCyan else TextSecondary
                )
            }

            Spacer(modifier = Modifier.width(8.dp))

            // Sensitivity Settings Button
            IconButton(
                onClick = onOpenSensitivity,
                modifier = Modifier
                    .clip(CircleShape)
                    .background(SurfaceElevated)
                    .border(1.dp, GlassBorder, CircleShape)
            ) {
                Icon(
                    imageVector = Icons.Default.Tune,
                    contentDescription = "Sensitivity Settings",
                    tint = TextSecondary
                )
            }
        }
    }
}

@Composable
fun QuickModifierStrip(
    inputEngine: RemoteInputEngine,
    onKeyClick: (Short) -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(16.dp))
            .background(SurfaceElevated.copy(alpha = 0.7f))
            .border(1.dp, GlassBorder, RoundedCornerShape(16.dp))
            .padding(horizontal = 8.dp, vertical = 6.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        ModifierKeyChip(
            label = "CTRL",
            isLatched = inputEngine.isCtrlLatched,
            onClick = { onKeyClick(VK_CONTROL) }
        )
        ModifierKeyChip(
            label = "ALT",
            isLatched = inputEngine.isAltLatched,
            onClick = { onKeyClick(VK_MENU) }
        )
        ModifierKeyChip(
            label = "SHIFT",
            isLatched = inputEngine.isShiftLatched,
            onClick = { onKeyClick(VK_SHIFT) }
        )
        ModifierKeyChip(
            label = "WIN",
            isLatched = inputEngine.isWinLatched,
            onClick = { onKeyClick(VK_LWIN) }
        )
        ModifierKeyChip(
            label = "ESC",
            isLatched = false,
            onClick = { onKeyClick(VK_ESCAPE) }
        )
        ModifierKeyChip(
            label = "TAB",
            isLatched = false,
            onClick = { onKeyClick(VK_TAB) }
        )
        ModifierKeyChip(
            label = "BACK",
            isLatched = false,
            onClick = { onKeyClick(VK_BACK) }
        )
    }
}

@Composable
fun ModifierKeyChip(
    label: String,
    isLatched: Boolean,
    onClick: () -> Unit
) {
    Box(
        modifier = Modifier
            .clip(RoundedCornerShape(10.dp))
            .background(if (isLatched) LiquidCyan.copy(alpha = 0.25f) else Color.Transparent)
            .border(
                width = 1.dp,
                color = if (isLatched) LiquidCyan else GlassBorder,
                shape = RoundedCornerShape(10.dp)
            )
            .clickable { onClick() }
            .padding(horizontal = 10.dp, vertical = 8.dp),
        contentAlignment = Alignment.Center
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.labelSmall,
            color = if (isLatched) LiquidCyan else TextSecondary,
            fontWeight = if (isLatched) FontWeight.Bold else FontWeight.Medium
        )
    }
}

@Composable
fun LowerControlDeck(
    inputEngine: RemoteInputEngine,
    isEnabled: Boolean,
    onHaptic: () -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .height(64.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        // Left Click Button (40% width)
        TactileDeckButton(
            label = "LEFT CLICK",
            modifier = Modifier.weight(0.4f),
            isEnabled = isEnabled,
            onPressDown = {
                onHaptic()
                inputEngine.setButtonState(MOUSE_BUTTON_LEFT, true)
            },
            onPressUp = {
                inputEngine.setButtonState(MOUSE_BUTTON_LEFT, false)
            }
        )

        // Middle / Scroll Button (20% width)
        TactileDeckButton(
            label = "SCROLL",
            modifier = Modifier.weight(0.2f),
            isEnabled = isEnabled,
            onPressDown = {
                onHaptic()
                inputEngine.setButtonState(MOUSE_BUTTON_MIDDLE, true)
            },
            onPressUp = {
                inputEngine.setButtonState(MOUSE_BUTTON_MIDDLE, false)
            }
        )

        // Right Click Button (40% width)
        TactileDeckButton(
            label = "RIGHT CLICK",
            modifier = Modifier.weight(0.4f),
            isEnabled = isEnabled,
            onPressDown = {
                onHaptic()
                inputEngine.setButtonState(MOUSE_BUTTON_RIGHT, true)
            },
            onPressUp = {
                inputEngine.setButtonState(MOUSE_BUTTON_RIGHT, false)
            }
        )
    }
}

@Composable
fun TactileDeckButton(
    label: String,
    modifier: Modifier = Modifier,
    isEnabled: Boolean,
    onPressDown: () -> Unit,
    onPressUp: () -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    val isPressed by interactionSource.collectIsPressedAsState()

    LaunchedEffect(isPressed) {
        if (isPressed) onPressDown() else onPressUp()
    }

    Box(
        modifier = modifier
            .fillMaxHeight()
            .clip(RoundedCornerShape(16.dp))
            .background(
                if (isPressed) LiquidCyan.copy(alpha = 0.2f) else SurfaceElevated
            )
            .border(
                width = 1.dp,
                color = if (isPressed) LiquidCyan else GlassBorder,
                shape = RoundedCornerShape(16.dp)
            )
            .clickable(
                interactionSource = interactionSource,
                indication = null,
                enabled = isEnabled,
                onClick = {}
            ),
        contentAlignment = Alignment.Center
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.labelMedium,
            color = if (isPressed) LiquidCyan else TextSecondary,
            fontWeight = FontWeight.Bold
        )
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SensitivityBottomSheet(
    inputEngine: RemoteInputEngine,
    onDismiss: () -> Unit
) {
    val sheetState = rememberModalBottomSheetState()
    val scope = rememberCoroutineScope()

    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = sheetState,
        containerColor = SurfaceElevated,
        scrimColor = Color.Black.copy(alpha = 0.6f)
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(24.dp)
        ) {
            Text(
                text = "INPUT SENSITIVITY CONFIGURATION",
                style = MaterialTheme.typography.titleMedium,
                color = LiquidCyan,
                fontWeight = FontWeight.Bold
            )
            Spacer(modifier = Modifier.height(16.dp))

            // Pointer Sensitivity
            Text(
                text = "Pointer Speed: ${String.format(java.util.Locale.US, "%.1f", inputEngine.pointerSensitivity)}x",
                style = MaterialTheme.typography.bodyMedium,
                color = TextPrimary
            )
            Slider(
                value = inputEngine.pointerSensitivity,
                onValueChange = { inputEngine.pointerSensitivity = it },
                valueRange = 0.5f..3.0f,
                steps = 25,
                colors = SliderDefaults.colors(
                    thumbColor = LiquidCyan,
                    activeTrackColor = LiquidCyan,
                    inactiveTrackColor = GlassBorder
                )
            )

            Spacer(modifier = Modifier.height(12.dp))

            // Scroll Sensitivity
            Text(
                text = "Scroll Speed: ${String.format("%.1f", inputEngine.scrollSensitivity)}x",
                style = MaterialTheme.typography.bodyMedium,
                color = TextPrimary
            )
            Slider(
                value = inputEngine.scrollSensitivity,
                onValueChange = { inputEngine.scrollSensitivity = it },
                valueRange = 0.5f..3.0f,
                steps = 25,
                colors = SliderDefaults.colors(
                    thumbColor = LiquidCyan,
                    activeTrackColor = LiquidCyan,
                    inactiveTrackColor = GlassBorder
                )
            )

            Spacer(modifier = Modifier.height(12.dp))

            // Air Mouse Sensitivity
            Text(
                text = "Air Mouse Sensitivity: ${String.format("%.1f", inputEngine.airMouseSensitivity)}x",
                style = MaterialTheme.typography.bodyMedium,
                color = TextPrimary
            )
            Slider(
                value = inputEngine.airMouseSensitivity,
                onValueChange = { inputEngine.airMouseSensitivity = it },
                valueRange = 0.5f..3.0f,
                steps = 25,
                colors = SliderDefaults.colors(
                    thumbColor = LiquidCyan,
                    activeTrackColor = LiquidCyan,
                    inactiveTrackColor = GlassBorder
                )
            )

            Spacer(modifier = Modifier.height(20.dp))

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.End
            ) {
                TextButton(
                    onClick = {
                        inputEngine.pointerSensitivity = 1.0f
                        inputEngine.scrollSensitivity = 1.0f
                        inputEngine.airMouseSensitivity = 1.0f
                    }
                ) {
                    Text("RESET DEFAULTS", color = TextMuted)
                }
                Spacer(modifier = Modifier.width(8.dp))
                TextButton(
                    onClick = {
                        scope.launch { sheetState.hide() }.invokeOnCompletion {
                            onDismiss()
                        }
                    }
                ) {
                    Text("DONE", color = LiquidCyan, fontWeight = FontWeight.Bold)
                }
            }
        }
    }
}
=======
package com.tether.phone.ui.screens

import androidx.compose.foundation.Canvas
import java.util.Locale
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Keyboard
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Sensors
import androidx.compose.material.icons.filled.TouchApp
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tether.phone.BUTTON_STATE_DOWN
import com.tether.phone.BUTTON_STATE_UP
import com.tether.phone.InputEvent
import com.tether.phone.MOUSE_BUTTON_LEFT
import com.tether.phone.MOUSE_BUTTON_MIDDLE
import com.tether.phone.MOUSE_BUTTON_RIGHT
import com.tether.phone.RemoteInputEngine
import com.tether.phone.TetherLanService
import com.tether.phone.TransportState
import com.tether.phone.VK_BACK
import com.tether.phone.VK_CONTROL
import com.tether.phone.VK_DELETE
import com.tether.phone.VK_DOWN
import com.tether.phone.VK_ESCAPE
import com.tether.phone.VK_LEFT
import com.tether.phone.VK_LWIN
import com.tether.phone.VK_MENU
import com.tether.phone.VK_RETURN
import com.tether.phone.VK_RIGHT
import com.tether.phone.VK_SHIFT
import com.tether.phone.VK_TAB
import com.tether.phone.VK_UP
import com.tether.phone.ui.components.DeepSpaceCanvasVisualizer
import com.tether.phone.ui.components.ProfessionalGlassSurface
import com.tether.phone.ui.theme.AlertRed
import com.tether.phone.ui.theme.GlassBorder
import com.tether.phone.ui.theme.IntegrityGreen
import com.tether.phone.ui.theme.LiquidCyan
import com.tether.phone.ui.theme.MatrixGold
import com.tether.phone.ui.theme.SurfaceElevated
import com.tether.phone.ui.theme.TextMuted
import com.tether.phone.ui.theme.TextPrimary
import com.tether.phone.ui.theme.TextSecondary
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

data class TouchPoint(val id: Long, val position: Offset)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RemoteInputScreen(
    transportState: TransportState = TetherLanService.instance?.currentState ?: TransportState.DISCONNECTED,
    onBackClick: () -> Unit = {}
) {
    val context = LocalContext.current
    val haptic = LocalHapticFeedback.current
    val keyboardController = LocalSoftwareKeyboardController.current
    val focusRequester = remember { FocusRequester() }

    val inputEngine = remember { RemoteInputEngine(context) }
    val isConnected = transportState == TransportState.READY || transportState == TransportState.AUTHENTICATED

    var isKeyboardVisible by remember { mutableStateOf(false) }
    var textBuffer by remember { mutableStateOf(TextFieldValue("\u200B", androidx.compose.ui.text.TextRange(1))) }
    var showSensitivitySheet by remember { mutableStateOf(false) }

    val activeTouchPoints = remember { mutableStateListOf<TouchPoint>() }

    DisposableEffect(Unit) {
        val s = TetherLanService.instance
        s?.isHeavyTaskActive = true
        s?.currentActiveScreen = "RemoteInput"
        onDispose {
            s?.isHeavyTaskActive = false
            s?.currentActiveScreen = null
            s?.triggerFullSyncIfNeeded()
            inputEngine.stopAirMouse()
            inputEngine.releaseAllModifiers()
        }
    }

    // On link loss the host auto-releases held keys/buttons (InputInjector
    // pipe teardown), so local latches must re-sync or they desync on reconnect.
    LaunchedEffect(isConnected) {
        if (!isConnected) inputEngine.releaseAllModifiers()
    }

    Box(modifier = Modifier.fillMaxSize()) {
        DeepSpaceCanvasVisualizer()

        // Hidden BasicTextField for Soft Keyboard IME Capture
        BasicTextField(
            value = textBuffer,
            onValueChange = { newValue ->
                val newText = newValue.text
                if (newText.isEmpty()) {
                    // Backspace deleted the sentinel: reliably fires for soft keyboards (Gboard, Samsung, etc.)
                    inputEngine.triggerKeyTap(VK_BACK)
                    textBuffer = TextFieldValue("\u200B", androidx.compose.ui.text.TextRange(1))
                } else {
                    val typed = newText.replace("\u200B", "")
                    if (typed.isNotEmpty()) {
                        inputEngine.sendUnicodeText(typed)
                    }
                    textBuffer = TextFieldValue("\u200B", androidx.compose.ui.text.TextRange(1))
                }
            },
            keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(
                keyboardType = androidx.compose.ui.text.input.KeyboardType.Password,
                autoCorrectEnabled = false
            ),
            modifier = Modifier
                .size(1.dp)
                .focusRequester(focusRequester)
                .onPreviewKeyEvent { keyEvent ->
                    val isDown = keyEvent.nativeKeyEvent.action == android.view.KeyEvent.ACTION_DOWN
                    if (isDown) {
                        when (keyEvent.key) {
                            Key.Backspace -> {
                                inputEngine.triggerKeyTap(VK_BACK)
                                true
                            }
                            Key.Enter -> {
                                inputEngine.triggerKeyTap(VK_RETURN)
                                true
                            }
                            Key.Escape -> {
                                inputEngine.triggerKeyTap(VK_ESCAPE)
                                true
                            }
                            Key.Tab -> {
                                inputEngine.triggerKeyTap(VK_TAB)
                                true
                            }
                            Key.DirectionLeft -> {
                                inputEngine.triggerKeyTap(VK_LEFT, isExtended = true)
                                true
                            }
                            Key.DirectionRight -> {
                                inputEngine.triggerKeyTap(VK_RIGHT, isExtended = true)
                                true
                            }
                            Key.DirectionUp -> {
                                inputEngine.triggerKeyTap(VK_UP, isExtended = true)
                                true
                            }
                            Key.DirectionDown -> {
                                inputEngine.triggerKeyTap(VK_DOWN, isExtended = true)
                                true
                            }
                            Key.Delete -> {
                                inputEngine.triggerKeyTap(VK_DELETE, isExtended = true)
                                true
                            }
                            else -> false
                        }
                    } else false
                }
        )

        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(16.dp)
        ) {
            // Top Bar
            RemoteInputTopBar(
                transportState = transportState,
                isAirMouseActive = inputEngine.isAirMouseActive,
                isKeyboardVisible = isKeyboardVisible,
                onToggleAirMouse = {
                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                    inputEngine.toggleAirMouse()
                },
                onToggleKeyboard = {
                    haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                    isKeyboardVisible = !isKeyboardVisible
                    if (isKeyboardVisible) {
                        focusRequester.requestFocus()
                        keyboardController?.show()
                    } else {
                        keyboardController?.hide()
                    }
                },
                onOpenSensitivity = {
                    haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                    showSensitivitySheet = true
                }
            )

            Spacer(modifier = Modifier.height(12.dp))

            // Quick Modifier Key Strip
            QuickModifierStrip(
                inputEngine = inputEngine,
                onKeyClick = { vkCode ->
                    haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                    inputEngine.toggleModifier(vkCode)
                }
            )

            Spacer(modifier = Modifier.height(12.dp))

            // Main Trackpad Touch Canvas Area
            Box(
                modifier = Modifier
                    .weight(1f)
                    .fillMaxWidth()
            ) {
                ProfessionalGlassSurface(
                    modifier = Modifier.fillMaxSize(),
                    alpha = 0.15f
                ) {
                    Box(
                        modifier = Modifier
                            .fillMaxSize()
                            .clip(RoundedCornerShape(28.dp))
                            .pointerInput(isConnected) {
                                if (!isConnected) return@pointerInput

                                awaitPointerEventScope {
                                    val screenEntryTime = System.currentTimeMillis()
                                    var touchStartTime = 0L
                                    var totalDragDistance = 0f
                                    var maxPointers = 0
                                    var isDragging = false
                                    var lastTapUpTime = 0L
                                    val touchSlopPx = viewConfiguration.touchSlop

                                    while (true) {
                                        val event = awaitPointerEvent(PointerEventPass.Main)
                                        val changes = event.changes
                                        val pressed = changes.filter { it.pressed }
                                        val pointerCount = pressed.size

                                        activeTouchPoints.clear()
                                        pressed.forEach {
                                            activeTouchPoints.add(TouchPoint(it.id.value, it.position))
                                        }

                                        if (pointerCount > 0) {
                                            if (maxPointers == 0) {
                                                touchStartTime = System.currentTimeMillis()
                                                totalDragDistance = 0f
                                                isDragging = inputEngine.isTapAndHoldActive
                                            }
                                            if (pointerCount > maxPointers) {
                                                maxPointers = pointerCount
                                            }

                                            if (pointerCount == 1) {
                                                val change = pressed[0]
                                                val dragDelta = change.position - change.previousPosition
                                                val dist = kotlin.math.hypot(dragDelta.x, dragDelta.y)
                                                totalDragDistance += dist

                                                if (isDragging || totalDragDistance > touchSlopPx) {
                                                    isDragging = true
                                                    if (dragDelta.x != 0f || dragDelta.y != 0f) {
                                                        inputEngine.processPointerDrag(dragDelta.x, dragDelta.y)
                                                        change.consume()
                                                    }
                                                }
                                            } else if (pointerCount == 2) {
                                                val drag1 = pressed.getOrNull(0)?.let { it.position - it.previousPosition }
                                                val drag2 = pressed.getOrNull(1)?.let { it.position - it.previousPosition }
                                                val dySum = listOfNotNull(drag1?.y, drag2?.y).sum()
                                                val avgDy = dySum / maxOf(pressed.size, 1)
                                                totalDragDistance += kotlin.math.abs(avgDy)

                                                if (isDragging || totalDragDistance > touchSlopPx) {
                                                    isDragging = true
                                                    if (kotlin.math.abs(avgDy) > 0.5f) {
                                                        inputEngine.processScrollDrag(avgDy)
                                                        pressed.forEach { it.consume() }
                                                    }
                                                }
                                            }
                                        }

                                        if (changes.all { !it.pressed }) {
                                            activeTouchPoints.clear()
                                            inputEngine.resetAccumulators()
                                            val now = System.currentTimeMillis()
                                            val duration = now - touchStartTime
                                            val isGracePeriod = (now - screenEntryTime) < 350L

                                            if (!isGracePeriod && !isDragging && totalDragDistance <= touchSlopPx && duration in 30L..350L) {
                                                if (maxPointers == 2) {
                                                    // Two-finger tap -> Right Click
                                                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                                                    inputEngine.triggerTwoFingerTapClick()
                                                    lastTapUpTime = 0L
                                                } else if (maxPointers == 1) {
                                                    if (now - lastTapUpTime < 300L) {
                                                        // Double tap -> Left Click
                                                        haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                                                        inputEngine.triggerSingleTapClick()
                                                        lastTapUpTime = 0L
                                                    } else {
                                                        // Single tap -> Left Click
                                                        haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                                                        inputEngine.triggerSingleTapClick()
                                                        lastTapUpTime = now
                                                    }
                                                }
                                            }

                                            if (inputEngine.isTapAndHoldActive) {
                                                inputEngine.stopTapAndHoldDrag()
                                            }

                                            maxPointers = 0
                                            isDragging = false
                                            totalDragDistance = 0f
                                        }
                                    }
                                }
                            }
                    ) {
                        // Canvas visualizer for touch contact ripples & feedback
                        Canvas(modifier = Modifier.fillMaxSize()) {
                            for (point in activeTouchPoints) {
                                drawCircle(
                                    brush = Brush.radialGradient(
                                        0.0f to LiquidCyan.copy(alpha = 0.5f),
                                        0.6f to LiquidCyan.copy(alpha = 0.15f),
                                        1.0f to Color.Transparent,
                                        center = point.position,
                                        radius = 60.dp.toPx()
                                    ),
                                    center = point.position,
                                    radius = 60.dp.toPx()
                                )
                                drawCircle(
                                    color = LiquidCyan,
                                    radius = 8.dp.toPx(),
                                    center = point.position
                                )
                            }
                        }

                        // Air Mouse Active Badge Indicator
                        if (inputEngine.isAirMouseActive) {
                            Box(
                                modifier = Modifier
                                    .padding(16.dp)
                                    .align(Alignment.TopEnd)
                                    .clip(RoundedCornerShape(12.dp))
                                    .background(LiquidCyan.copy(alpha = 0.2f))
                                    .border(1.dp, LiquidCyan, RoundedCornerShape(12.dp))
                                    .padding(horizontal = 12.dp, vertical = 6.dp)
                            ) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Icon(
                                        imageVector = Icons.Default.Sensors,
                                        contentDescription = null,
                                        tint = LiquidCyan,
                                        modifier = Modifier.size(16.dp)
                                    )
                                    Spacer(modifier = Modifier.width(6.dp))
                                    Text(
                                        text = "AIR MOUSE ACTIVE",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = LiquidCyan,
                                        fontWeight = FontWeight.Bold
                                    )
                                }
                            }
                        }

                        // Disconnected / Offline Overlay
                        if (!isConnected) {
                            Box(
                                modifier = Modifier
                                    .fillMaxSize()
                                    .background(Color.Black.copy(alpha = 0.75f)),
                                contentAlignment = Alignment.Center
                            ) {
                                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                    Icon(
                                        imageVector = Icons.Default.Refresh,
                                        contentDescription = null,
                                        tint = AlertRed,
                                        modifier = Modifier.size(48.dp)
                                    )
                                    Spacer(modifier = Modifier.height(12.dp))
                                    Text(
                                        text = "RECONNECTING TO PC...",
                                        style = MaterialTheme.typography.titleMedium,
                                        color = TextPrimary,
                                        fontWeight = FontWeight.Bold
                                    )
                                    Spacer(modifier = Modifier.height(4.dp))
                                    Text(
                                        text = "Trackpad input suspended while link is offline",
                                        style = MaterialTheme.typography.bodySmall,
                                        color = TextMuted
                                    )
                                }
                            }
                        }
                    }
                }
            }

            Spacer(modifier = Modifier.height(16.dp))

            // Lower Control Deck (Tactile Physical Target Buttons)
            LowerControlDeck(
                inputEngine = inputEngine,
                isEnabled = isConnected,
                onHaptic = { haptic.performHapticFeedback(HapticFeedbackType.TextHandleMove) }
            )
        }

        // Sensitivity Settings Bottom Sheet
        if (showSensitivitySheet) {
            SensitivityBottomSheet(
                inputEngine = inputEngine,
                onDismiss = { showSensitivitySheet = false }
            )
        }
    }
}

@Composable
fun RemoteInputTopBar(
    transportState: TransportState,
    isAirMouseActive: Boolean,
    isKeyboardVisible: Boolean,
    onToggleAirMouse: () -> Unit,
    onToggleKeyboard: () -> Unit,
    onOpenSensitivity: () -> Unit
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        // Connection State Badge
        val (badgeColor, statusLabel) = when (transportState) {
            TransportState.READY, TransportState.AUTHENTICATED -> IntegrityGreen to "CONNECTED"
            TransportState.CONNECTING, TransportState.TLS_HANDSHAKE, TransportState.AUTHENTICATING -> MatrixGold to "CONNECTING..."
            else -> AlertRed to "DISCONNECTED"
        }

        Box(
            modifier = Modifier
                .clip(RoundedCornerShape(16.dp))
                .background(badgeColor.copy(alpha = 0.15f))
                .border(1.dp, badgeColor.copy(alpha = 0.5f), RoundedCornerShape(16.dp))
                .padding(horizontal = 12.dp, vertical = 6.dp)
        ) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(
                    modifier = Modifier
                        .size(8.dp)
                        .clip(CircleShape)
                        .background(badgeColor)
                )
                Spacer(modifier = Modifier.width(8.dp))
                Text(
                    text = statusLabel,
                    style = MaterialTheme.typography.labelSmall,
                    color = badgeColor,
                    fontWeight = FontWeight.Bold
                )
            }
        }

        // Action Buttons Row
        Row {
            // Air Mouse Toggle Button
            IconButton(
                onClick = onToggleAirMouse,
                modifier = Modifier
                    .clip(CircleShape)
                    .background(if (isAirMouseActive) LiquidCyan.copy(alpha = 0.25f) else SurfaceElevated)
                    .border(1.dp, if (isAirMouseActive) LiquidCyan else GlassBorder, CircleShape)
            ) {
                Icon(
                    imageVector = Icons.Default.Sensors,
                    contentDescription = "Air Mouse",
                    tint = if (isAirMouseActive) LiquidCyan else TextSecondary
                )
            }

            Spacer(modifier = Modifier.width(8.dp))

            // Soft Keyboard Toggle Button
            IconButton(
                onClick = onToggleKeyboard,
                modifier = Modifier
                    .clip(CircleShape)
                    .background(if (isKeyboardVisible) LiquidCyan.copy(alpha = 0.25f) else SurfaceElevated)
                    .border(1.dp, if (isKeyboardVisible) LiquidCyan else GlassBorder, CircleShape)
            ) {
                Icon(
                    imageVector = Icons.Default.Keyboard,
                    contentDescription = "Toggle Keyboard",
                    tint = if (isKeyboardVisible) LiquidCyan else TextSecondary
                )
            }

            Spacer(modifier = Modifier.width(8.dp))

            // Sensitivity Settings Button
            IconButton(
                onClick = onOpenSensitivity,
                modifier = Modifier
                    .clip(CircleShape)
                    .background(SurfaceElevated)
                    .border(1.dp, GlassBorder, CircleShape)
            ) {
                Icon(
                    imageVector = Icons.Default.Tune,
                    contentDescription = "Sensitivity Settings",
                    tint = TextSecondary
                )
            }
        }
    }
}

@Composable
fun QuickModifierStrip(
    inputEngine: RemoteInputEngine,
    onKeyClick: (Short) -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(16.dp))
            .background(SurfaceElevated.copy(alpha = 0.7f))
            .border(1.dp, GlassBorder, RoundedCornerShape(16.dp))
            .padding(horizontal = 8.dp, vertical = 6.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        ModifierKeyChip(
            label = "CTRL",
            isLatched = inputEngine.isCtrlLatched,
            onClick = { onKeyClick(VK_CONTROL) }
        )
        ModifierKeyChip(
            label = "ALT",
            isLatched = inputEngine.isAltLatched,
            onClick = { onKeyClick(VK_MENU) }
        )
        ModifierKeyChip(
            label = "SHIFT",
            isLatched = inputEngine.isShiftLatched,
            onClick = { onKeyClick(VK_SHIFT) }
        )
        ModifierKeyChip(
            label = "WIN",
            isLatched = inputEngine.isWinLatched,
            onClick = { onKeyClick(VK_LWIN) }
        )
        ModifierKeyChip(
            label = "ESC",
            isLatched = false,
            onClick = { onKeyClick(VK_ESCAPE) }
        )
        ModifierKeyChip(
            label = "TAB",
            isLatched = false,
            onClick = { onKeyClick(VK_TAB) }
        )
        ModifierKeyChip(
            label = "BACK",
            isLatched = false,
            onClick = { onKeyClick(VK_BACK) }
        )
    }
}

@Composable
fun ModifierKeyChip(
    label: String,
    isLatched: Boolean,
    onClick: () -> Unit
) {
    Box(
        modifier = Modifier
            .clip(RoundedCornerShape(10.dp))
            .background(if (isLatched) LiquidCyan.copy(alpha = 0.25f) else Color.Transparent)
            .border(
                width = 1.dp,
                color = if (isLatched) LiquidCyan else GlassBorder,
                shape = RoundedCornerShape(10.dp)
            )
            .clickable { onClick() }
            .padding(horizontal = 10.dp, vertical = 8.dp),
        contentAlignment = Alignment.Center
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.labelSmall,
            color = if (isLatched) LiquidCyan else TextSecondary,
            fontWeight = if (isLatched) FontWeight.Bold else FontWeight.Medium
        )
    }
}

@Composable
fun LowerControlDeck(
    inputEngine: RemoteInputEngine,
    isEnabled: Boolean,
    onHaptic: () -> Unit
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .height(64.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp)
    ) {
        // Left Click Button (40% width)
        TactileDeckButton(
            label = "LEFT CLICK",
            modifier = Modifier.weight(0.4f),
            isEnabled = isEnabled,
            onPressDown = {
                onHaptic()
                inputEngine.setButtonState(MOUSE_BUTTON_LEFT, true)
            },
            onPressUp = {
                inputEngine.setButtonState(MOUSE_BUTTON_LEFT, false)
            }
        )

        // Middle / Scroll Button (20% width)
        TactileDeckButton(
            label = "SCROLL",
            modifier = Modifier.weight(0.2f),
            isEnabled = isEnabled,
            onPressDown = {
                onHaptic()
                inputEngine.setButtonState(MOUSE_BUTTON_MIDDLE, true)
            },
            onPressUp = {
                inputEngine.setButtonState(MOUSE_BUTTON_MIDDLE, false)
            }
        )

        // Right Click Button (40% width)
        TactileDeckButton(
            label = "RIGHT CLICK",
            modifier = Modifier.weight(0.4f),
            isEnabled = isEnabled,
            onPressDown = {
                onHaptic()
                inputEngine.setButtonState(MOUSE_BUTTON_RIGHT, true)
            },
            onPressUp = {
                inputEngine.setButtonState(MOUSE_BUTTON_RIGHT, false)
            }
        )
    }
}

@Composable
fun TactileDeckButton(
    label: String,
    modifier: Modifier = Modifier,
    isEnabled: Boolean,
    onPressDown: () -> Unit,
    onPressUp: () -> Unit
) {
    val interactionSource = remember { MutableInteractionSource() }
    val isPressed by interactionSource.collectIsPressedAsState()

    LaunchedEffect(isPressed) {
        if (isPressed) onPressDown() else onPressUp()
    }

    Box(
        modifier = modifier
            .fillMaxHeight()
            .clip(RoundedCornerShape(16.dp))
            .background(
                if (isPressed) LiquidCyan.copy(alpha = 0.2f) else SurfaceElevated
            )
            .border(
                width = 1.dp,
                color = if (isPressed) LiquidCyan else GlassBorder,
                shape = RoundedCornerShape(16.dp)
            )
            .clickable(
                interactionSource = interactionSource,
                indication = null,
                enabled = isEnabled,
                onClick = {}
            ),
        contentAlignment = Alignment.Center
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.labelMedium,
            color = if (isPressed) LiquidCyan else TextSecondary,
            fontWeight = FontWeight.Bold
        )
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SensitivityBottomSheet(
    inputEngine: RemoteInputEngine,
    onDismiss: () -> Unit
) {
    val sheetState = rememberModalBottomSheetState()
    val scope = rememberCoroutineScope()

    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = sheetState,
        containerColor = SurfaceElevated,
        scrimColor = Color.Black.copy(alpha = 0.6f)
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(24.dp)
        ) {
            Text(
                text = "INPUT SENSITIVITY CONFIGURATION",
                style = MaterialTheme.typography.titleMedium,
                color = LiquidCyan,
                fontWeight = FontWeight.Bold
            )
            Spacer(modifier = Modifier.height(16.dp))

            // Pointer Sensitivity
            Text(
                text = "Pointer Speed: ${String.format(java.util.Locale.US, "%.1f", inputEngine.pointerSensitivity)}x",
                style = MaterialTheme.typography.bodyMedium,
                color = TextPrimary
            )
            Slider(
                value = inputEngine.pointerSensitivity,
                onValueChange = { inputEngine.pointerSensitivity = it },
                valueRange = 0.5f..3.0f,
                steps = 25,
                colors = SliderDefaults.colors(
                    thumbColor = LiquidCyan,
                    activeTrackColor = LiquidCyan,
                    inactiveTrackColor = GlassBorder
                )
            )

            Spacer(modifier = Modifier.height(12.dp))

            // Scroll Sensitivity
            Text(
                text = "Scroll Speed: ${String.format(Locale.US, "%.1f", inputEngine.scrollSensitivity)}x",
                style = MaterialTheme.typography.bodyMedium,
                color = TextPrimary
            )
            Slider(
                value = inputEngine.scrollSensitivity,
                onValueChange = { inputEngine.scrollSensitivity = it },
                valueRange = 0.5f..3.0f,
                steps = 25,
                colors = SliderDefaults.colors(
                    thumbColor = LiquidCyan,
                    activeTrackColor = LiquidCyan,
                    inactiveTrackColor = GlassBorder
                )
            )

            Spacer(modifier = Modifier.height(12.dp))

            // Air Mouse Sensitivity
            Text(
                text = "Air Mouse Sensitivity: ${String.format(Locale.US, "%.1f", inputEngine.airMouseSensitivity)}x",
                style = MaterialTheme.typography.bodyMedium,
                color = TextPrimary
            )
            Slider(
                value = inputEngine.airMouseSensitivity,
                onValueChange = { inputEngine.airMouseSensitivity = it },
                valueRange = 0.5f..3.0f,
                steps = 25,
                colors = SliderDefaults.colors(
                    thumbColor = LiquidCyan,
                    activeTrackColor = LiquidCyan,
                    inactiveTrackColor = GlassBorder
                )
            )

            Spacer(modifier = Modifier.height(20.dp))

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.End
            ) {
                TextButton(
                    onClick = {
                        inputEngine.pointerSensitivity = 1.0f
                        inputEngine.scrollSensitivity = 1.0f
                        inputEngine.airMouseSensitivity = 1.0f
                    }
                ) {
                    Text("RESET DEFAULTS", color = TextMuted)
                }
                Spacer(modifier = Modifier.width(8.dp))
                TextButton(
                    onClick = {
                        scope.launch { sheetState.hide() }.invokeOnCompletion {
                            onDismiss()
                        }
                    }
                ) {
                    Text("DONE", color = LiquidCyan, fontWeight = FontWeight.Bold)
                }
            }
        }
    }
}
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
