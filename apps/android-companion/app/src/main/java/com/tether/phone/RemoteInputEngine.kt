package com.tether.phone
import android.content.Context
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import android.util.Log
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.math.hypot
import kotlin.math.roundToInt
class RemoteInputEngine(
    context: Context,
    private val sendFrameCallback: (ByteArray) -> Unit = { frame ->
        TetherLanService.instance?.sendInputFrame(frame)
    },
) : SensorEventListener {
    companion object {
        private const val TAG = "RemoteInputEngine"
        private const val CLICK_HOLD_DELAY_MS = 35L
        private const val GYRO_DEADZONE = 0.05f
        private const val GYRO_GAIN = 220f
        private const val POINTER_BASE_SCALE = 0.35f
        private const val POINTER_ACCEL_VEL_REF = 40f   
        private const val POINTER_ACCEL_MAX = 2.5f      
        private const val SCROLL_BASE_SCALE = 8f
    }
    private val engineScope = CoroutineScope(Dispatchers.IO + SupervisorJob())
    private val clickLane = Dispatchers.IO.limitedParallelism(1)
    var pointerSensitivity by mutableFloatStateOf(1.0f)
    var scrollSensitivity by mutableFloatStateOf(1.0f)
    var airMouseSensitivity by mutableFloatStateOf(1.0f)
    var isAirMouseActive by mutableStateOf(false)
        private set
    var isCtrlLatched by mutableStateOf(false)
        private set
    var isAltLatched by mutableStateOf(false)
        private set
    var isShiftLatched by mutableStateOf(false)
        private set
    var isWinLatched by mutableStateOf(false)
        private set
    var isTapAndHoldActive by mutableStateOf(false)
        private set
    private val sensorManager = context.getSystemService(Context.SENSOR_SERVICE) as? SensorManager
    private val gyroSensor = sensorManager?.getDefaultSensor(Sensor.TYPE_GYROSCOPE)
    private var sensorThread: android.os.HandlerThread? = null
    private val accumulatorLock = Any()
    private var accumulatedDx = 0f
    private var accumulatedDy = 0f
    private var accumulatedScroll = 0f
    fun resetAccumulators() {
        synchronized(accumulatorLock) {
            accumulatedDx = 0f
            accumulatedDy = 0f
            accumulatedScroll = 0f
        }
    }
    fun dispose() {
        try { stopAirMouse() } catch (_: Exception) {}
        try { engineScope.cancel() } catch (_: Exception) {}
    }
    fun dispatchEvent(event: InputEvent) {
        val frame = event.toBinaryFrame()
        if (frame.isNotEmpty()) {
            val firstByte = frame[0]
        }
        sendFrameCallback(frame)
    }
    fun dispatchEvents(events: List<InputEvent>) {
        engineScope.launch(clickLane) {
            for (event in events) {
                dispatchEvent(event)
            }
        }
    }
    fun processPointerDrag(rawDx: Float, rawDy: Float) {
        val rawVel = hypot(rawDx, rawDy)
        if (rawVel < 0.2f) return
        val accelFactor = 1.0f + (rawVel / POINTER_ACCEL_VEL_REF)
            .coerceIn(0f, POINTER_ACCEL_MAX - 1.0f)
        val scale = POINTER_BASE_SCALE * pointerSensitivity * accelFactor
        val scaledDx: Short
        val scaledDy: Short
        synchronized(accumulatorLock) {
            accumulatedDx += rawDx * scale
            accumulatedDy += rawDy * scale
            val stepDx = accumulatedDx.toInt()
            val stepDy = accumulatedDy.toInt()
            accumulatedDx -= stepDx
            accumulatedDy -= stepDy
            scaledDx = stepDx.coerceIn(-32768, 32767).toShort()
            scaledDy = stepDy.coerceIn(-32768, 32767).toShort()
        }
        if ((scaledDx != 0.toShort()) || (scaledDy != 0.toShort())) {
            dispatchEvent(InputEvent.RelativeMove(scaledDx, scaledDy))
        }
    }
    fun processScrollDrag(rawDy: Float) {
        val scrollAmount: Short
        synchronized(accumulatorLock) {
            accumulatedScroll += (-rawDy * SCROLL_BASE_SCALE * scrollSensitivity)
            val stepScroll = accumulatedScroll.toInt()
            accumulatedScroll -= stepScroll
            scrollAmount = stepScroll
                .coerceIn(-32768, 32767)
                .toShort()
        }
        if (scrollAmount != 0.toShort()) {
            dispatchEvent(InputEvent.ScrollDelta(scrollAmount))
        }
    }
    fun triggerSingleTapClick() {
        engineScope.launch(clickLane) {
            dispatchEvent(InputEvent.ButtonState(MOUSE_BUTTON_LEFT, BUTTON_STATE_DOWN))
            delay(CLICK_HOLD_DELAY_MS)
            dispatchEvent(InputEvent.ButtonState(MOUSE_BUTTON_LEFT, BUTTON_STATE_UP))
        }
    }
    fun triggerTwoFingerTapClick() {
        engineScope.launch(clickLane) {
            dispatchEvent(InputEvent.ButtonState(MOUSE_BUTTON_RIGHT, BUTTON_STATE_DOWN))
            delay(CLICK_HOLD_DELAY_MS)
            dispatchEvent(InputEvent.ButtonState(MOUSE_BUTTON_RIGHT, BUTTON_STATE_UP))
        }
    }
    fun startTapAndHoldDrag() {
        if (!isTapAndHoldActive) {
            isTapAndHoldActive = true
            dispatchEvent(InputEvent.ButtonState(MOUSE_BUTTON_LEFT, BUTTON_STATE_DOWN))
        }
    }
    fun stopTapAndHoldDrag() {
        if (isTapAndHoldActive) {
            isTapAndHoldActive = false
            dispatchEvent(InputEvent.ButtonState(MOUSE_BUTTON_LEFT, BUTTON_STATE_UP))
        }
    }
    fun setButtonState(buttonId: Byte, isDown: Boolean) {
        val state = if (isDown) BUTTON_STATE_DOWN else BUTTON_STATE_UP
        dispatchEvent(InputEvent.ButtonState(buttonId, state))
    }
    fun toggleModifier(vkCode: Short) {
        when (vkCode) {
            VK_CONTROL -> {
                isCtrlLatched = !isCtrlLatched
                val state = if (isCtrlLatched) KEY_STATE_DOWN else KEY_STATE_UP
                dispatchEvent(InputEvent.VirtualKey(VK_CONTROL, state))
            }
            VK_MENU -> {
                isAltLatched = !isAltLatched
                val state = if (isAltLatched) KEY_STATE_DOWN else KEY_STATE_UP
                dispatchEvent(InputEvent.VirtualKey(VK_MENU, state))
            }
            VK_SHIFT -> {
                isShiftLatched = !isShiftLatched
                val state = if (isShiftLatched) KEY_STATE_DOWN else KEY_STATE_UP
                dispatchEvent(InputEvent.VirtualKey(VK_SHIFT, state))
            }
            VK_LWIN -> {
                isWinLatched = !isWinLatched
                val state = if (isWinLatched) KEY_STATE_DOWN else KEY_STATE_UP
                dispatchEvent(InputEvent.VirtualKey(VK_LWIN, state))
            }
            else -> triggerKeyTap(vkCode)
        }
    }
    fun triggerKeyTap(vkCode: Short, isExtended: Boolean = false) {
        engineScope.launch(clickLane) {
            val flags = if (isExtended) KEY_STATE_EXTENDED else KEY_STATE_DOWN
            dispatchEvent(InputEvent.VirtualKey(vkCode, flags))
            delay(CLICK_HOLD_DELAY_MS)
            dispatchEvent(InputEvent.VirtualKey(vkCode, KEY_STATE_UP))
        }
    }
    fun sendUnicodeText(text: String) {
        if (text.isEmpty()) return
        dispatchEvents(InputFactory.createUnicodeText(text))
    }
    fun releaseAllModifiers() {
        if (isCtrlLatched) {
            isCtrlLatched = false
            dispatchEvent(InputEvent.VirtualKey(VK_CONTROL, KEY_STATE_UP))
        }
        if (isAltLatched) {
            isAltLatched = false
            dispatchEvent(InputEvent.VirtualKey(VK_MENU, KEY_STATE_UP))
        }
        if (isShiftLatched) {
            isShiftLatched = false
            dispatchEvent(InputEvent.VirtualKey(VK_SHIFT, KEY_STATE_UP))
        }
        if (isWinLatched) {
            isWinLatched = false
            dispatchEvent(InputEvent.VirtualKey(VK_LWIN, KEY_STATE_UP))
        }
    }
    fun toggleAirMouse(): Boolean {
        if (isAirMouseActive) stopAirMouse() else startAirMouse()
        return isAirMouseActive
    }
    fun startAirMouse() {
        if (sensorManager == null || gyroSensor == null) {
            Log.w(TAG, "Gyroscope sensor not available on this device")
            return
        }
        if (!isAirMouseActive) {
            isAirMouseActive = true
            val thread = android.os.HandlerThread("AirMouseThread").apply { start() }
            sensorThread = thread
            val handler = android.os.Handler(thread.looper)
            sensorManager.registerListener(this, gyroSensor, SensorManager.SENSOR_DELAY_GAME, handler)
            Log.i(TAG, "Air Mouse sensor fusion started")
        }
    }
    fun stopAirMouse() {
        if (isAirMouseActive) {
            isAirMouseActive = false
            sensorManager?.unregisterListener(this)
            sensorThread?.quitSafely()
            sensorThread = null
            Log.i(TAG, "Air Mouse sensor fusion stopped")
        }
    }
    override fun onSensorChanged(event: SensorEvent?) {
        if (!isAirMouseActive || event == null) return
        if (event.sensor.type == Sensor.TYPE_GYROSCOPE) {
            val gyroX = event.values[0]
            val gyroZ = event.values[2]
            val radMagnitude = hypot(gyroZ, gyroX)
            if (radMagnitude < GYRO_DEADZONE) return
            val rawDx = -gyroZ * GYRO_GAIN * airMouseSensitivity
            val rawDy = -gyroX * GYRO_GAIN * airMouseSensitivity
            val deltaX: Short
            val deltaY: Short
            synchronized(accumulatorLock) {
                accumulatedDx += rawDx
                accumulatedDy += rawDy
                val stepDx = accumulatedDx.toInt()
                val stepDy = accumulatedDy.toInt()
                accumulatedDx -= stepDx
                accumulatedDy -= stepDy
                deltaX = stepDx.coerceIn(-32768, 32767).toShort()
                deltaY = stepDy.coerceIn(-32768, 32767).toShort()
            }
            if ((deltaX != 0.toShort()) || (deltaY != 0.toShort())) {
                dispatchEvent(InputEvent.RelativeMove(deltaX, deltaY))
            }
        }
    }
    override fun onAccuracyChanged(sensor: Sensor?, accuracy: Int) {}
}
