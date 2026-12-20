package com.tether.phone.ui.screens

import android.content.res.Configuration
import android.graphics.BitmapFactory
import android.view.HapticFeedbackConstants
import android.view.Surface
import android.graphics.SurfaceTexture
import android.view.TextureView
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectVerticalDragGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.tether.phone.*
import com.tether.phone.ui.components.DeepSpaceCanvasVisualizer
import com.tether.phone.ui.components.ProfessionalGlassSurface
import com.tether.phone.ui.theme.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlin.math.roundToInt
import java.io.BufferedInputStream
import java.security.MessageDigest
import java.io.ByteArrayOutputStream
import java.io.InputStream
import okhttp3.Call

private fun mapDesktopPoint(
    offset: Offset,
    box: IntSize,
    bitmap: android.graphics.Bitmap?,
    sourceWidth: Int = bitmap?.width ?: 0,
    sourceHeight: Int = bitmap?.height ?: 0
): Pair<Int, Int>? {
    if (box.width <= 0 || box.height <= 0) return null
    if (sourceWidth > 0 && sourceHeight > 0) {
        val scale = minOf(box.width.toFloat() / sourceWidth, box.height.toFloat() / sourceHeight)
        val displayedW = sourceWidth * scale
        val displayedH = sourceHeight * scale
        val offsetX = (box.width - displayedW) / 2f
        val offsetY = (box.height - displayedH) / 2f
        val nx = ((offset.x - offsetX) / displayedW).coerceIn(0f, 1f)
        val ny = ((offset.y - offsetY) / displayedH).coerceIn(0f, 1f)
        return Pair((nx * 65535f).roundToInt().coerceIn(0, 65535), (ny * 65535f).roundToInt().coerceIn(0, 65535))
    }
    val nx = (offset.x / box.width.toFloat()).coerceIn(0f, 1f)
    val ny = (offset.y / box.height.toFloat()).coerceIn(0f, 1f)
    return Pair((nx * 65535f).roundToInt().coerceIn(0, 65535), (ny * 65535f).roundToInt().coerceIn(0, 65535))
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RemoteDesktopScreen(
    onBack: () -> Unit
) {
    val context = LocalContext.current
    val view = LocalView.current
    val coroutineScope = rememberCoroutineScope()
    val service = TetherLanService.instance
    val hostIp = service?.connectedHostAddress

    val configuration = LocalConfiguration.current
    var isFullScreenLandscape by remember { mutableStateOf(false) }
    val isLandscape = configuration.orientation == Configuration.ORIENTATION_LANDSCAPE || isFullScreenLandscape

    var token by remember { mutableStateOf<String?>(null) }
    var currentFrame by remember { mutableStateOf<android.graphics.Bitmap?>(null) }
    var videoWidth by remember { mutableIntStateOf(0) }
    var videoHeight by remember { mutableIntStateOf(0) }
    var activeStreamCall by remember { mutableStateOf<Call?>(null) }
    var videoSurface by remember { mutableStateOf<Surface?>(null) }
    val videoSurfaceView = remember(context) { TextureView(context).apply { isOpaque = false } }
    DisposableEffect(videoSurfaceView) {
        val listener = object : TextureView.SurfaceTextureListener {
            override fun onSurfaceTextureAvailable(texture: SurfaceTexture, width: Int, height: Int) {
                videoSurface = Surface(texture)
            }
            override fun onSurfaceTextureSizeChanged(texture: SurfaceTexture, width: Int, height: Int) = Unit
            override fun onSurfaceTextureDestroyed(texture: SurfaceTexture): Boolean {
                videoSurface?.release()
                videoSurface = null
                return true
            }
            override fun onSurfaceTextureUpdated(texture: SurfaceTexture) = Unit
        }
        videoSurfaceView.surfaceTextureListener = listener
        if (videoSurfaceView.isAvailable) {
            videoSurfaceView.surfaceTexture?.let { videoSurface = Surface(it) }
        }
        onDispose {
            videoSurfaceView.surfaceTextureListener = null
            videoSurface?.release()
            videoSurface = null
        }
    }
    var isStreaming by remember { mutableStateOf(true) }
    var usingH264 by remember { mutableStateOf(false) }
    var streamError by remember { mutableStateOf<String?>(null) }
    var streamSessionKey by remember { mutableIntStateOf(0) }
    var targetFps by remember { mutableIntStateOf(if (service?.connectedPeerOs.equals("linux", ignoreCase = true)) 60 else 30) }
    var targetQuality by remember { mutableIntStateOf(65) }
    var showFpsMenu by remember { mutableStateOf(false) }

    var showWindowDialog by remember { mutableStateOf(false) }
    var openWindows by remember { mutableStateOf<List<DesktopWindow>>(emptyList()) }
    var selectedWindow by remember { mutableStateOf<DesktopWindow?>(null) }

    var showScreenshotPreview by remember { mutableStateOf(false) }
    var screenshotBitmap by remember { mutableStateOf<android.graphics.Bitmap?>(null) }
    var isCapturingScreenshot by remember { mutableStateOf(false) }

    var imageBoxSize by remember { mutableStateOf(IntSize.Zero) }

    // Prioritization: Mark active heavy task so background sync yields completely
    DisposableEffect(Unit) {
        service?.isHeavyTaskActive = true
        service?.currentActiveScreen = "RemoteDesktop"
        onDispose {
            activeStreamCall?.cancel()
            activeStreamCall = null
            service?.isHeavyTaskActive = false
            service?.currentActiveScreen = null
            service?.triggerFullSyncIfNeeded()
        }
    }

    LaunchedEffect(Unit) {
        if (service != null && hostIp != null) {
            try {
                token = service.requestFileTransferToken()
            } catch (e: Exception) {
                streamError = "Failed to acquire session token: ${e.message}"
            }
        } else {
            streamError = "Host computer not connected."
        }
    }

    // Closing the underlying OkHttp call interrupts a blocking multipart read.
    LaunchedEffect(isStreaming) {
        if (!isStreaming) {
            activeStreamCall?.cancel()
            activeStreamCall = null
        }
    }

    // Desktop streaming coroutine (H.264 preferred on Linux when Surface is ready, MJPEG fallback).
    LaunchedEffect(hostIp, token, isStreaming, targetFps, targetQuality, selectedWindow, streamSessionKey, videoSurface) {
        val currentHost = hostIp ?: return@LaunchedEffect
        val currentToken = token ?: return@LaunchedEffect
        if (!isStreaming) return@LaunchedEffect

        withContext(Dispatchers.IO) {
            var streamCall: Call? = null
            var h264FallbackReason: String? = null
            try {
                // Prefer the persistent H.264 pipeline on Linux. A 501/503 response
                // falls back cleanly to the authenticated MJPEG compatibility stream.
                val surface = videoSurface
                if (service?.connectedPeerOs.equals("linux", ignoreCase = true) && surface?.isValid == true) {
                    try {
                        val videoRate = targetFps.takeIf { it in setOf(30, 60, 90, 120, 144, 165, 240) } ?: 60
                        val videoResponse = FileTransferClient.openDesktopVideo(
                            hostIp = currentHost,
                            token = currentToken,
                            targetFps = videoRate,
                            bitrateKbps = 12000,
                            windowId = selectedWindow?.hwnd,
                            context = context,
                            onCallCreated = { call ->
                                streamCall = call
                                activeStreamCall = call
                            }
                        )
                        videoResponse.use { response ->
                            if (response.isSuccessful) {
                                usingH264 = true
                                currentFrame = null
                                streamError = null
                                val width = response.header("X-Tether-Video-Width")?.toIntOrNull() ?: 0
                                val height = response.header("X-Tether-Video-Height")?.toIntOrNull() ?: 0
                                if (width <= 0 || height <= 0) throw java.io.IOException("Host returned invalid H.264 dimensions")
                                videoWidth = width
                                videoHeight = height
                                val body = response.body ?: throw java.io.IOException("Host returned an empty H.264 stream")
                                H264SurfaceDecoder(surface, width, height, videoRate, view.display?.refreshRate ?: 60f).use { decoder ->
                                    decoder.decode(body.byteStream())
                                }
                                return@withContext
                            }
                            val rawErr = response.body?.string()?.take(512)?.ifBlank { null }
                            h264FallbackReason = rawErr?.let {
                                runCatching { org.json.JSONObject(it).optString("error").ifBlank { it } }.getOrDefault(it)
                            }
                        }
                    } catch (videoError: Exception) {
                        if (!isActive || !isStreaming) return@withContext
                        usingH264 = false
                        videoWidth = 0
                        videoHeight = 0
                        h264FallbackReason = videoError.message
                    }
                }

                FileTransferClient.openDesktopStream(
                    hostIp = currentHost,
                    token = currentToken,
                    targetFps = targetFps,
                    targetQuality = targetQuality,
                    windowId = selectedWindow?.hwnd,
                    context = context,
                    onCallCreated = { call ->
                        streamCall = call
                        activeStreamCall = call
                    },
                ).use { response ->
                    if (!response.isSuccessful) {
                        val rawErr = response.body?.string()?.take(512)?.ifBlank { null }
                        val mjpegErr = rawErr?.let {
                            runCatching { org.json.JSONObject(it).optString("error").ifBlank { it } }.getOrDefault(it)
                        }
                        streamError = h264FallbackReason ?: mjpegErr ?: "Stream connection failed: HTTP ${response.code}"
                        isStreaming = false
                        return@use
                    }
                    val rawStream: InputStream = response.body?.byteStream() ?: return@use
                    val bis = BufferedInputStream(rawStream, 65536)

                    val headerBuf = ByteArrayOutputStream(256)
                    val maxHeaderBytes = 8192

                    fun readLine(): String? {
                        headerBuf.reset()
                        while (isActive && isStreaming) {
                            val c = bis.read()
                            if (c == -1) {
                                if (headerBuf.size() == 0) return null
                                break
                            }
                            if (c == '\n'.code) {
                                val bytes = headerBuf.toByteArray()
                                var len = bytes.size
                                if (len > 0 && bytes[len - 1] == '\r'.code.toByte()) {
                                    len--
                                }
                                return String(bytes, 0, len, Charsets.US_ASCII)
                            }
                            headerBuf.write(c)
                            if (headerBuf.size() > maxHeaderBytes) {
                                throw java.io.IOException("Stream header exceeded maximum allowed size (8KB)")
                            }
                        }
                        return if (headerBuf.size() > 0) String(headerBuf.toByteArray(), Charsets.US_ASCII) else null
                    }

                    while (isActive && isStreaming) {
                        var contentLength = -1
                        var inHeaderSection = false
                        var eofDetected = false
                        while (isActive && isStreaming) {
                            val rawLine = readLine()
                            if (rawLine == null) {
                                eofDetected = true
                                break
                            }
                            val line = rawLine.trim()
                            if (line.isEmpty()) {
                                if (inHeaderSection) break
                                continue
                            }
                            if (line.startsWith("--")) {
                                inHeaderSection = true
                                continue
                            }
                            inHeaderSection = true
                            if (line.startsWith("Content-Length:", ignoreCase = true)) {
                                contentLength = line.substringAfter(":").trim().toIntOrNull() ?: -1
                            }
                        }

                        if (eofDetected) {
                            streamError = "Stream closed by server"
                            isStreaming = false
                            break
                        }

                        if (contentLength > 0 && contentLength <= 10_485_760) {
                            val imgBytes = ByteArray(contentLength)
                            var readTotal = 0
                            while (readTotal < contentLength && isActive && isStreaming) {
                                val r = bis.read(imgBytes, readTotal, contentLength - readTotal)
                                if (r == -1) break
                                readTotal += r
                            }

                            if (readTotal == contentLength) {
                                val bmp = BitmapFactory.decodeByteArray(imgBytes, 0, contentLength)
                                if (bmp != null) {
                                    currentFrame = bmp
                                }
                            } else {
                                streamError = "Stream connection truncated"
                                isStreaming = false
                                break
                            }
                        } else if (contentLength > 10_485_760) {
                            throw java.io.IOException("Stream frame exceeded maximum allowed size (10MB)")
                        }
                    }
                }
            } catch (e: Exception) {
                if (isActive) {
                    streamError = "Stream interrupted: ${e.message}"
                    isStreaming = false
                }
            } finally {
                if (usingH264 && isActive && isStreaming) {
                    streamError = "H.264 stream ended unexpectedly"
                    isStreaming = false
                }
                usingH264 = false
                streamCall?.cancel()
                if (activeStreamCall === streamCall) activeStreamCall = null
            }
        }
    }

    val clickMutex = remember { Mutex() }

    fun sendClick(buttonId: Byte, clickCount: Int = 1) {
        view.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY)
        coroutineScope.launch {
            clickMutex.withLock {
                repeat(clickCount.coerceAtLeast(1)) {
                    service?.sendInputFrame(InputEvent.ButtonState(buttonId, BUTTON_STATE_DOWN).toBinaryFrame())
                    delay(35L)
                    service?.sendInputFrame(InputEvent.ButtonState(buttonId, BUTTON_STATE_UP).toBinaryFrame())
                    if (clickCount > 1) delay(35L)
                }
            }
        }
    }

    Box(modifier = Modifier.fillMaxSize()) {
        DeepSpaceCanvasVisualizer()

        if (isLandscape) {
            // Fullscreen Landscape Display Mode
            Box(modifier = Modifier.fillMaxSize()) {
                if (service?.connectedPeerOs.equals("linux", ignoreCase = true)) AndroidView(
                    factory = { videoSurfaceView },
                    update = { it.visibility = if (currentFrame == null) android.view.View.VISIBLE else android.view.View.INVISIBLE },
                    modifier = Modifier
                        .fillMaxSize()
                        .onGloballyPositioned { imageBoxSize = it.size }
                        .pointerInput(Unit) {
                            detectDragGestures { change, dragAmount ->
                                change.consume()
                                val dx = (dragAmount.x * 1.5f).toInt().coerceIn(-32000, 32000).toShort()
                                val dy = (dragAmount.y * 1.5f).toInt().coerceIn(-32000, 32000).toShort()
                                if (dx != 0.toShort() || dy != 0.toShort()) {
                                    service?.sendInputFrame(InputEvent.RelativeMove(dx, dy).toBinaryFrame())
                                }
                            }
                        }
                        .pointerInput(Unit) {
                            detectTapGestures(
                                onTap = { offset ->
                                    mapDesktopPoint(offset, imageBoxSize, currentFrame, videoWidth, videoHeight)?.let { (x, y) ->
                                        service?.sendInputFrame(InputEvent.AbsoluteMove(x, y).toBinaryFrame())
                                        sendClick(MOUSE_BUTTON_LEFT)
                                    }
                                },
                                onDoubleTap = { offset ->
                                    mapDesktopPoint(offset, imageBoxSize, currentFrame, videoWidth, videoHeight)?.let { (x, y) ->
                                        service?.sendInputFrame(InputEvent.AbsoluteMove(x, y).toBinaryFrame())
                                        sendClick(MOUSE_BUTTON_LEFT, 2)
                                    }
                                },
                                onLongPress = { offset ->
                                    mapDesktopPoint(offset, imageBoxSize, currentFrame, videoWidth, videoHeight)?.let { (x, y) ->
                                        service?.sendInputFrame(InputEvent.AbsoluteMove(x, y).toBinaryFrame())
                                        sendClick(MOUSE_BUTTON_RIGHT)
                                    }
                                }
                            )
                        }
                )
                if (currentFrame != null) {
                    Image(
                        bitmap = currentFrame!!.asImageBitmap(),
                        contentDescription = "Desktop Stream Fullscreen",
                        modifier = Modifier
                            .fillMaxSize()
                            .onGloballyPositioned { coordinates ->
                                imageBoxSize = coordinates.size
                            }
                            .pointerInput(Unit) {
                                detectDragGestures { change, dragAmount ->
                                    change.consume()
                                    val dx = (dragAmount.x * 1.5f).toInt().coerceIn(-32000, 32000).toShort()
                                    val dy = (dragAmount.y * 1.5f).toInt().coerceIn(-32000, 32000).toShort()
                                    if (dx != 0.toShort() || dy != 0.toShort()) {
                                        service?.sendInputFrame(InputEvent.RelativeMove(dx, dy).toBinaryFrame())
                                    }
                                }
                            }
                            .pointerInput(Unit) {
                                detectTapGestures(
                                    onTap = { offset ->
                                        mapDesktopPoint(offset, imageBoxSize, currentFrame)?.let { (normX, normY) ->
                                            service?.sendInputFrame(InputEvent.AbsoluteMove(normX, normY).toBinaryFrame())
                                            sendClick(MOUSE_BUTTON_LEFT)
                                        }
                                    },
                                    onDoubleTap = { offset ->
                                        mapDesktopPoint(offset, imageBoxSize, currentFrame)?.let { (normX, normY) ->
                                            service?.sendInputFrame(InputEvent.AbsoluteMove(normX, normY).toBinaryFrame())
                                            sendClick(MOUSE_BUTTON_LEFT, 2)
                                        }
                                    },
                                    onLongPress = { offset ->
                                        mapDesktopPoint(offset, imageBoxSize, currentFrame)?.let { (normX, normY) ->
                                            service?.sendInputFrame(InputEvent.AbsoluteMove(normX, normY).toBinaryFrame())
                                            sendClick(MOUSE_BUTTON_RIGHT)
                                        }
                                    }
                                )
                            },
                        contentScale = ContentScale.Fit
                    )
                }

                // Landscape Floating Controls Overlay
                Row(
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .padding(12.dp)
                        .clip(CircleShape)
                        .background(SurfaceElevated.copy(alpha = 0.85f))
                        .padding(horizontal = 8.dp, vertical = 4.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    IconButton(onClick = { isFullScreenLandscape = false }) {
                        Icon(Icons.Default.FullscreenExit, contentDescription = "Exit Fullscreen", tint = LiquidCyan)
                    }
                    IconButton(onClick = { isStreaming = !isStreaming }) {
                        Icon(
                            if (isStreaming) Icons.Default.Pause else Icons.Default.PlayArrow,
                            contentDescription = "Toggle Stream",
                            tint = if (isStreaming) IntegrityGreen else MatrixGold
                        )
                    }
                    IconButton(onClick = onBack) {
                        Icon(Icons.Default.Close, contentDescription = "Close", tint = TextPrimary)
                    }
                }
            }
        } else {
            // Portrait Mode: Framed Screen at Top + Dedicated Trackpad & Controls Below
            Scaffold(
                topBar = {
                    TopAppBar(
                        title = {
                            Column {
                                Text("Remote Desktop", style = MaterialTheme.typography.titleMedium, color = TextPrimary)
                                Text(
                                    if (selectedWindow != null) selectedWindow!!.title else "Full Desktop Display",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = LiquidCyan
                                )
                            }
                        },
                        navigationIcon = {
                            IconButton(onClick = onBack) {
                                Icon(Icons.Default.ArrowBack, contentDescription = "Back", tint = TextPrimary)
                            }
                        },
                        actions = {
                            // Fullscreen Landscape Toggle
                            IconButton(onClick = { isFullScreenLandscape = true }) {
                                Icon(Icons.Default.Fullscreen, contentDescription = "Landscape Fullscreen", tint = LiquidCyan)
                            }

                            // Capture screenshot
                            IconButton(
                                onClick = {
                                    coroutineScope.launch {
                                        if (hostIp == null || token == null) return@launch
                                        isCapturingScreenshot = true
                                        try {
                                            val bytes = FileTransferClient.fetchScreenshotBytes(
                                                hostIp = hostIp,
                                                windowId = selectedWindow?.hwnd ?: 0L,
                                                quality = 90,
                                                token = token!!,
                                                context = context
                                            )
                                            if (bytes != null) {
                                                screenshotBitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
                                                showScreenshotPreview = true
                                            }
                                        } catch (e: Exception) {
                                            streamError = "Screenshot failed: ${e.message}"
                                        } finally {
                                            isCapturingScreenshot = false
                                        }
                                    }
                                }
                            ) {
                                Icon(Icons.Default.CameraAlt, contentDescription = "Capture Screenshot", tint = LiquidCyan)
                            }

                            // Select Window
                            IconButton(
                                onClick = {
                                    coroutineScope.launch {
                                        if (hostIp == null || token == null) return@launch
                                        try {
                                            openWindows = FileTransferClient.fetchDesktopWindows(hostIp, token!!, context)
                                            showWindowDialog = true
                                        } catch (e: Exception) {
                                            streamError = "Failed loading windows: ${e.message}"
                                        }
                                    }
                                }
                            ) {
                                Icon(Icons.Default.FeaturedPlayList, contentDescription = "Select Window", tint = TextPrimary)
                            }

                            // Pause / Resume Stream
                            IconButton(onClick = { isStreaming = !isStreaming }) {
                                Icon(
                                    if (isStreaming) Icons.Default.Pause else Icons.Default.PlayArrow,
                                    contentDescription = "Toggle Stream",
                                    tint = if (isStreaming) IntegrityGreen else MatrixGold
                                )
                            }
                        },
                        colors = TopAppBarDefaults.topAppBarColors(containerColor = Color.Transparent)
                    )
                },
                containerColor = Color.Transparent
            ) { padding ->
                Column(
                    modifier = Modifier
                        .padding(padding)
                        .fillMaxSize()
                        .padding(horizontal = 12.dp, vertical = 6.dp)
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.End,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Box {
                            TextButton(onClick = { showFpsMenu = true }) {
                                Text("Target: $targetFps FPS", color = LiquidCyan)
                                Icon(Icons.Default.ArrowDropDown, contentDescription = "Choose target frame rate", tint = LiquidCyan)
                            }
                            DropdownMenu(
                                expanded = showFpsMenu,
                                onDismissRequest = { showFpsMenu = false }
                            ) {
                                val rates = if (service?.connectedPeerOs.equals("linux", ignoreCase = true))
                                    listOf(30, 60, 90, 120, 144, 165, 240)
                                else listOf(30)
                                rates.forEach { rate ->
                                    DropdownMenuItem(
                                        text = { Text("$rate FPS") },
                                        onClick = {
                                            targetFps = rate
                                            showFpsMenu = false
                                        }
                                    )
                                }
                            }
                        }
                    }
                    // TOP: Laptop Screen Display Viewport
                    ProfessionalGlassSurface(
                        modifier = Modifier
                            .fillMaxWidth()
                            .weight(1.15f)
                            .clip(RoundedCornerShape(16.dp))
                    ) {
                        Box(modifier = Modifier.fillMaxSize()) {
                            if (service?.connectedPeerOs.equals("linux", ignoreCase = true)) AndroidView(
                                factory = { videoSurfaceView },
                                update = { it.visibility = if (currentFrame == null) android.view.View.VISIBLE else android.view.View.INVISIBLE },
                                modifier = Modifier
                                    .fillMaxSize()
                                    .onGloballyPositioned { imageBoxSize = it.size }
                                    .pointerInput(Unit) {
                                        detectDragGestures { change, dragAmount ->
                                            change.consume()
                                            val dx = (dragAmount.x * 1.5f).toInt().coerceIn(-32000, 32000).toShort()
                                            val dy = (dragAmount.y * 1.5f).toInt().coerceIn(-32000, 32000).toShort()
                                            if (dx != 0.toShort() || dy != 0.toShort()) {
                                                service?.sendInputFrame(InputEvent.RelativeMove(dx, dy).toBinaryFrame())
                                            }
                                        }
                                    }
                                    .pointerInput(Unit) {
                                        detectTapGestures(
                                            onTap = { offset ->
                                                mapDesktopPoint(offset, imageBoxSize, currentFrame, videoWidth, videoHeight)?.let { (normX, normY) ->
                                                    service?.sendInputFrame(InputEvent.AbsoluteMove(normX, normY).toBinaryFrame())
                                                    sendClick(MOUSE_BUTTON_LEFT)
                                                }
                                            },
                                            onDoubleTap = { offset ->
                                                mapDesktopPoint(offset, imageBoxSize, currentFrame, videoWidth, videoHeight)?.let { (normX, normY) ->
                                                    service?.sendInputFrame(InputEvent.AbsoluteMove(normX, normY).toBinaryFrame())
                                                    sendClick(MOUSE_BUTTON_LEFT, 2)
                                                }
                                            },
                                            onLongPress = { offset ->
                                                mapDesktopPoint(offset, imageBoxSize, currentFrame, videoWidth, videoHeight)?.let { (normX, normY) ->
                                                    service?.sendInputFrame(InputEvent.AbsoluteMove(normX, normY).toBinaryFrame())
                                                    sendClick(MOUSE_BUTTON_RIGHT)
                                                }
                                            }
                                        )
                                    }
                            )
                            if (currentFrame != null) {
                                Image(
                                    bitmap = currentFrame!!.asImageBitmap(),
                                    contentDescription = "Desktop Stream Viewport",
                                    modifier = Modifier
                                        .fillMaxSize()
                                        .onGloballyPositioned { coordinates ->
                                            imageBoxSize = coordinates.size
                                        }
                                        .pointerInput(Unit) {
                                            detectTapGestures(
                                                onTap = { offset ->
                                                    mapDesktopPoint(offset, imageBoxSize, currentFrame)?.let { (normX, normY) ->
                                                        service?.sendInputFrame(InputEvent.AbsoluteMove(normX, normY).toBinaryFrame())
                                                        sendClick(MOUSE_BUTTON_LEFT)
                                                    }
                                                },
                                                onDoubleTap = { offset ->
                                                    mapDesktopPoint(offset, imageBoxSize, currentFrame)?.let { (normX, normY) ->
                                                        service?.sendInputFrame(InputEvent.AbsoluteMove(normX, normY).toBinaryFrame())
                                                        sendClick(MOUSE_BUTTON_LEFT, 2)
                                                    }
                                                },
                                                onLongPress = { offset ->
                                                    mapDesktopPoint(offset, imageBoxSize, currentFrame)?.let { (normX, normY) ->
                                                        service?.sendInputFrame(InputEvent.AbsoluteMove(normX, normY).toBinaryFrame())
                                                        sendClick(MOUSE_BUTTON_RIGHT)
                                                    }
                                                }
                                            )
                                        },
                                    contentScale = ContentScale.Fit
                                )
                            } else if (usingH264 && videoWidth > 0) {
                                // H.264 stream is actively rendering on videoSurfaceView.
                            } else if (streamError != null) {
                                Column(
                                    modifier = Modifier
                                        .align(Alignment.Center)
                                        .padding(16.dp),
                                    horizontalAlignment = Alignment.CenterHorizontally
                                ) {
                                    Icon(Icons.Default.Warning, contentDescription = null, tint = AlertRed, modifier = Modifier.size(36.dp))
                                    Spacer(modifier = Modifier.height(8.dp))
                                    Text(streamError!!, color = AlertRed, style = MaterialTheme.typography.bodySmall)
                                    Spacer(modifier = Modifier.height(10.dp))
                                    Button(
                                        onClick = {
                                            streamError = null
                                            isStreaming = true
                                            streamSessionKey++
                                        },
                                        colors = ButtonDefaults.buttonColors(containerColor = LiquidCyan)
                                    ) {
                                        Text("Retry", color = DeepSpace, style = MaterialTheme.typography.labelSmall)
                                    }
                                }
                            } else {
                                Column(
                                    modifier = Modifier.align(Alignment.Center),
                                    horizontalAlignment = Alignment.CenterHorizontally
                                ) {
                                    CircularProgressIndicator(color = LiquidCyan, modifier = Modifier.size(32.dp))
                                    Spacer(modifier = Modifier.height(8.dp))
                                    Text("Connecting Display Stream...", color = TextSecondary, style = MaterialTheme.typography.labelSmall)
                                }
                            }

                            // Minimal FPS/Quality badge inside screen
                            Row(
                                modifier = Modifier
                                    .align(Alignment.BottomEnd)
                                    .padding(8.dp)
                                    .clip(RoundedCornerShape(8.dp))
                                    .background(DeepSpace.copy(alpha = 0.75f))
                                    .padding(horizontal = 8.dp, vertical = 3.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                val streamModeLabel = when {
                                    usingH264 -> "H.264 · ${targetFps} target"
                                    service?.connectedPeerOs.equals("linux", ignoreCase = true) -> "MJPEG compatibility"
                                    else -> "${targetFps} FPS target"
                                }
                                Text(streamModeLabel, color = LiquidCyan, style = MaterialTheme.typography.labelSmall, fontSize = 10.sp)
                                Spacer(modifier = Modifier.width(6.dp))
                                Text(if (isStreaming && streamError == null) "LIVE" else if (streamError != null) "STALLED" else "PAUSED", color = if (isStreaming && streamError == null) IntegrityGreen else MatrixGold, style = MaterialTheme.typography.labelSmall, fontSize = 10.sp)
                            }
                        }
                    }

                    Spacer(modifier = Modifier.height(10.dp))

                    // BOTTOM: High-Precision Mouse Trackpad Area
                    ProfessionalGlassSurface(
                        modifier = Modifier
                            .fillMaxWidth()
                            .weight(1f)
                            .clip(RoundedCornerShape(16.dp))
                    ) {
                        Row(modifier = Modifier.fillMaxSize()) {
                            // Main Trackpad Surface
                            Box(
                                modifier = Modifier
                                    .weight(1f)
                                    .fillMaxHeight()
                                    .pointerInput(Unit) {
                                        detectDragGestures { change, dragAmount ->
                                            change.consume()
                                            // High-speed relative movement: input pump automatically aggregates micro deltas
                                            val dx = (dragAmount.x * 1.8f).toInt().coerceIn(-32000, 32000).toShort()
                                            val dy = (dragAmount.y * 1.8f).toInt().coerceIn(-32000, 32000).toShort()
                                            if (dx != 0.toShort() || dy != 0.toShort()) {
                                                service?.sendInputFrame(InputEvent.RelativeMove(dx, dy).toBinaryFrame())
                                            }
                                        }
                                    }
                                    .pointerInput(Unit) {
                                        detectTapGestures(
                                            onTap = {
                                                sendClick(MOUSE_BUTTON_LEFT)
                                            },
                                            onDoubleTap = {
                                                sendClick(MOUSE_BUTTON_LEFT)
                                                sendClick(MOUSE_BUTTON_LEFT)
                                            },
                                            onLongPress = {
                                                sendClick(MOUSE_BUTTON_RIGHT)
                                            }
                                        )
                                    }
                            ) {
                                Column(
                                    modifier = Modifier.align(Alignment.Center),
                                    horizontalAlignment = Alignment.CenterHorizontally
                                ) {
                                    Icon(Icons.Default.TouchApp, contentDescription = null, tint = LiquidCyan.copy(alpha = 0.4f), modifier = Modifier.size(36.dp))
                                    Spacer(modifier = Modifier.height(4.dp))
                                    Text("HIGH-SPEED TRACKPAD", color = TextMuted, style = MaterialTheme.typography.labelSmall, letterSpacing = 1.sp)
                                    Text("Slide to move cursor • Tap to click", color = TextMuted.copy(alpha = 0.6f), style = MaterialTheme.typography.labelSmall, fontSize = 9.sp)
                                }
                            }

                            // Right Edge Scroll Strip
                            Box(
                                modifier = Modifier
                                    .width(36.dp)
                                    .fillMaxHeight()
                                    .background(SurfaceElevated.copy(alpha = 0.5f))
                                    .pointerInput(Unit) {
                                        detectVerticalDragGestures { change, dragAmount ->
                                            change.consume()
                                            val delta = (-dragAmount * 8f).toInt().coerceIn(-1200, 1200).toShort()
                                            if (delta != 0.toShort()) {
                                                service?.sendInputFrame(InputEvent.ScrollDelta(delta).toBinaryFrame())
                                            }
                                        }
                                    },
                                contentAlignment = Alignment.Center
                            ) {
                                Icon(
                                    Icons.Default.UnfoldMore,
                                    contentDescription = "Scroll Strip",
                                    tint = LiquidCyan.copy(alpha = 0.5f),
                                    modifier = Modifier.size(20.dp)
                                )
                            }
                        }
                    }

                    Spacer(modifier = Modifier.height(8.dp))

                    // Left & Right Physical Mouse Click Buttons
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(52.dp),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Button(
                            onClick = { sendClick(MOUSE_BUTTON_LEFT) },
                            modifier = Modifier
                                .weight(1.5f)
                                .fillMaxHeight(),
                            shape = RoundedCornerShape(12.dp),
                            colors = ButtonDefaults.buttonColors(containerColor = SurfaceElevated)
                        ) {
                            Text("Left Click", color = TextPrimary, fontWeight = FontWeight.SemiBold)
                        }

                        Button(
                            onClick = { sendClick(MOUSE_BUTTON_RIGHT) },
                            modifier = Modifier
                                .weight(1f)
                                .fillMaxHeight(),
                            shape = RoundedCornerShape(12.dp),
                            colors = ButtonDefaults.buttonColors(containerColor = SurfaceElevated)
                        ) {
                            Text("Right Click", color = LiquidCyan, fontWeight = FontWeight.SemiBold)
                        }
                    }
                }
            }
        }
    }

    // Windows selector dialog
    if (showWindowDialog) {
        AlertDialog(
            onDismissRequest = { showWindowDialog = false },
            title = { Text("Select Capture Target", color = TextPrimary) },
            text = {
                LazyColumn(modifier = Modifier.fillMaxWidth().heightIn(max = 400.dp)) {
                    item {
                        Surface(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable {
                                    selectedWindow = null
                                    showWindowDialog = false
                                }
                                .padding(vertical = 8.dp),
                            color = Color.Transparent
                        ) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Icon(Icons.Default.DesktopWindows, contentDescription = null, tint = LiquidCyan)
                                Spacer(modifier = Modifier.width(12.dp))
                                Text("Entire Desktop Display", color = TextPrimary, fontWeight = FontWeight.SemiBold)
                            }
                        }
                        Divider(color = GlassBorder)
                    }
                    items(openWindows) { win ->
                        Surface(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable {
                                    selectedWindow = win
                                    showWindowDialog = false
                                }
                                .padding(vertical = 8.dp),
                            color = Color.Transparent
                        ) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Icon(Icons.Default.Window, contentDescription = null, tint = TextSecondary)
                                Spacer(modifier = Modifier.width(12.dp))
                                Column {
                                    Text(win.title, color = TextPrimary, fontWeight = FontWeight.Medium, maxLines = 1)
                                    Text(win.processName, color = TextMuted, style = MaterialTheme.typography.bodySmall)
                                }
                            }
                        }
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = { showWindowDialog = false }) {
                    Text("Cancel", color = LiquidCyan)
                }
            },
            containerColor = SurfaceElevated
        )
    }

    // Screenshot full preview dialog
    if (showScreenshotPreview && screenshotBitmap != null) {
        AlertDialog(
            onDismissRequest = { showScreenshotPreview = false },
            title = { Text("Screenshot Captured", color = TextPrimary) },
            text = {
                Image(
                    bitmap = screenshotBitmap!!.asImageBitmap(),
                    contentDescription = "Captured Screenshot",
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(300.dp)
                        .clip(RoundedCornerShape(12.dp)),
                    contentScale = ContentScale.Fit
                )
            },
            confirmButton = {
                TextButton(onClick = { showScreenshotPreview = false }) {
                    Text("Close", color = LiquidCyan)
                }
            },
            containerColor = SurfaceElevated
        )
    }
}
