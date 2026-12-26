<p align="center">
  <img src="docs/assets/branding/tether-logo-1024.png" width="160" height="160" alt="Tether Brand Logo" />
</p>

<h1 align="center">Tether</h1>

**Adaptive personal trust and security system for Linux, Windows, and Android.**

- **Platforms:** Linux, Windows, and Android
- **Status:** Active Development
- **Transport:** Local Wi-Fi/LAN — TLS 1.3 over direct TCP

> [!NOTE]
> **ACTIVE DEVELOPMENT · SECURITY-REVIEWED**
>
> Tether is actively developed and undergoes continuing security review. Findings are tracked against implementation and regression tests; security claims in this document describe specific controls and their limits. Review the [Security Model](#security-model) and release notes for implementation details and platform-specific availability.

## Table of Contents

- [Overview](#overview)
- [Installation and Setup](#installation-and-setup)
- [Use Cases and Value Proposition](#use-cases-and-value-proposition)
- [Key Features](#key-features)
- [Architecture and System Design](#architecture-and-system-design)
- [Architecture Deep Dive for Contributors](#architecture-deep-dive-for-contributors)
- [Visual Highlights and UI Screenshots](#visual-highlights-and-ui-screenshots)
- [Supported Platforms](#supported-platforms)
- [Prerequisites](#prerequisites)
- [Quick Start and Usage](#quick-start-and-usage)
- [Security Model](#security-model)
- [Project Structure](#project-structure)
- [Brand Identity &amp; Visual Assets](docs/BRANDING.md)
- [Configuration](#configuration)
- [Troubleshooting and Error Matrix](#troubleshooting-and-error-matrix)
- [Roadmap](#roadmap)
- [Contributing](#contributing)
- [License](#license)
- [Acknowledgements](#acknowledgements)

---

## Overview

**Tether** is a source-available personal trust and authentication platform designed to connect an Android device with a Linux or Windows workstation. It aims to use a smartphone as a cryptographically secured **trust anchor**, enabling device-based authentication workflows, workstation locking, PAM / Credential Provider login, trust validation, emergency lockdown, and remote workstation control.

Unlike cloud-dependent companion applications, Tether communicates directly over local Wi-Fi/LAN infrastructure without requiring a cloud relay.

## Installation and Setup

Download prebuilt binaries directly from the official releases:

[**Download Tether from GitHub Releases**](https://github.com/tirthsaraiya29/Tether/releases)

### 1. Download Artifacts

- Linux installer: `installer/linux/install.sh` (source build or verified prebuilt bundle)
- Windows Installer: `Tether-Setup-*.exe`
- Android Companion: `Tether-*.apk`

### 2. Install on Linux

Run the automated one-line installer with root privileges:

```bash
sudo ./installer/linux/install.sh
```

Or run the installer directly:
```bash
sudo ./installer/linux/install.sh
```

This automated installation:
1. Compiles and installs `Tether.LinuxDaemon` to `/opt/tether/daemon/`.
2. Compiles and installs the native PAM module `/usr/lib64/security/pam_tether.so` (or Debian/Ubuntu multiarch equivalent).
3. Configures `/etc/udev/rules.d/99-tether-uinput.rules` for virtual mouse/keyboard input injection without root.
4. Hardens firewall rules via `firewalld` or `ufw` for ports `37123/tcp`, `37124/udp`, `37124/tcp`, and `5353/udp`.
5. Deploys and activates the hardened systemd unit `/etc/systemd/system/tether.service`.
6. Installs the `tetherctl` CLI management utility and the `tether` compatibility command under `/usr/local/bin`.

### 3. Windows Account Preparation

> [!WARNING]
> Do not disable your default sign-in methods or remove PIN/password options. Maintain a secondary administrator account while validating configuration and recovery workflows.

### 4. Install on Windows

1. Run `Tether-Setup-*.exe` as Administrator.
2. Complete the wizard to install `Tether.CommunicationService`, register `TetherCredentialProvider.dll`, and open local firewall port 37123 (control). The service also attempts to add the matching netsh rules on startup.
3. Launch `Tether Desktop UI`.

### 5. Install on Android

1. Transfer and install `Tether-*.apk` on your mobile device.
2. Open Tether and grant the requested local network permissions.

### 6. Pair Devices

1. Connect both devices to the same local Wi-Fi network.
2. Open Tether Desktop UI and the Android companion app.
3. Initiate pairing from Android and enter the pairing code displayed on the desktop UI.
4. Verify the generated cryptographic fingerprint.
5. On Windows, the Tether Credential Provider now offers a single sign-in path: unlock with the phone app. The Credential Provider's available scenarios and fallback behavior are implementation-specific; retain and test a native Windows sign-in/recovery method. The v2.0.0 Windows account-password vault uses TPM 2.0-backed CNG key wrapping. Saving requires running Tether Desktop UI as administrator to provision the machine key and write the protected registry value. Existing DPAPI-protected account-password blobs must be re-saved in Vault Settings; if the TPM key is unavailable, save or retrieval fails closed.

---

### Who Is Tether For?

- **Privacy Enthusiasts:** Users who prefer local-first communication and minimal dependence on cloud infrastructure.
- **Security-Conscious Users:** Users interested in device-based authentication, cryptographic identity, and workstation security.
- **Developers and Security Researchers:** People exploring Windows Credential Providers, secure inter-process communication (IPC), Android Keystore cryptography, and cross-platform authentication.

> [!NOTE]
> **Active Development · Security-Reviewed**
>
> Tether is actively developed and has undergone repeated security reviews, including AI-assisted audits. Findings identified during these reviews have been investigated and addressed. Automated analysis, regression testing, and continued security hardening remain part of the development process.

## Use Cases and Value Proposition

- **Device-Assisted Windows Unlock:** Use an Android device as part of a supported Windows authentication workflow.
- **Emergency Workstation Locking:** Request an immediate workstation lock from the mobile companion application.
- **Trust Revocation:** Initiate trust-related state invalidation through supported security workflows.
- **Remote Desktop Controls:** Adjust supported PC settings, including audio volume, and invoke supported desktop actions.
- **Remote Trackpad and Input:** Control cursor movement, scrolling, clicks, and supported keyboard input from Android.
- **Local-First Connectivity:** Communicate directly over a supported local network without requiring a cloud relay.

## Key Features

### Android Trust Anchor and Pairing

- **Android Keystore Integration:** Uses Android Keystore for cryptographic key management, with StrongBox-required Android Keystore keys.
- **ECDSA P-256 Key Material:** Uses hardware-backed ECDSA P-256 (`TetherIdentityKey_v3`) in AndroidKeyStore for signing identity nonces with `SHA256withECDSA`.
- **Local Device Discovery:** Supports mDNS discovery using `_tether._tcp.` (port 5353) and UDP broadcast discovery on port `37124`. The Windows service advertises automatically at startup; discovery metadata is not authentication and contains no credentials or private keys.
- **Device Integrity Checks:** Evaluates selected security signals, including root status, developer settings, and biometric availability.
- **Persistent Device Identity:** Binds paired devices to cryptographic identities for subsequent connections.

### Panic Mode and Emergency Lockdown

- **Workstation Locking:** Requests immediate workstation locking through the configured command path.
- **Trust Revocation:** Invalidates active trust relationships and associated session state.
- **Emergency Command Dispatch:** Dedicated workflow for high-priority security events.
- **Safe Credential Provider Restoration:** Safely captures pre-filter visibility states and idempotently restores exclusively Tether-hidden credential providers upon panic unlock, never unhiding third-party or system providers that were already hidden.

### Continuous Trust Validation

- **Connectivity Monitoring:** Uses Android connectivity callbacks to detect Wi-Fi disconnections and network changes.
- **Session Cleanup:** Invalidates active session state when connectivity drops or switches interfaces.
- **Stale Request Protection:** Uses monotonic request identifiers, timestamps, and nonces for replay prevention.

### Windows Integration

- **Custom Credential Provider:** Native C++ Win32 Credential Provider integration through `TetherCredentialProvider` with thread-safe COM event callbacks, non-blocking asynchronous IPC synchronization, seamless sign-in option switching, direct service management (start/restart), and multi-user credential enumeration on the secure logon desktop.
- **Immediate Power State Synchronization:** Instantaneous detection of Windows shutdown and restart events via `EventLogWatcher` (USER32 Event ID 1074) and `WM_QUERYENDSESSION` handling in interactive components, immediately syncing powered off and restarting states to Android before link loss.
- **On-Demand Unlock Prompts:** Unlock prompts trigger exclusively when requested by the Credential Provider, keeping routine lock events quiet.
- **Communication Service:** `Tether.CommunicationService` handles local network communication, packet routing, and command dispatch.
- **Interactive Session Helper:** `Tether.SessionHelper.exe` operates inside active user sessions for session-bound operations.
- **Desktop Configuration UI:** `Tether.DesktopUI` provides an interface for status monitoring, configuration, and diagnostics.
- **Named-Pipe IPC:** Windows services and desktop clients communicate through authenticated inter-process communication channels.
- **Service Lifecycle Management:** Direct service restart control from `Tether.DesktopUI` using the Windows Service Control Manager (SCM) APIs.

### Linux Integration

- **Linux Communication Daemon (`Tether.LinuxDaemon`):** Production background daemon built on .NET 10, supervised by systemd (`tether.service`) with hardened sandboxing (`ProtectSystem=strict`, `ProtectHome=no`, `NoNewPrivileges=true`, `RuntimeDirectory=tether`, restricted device/capability sets, `PrivateTmp=false` for X11 auth). Linux trust and identity secrets require systemd-creds TPM 2.0 sealing; daemon startup performs a seal/unseal self-test and refuses to run without a usable TPM. Legacy host-file-sealed material is rewrapped to T2LN under TPM during migration; the legacy sealing key is retired only after both identity and trust keys are verified T2LN, and new production writes have no software-key fallback. The unit retains writable home-directory access for file-transfer operations and the minimal capabilities required for device operations; review the shipped unit for the exact security boundary.
- **Native PAM Authentication Module (`pam_tether.so`):** Native C PAM module interfacing with Linux Display Managers (GDM, SDDM, LightDM) and screen lockers. Communicates securely with daemon via `/run/tether/auth.sock` UNIX domain socket with `SO_PEERCRED` root UID identity verification.
- **Synthetic Input Injection (`/dev/uinput`):** Native Linux kernel input subsystem integration via `LinuxUinputInjector`. Creates virtual mouse and keyboard devices for sub-millisecond cursor movement, scrolling, clicks, virtual keys, and Unicode characters without X11/Wayland protocol dependencies.
- **Pseudoterminal Session Manager:** Multi-session streaming Linux PTY (`script` over `/dev/ptmx` under `runuser`) supporting bash, sh, zsh, and fish with device owner isolation, per-device quotas, allowlisted child environment, real foreground process-group interaction (Ctrl+C), directory tracking, and a best-effort command filter. The filter is not an authorization boundary; remote terminal access requires the `TERMINAL` capability and valid attestation.
- **MPRIS2 & Notification Integration:** Remote media control via D-Bus MPRIS2 / playerctl (play/pause, skip, scrubbing, album art), plus active session desktop notifications via `notify-send`.
- **Hardware & Laptop State Collector:** Audio volume and mute via PipeWire (`wpctl`) or ALSA (`amixer`), screen brightness via `/sys/class/backlight/`, battery metrics from `/sys/class/power_supply/`, session lock/unlock via `loginctl`, and desktop wallpaper detection for GNOME and KDE.
- **Administration & Diagnostics Telemetry:** Real-time CPU, RAM, disk, network throughput, systemd unit control, DNF/APT package update counts, and CPU governor switching.
- **CLI Management Utility (`tetherctl`):** Unified administrative CLI (`tether status`, `tether devices`, `tether unpair`, `tether lock`, `tether unlock`, `tether restart`, `tether logs`).

### Expanded Capability Ecosystem

Tether provides eight integrated remote capability domains accessible from the Android companion app:

1. **Remote Desktop Streaming:**
   - Real-time screen streaming (multipart MJPEG through the Linux desktop endpoints where supported; the transfer/desktop data plane is separate from the 37123 control listener).
   - High-resolution screenshot capture.
   - Targeting of the full desktop or specific open application windows.
   - Touch-to-pointer input mapping for direct workstation navigation.

2. **Advanced Audio and Media Stack:**
   - Per-application volume control and mute toggling via Windows Core Audio session managers.
   - Audio endpoint device switching across active playback and recording hardware.
   - Microphone gain adjustments and hardware muting.
   - System Media Transport Controls (SMTC) integration supporting track title, artist, album, thumbnail extraction, play/pause, track skipping, and scrubbing.

3. **Interactive Remote Terminal:**
   - Multi-session pseudoterminal interface supporting Windows PowerShell 5.1, Command Prompt, PowerShell 7 (pwsh), and Windows Subsystem for Linux (WSL).
   - Scrollable monospace output canvas with streaming UTF-8 I/O.
   - Virtual terminal shortcut bar (Tab, Ctrl+C, Esc, Arrow keys) and quick diagnostic presets.

4. **Notification Bridge:**
   - Windows toast notification forwarding to the companion app.
   - Android notification mirroring to Windows desktop toasts via NotificationListenerService.
   - Remote notification dismissal across devices.

5. **Advanced File Management:**
   - Directory navigation with recursive search.
   - Remote file renaming, moving, and folder creation.
   - Recycle Bin integration for safe deletion with optional permanent removal.
   - One-tap Recycle Bin emptying.
   - Resumable chunked file transfers protected by SHA-512 integrity hashes.
   - Live bidirectional progress bar notifications with transfer speed (MB/s), ETA calculations, and saved location indicators on both Windows and Android.
   - Direct "Open Folder" explorer shortcut and tap-to-view notification triggers upon completion.

6. **Windows Administration and Diagnostics:**
   - Hardware telemetry: CPU load percentage, RAM usage, logical disk storage meters, and network adapter throughput.
   - Battery health analytics: Design capacity, full charge capacity, wear level percentage, and charge cycle counts via WMI.
   - Windows ACPI power plan switching via native powrprof APIs.
   - USB peripheral enumeration and printer spooler queue monitoring.
   - Windows Services control: start, stop, and restart services by name.
   - Windows Update queries: pending update counts and title inspection.

7. **Application and Window Management:**
   - Start Menu catalog scanning with one-tap application launching.
   - Live desktop window management: focus, left/right snap, maximize, minimize, graceful close, and process termination.

8. **Automation Workflows:**
   - Persistent multi-command workflow recipes stored on the Windows host.
   - Trigger options: manual execution, recurring time intervals, and scheduled wall-clock times.
   - Conditional evaluation: execution gated on battery level, charging status, or process presence.
   - Sequenced action pipelines: automatic workstation lock, mute, process shutdown, and sleep.

### Android Update Checks and Permissions

- **Background update notifications:** A foreground `UpdateCheckService` checks GitHub releases on a dedicated notification channel and offers an in-app update dialog.
- **In-app updates:** Downloading the update APK happens inside the app; the package is signature-checked against the installed app before the system installer is invoked. "Install unknown apps" is requested as part of the Permissions screen.
- **Permissions screen:** A dedicated Permissions screen, reachable after the app lock is unlocked, tracks the runtime permissions Tether needs (nearby Wi-Fi, location, notifications, notification listener access, battery optimization exemption, overlays, full-screen intents, install-unknown-apps) and offers per-item grant actions. Nothing is auto-prompted at first launch.
---

## Architecture and System Design

Tether connects an Android companion application to Windows and Linux hosts through platform-specific local-network services and a shared Android client. Windows uses a Communication Service plus an interactive Session Helper and native Credential Provider; Linux uses a separate .NET daemon, native PAM module and Linux session integrations.

### Component Interaction Diagram

```mermaid
flowchart TD

subgraph group_android["Android companion"]
  node_android_ui["Companion UI<br/>[MainActivity.kt]"]
  node_identity["Phone identity"]
  node_discovery["LAN discovery"]
  node_phone_service["Phone session service"]
  node_phone_transport["Phone transport<br/>[TetherTransport.kt]"]
  node_remote_input["Remote input"]
  node_phone_files["Phone file transfer"]
end

subgraph group_windows["Windows connectivity"]
  node_desktop_ui["Desktop UI<br/>[MainWindow.xaml.cs]"]
  node_service["Communication service<br/>[Program.cs]"]
  node_server["TLS session server<br/>[TetherTcpServer.cs]"]
  node_session["Authenticated session<br/>[TetherSession.cs]"]
  node_router["Packet router<br/>[PacketRouter.cs]"]
  node_device_registry["Paired device registry<br/>[DeviceManager.cs]"]
end

subgraph group_security["Trust and security"]
  node_trust_store[("Trust store<br/>[TrustStore.cs]")]
  node_pairing["Pairing manager<br/>[PairingManager.cs]"]
  node_identity_win["Windows identity<br/>[WindowsIdentity.cs]"]
  node_event_bus["Event bus"]
  node_trust_engine["Trust state"]
  node_panic["Panic workflow<br/>[PanicManager.cs]"]
  node_recovery["Recovery workflow<br/>[RecoveryManager.cs]"]
  node_enforcement["Lock enforcement"]
end

subgraph group_control["Control and sharing"]
  node_capabilities["Capability dispatch"]
  node_hardware["Hardware actions"]
  node_laptop_state["Laptop state"]
  node_session_helper["Interactive session helper<br/>[Program.cs]"]
  node_file_server["File transfer server"]
  node_token_store[("Transfer tokens<br/>[TokenStore.cs]")]
end

node_user(("Phone user"))
node_phone(("Android device"))
node_workstation(("Windows workstation"))

node_user -->|"uses"| node_android_ui
node_android_ui -.->|"starts session"| node_phone_service
node_phone_service -->|"uses keys"| node_identity
node_phone_service -->|"discovers peers"| node_discovery
node_phone_service -->|"sends frames"| node_phone_transport
node_phone -.->|"advertises presence"| node_discovery
node_discovery -.->|"finds service"| node_server
node_desktop_ui -.->|"configures"| node_service
node_service -->|"starts listener"| node_server
node_server -.->|"creates sessions"| node_session
node_session -->|"authenticates identity"| node_identity_win
node_session -->|"resolves device"| node_device_registry
node_device_registry -->|"loads and persists"| node_trust_store
node_session -.->|"routes frames"| node_router
node_router -->|"checks capability"| node_capabilities
node_router -->|"collects state"| node_laptop_state
node_router -->|"executes commands"| node_hardware
node_router -->|"handles transfer"| node_file_server
node_router -->|"requests tokens"| node_token_store
node_file_server -.->|"transfers files"| node_phone_files
node_session -.->|"exchanges frames"| node_phone_service
node_phone_service -.->|"dispatches input"| node_remote_input
node_hardware -.->|"delegates actions"| node_session_helper
node_session_helper -.->|"controls session"| node_workstation
node_pairing -->|"uses identity"| node_identity_win
node_pairing -->|"registers device"| node_device_registry
node_pairing -->|"persists pairing"| node_trust_store
node_pairing -->|"publishes events"| node_event_bus
node_event_bus -->|"delivers events"| node_trust_engine
node_event_bus -->|"delivers events"| node_panic
node_event_bus -->|"delivers events"| node_recovery
node_event_bus -->|"delivers events"| node_enforcement
node_event_bus -->|"publishes transitions"| node_trust_engine
node_event_bus -.->|"signals lockdown"| node_enforcement
node_phone_service -.->|"shows pairing prompt"| node_user
node_workstation -.->|"local Wi-Fi"| node_phone

click node_android_ui "[https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/MainActivity.kt](https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/MainActivity.kt)"
click node_identity "[https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/ProductionSecurityEngine.kt](https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/ProductionSecurityEngine.kt)"
click node_discovery "[https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/TetherDiscoveryManager.kt](https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/TetherDiscoveryManager.kt)"
click node_phone_service "[https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/TetherLanService.kt](https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/TetherLanService.kt)"
click node_phone_transport "[https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/TetherTransport.kt](https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/TetherTransport.kt)"
click node_remote_input "[https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/RemoteInputEngine.kt](https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/RemoteInputEngine.kt)"
click node_phone_files "[https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/FileTransferClient.kt](https://github.com/tirthsaraiya29/tether/blob/main/apps/android-companion/app/src/main/java/com/tether/phone/FileTransferClient.kt)"
click node_desktop_ui "[https://github.com/tirthsaraiya29/tether/blob/main/apps/desktop-ui/Tether.DesktopUI/MainWindow.xaml.cs](https://github.com/tirthsaraiya29/tether/blob/main/apps/desktop-ui/Tether.DesktopUI/MainWindow.xaml.cs)"
click node_service "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Program.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Program.cs)"
click node_server "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Transport/TetherTcpServer.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Transport/TetherTcpServer.cs)"
click node_session "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Transport/TetherSession.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Transport/TetherSession.cs)"
click node_router "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Protocol/PacketRouter.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Protocol/PacketRouter.cs)"
click node_device_registry "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Devices/DeviceManager.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Devices/DeviceManager.cs)"
click node_trust_store "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Trust/TrustStore.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Trust/TrustStore.cs)"
click node_pairing "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Pairing/PairingManager.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Pairing/PairingManager.cs)"
click node_identity_win "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Security/WindowsIdentity.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Security/WindowsIdentity.cs)"
click node_event_bus "[https://github.com/tirthsaraiya29/tether/blob/main/services/event-bus/Tether.EventBus/InMemoryEventBus.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/event-bus/Tether.EventBus/InMemoryEventBus.cs)"
click node_trust_engine "[https://github.com/tirthsaraiya29/tether/blob/main/services/trust-engine/Tether.TrustEngine/TrustStateManager.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/trust-engine/Tether.TrustEngine/TrustStateManager.cs)"
click node_panic "[https://github.com/tirthsaraiya29/tether/blob/main/services/panic-engine/Tether.PanicEngine/PanicManager.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/panic-engine/Tether.PanicEngine/PanicManager.cs)"
click node_recovery "[https://github.com/tirthsaraiya29/tether/blob/main/services/recovery-engine/Tether.RecoveryEngine/RecoveryManager.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/recovery-engine/Tether.RecoveryEngine/RecoveryManager.cs)"
click node_enforcement "[https://github.com/tirthsaraiya29/tether/blob/main/services/enforcement-engine/Tether.EnforcementEngine/EnforcementManager.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/enforcement-engine/Tether.EnforcementEngine/EnforcementManager.cs)"
click node_capabilities "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Capabilities/CapabilityManager.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Capabilities/CapabilityManager.cs)"
click node_hardware "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Capabilities/HardwareExecutor.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Capabilities/HardwareExecutor.cs)"
click node_laptop_state "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Capabilities/LaptopStateCollector.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/Capabilities/LaptopStateCollector.cs)"
click node_session_helper "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.SessionHelper/Program.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.SessionHelper/Program.cs)"
click node_file_server "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/FileTransfer/FileTransferServer.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/FileTransfer/FileTransferServer.cs)"
click node_token_store "[https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/FileTransfer/TokenStore.cs](https://github.com/tirthsaraiya29/tether/blob/main/services/communication-service/Tether.CommunicationService/FileTransfer/TokenStore.cs)"

classDef toneNeutral fill:#f8fafc,stroke:#334155,stroke-width:1.5px,color:#0f172a
classDef toneBlue fill:#dbeafe,stroke:#2563eb,stroke-width:1.5px,color:#172554
classDef toneAmber fill:#fef3c7,stroke:#d97706,stroke-width:1.5px,color:#78350f
classDef toneMint fill:#dcfce7,stroke:#16a34a,stroke-width:1.5px,color:#14532d
classDef toneRose fill:#ffe4e6,stroke:#e11d48,stroke-width:1.5px,color:#881337
classDef toneIndigo fill:#e0e7ff,stroke:#4f46e5,stroke-width:1.5px,color:#312e81
classDef toneTeal fill:#ccfbf1,stroke:#0f766e,stroke-width:1.5px,color:#134e4a
class node_android_ui,node_identity,node_discovery,node_phone_service,node_phone_transport,node_remote_input,node_phone_files,node_user toneBlue
class node_desktop_ui,node_service,node_server,node_session,node_router,node_device_registry toneAmber
class node_trust_store,node_pairing,node_identity_win,node_event_bus,node_trust_engine,node_panic,node_recovery,node_enforcement toneMint
class node_capabilities,node_hardware,node_laptop_state,node_session_helper,node_file_server,node_token_store toneRose
class node_phone,node_workstation toneIndigo
```

### Network Design Principles

- **Transport:** TLS 1.3 over direct TCP.
- **Default Communication Port:** `37123`.
- **Discovery:** mDNS and UDP broadcast.
- **Cloud Relay:** None.
- **BLE:** Not used as the primary command transport.
- **Mobile Hotspot:** Supported (transparent direct discovery and connection via Android Hotspot SoftAP without requiring a Wi-Fi router).

### Architectural Source References

| Component | Source File |
|---|---|
| Android mobile controls | [`MainScreens.kt`](apps/android-companion/app/src/main/java/com/tether/phone/ui/screens/MainScreens.kt) |
| Android remote input | [`RemoteInputScreen.kt`](apps/android-companion/app/src/main/java/com/tether/phone/ui/screens/RemoteInputScreen.kt) |
| Android LAN service | [`TetherLanService.kt`](apps/android-companion/app/src/main/java/com/tether/phone/TetherLanService.kt) |
| Android security engine | [`ProductionSecurityEngine.kt`](apps/android-companion/app/src/main/java/com/tether/phone/ProductionSecurityEngine.kt) |
| Android discovery | [`TetherDiscoveryManager.kt`](apps/android-companion/app/src/main/java/com/tether/phone/TetherDiscoveryManager.kt) |
| Android pairing | [`TetherPairingManager.kt`](apps/android-companion/app/src/main/java/com/tether/phone/TetherPairingManager.kt) |
| TCP server | [`TetherTcpServer.cs`](services/communication-service/Tether.CommunicationService/Transport/TetherTcpServer.cs) |
| Secure session | [`TetherSession.cs`](services/communication-service/Tether.CommunicationService/Transport/TetherSession.cs) |
| Session manager | [`SessionManager.cs`](services/communication-service/Tether.CommunicationService/Sessions/SessionManager.cs) |
| Packet router | [`PacketRouter.cs`](services/communication-service/Tether.CommunicationService/Protocol/PacketRouter.cs) |
| Windows pairing | [`PairingManager.cs`](services/communication-service/Tether.CommunicationService/Pairing/PairingManager.cs) |
| Device manager | [`DeviceManager.cs`](services/communication-service/Tether.CommunicationService/Devices/DeviceManager.cs) |
| Trusted-device store | [`TrustStore.cs`](services/communication-service/Tether.CommunicationService/Trust/TrustStore.cs) |
| Capability manager | [`CapabilityManager.cs`](services/communication-service/Tether.CommunicationService/Capabilities/CapabilityManager.cs) |
| Hardware executor | [`HardwareExecutor.cs`](services/communication-service/Tether.CommunicationService/Capabilities/HardwareExecutor.cs) |
| Laptop state collector | [`LaptopStateCollector.cs`](services/communication-service/Tether.CommunicationService/Capabilities/LaptopStateCollector.cs) |
| Session helper | [`Program.cs`](services/communication-service/Tether.SessionHelper/Program.cs) |
| Event bus | [`InMemoryEventBus.cs`](services/event-bus/Tether.EventBus/InMemoryEventBus.cs) |
| Shared trust events | [`TetherEvent.cs`](shared/Tether.Shared/Events/TetherEvent.cs) |
| Trust-state manager | [`TrustStateManager.cs`](services/trust-engine/Tether.TrustEngine/TrustStateManager.cs) |
| Panic manager | [`PanicManager.cs`](services/panic-engine/Tether.PanicEngine/PanicManager.cs) |
| Enforcement manager | [`EnforcementManager.cs`](services/enforcement-engine/Tether.EnforcementEngine/EnforcementManager.cs) |
| Desktop configuration UI | [`MainWindow.xaml.cs`](apps/desktop-ui/Tether.DesktopUI/MainWindow.xaml.cs) |

---

## Architecture Deep Dive for Contributors

### Windows Session 0 Isolation and Session Helper

Windows services run in Session 0, which is isolated from interactive desktop user sessions.

To interact with resources in an active user session:

1. Query the active console session with `WTSGetActiveConsoleSessionId()`.
2. Obtain an appropriate user token through `WTSQueryUserToken()`.
3. Duplicate the token using `DuplicateTokenEx()`.
4. Launch `Tether.SessionHelper.exe` in the target interactive session using `CreateProcessAsUser()`.

### Named-Pipe IPC Mapping

Windows components use named pipes for local inter-process communication:

- **`TetherPipe`:** Service-to-desktop-UI control and event channel (`Tether.Shared.IPC.IpcConstants.PipeName`).
- **`TetherUiPipe`:** Service-to-desktop-UI diagnostics relay (`IpcConstants.UiPipeName`), operating in byte transmission mode.
- **`Tether.InputPipe`:** Communication-service-to-session-helper stream for remote input events.

Named pipes must be hardened with strict ACLs, process identity validation, and message length validation to prevent unauthorized local manipulation.

---

## Visual Highlights and UI Screenshots

**Screenshot directory:** `docs/assets/screenshots/`

### Workstation Control Plane

The Windows desktop interface provides IPC diagnostics, system audio and display-brightness controls, and TPM 2.0-backed account-credential vault integration.

<p align="center">
  <img src="docs/assets/screenshots/desktop-telemetry-control-plane.png" alt="Tether Windows Desktop Telemetry Control Plane" width="100%" />
</p>

<p align="center">
  <em><strong>Desktop Telemetry Control Plane</strong> — IPC diagnostic event stream, Core Audio and display-brightness integrations, and TPM 2.0-backed account-credential vault subsystem.</em>
</p>

### Mobile Command, Streaming, and Input

<table>
  <tr>
    <td width="33%" align="center" valign="top">
      <img src="docs/assets/screenshots/android-command-center.jpg" alt="Tether Mobile Trust Command Center" width="92%" />
      <br /><br />
      <strong>Mobile Trust Command Center</strong>
      <p>Workstation connection status, lock and unlock controls, emergency lockdown, audio controls, and brightness sliders.</p>
    </td>
    <td width="33%" align="center" valign="top">
      <img src="docs/assets/screenshots/android-remote-desktop.jpg" alt="Tether Remote Desktop Live Streaming" width="92%" />
      <br /><br />
      <strong>Remote Desktop Streaming</strong>
      <p>Real-time 30 FPS MJPEG desktop and window streaming paired with an integrated high-speed touch trackpad.</p>
    </td>
    <td width="33%" align="center" valign="top">
      <img src="docs/assets/screenshots/android-remote-trackpad.jpg" alt="Tether Remote Trackpad and Modifier Keys" width="92%" />
      <br /><br />
      <strong>Remote Trackpad</strong>
      <p>Cursor movement, scrolling, and supported Windows modifier-key input.</p>
    </td>
  </tr>
</table>

### Remote Execution and Session Control

<table>
  <tr>
    <td width="33%" align="center" valign="top">
      <img src="docs/assets/screenshots/android-terminal.jpg" alt="Tether Interactive Remote Terminal" width="92%" />
      <br /><br />
      <strong>Interactive Remote Terminal</strong>
      <p>Multi-session PowerShell, CMD, and WSL shell with streaming I/O and quick control-key shortcuts.</p>
    </td>
    <td width="33%" align="center" valign="top">
      <img src="docs/assets/screenshots/android-system-apps-launcher.jpg" alt="Tether Application and Window Management" width="92%" />
      <br /><br />
      <strong>Application &amp; Window Management</strong>
      <p>Live desktop window focus, snap, maximize/minimize controls, and Start Menu application launching.</p>
    </td>
    <td width="33%" align="center" valign="top">
      <img src="docs/assets/screenshots/android-handshake-verified.jpg" alt="Tether Cryptographic Handshake Verification" width="92%" />
      <br /><br />
      <strong>Handshake Verification</strong>
      <p>Connection verification and authorization-state checks before sensitive command dispatch.</p>
    </td>
  </tr>
</table>

### Identity Pinning, Integrity, and Local Network

<table>
  <tr>
    <td width="33%" align="center" valign="top">
      <img src="docs/assets/screenshots/android-device-pairing.jpg" alt="Tether Cryptographic Device Pairing" width="92%" />
      <br /><br />
      <strong>Cryptographic Device Pairing</strong>
      <p>Public-key fingerprint verification and persistent identity binding between Android and Windows.</p>
    </td>
    <td width="33%" align="center" valign="top">
      <img src="docs/assets/screenshots/android-system-config-integrity.jpg" alt="Tether Device Integrity and Security Policy Configuration" width="92%" />
      <br /><br />
      <strong>Device Integrity &amp; Policy Config</strong>
      <p>Device-security signals, runtime policies, background persistence, and socket-daemon controls.</p>
    </td>
    <td width="33%" align="center" valign="top">
      <img src="docs/assets/screenshots/local-lan-connectivity.jpg" alt="Tether Local LAN Connectivity" width="92%" />
      <br /><br />
      <strong>Local Network Boundary</strong>
      <p>Direct peer-to-peer communication between paired devices over local Wi-Fi/LAN without a cloud relay.</p>
    </td>
  </tr>
</table>

---

## Supported Platforms

| Platform | Target Version | Architecture | Technology |
|---|---|---|---|
| Linux | Fedora 40+, RHEL 9+, Ubuntu 24.04+, Debian 12+, Arch | x64 / ARM64 | .NET 10, C (PAM), systemd, uinput, PipeWire, D-Bus |
| Windows | Windows 10 / 11 | x64 | .NET 10, C++, Win32 APIs |
| Android | Android 9 (API 28) and later | ARM64 / x86_64 | Kotlin, Jetpack Compose |

---

## Prerequisites

### Linux Host
- Linux distribution running systemd (Fedora, RHEL, Ubuntu, Debian, Arch).
- Kernel with `/dev/uinput` enabled (standard on desktop/server kernels).
- Root/sudo access for initial daemon and PAM module installation.
- Display manager with PAM support (GDM, SDDM, LightDM, greetd).
- Audio daemon: PipeWire (`wpctl`) or ALSA (`amixer`).

### Windows Workstation
- Windows 10 or Windows 11 x64 workstation.
- Administrative privileges for initial service/credential provider registration.
- An active, verified backup login method on Windows (PIN, Password, or Windows Hello).

### Android Companion
- Android device running Android 9 (API 28)+.
- Device lock screen configured (PIN, pattern, password, or biometrics).

### Network
- Shared local Wi-Fi/LAN connection on both devices (AP/client isolation disabled on router).

---

## Quick Start and Usage

### Linux CLI Management (`tether`)

```bash
# Check daemon service status, system telemetry, and active desktop session
tether status

# List paired mobile devices and their cryptographic fingerprints
tether devices

# Emergency lock the Linux workstation immediately
tether lock

# Arm a 20-second mobile unlock grant for the active session user
sudo tether unlock

# Restart the background daemon service
sudo tether restart

# View live streaming systemd daemon logs
tether logs -f
```

### Mobile Companion Workflows

| Action | Mobile Workflow | Expected Result (Linux / Windows) |
|---|---|---|
| **Unlock PC** | Tap Unlock and pass biometric challenge. | Arms PAM unlock grant (`pam_tether.so`) or delivers credentials to `TetherCredentialProvider`. |
| **Lock PC** | Tap `LOCK`. | Calls workstation lock (`loginctl lock-session` or `LockWorkStation`). |
| **Panic** | Tap `PANIC`. | Invalidates trust session and locks workstation immediately. |
| **Trackpad** | Swipe/tap trackpad screen. | Injects synthetic mouse/keyboard events (`/dev/uinput` on Linux, `SendInput` on Windows). |
| **Launch App** | Tap desired application shortcut. | Spawns desktop application (`gtk-launch` on Linux, `ShellExecuteEx` on Windows). |
| **Audio Control** | Adjust volume slider. | Updates master volume (PipeWire/amixer on Linux, Core Audio on Windows). |
| **Brightness Control** | Adjust brightness slider. | Updates display brightness (`/sys/class/backlight` on Linux, WMI on Windows). |

---

## Security Model

### 1. TLS 1.3 & Cryptographic Handshake
All control traffic is encapsulated within TLS over direct TCP (37123). The Windows control channel requires TLS 1.3; TLS 1.2 is not accepted. File transfers operate over a dedicated HTTPS channel on TCP 37124 with short-lived tokens and certificate pinning. TLS certificate pinning still uses classical ECDSA P-256 transport certificates (`TetherIdentityKey_v3` on Android, `CN=Tether Windows Identity` on Windows). After TLS setup, the application handshake requires hybrid X25519 + ML-KEM-1024 key establishment; HKDF-SHA-512 derives session keys and AES-256-GCM protects application frames. Pairing/reconnect transcripts, biometric unlock identity proofs and file-transfer client proofs require ML-DSA-87 signatures. AES-256-GCM is not replaced by PQC: ML-KEM establishes symmetric keys and ML-DSA authenticates identities, while AES-256-GCM remains the appropriate bulk authenticated-encryption primitive. TLS certificate authentication remains classical ECDSA. Unlock now requires a StrongBox-backed ECDSA user-presence proof plus an ML-DSA-87 identity proof.

### 2. Hardware Keystore Binding
Android identity, unlock, and AES-256 storage keys are provisioned with StrongBox explicitly required; key use verifies hardware security metadata (StrongBox security level on Android 12+, hardware-backed status on earlier supported versions). Devices without StrongBox provisioning fail closed. The Android app minimum SDK is 28. ML-KEM ephemeral secrets and ML-DSA signing seeds are processed in app memory. Windows/Linux keep the ML-DSA seed TPM-wrapped/sealed between operations and unseal temporary copies for each signature; Android wraps its seed with the StrongBox-backed storage key. Signing still occurs in application code, not inside the hardware module. Android Key Attestation and server-side chain verification are implemented (hardware validation on real StrongBox devices remains release-gate work). Windows TPM-wrapped secret envelopes currently use classical RSA-OAEP, so PQ-safe Windows at-rest wrapping is also outstanding. The updater includes an ML-DSA-65 manifest verifier, but the production public-key pin and private-key custody/rotation are not yet provisioned; production releases still use the legacy ECDSA manifest signature.

### 3. Replay Protection & Freshness
Control-channel state-changing commands use monotonically increasing request IDs, timestamp freshness checks, and one-use cryptographic challenges. Unlock challenges are bounded globally and per paired device; consumed and expired challenge nonces are cleared from memory.

Remote file-transfer requests require an ML-DSA-87 signature over a canonical, length-prefixed transcript binding the bearer token, timestamp, pinned host SPKI, HTTP method, exact encoded request target (including query), and SHA-512 content digest. Windows and Linux verify signed control-body digests before dispatch; upload requests bind the declared file digest, which the streaming endpoint independently checks against the received bytes before committing the file. A bounded replay cache rejects reused proofs.

### 4. Mandatory Android Device Integrity
`DeviceIntegrityRegistry` requires every check below to pass before normal-release access is granted:
- Locked bootloader.
- No detected root indicators or test-key / engineering build.
- Developer options disabled.
- USB debugging disabled.
- Installed APK signing identity matches the pinned GitHub Release signing key.
- Secure Android device lockscreen enabled.

There is no weighted trust score or partial-credit threshold. Any failed or unavailable check rejects access. Because Android builds are distributed through GitHub Releases as sideloaded APKs rather than Google Play, app integrity is verified using the release signing-key pin; Google Play Integrity attestation is not required.

### 5. Windows Credential Storage & Password Verification
- **Phone-app unlock only:** The Credential Provider tile (labeled simply **Tether**) offers a focused sign-in path driven by the paired Android app. It monitors phone connection state in real time and presents the "Send unlock prompt to phone" command link only when the phone is actively connected.
- **Service Management from Logon Screen:** The Credential Provider allows starting or restarting `TetherCommService` directly from the secure logon UI.
- **Registry Vault Hardening:** Credential secrets are stored only in `HKLM\SOFTWARE\Tether\CredentialProvider\Secrets`, with a protected DACL granting access to Local System and Administrators. Legacy inherited-DACL vault locations are deliberately ignored; existing credentials must be re-saved through Vault Settings.
- **TPM 2.0 credential protection:** The account password is encrypted with a fresh AES-256-GCM data key; that key is wrapped with RSA-OAEP-SHA256 by a non-exportable machine key created through the Microsoft Platform Crypto Provider. The account-password vault has no DPAPI or plaintext fallback. Existing DPAPI-protected account-password blobs must be re-saved.
- **Fallback verifier:** The separate fallback PIN/password verifier is a salted PBKDF2-HMAC-SHA-512 verifier wrapped by its own TPM 2.0-backed key. It is not the Windows account password and is not reversible into the original input.

---

### 6. Windows Security Audit Trail

When `TetherCommService` runs as a Windows service, sanitized security events are written to the Windows **Application** event log under source `TetherCommService`. Event IDs 6100–6104 cover pairing and trust changes, 6201–6204 cover unlock and authentication outcomes, and 6301–6302 cover panic lockdown transitions. Records contain bounded identifiers and reason codes only; they never contain passwords, PINs, bearer tokens, private keys, signatures, challenges, or raw protocol payloads.

The audit stream is observational telemetry only. Tether does not read log entries to make authorization decisions or store runtime state in the event log. Retention, access policy, and SIEM forwarding remain administrator-managed.

## Project Structure

```text
Tether/
├── Tether.slnx
├── TetherCredentialProvider/       # Native C++ Win32 Credential Provider
├── apps/
│   ├── android-companion/          # Kotlin / Jetpack Compose Android client
│   └── desktop-ui/                 # Windows desktop management UI
├── services/
│   ├── communication-service/
│   │   ├── Tether.CommunicationService/
│   │   └── Tether.SessionHelper/
│   ├── enforcement-engine/
│   ├── event-bus/
│   ├── panic-engine/
│   ├── recovery-engine/
│   └── trust-engine/
├── shared/
│   └── Tether.Shared/
└── tests/
    └── PipeTest/

```

## Component Overview

| Component | Responsibility |
| --- | --- |
| `TetherCredentialProvider` | Native Windows logon integration |
| `Tether.CommunicationService` | Local TCP communication and command dispatch |
| `Tether.SessionHelper` | Interactive user-session integration |
| `Tether.TrustEngine` | Trust validation and state management |
| `Tether.PanicEngine` | Emergency-lockdown workflows |
| `Tether.RecoveryEngine` | Recovery-related workflows |
| `Tether.EnforcementEngine` | Enforcement and policy handling |
| `Tether.Shared` | Shared data structures, IPC constants, and utilities |
| `android-companion` | Device pairing and mobile-side controls |
| `desktop-ui` | Windows configuration and device management |

---

## Configuration

Settings can be inspected and modified via `appsettings.json` within service directories:

| Setting | Default | Purpose |
| --- | --- | --- |
| `Port` | `37123` | Direct TCP TLS listener port |
| `ServiceType` | `_tether._tcp.` | mDNS broadcast service type |
| `HeartbeatIntervalSec` | `5` | Keepalive and connection drop detection |
| `ReplayWindowSeconds` | `30` | Maximum acceptable command timestamp drift |

> [!WARNING]
> Do not forward port `37123` on your WAN/router. Tether is strictly intended for local subnet operation.

---

## Troubleshooting and Error Matrix

| Error Code / Symptom | Root Cause | Resolution |
| --- | --- | --- |
| `DISCOVERY_FAILED` | Multicast/mDNS packets blocked by router isolation or firewall. | Ensure Client Isolation is disabled on the router, or allow inbound UDP `37124` and `5353`. On hotspot networks, ensure laptop is connected to phone's AP. |
| `Connection timeout` | `Tether.CommunicationService` is stopped or TCP `37123` blocked. | Verify service status in `services.msc` and inspect Windows Firewall rules. |
| `TLS handshake failure` | Mismatched certificates or broken pairing state. | Reset pairing on both devices and establish a new handshake. |
| `HELPER_NOT_FOUND` | `Tether.SessionHelper.exe` missing from expected path. | Reinstall or repair the Windows package via the installer. |
| `BIOMETRIC_FAILED` | Fingerprint/Face auth canceled or unconfigured. | Enroll biometrics in Android settings and ensure prompt is satisfied. |
| `Windows unlock rejected` | Credential Provider unable to locate credentials or invalid hash. | Unlock via standard Windows PIN/Password and verify pairing state in Desktop UI. |
| `Connection timeout` | `TetherCommService` (`Tether.CommunicationService`) is stopped or TCP `37123` blocked. | Verify service status in `services.msc` and inspect Windows Firewall rules. |

If issues persist, file a bug on [GitHub Issues](https://github.com/tirthsaraiya29/Tether/issues) with service logs and system specifications.

---

## Roadmap

* [ ] FIDO2 / WebAuthn passkey support on Android.
* [ ] Multi-workstation management from a single mobile companion.
* [ ] Direct BLE fallback channel for zero-Wi-Fi environments.
* [ ] Automated end-to-end integration test harness for Credential Provider.
* [ ] Native ARM64 Windows build support.

---

## Contributing

1. Fork the [Tether repository](https://github.com/tirthsaraiya29/Tether).
2. Create your branch (`git checkout -b feature/new-capability`).
3. Commit your changes (`git commit -m "feat: implement capability"`).
4. Push to branch (`git push origin feature/new-capability`).
5. Open a Pull Request.

### Security Vulnerabilities

To report vulnerabilities that bypass authentication or lead to privilege escalation, submit an advisory through GitHub Security Advisories or open a private issue.

---

## License

Tether is licensed under the **GNU General Public License v3.0 only (GPL-3.0-only)**. You may use, study, modify, and redistribute Tether under the terms of the GPL-3.0-only. Distributed modified versions and combined derivative works must comply with the licence's corresponding-source and copyleft requirements. See [LICENSE](LICENSE) for the complete licence text.

---

## Acknowledgements

* [.NET Runtime & Libraries](https://dotnet.microsoft.com/)
* [Win32 Credential Provider API Samples](https://learn.microsoft.com/en-us/windows/win32/)
* [Android Keystore System](https://developer.android.com/privacy-and-security/keystore)
* [Bouncy Castle Cryptography](https://www.bouncycastle.org/)

---

## Website

[Visit my website](https://tirthsaraiya.vercel.app)
