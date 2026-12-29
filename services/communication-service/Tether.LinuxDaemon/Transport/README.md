# Linux host transport

## Purpose

This package owns the Linux daemon's network transport and message framing. It accepts the Tether control connection, applies the required TLS and peer-validation behavior, and moves bounded protocol frames between the network and host message router.

## Transport rules

Keep the control channel distinct from discovery, file transfer, and desktop streaming. Enforce TLS 1.3 and the host identity/pinning rules required by the current protocol. A successful TLS handshake is not a substitute for pairing or capability authorization. Bound connection count, frame size, read/write time, and per-client resource use.

Handle partial reads and writes correctly; TCP is a byte stream, not a message transport. Cancellation and disconnect must close resources and invalidate associated session state. Do not permit a slow or malformed peer to hold unbounded buffers or worker tasks.

## Integration

Android's TetherTransport and the Windows transport implementation must remain compatible on framing, protocol version, certificate/identity validation, and error semantics. The router consumes decoded protocol messages; the session manager owns interaction lifecycle; the trust subsystem supplies authoritative peer identity.

## Validation

Test TLS negotiation, certificate/pin mismatch, malformed and oversized frames, partial reads, slow clients, connection floods, interrupted writes, cancellation, listener restart, and daemon shutdown. Confirm that unauthenticated peers cannot reach privileged capability handlers.