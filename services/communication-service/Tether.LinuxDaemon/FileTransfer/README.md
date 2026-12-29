# Linux host file transfer

## Purpose

This package implements the Linux side of Tether's file-transfer capability. It handles transfer authorization and host filesystem interaction separately from the main control channel. The Android client may request a transfer, but the daemon must independently validate the peer, authorization proof, destination, and transfer limits.

## Implementation expectations

The Linux implementation must preserve the same security contract as Windows while using Linux filesystem semantics. Treat filenames and paths as untrusted. Resolve destinations safely, reject traversal and symlink escapes, handle case sensitivity correctly, and avoid following unexpected links or mount boundaries. Enforce payload limits, bounded streaming, timeouts, and disk-space checks. Use temporary files and atomic finalization where appropriate.

Transfer state must be scoped to the intended peer and session. Expired or replayed authorization must be rejected. Cancellation, connection loss, daemon termination, and disk-full errors must not leave a partial file that appears complete. Return explicit outcomes to Android and clean up temporary state deterministically.

## Validation

Exercise small, large, and zero-byte transfers; nested paths; traversal; symlink targets; destination collisions; permission denial; insufficient disk space; interrupted writes; cancellation; stale/replayed proofs; and daemon restart. Test on filesystems with different case and permission behavior where practical. Coordinate protocol and response changes with Windows and Android.