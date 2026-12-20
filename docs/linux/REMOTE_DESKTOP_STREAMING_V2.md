# Tether remote desktop streaming v2

## Status

This document defines the replacement architecture for the current MJPEG screenshot stream. It is not a claim that the replacement has shipped. The current Linux implementation remains a screenshot/MJPEG compatibility path (Wayland is capped at 5 FPS; X11 is capped at 30 FPS), and Android currently decodes each JPEG into a Bitmap. Do not raise those limits or label the stream 120/144/240 FPS until the corresponding capture, encode, transport, decode, and presentation paths are implemented and measured.

## Implemented on fix/linux-cross-desktop-parity (incremental)

The current branch now contains an authenticated persistent H.264 path for native X11 sessions:

- `GET /api/desktop/video` is a separate media response, not the file-transfer upload/download endpoint. It traverses the existing TLS 1.3 server, transfer-token validation, device fingerprint binding, signed client-proof replay checks, trust-store lookup, and exact `INPUT` capability checks used by the existing desktop endpoints.
- Linux starts one trusted distribution FFmpeg process per stream. It captures the verified active X11 session with `x11grab`, encodes a continuous Annex-B H.264 stream using libx264 zerolatency settings, emits AUD boundaries, and applies response-stream backpressure rather than accumulating an unbounded application frame queue.
- Android requests the H.264 route first for Linux peers, configures `MediaCodec` against a `SurfaceView`, and renders decoded output directly to the surface. The existing authenticated MJPEG path remains the compatibility fallback when the host reports that the H.264 backend is unavailable.
- Stream cancellation closes the HTTP call; the host kills the FFmpeg process tree and releases its process/pipe resources. The Android decoder releases MediaCodec on completion or failure.

This is an initial integrated X11 software-encoding path, **not the completed v2 architecture**. It currently uses the existing INPUT grant for compatibility, rather than a separately consented desktop-stream capability. The video bytes travel over the existing pinned TLS 1.3 HTTP connection (TCP), not WebRTC/RTP/QUIC. The path currently has no congestion-control feedback loop, packet-loss recovery protocol, codec negotiation, encoder capability probe, hardware VA-API/NVENC selection, measured end-to-end FPS telemetry, or adaptive resolution controller. The FFmpeg capture/encode rate is a requested operating point, not a measured or guaranteed rate. No 240-FPS performance claim is made.

Native Wayland is deliberately rejected by this H.264 endpoint until an XDG Desktop Portal ScreenCast + persistent PipeWire backend is implemented. It falls back to the legacy Wayland screenshot/MJPEG implementation, which retains its existing low frame-rate ceiling. Per-window H.264 capture is not implemented. Only the full X11 desktop is supported by this path.

## Performance objective

- Experimental ceiling: 240 frames per second.
- Negotiated operating points: 30, 60, 90, 120, 144, 165, and 240 FPS.
- The negotiated rate is the minimum of host capture capability, encoder capability, network budget, Android decoder capability, and display refresh capability.
- Never promise 240 displayed FPS on a display whose refresh rate is lower. A higher capture/decode rate may be useful for frame selection and latency, but must not be reported as displayed FPS.
- Latency and freshness take priority over delivering stale frames. Every queue between capture and presentation must be bounded, with an explicit drop policy.

## Target media pipeline

### Linux capture

1. Wayland: create a user-authorized XDG Desktop Portal ScreenCast session (CreateSession, SelectSources, Start, OpenPipeWireRemote) and consume the resulting PipeWire stream continuously.
2. X11: use a persistent capture source rather than launching a screenshot utility once per frame.
3. Keep the capture session bound to the active graphical user's verified session. Never bypass portal consent, capture a root framebuffer, or silently fall back to an unauthorized capture method.
4. Recreate sessions on compositor/session changes and handle portal revocation, PipeWire disconnect, format renegotiation, and cancellation.
5. Per-window capture must be advertised only when the compositor/API actually supports it.

### Encoding

