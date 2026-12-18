# Tether Linux Testing & Quality Assurance Guide

## Overview
Tether Linux is verified through a multi-tiered testing strategy comprising native C PAM tests, .NET 10 xUnit integration tests, cryptographic signature verification tests, and automated installer lifecycle simulation.

---

## Test Suites & Execution

### 1. Native C PAM Module Tests
Located at [`services/pam-tether/test_pam_tether.c`](../../services/pam-tether/test_pam_tether.c), this suite tests PAM module invariants directly against a mock socket server without requiring GDM or root privileges.

**To Run:**
```bash
make -C services/pam-tether test
```

**Coverage:**
- `PAM_SUCCESS` for authorized user with active grant.
- `PAM_AUTHINFO_UNAVAIL` for unavailable/no-grant fallback and explicit authorization failures according to the module contract.
- `PAM_AUTHINFO_UNAVAIL` when socket is missing (fail-closed).
- Socket communication timeouts.
- Strict parser rejecting substring collisions (e.g. `DENIED` with embedded "SUCCESS").
- JSON escaping for usernames with special characters.
- `NO_GRANT` translation to `PAM_AUTHINFO_UNAVAIL` for seamless password fallback.
- `pam_sm_setcred` and `pam_sm_acct_mgmt` lifecycle stubs.

### 2. .NET 10 Linux Integration & Authorization Tests
Located at [`tests/Tether.LinuxTests/`](../../tests/Tether.LinuxTests/), this suite contains unit/integration coverage and live-daemon network tests; the exact case count changes as the suite evolves.

**To Run:**
```bash
dotnet test tests/Tether.LinuxTests/Tether.LinuxTests.csproj
```

**Test Suites:**
- [`LinuxPamAuthServerTests.cs`](../../tests/Tether.LinuxTests/LinuxPamAuthServerTests.cs): Service whitelisting (`gdm-password`, `sddm`, `lightdm`), rejection of unauthorized services (`sudo`, `sshd`), single-use grant consumption, 20s TTL expiry, symlink rejection on socket path.
- [`FileTransferTests.cs`](../../tests/Tether.LinuxTests/FileTransferTests.cs): Path canonicalization, symlink confinement, and transfer-token behavior.
- [`LinuxForensicRemediationTests.cs`](../../tests/Tether.LinuxTests/LinuxForensicRemediationTests.cs): HTTP route capability mapping, canonical proof replay protection, dotfile policy, MaxUses concurrency, UTC certificate validity, and pairing protocol checks.
- [`LinuxFileTransferHttpTests.cs`](../../tests/Tether.LinuxTests/LinuxFileTransferHttpTests.cs): In-process Kestrel HTTPS loopback tests over TLS 1.3 covering `/health`, missing-token 401, `LOCAL_UI` `/api/fs` 403, per-route capability enforcement, non-canonical Base64 proof rejection, valid proof acceptance, and replay rejection.
- [`LinuxPacketRouterAuthorizationTests.cs`](../../tests/Tether.LinuxTests/LinuxPacketRouterAuthorizationTests.cs): Capability enforcement (`MEDIA`, `NOTIFICATIONS`, `LOCK`, `TERMINAL`, `POWER_ELEVATED`, `LINUX_ADMIN`, `APP_LAUNCH`, `APP_MANAGEMENT`), audio device enumeration, microphone controls, request deduplication.
- [`LinuxCapabilityContractTests.cs`](../../tests/Tether.LinuxTests/LinuxCapabilityContractTests.cs): Canonical capability model v2, wildcard/unknown/cross-OS (`WINDOWS_ADMIN` on Linux) rejection, `APP_LAUNCH` vs `APP_MANAGEMENT` separation, and immediate live-session capability/token revocation.
- [`LinuxPairingConsentTests.cs`](../../tests/Tether.LinuxTests/LinuxPairingConsentTests.cs): Non-blocking desktop consent, headless fail-closed behavior, locked-session rejection, and session-change detection.
- [`LinuxPairingCommitAndAttestationTests.cs`](../../tests/Tether.LinuxTests/LinuxPairingCommitAndAttestationTests.cs): `PAIRING_COMMIT_ACK` / `PAIRING_COMMIT_RESULT` fail-closed commit, attestation challenge verification, and expiry enforcement.
- [`LinuxConcurrencyAndLifecycleTests.cs`](../../tests/Tether.LinuxTests/LinuxConcurrencyAndLifecycleTests.cs): Concurrent writes with idempotent disposal, per-session broadcast isolation, and concurrent capability revocation.
- [`LinuxHardwareExecutorTests.cs`](../../tests/Tether.LinuxTests/LinuxHardwareExecutorTests.cs): PipeWire / `wpctl` volume level parsing, brightness control, laptop state collection.
- [`LinuxTrustStoreTests.cs`](../../tests/Tether.LinuxTests/LinuxTrustStoreTests.cs): Atomic storage, JSON corruption recovery, device revocation, key pinning.
- [`LinuxDevProdProfileTests.cs`](../../tests/Tether.LinuxTests/LinuxDevProdProfileTests.cs): Compile-time dev/prod profile separation, `trust.dev.json` vs `trust.json` isolation, rejection of `devAttestationBypass` in production builds, and `AndroidAttestationPolicy` dev vs prod rules.
- [`LinuxInputTests.cs`](../../tests/Tether.LinuxTests/LinuxInputTests.cs): Virtual mouse/keyboard event injection, modifier handling, Unicode character translation.
- [`LinuxTerminalTests.cs`](../../tests/Tether.LinuxTests/LinuxTerminalTests.cs): POSIX PTY session allocation, input forwarding, session termination.

