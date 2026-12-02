# Tether — Developer & Contributor Guide

This guide describes the repository structure and contribution practices visible in the current `main` branch. Treat project files, build definitions, CI workflows and tests as authoritative when details change.

## 1. Current architecture

Tether is a multi-platform monorepo with an Android companion and separate Windows and Linux host implementations.

| Area | Main implementation | Responsibility |
|---|---|---|
| Android client | `apps/android-companion/` | Kotlin/Jetpack Compose UI, discovery, TLS transport, pairing, Android Keystore and host capabilities |
| Windows host service | `services/communication-service/Tether.CommunicationService/` | .NET service composition root, discovery, TCP/TLS sessions, pairing, trust, routing, capabilities and IPC |
| Windows session helper | `services/communication-service/Tether.SessionHelper/` | Operations requiring an interactive Windows user session |
| Windows sign-in | `TetherCredentialProvider/` | Native C++ Win32 Credential Provider COM implementation |
| Windows desktop UI | `apps/desktop-ui/Tether.DesktopUI/` | Windows configuration and status UI |
| Linux host | `services/communication-service/Tether.LinuxDaemon/` | Separate .NET daemon, Linux transport, pairing, trust, PAM authorization, input and desktop capabilities |
| Linux PAM module | `services/pam-tether/` | Native C PAM module that consults the Linux daemon over a Unix-domain socket |
| Linux administration | `tools/tetherctl/`, `tools/tether-greeter/` | CLI and optional greeter/status helper |
| Shared contracts | `shared/Tether.Shared/` | Shared .NET types, events, constants and contracts |
| Tests | `tests/`, Android `app/src/test` and `app/src/androidTest` | Automated unit, integration and platform-specific tests |
| Packaging | `installer/`, `.github/workflows/` | Windows/Linux installers and CI/release artifact workflows |

The Linux daemon is not simply the Windows service running under Linux. It has its own transport, pairing, trust, authorization, PAM and host-capability implementation.

## 2. Important security and protocol boundaries

- **Discovery is not authentication.** mDNS and UDP discovery metadata are untrusted hints. Never authorize a device because it is visible on the LAN.
- **Transport is not pairing.** The control path uses TLS 1.3, while application-level identity checks and first-pairing proof establish the device relationship.
- **First pairing uses J-PAKE.** The current pairing protocol identifier is `JPAKE-v1`; do not document or reintroduce a legacy PIN proof or downgrade path without a deliberate protocol migration.
- **Persisted pins are authoritative.** Corrupt/inaccessible trust material and key mismatches must fail closed. Do not silently replace a stored identity during reconnect.
- **Capabilities are authorization decisions.** Sensitive operations must remain gated by the host's capability policy and, where applicable, explicit interactive approval.
- **Windows session boundaries matter.** The Windows service runs independently of the interactive desktop. Session-bound work belongs in the Session Helper and must cross an authenticated, appropriately ACLed IPC boundary.
- **Linux privilege boundaries matter.** The daemon, PAM socket, systemd unit, uinput device and user-session integrations have distinct privilege requirements. Review the shipped unit and socket setup rather than assuming generic least-privilege properties.
- **File transfer is a separate data plane.** Keep its tokens, proof checks, limits and endpoint configuration distinct from control-session authentication.

## 3. Build and test

Use the repository's current solution/project files and workflow definitions as the source of truth. The root README and platform-specific guides provide supported commands. Typical entry points include:

### Windows/.NET

```powershell
dotnet restore Tether.slnx
dotnet build Tether.slnx -c Release
dotnet test Tether.slnx -c Release
```

The native Credential Provider is built separately through `TetherCredentialProvider/TetherCredentialProvider.vcxproj` with the Visual C++ toolchain. The Windows installer is defined under `installer/`; verify its current script and staging inputs before packaging.

### Android

```bash
cd apps/android-companion
./gradlew assembleDebug
./gradlew test
./gradlew assembleRelease
```

### Linux

The Linux daemon project is `services/communication-service/Tether.LinuxDaemon/Tether.LinuxDaemon.csproj`; the native PAM module and lifecycle test assets are under `services/pam-tether/` and `installer/linux/`. See [Linux installation](docs/linux/INSTALLATION.md) and [Linux testing](docs/linux/TESTING.md) before running privileged integration tests.

Do not infer release readiness from a successful local build alone. CI artifact creation, automated test results, signed/public release publication and real-machine validation are separate evidence.

## 4. Coding expectations

- Keep C#, C/C++, Kotlin and build scripts idiomatic and explicit about error handling.
- Preserve cancellation, bounded resource use, deterministic cleanup and thread/session ownership.
- Validate lengths, identifiers, paths, enum values and protocol versions at trust boundaries.
- Never log PINs, private keys, bearer tokens, authentication payloads or other secrets.
- Add negative tests for malformed input, unauthorized capabilities, replay, stale sessions, corrupt trust state, disconnects and cleanup paths.
- For platform APIs, document the OS/version/device prerequisites and fallback behavior actually implemented.
- Avoid claims such as “production-ready”, “fully secure” or “tested on all distributions” unless the evidence supports the exact scope.

## 5. Git workflow

Use focused branches and conventional commit messages where practical:

```text
feat(scope): ...
fix(scope): ...
sec(scope): ...
refactor(scope): ...
test(scope): ...
docs(scope): ...
build(scope): ...
```

Suggested branch prefixes: `feature/`, `fix/`, `sec/`, `refactor/`, and `docs/`.

## 6. Security reporting

Do not publish exploitable vulnerability details in a public issue. Use GitHub's private vulnerability reporting/security advisory mechanism where available, or the private contact route documented by the repository. Include affected commit, platform, prerequisites, impact and a minimal reproduction. Coordinate disclosure with the maintainer.

## 7. Licensing

The repository is distributed under the license in the root `LICENSE` file. By contributing, ensure that you have the right to submit the contribution under that license; consult the license text for its exact terms.