- Negotiate H.264 first for broad Android hardware-decoder compatibility; optionally negotiate HEVC or AV1 only when both endpoints report support.
- Prefer hardware encoders (VA-API or the platform's supported encoder) and verify that the selected device/driver can sustain the requested resolution and frame rate.
- Use low-latency settings, short/no reordering where supported, bounded encoder queues, and periodic IDR frames for recovery.
- Software encoding is a fallback, not an assumption that 240 FPS is achievable.
- Adapt bitrate and, if necessary, resolution based on measured throughput and loss.

### Transport and session security

- Keep the existing TLS 1.3 host identity pinning, transfer-token validation, and ML-DSA client request proof for stream setup.
- Video data must remain inside an authenticated, encrypted channel bound to the authorized stream session. Do not introduce unauthenticated UDP listeners or expose a new port without an explicit protocol/security review.
- Prefer a framed low-latency media transport with sequence numbers, monotonic capture timestamps, codec/configuration metadata, keyframe markers, and explicit stream/session identifiers.
- Bound all queues and memory. Drop obsolete non-reference frames when the consumer falls behind; request/recover with a keyframe rather than allowing latency to grow without bound.
- Input must remain on its independent authenticated channel and must not wait behind video writes.
- Apply rate limits and maximum frame/packet sizes before allocation; cancellation and token expiry must close the media session and child processes.

### Android receive and presentation

- Replace per-frame JPEG Bitmap allocation with MediaCodec hardware decoding into a Surface.
- Configure the decoder from negotiated codec/profile/size and handle format changes, codec errors, device-specific limits, and secure teardown.
- Pace presentation against the actual display refresh rate (Display/Choreographer); avoid retaining stale decoded frames.
- Keep touch/mouse coordinate mapping tied to the negotiated video dimensions and the actual displayed content rectangle.
- Expose requested, negotiated, decoded, and displayed FPS separately. Never label a requested rate as measured output.

## Capability negotiation

The host should report capture backends, supported pixel formats, encoder implementations, codec profiles, maximum tested dimensions/rates, and whether the session is portal-authorized. Android should report supported decoders/profiles and display refresh modes. The negotiated result must include a reason when a requested mode is reduced.

Suggested capability fields (versioned and validated before use):

- protocol version and stream session ID
- capture backend and authorization state
- codec, profile, level, width, height, frame rate
- bitrate range and current bitrate
- color format/space/range
- keyframe interval
- host capture/encode and client decode/presentation timestamps
- supported adaptive operating points and downgrade reason

## Rollout and compatibility

1. Add protocol/capability tests and retain the current authenticated MJPEG route as an explicitly named legacy fallback.
2. Implement and test portal-backed PipeWire capture on GNOME, KDE, and wlroots compositors, including cancellation and revocation.
3. Implement persistent X11 capture and common capture-session lifecycle abstractions.
4. Implement hardware/software encoder selection and a bounded framed transport over an authenticated channel.
5. Implement Android MediaCodec decoding and Surface presentation, with instrumentation for frame pacing and latency.
6. Enable the new path only when both endpoints negotiate a supported protocol; otherwise use the existing fallback with its honest limits.
7. Run real-device tests across resolutions, refresh rates, codecs, network conditions, sleep/resume, session switching, and portal denial/revocation before claiming any performance target.

## Required validation before claiming 240 FPS

- Automated unit/integration tests for protocol parsing, malformed lengths, session binding, cancellation, reconnect, keyframe recovery, and bounded queues.
- Linux tests for portal lifecycle and PipeWire stream negotiation on GNOME/KDE/wlroots, plus X11 capture.
- Android tests for decoder initialization, output-surface lifecycle, codec errors, orientation changes, display mode changes, and input mapping.
- Hardware-in-the-loop measurements reporting capture, encode, network, decode, and displayed FPS separately, plus p50/p95 glass-to-glass latency and frame-drop rate.
- Security review confirming that portal authorization and existing Tether pairing/request-proof checks are not weakened.

## Current limitations (do not conceal)

The current /api/desktop/stream route is multipart MJPEG. Linux calls screenshot capture for each frame; Wayland is capped at 5 FPS and X11 at 30 FPS. Android parses multipart boundaries and calls BitmapFactory.decodeByteArray for each frame. This implementation is not a 240-FPS-capable pipeline. The existing retry behavior prevents premature EOF after capture misses but does not make capture persistent.