### 3. Installer & Uninstaller PAM Lifecycle Verification
Located at [`installer/linux/test_installer_lifecycle.sh`](../../installer/linux/test_installer_lifecycle.sh), this automated script sources [`lib_tether_linux.sh`](../../installer/linux/lib_tether_linux.sh) and tests PAM configuration insertion, symlink isolation, protected-file refusal, malformed PAM handling, idempotency, profile mismatch rejection, systemd unit verification, and clean restoration.

**To Run:**
```bash
./installer/linux/test_installer_lifecycle.sh
```

**Scenarios Tested:**
1. Initial installation with pristine backup (`.tether-orig`) creation across Fedora, Debian/Ubuntu, and Arch mock PAM files.
2. Idempotency test verifying that repeated installations do not produce duplicate entries.
3. Protected distro PAM files (`system-auth`, `common-auth`) are never modified.
4. Symlinked PAM service files are isolated and restored as symlinks without mutating upstream targets.
5. Missing or malformed PAM files and missing `pam_tether.so` are handled safely without breaking login.
6. Clean uninstallation (idempotent) verifying pristine backups are restored, `.tether-orig` files removed, and fallback stripping preserves password authentication.
7. Bundle `BUILD_PROFILE` verification rejects production bundles in development installs and vice versa.
8. `tether.service` systemd unit validation.

---

## Negative Security Test Matrix

| Security Scenario | Expected Result | Verified Test Case |
| :--- | :--- | :--- |
| `sudo` requests mobile unlock grant | `SERVICE_DENIED` | `PamAuthServer_RejectsUnauthorizedPamService` |
| Client requests stream without valid proof | `HTTP 401 Unauthorized` | `LinuxFileTransferHttpTests.ProtectedEndpoints_RequireTokenAndRejectLocalUiFsAccess` |
| Client reuses a valid proof or sends non-canonical Base64 whitespace | `HTTP 401 Unauthorized` | `LinuxFileTransferHttpTests.CanonicalProof_RejectsWhitespaceAndReplays` |
| `LOCAL_UI` token requests `/api/fs/*` or token lacks route capability | `HTTP 403 Forbidden` | `LinuxFileTransferHttpTests.ProtectedEndpoints_RequireTokenAndRejectLocalUiFsAccess` |
| Client requests stream with expired timestamp (>300s) | `HTTP 401 Unauthorized` | File-transfer authorization middleware validation |
| Client requests stream with signature from unknown device | `HTTP 401 Unauthorized` | Trust-store device binding checks |
| Device without `MEDIA` requests audio devices | `CONFIRM_ACTION success=false` | `LinuxPacketRouterAuthorizationTests` |
| Device without `TERMINAL` requests shell | `TERMINAL_START_RESPONSE success=false` | `LinuxPacketRouterAuthorizationTests` |
| Daemon socket path replaced by symlink | Atomic replace/dev-safe socket publishing | `LinuxPamAuthServerTests` |
| Mobile unlock grant expired after 20s | `NO_GRANT` -> `PAM_AUTHINFO_UNAVAIL` | `LinuxPamAuthServerTests` / native PAM tests |
| Unlock grant consumed once | Second attempt returns `NO_GRANT` | `LinuxPamAuthServerTests` |
