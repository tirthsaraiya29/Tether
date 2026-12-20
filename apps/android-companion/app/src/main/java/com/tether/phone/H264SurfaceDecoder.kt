package com.tether.phone

import android.os.Build
import android.media.MediaCodec
import android.media.MediaFormat
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.view.Surface
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.io.IOException
import java.util.concurrent.atomic.AtomicBoolean

/**
 * Low-allocation Annex-B H.264 decoder. The server emits AUD-delimited access units
 * (x264 aud=1); each complete access unit is submitted to MediaCodec and rendered
 * directly to a Surface. No per-frame Bitmap is created.
 */
class H264SurfaceDecoder(
    private val surface: Surface,
    private val width: Int,
    private val height: Int,
    private val fps: Int,
    private val displayRefreshRate: Float
) : AutoCloseable {
    private val stopped = AtomicBoolean(false)
    private var codec: MediaCodec? = null
    var selectedDecoderName: String = "platform-default"
        private set
    var usingHardwareDecoder: Boolean = false
        private set

    init {
        require(surface.isValid) { "Video output surface is not valid" }
        require(width in 2..16384 && height in 2..16384) { "Invalid H.264 dimensions" }
        if (Build.VERSION.SDK_INT >= 30 && displayRefreshRate.isFinite() && displayRefreshRate > 0f) {
            surface.setFrameRate(minOf(fps.toFloat(), displayRefreshRate), Surface.FRAME_RATE_COMPATIBILITY_FIXED_SOURCE)
        }
        val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, width, height).apply {
            setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, 4 * 1024 * 1024)
            if (Build.VERSION.SDK_INT >= 30) setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            setInteger(MediaFormat.KEY_FRAME_RATE, fps.coerceIn(1, 240))
        }
        val candidates = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
            .filter { info ->
                !info.isEncoder && info.supportedTypes.any { it.equals(MediaFormat.MIMETYPE_VIDEO_AVC, ignoreCase = true) } &&
                    runCatching { info.getCapabilitiesForType(MediaFormat.MIMETYPE_VIDEO_AVC).isFormatSupported(format) }.getOrDefault(false)
            }
            .sortedByDescending { info ->
                Build.VERSION.SDK_INT >= 29 && info.isHardwareAccelerated
            }
        val selectedInfo = candidates.firstOrNull()
        val decoder = if (selectedInfo != null) {
            selectedDecoderName = selectedInfo.name
            usingHardwareDecoder = Build.VERSION.SDK_INT >= 29 && selectedInfo.isHardwareAccelerated
            MediaCodec.createByCodecName(selectedInfo.name)
        } else {
            // Platform fallback remains available for API 28 and devices with incomplete
            // codec capability metadata; MediaCodec still owns decoder selection.
            MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
        }
        try {
            decoder.configure(format, surface, null, 0)
            decoder.start()
            codec = decoder
        } catch (t: Throwable) {
            try { decoder.release() } catch (_: Exception) {}
            throw t
        }
    }

    fun decode(input: InputStream) {
        val stream = BufferedInputStream(input, 256 * 1024)
        val reader = AnnexBReader(stream)
        val accessUnit = ByteArrayOutputStream(256 * 1024)
        var ptsUs = 0L
        val frameIntervalUs = 1_000_000L / fps.coerceIn(1, 240)
        try {
            while (!stopped.get()) {
                val nal = reader.readNal() ?: break
                val type = nal[0].toInt() and 0x1f
                if (type == 9 && accessUnit.size() > 0) {
                    submit(accessUnit.toByteArray(), ptsUs)
                    ptsUs += frameIntervalUs
                    accessUnit.reset()
                }
                accessUnit.write(byteArrayOf(0, 0, 0, 1))
                accessUnit.write(nal)
                if (accessUnit.size() > MAX_ACCESS_UNIT_BYTES)
                    throw IOException("H.264 access unit exceeds the 4 MiB safety limit")
            }
            if (accessUnit.size() > 0 && !stopped.get()) submit(accessUnit.toByteArray(), ptsUs)
            drain(endOfStream = true)
        } finally {
            try { stream.close() } catch (_: Exception) {}
        }
    }

    private fun submit(bytes: ByteArray, ptsUs: Long) {
        if (stopped.get() || bytes.isEmpty()) return
        val decoder = codec ?: return
        var index: Int
        while (true) {
            if (stopped.get()) return
            index = decoder.dequeueInputBuffer(10_000)
            if (index >= 0) break
            // Let the decoder drain before accepting more network bytes. This applies
            // bounded backpressure instead of dropping reference frames or queueing latency.
            drain(endOfStream = false)
        }
        val buffer = decoder.getInputBuffer(index)
            ?: throw IllegalStateException("MediaCodec returned a null input buffer")
        if (bytes.size > buffer.capacity()) {
            decoder.queueInputBuffer(index, 0, 0, ptsUs, 0)
            throw IllegalStateException("H.264 access unit exceeds the decoder input buffer capacity")
        }
        buffer.clear()
        buffer.put(bytes)
        decoder.queueInputBuffer(index, 0, bytes.size, ptsUs, 0)
        drain(endOfStream = false)
    }

    private fun drain(endOfStream: Boolean) {
        val decoder = codec ?: return
        val info = MediaCodec.BufferInfo()
        var idle = 0
        while (!stopped.get() && idle < (if (endOfStream) 100 else 3)) {
            val index = decoder.dequeueOutputBuffer(info, 0)
            when {
                index >= 0 -> {
                    decoder.releaseOutputBuffer(index, true)
                    idle = 0
                }
                index == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED ||
                    index == MediaCodec.INFO_OUTPUT_BUFFERS_CHANGED -> idle = 0
                else -> idle++
            }
        }
    }

    override fun close() {
        if (!stopped.compareAndSet(false, true)) return
        val decoder = codec
        codec = null
        try { decoder?.stop() } catch (_: Exception) {}
        try { decoder?.release() } catch (_: Exception) {}
    }

    companion object {
        private const val MAX_NAL_BYTES = 4 * 1024 * 1024
        private const val MAX_ACCESS_UNIT_BYTES = 4 * 1024 * 1024
    }

    private class AnnexBReader(private val input: InputStream) {
        private var started = false
        fun readNal(): ByteArray? {
            val out = ByteArrayOutputStream(64 * 1024)
            var zeroCount = 0
            while (true) {
                val value = input.read()
                if (value < 0) {
                    repeat(zeroCount) { if (started) out.write(0) }
                    return out.toByteArray().takeIf { it.isNotEmpty() }
                }
                if (value == 0) {
                    zeroCount++
                    continue
                }
                if (value == 1 && zeroCount >= 2) {
                    if (started && out.size() > 0) return out.toByteArray()
                    started = true
                    zeroCount = 0
                    continue
                }
                if (started) {
                    repeat(zeroCount) { out.write(0) }
                    out.write(value)
                    if (out.size() > MAX_NAL_BYTES)
                        throw IOException("H.264 NAL unit exceeds the 4 MiB safety limit")
                }
                zeroCount = 0
            }
        }
    }
}
