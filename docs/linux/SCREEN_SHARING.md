# Tether Linux Desktop Screen Sharing & Remote View

## Overview
Tether Linux implements high-performance desktop screen sharing, screenshot capture, and running application window enumeration designed for seamless consumption by the Android companion app's `RemoteDesktopScreen`.

---

## Streaming Protocol & Endpoints

All desktop streaming endpoints run over HTTP/TLS on port 37124 and require client cryptographic proof:

| Endpoint | Method | Response Content-Type | Description |
| :--- | :--- | :--- | :--- |
| `/api/desktop/stream` | GET | `multipart/x-mixed-replace; boundary=--frame` | Live MJPEG continuous desktop stream (up to 30 FPS). |
| `/api/desktop/screenshot` | GET | `image/jpeg` | Instant full-resolution desktop snapshot. |
| `/api/desktop/windows` | GET | `application/json` | List of running application windows with IDs, titles, and PIDs. |

---

## Cryptographic Client Proof Authentication
To prevent unauthorized network entities from accessing the desktop stream, all requests MUST include cryptographic proof headers signed by the paired Android companion device's private ML-DSA-87 key:

```http
GET /api/desktop/stream HTTP/1.1
Host: 192.168.1.100:37124
Authorization: Bearer <transferToken>
X-Tether-Client-Proof: <canonical Base64 ML-DSA-87 signature>
X-Tether-Client-Timestamp: 1732398000000
X-Tether-Client-WinSpki: <pinned host SubjectPublicKeyInfo Base64>
X-Tether-Content-SHA512: <SHA-512 of request body/empty body>
```

### Signature Validation Invariant
1. Signature transcript (canonical, length-prefixed): domain `TETHER-HTTP-REQUEST-PROOF-v2-MLDSA87`, transfer token, timestamp, host SPKI, HTTP method, exact raw target, and lowercase SHA-512 body digest (`FileTransferRequestProof.Build`).
2. Timestamp skew check: `|UtcNow - ClientTimestamp| <= 5 minutes`.
3. Replay protection: canonical Base64 signature bytes are keyed by SHA-256 with per-device quotas and accepted only once inside the freshness window.
4. The token must be bound to a paired device fingerprint present in `LinuxTrustStore`, carry the exact route capability (`INPUT` for stream/screenshot, `APP_MANAGEMENT` for windows/apps, `FILES` for `/api/fs/*`), and the proof must verify against that device's pinned ML-DSA-87 public key.
5. If any check fails, the server returns `HTTP 401 Unauthorized` (or `403` for capability denial) without processing frames.

---

## Capture Pipeline & Limitations

```mermaid
graph TD
    Request[Android Stream Request] --> ProofCheck{Client Proof Valid?}
    ProofCheck -->|No| Reject[HTTP 401 Unauthorized]
    ProofCheck -->|Yes| SessionCheck{Session Server Type}

    SessionCheck -->|"X11"| X11Capture[ffmpeg x11grab]
    SessionCheck -->|"Wayland"| WaylandUtility[GNOME Shell / xdg-desktop-portal / desktop utility -> ffmpeg]

    X11Capture --> FrameStream[JPEG Compressor]
    WaylandUtility --> FrameStream
    FrameStream --> Output[Multipart MJPEG Stream --frame]
```

**Wayland:** Tether captures at up to **5 FPS** in the active desktop user session using GNOME Shell's session D-Bus screenshot API (when permitted), the standard `org.freedesktop.portal.Screenshot` D-Bus API (`xdg-desktop-portal`), or a supported desktop capture utility (`gnome-screenshot`, `spectacle`, or `grim`), then converts the PNG to JPEG with `ffmpeg`. Window enumeration and per-window capture require native X11 (`wmctrl`). Wayland capture fails closed (HTTP 503) when none of the portal/D-Bus/capture utilities succeed or the active session is locked or not owned by an active local graphical user.

**X11:** capture uses `ffmpeg -f x11grab` with the active session's `DISPLAY`/`XAUTHORITY`. When
`ffmpeg` is missing or the capture fails, the endpoint returns an error rather than a synthetic frame.

### Frame Encoding
- Format: Progressive JPEG.
- MJPEG Boundary: `--frame` matching the Android client parser in `RemoteDesktopScreen.kt`.
- Quality: Default 75% quality for optimal balance between network bandwidth and clarity.
- Frame Rate: Dynamically throttled between 15 and 30 FPS depending on network latency.
