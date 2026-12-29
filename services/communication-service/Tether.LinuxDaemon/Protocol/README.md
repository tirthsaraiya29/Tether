# Linux control protocol

## Purpose

This package defines and routes the Linux daemon's host-side control messages. It is the point where framed, deserialized requests are mapped to host operations. Protocol parsing must remain separate from authorization: a well-formed message from an encrypted connection is not automatically permitted to perform the requested action.

## Responsibilities

Keep message names, fields, versioning, optionality, and response semantics compatible with the Android companion and Windows CommunicationService. Validate payload bounds and required fields before dispatch. Reject unknown or invalid values safely, and avoid permissive defaults for sensitive operations. Ensure replay-sensitive messages are checked before handlers run.

The router should dispatch to narrow capability, session, pairing, transfer, or security handlers rather than becoming a second implementation of those subsystems. Handler failures must become explicit protocol outcomes without leaking stack traces or sensitive host state to the client.

## Security invariants

- Discovery packets never enter the privileged operation path.
- Peer identity and trust are established by pairing/trust and transport checks, not by message fields.
- Capability grants and per-operation policy are checked on the host.
- Session-bound proofs and identifiers expire when their session ends.
- Oversized, malformed, replayed, or out-of-order messages are rejected before expensive work.

## Validation

Test malformed payloads, missing fields, unknown message types, invalid enum values, oversized frames, replay, wrong peer identity, unauthorized capability, stale session, handler exceptions, and concurrent requests. Any wire-format change must be reviewed and tested on Android and Windows in the same change.