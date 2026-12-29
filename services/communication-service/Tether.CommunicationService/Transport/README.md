# Windows host transport and framing

## Purpose

This package owns the Windows control-channel transport: accepting network connections, framing messages, managing per-connection session state, and forwarding supported input/session traffic. The control transport is protected with TLS 1.3, but encryption alone is not the complete trust model. Peer identity and pairing state are validated by the relevant security and trust components.

## File guide

- **`FrameCodec.cs`** — encodes and decodes framed protocol messages. Enforce explicit frame-size limits, exact length handling, and safe behavior for truncated or malformed input.
- **`InputForwarder.cs`** — forwards authorized remote-input events to the appropriate host/session input path. Validate event types and ranges and bind delivery to the active authorized session.
- **`SessionHelperDaemon.cs`** — coordinates the Windows interactive-session helper side of the service boundary. Keep the helper lifecycle and IPC authentication aligned with the SessionHelper project.
- **`TetherSession.cs`** — represents transport/session state for an active peer connection. Do not conflate socket state with pairing, trust, or per-capability authorization.
- **`TetherTcpServer.cs`** — owns the TCP listener and accepted-connection lifecycle. Preserve connection limits, cancellation, timeouts, TLS requirements, and cleanup on handshake failure.

## Network contract

The control listener uses the Tether TCP/TLS control endpoint. Discovery is handled separately. File transfer and desktop streaming have their own data-plane behavior and authorization; do not silently route their payloads through the control listener. Keep the Android transport implementation and shared protocol framing compatible.

## Validation

Test TLS negotiation, pinned identity acceptance/rejection, malformed and oversized frames, slow clients, partial reads, abrupt disconnects, connection floods, cancellation, listener restart, and input delivery after session expiry. Confirm that untrusted connections cannot reach capability handlers.