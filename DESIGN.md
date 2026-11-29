<<<<<<< HEAD
# Tether — System Architecture & Security Design Specification

This specification documents the complete architectural design, cryptographic threat model, communication protocol, and subsystem breakdown for the **Tether** ecosystem across Windows and Android platforms.

---

## 1. System Goals & Design Philosophy

Tether is built to provide an adaptive personal trust and security framework linking an Android mobile device with a Windows 10/11 workstation.

### Key Architectural Pillars
1. **Local-First & Zero-Cloud Dependency**: Tether operates completely within local Wi-Fi/LAN networks. No cloud services, external identity providers, or third-party relays are used.
2. **Hardware-Backed Identity Enclaves**: Cryptographic key pairs are generated inside hardware security enclaves (`AndroidKeyStore` with StrongBox / TEE on Android, DPAPI system-bound entropy on Windows).
3. **Session 0 Privileged Isolation**: Windows background services operate in isolated Session 0, delegating interactive user operations to an ephemeral Session Helper inside active user desktop sessions.
4. **Instant Panic & Trust Revocation**: Workstation trust state can be dynamically downgraded or completely revoked instantly from the mobile companion app or Windows system events.

---

## 2. Threat Model & Security Invariants

Tether is designed to defend against network eavesdropping, local workstation tampering, relay attacks, and privilege escalation.

### Threat Matrix & Mitigations

| Threat Vector | Attack Scenario | Architectural Mitigation |
|---|---|---|
| **Local Network Interception** | Eavesdropping or MitM attacks on local Wi-Fi. | Mandatory **TLS 1.3** transport on direct TCP socket. Public keys pinned after initial pairing. |
| **Replay Attacks** | Capturing command frames and replaying them later. | Monotonically increasing `requestId`, UTC timestamp drift validation ($\le 30\text{s}$ window), and ephemeral nonces. |
| **Session 0 Privilege Escalation** | Rogue local processes attempting to hijack service IPC. | Named pipes (`TetherPipe`, `TetherUiPipe`, `Tether.InputPipe`) enforce strict Security Descriptors (ACLs) restricting access to Local System and authenticated user SIDs. |
| **Local Registry Secret Theft** | Unprivileged local malware reading stored credentials. | Credentials stored in `HKLM\SOFTWARE\Tether\Secrets` with `VaultDaclVersion=2` DACL restriction and encrypted via **DPAPI** using system-bound entropy (`Tether_System_Bound_Vault_v1`). |
| **Compromised Mobile Device** | Rooted Android device or malware attempting unauthorized unlock. | `DeviceIntegrityRegistry` performs hardware root checks (`su` binary, `test-keys`), audits developer options, and mandates **BiometricPrompt** cryptographic challenge. |
| **Credential Provider Exception Crashing** | Malicious input causing logon UI crashes in Winlogon. | Native C++ COM interface methods (`ICredentialProvider`, `ICredentialProviderCredential2`) catch all exceptions, log diagnostic errors, and clear secrets via `SecureZeroMemory()`. |

---

## 3. Communication Protocol & Network Architecture

Tether employs a dual-channel network architecture for control and high-throughput data transfer over local TCP/UDP.

```
+-----------------------------------------------------------------------+
|                       ANDROID COMPANION DEVICE                        |
|                                                                       |
|  +--------------------+   +-------------------+   +----------------+  |
|  |  Jetpack Compose   |   | ProductionSecurity|   | TetherLanSvc   |  |
|  |  MainScreens / UI  |   | Engine (KeyStore) |   | TLS Client     |  |
|  +---------+----------+   +---------+---------+   +-------+--------+  |
+------------|------------------------|---------------------|-----------+
             |                        |                     |
             | Local Wi-Fi / LAN      |                     |
             | TCP 37123 (TLS 1.3)    | UDP 37124 / 5353    | TCP 37124 (File HTTPS)
             v                        v                     v
+-----------------------------------------------------------------------+
|                         WINDOWS WORKSTATION                           |
|                                                                       |
|  +-----------------------------------------------------------------+  |
|  | Tether.CommunicationService (Worker Service - Session 0)        |  |
|  |                                                                 |  |
|  |  +----------------+  +-----------------+  +------------------+  |  |
|  |  | TetherTcpServer|  | UdpDiscovery /  |  | TrustStore /     |  |  |
|  |  | (TLS 1.3 37123)|  | MdnsAdvertiser  |  | DeviceManager    |  |  |
|  |  +-------+--------+  +-----------------+  +--------+---------+  |  |
|  |          |                                         |            |  |
|  |          +--------------------+--------------------+            |  |
|  |                               |                                 |  |
|  |                               v                                 |  |
|  |                   PacketRouter & Event Bus                      |  |
|  +-----------+---------------------------------------+-------------+  |
|              |                                       |                |
|              | Named Pipe (Tether.InputPipe)         | Pipe (TetherPipe)
|              v                                       v                |
|  +-----------------------+               +-------------------------+  |
|  | Tether.SessionHelper  |               | Tether.DesktopUI        |  |
|  | Active User Session   |               | WPF Management App      |  |
|  | (SendInput / Audio)   |               | (Telemetry & Settings)  |  |
|  +-----------------------+               +-------------------------+  |
|                                                                       |
|  +-----------------------------------------------------------------+  |
|  | TetherCredentialProvider (Win32 DLL in Winlogon / Logon UI)    |  |
|  +-----------------------------------------------------------------+  |
+-----------------------------------------------------------------------+
```

### Protocol Specifications
* **Control Channel**: TCP Port `37123` (Dual-stack IPv6/IPv4). Enforces TLS 1.3 with mutual public key pinning.
* **Discovery Channels**:
  * **mDNS**: Advertises service type `_tether._tcp.` over UDP Port `5353`.
  * **UDP Broadcast**: Port `37124` for instant peer discovery on local subnets.
* **File Transfer Channel**: TCP Port `37124`. Driven by Kestrel HTTPS server with `FileTransferAuthMiddleware`, `TokenStore` short-lived token authorization, 4GB size limits, Win32 handle resolution to prevent symlink escape, and public key certificate pinning (`TetherPinnedTrustManager`).

### Frame Structure & Packet Codec
Network payloads are framed using length-prefixed encoding (`FrameCodec.cs`):

```text
+-----------------------+-------------------------------+
|  Length (4 Bytes)     |  Payload JSON (UTF-8 Encoded) |
|  Big-Endian Int32     |  Command or Event Payload     |
+-----------------------+-------------------------------+
```
The JSON payload contains standard routing attributes such as `type` (identifying the message opcode/command), `requestId`, and command-specific parameters.

### Pairing Handshake Lifecycle
1. **Discovery**: Android discovers Windows workstation via mDNS or UDP broadcast.
2. **Session Initiation**: Android opens TCP TLS connection to Port `37123`.
3. **Short Authentication String (SAS)**: A 6-digit numeric pairing code is displayed on `Tether.DesktopUI`.
4. **Key Exchange & Signing**: Android sends its EC public key (`TetherIdentityKey_v1`). Windows verifies the SAS code, verifies its self-signed ECDSA P-256 identity certificate (`CN=Tether Windows Identity`), signs the handshake nonce, and stores the trusted device record in `TrustStore`.
5. **Fingerprint Verification**: Both devices compute and display a SHA-256 public key fingerprint formatted as `XX:XX:XX:...:XX`.

---

## 4. Windows Subsystem Architecture

### 4.1 Communication Service (`Tether.CommunicationService`)
The primary background Windows service (`TetherCommService`), running as `NT AUTHORITY\SYSTEM` in Session 0:
* **`Worker.cs`**: Orchestrates service lifecycle, firewall rule management via `netsh advfirewall`, and system power event integration (`PowerEventWatcher.cs`).
* **`TetherTcpServer.cs`**: Handles dual-mode TCP sockets, limits concurrent sessions (max 16), and instantiates `TetherSession` objects.
* **`PacketRouter.cs`**: Validates request sequence IDs, parses JSON packet frames, checks required capabilities (`CapabilityManager.cs`), and routes execution to `HardwareExecutor.cs` or the internal `InMemoryEventBus`.
* **`TrustStore.cs`**: Persists paired device records, public keys, and trust state to `HKLM\SOFTWARE\Tether\Secrets` with DPAPI system-bound protection (`Tether_System_Bound_Vault_v1`).

### 4.2 Interactive Session Helper (`Tether.SessionHelper`)
Because Session 0 is isolated from user desktop sessions:
* When an active console user session is detected (`WTSGetActiveConsoleSessionId`), `Tether.CommunicationService` obtains the user token (`WTSQueryUserToken`), duplicates it (`DuplicateTokenEx`), and spawns `Tether.SessionHelper.exe` using `CreateProcessAsUser`.
* `SessionHelper` operates a bidirectional named pipe (`\\.\pipe\Tether.InputPipe.{sessionId}`) to perform user-session operations:
  * **Synthetic Input Injection**: `InputInjector.cs` calls Win32 `SendInput` for mouse pointer movement, clicks, scrolling, and keyboard keystrokes.
  * **Screen Capture Engine**: `ScreenCaptureEngine.cs` captures desktop displays and individual HWND windows using GDI `BitBlt` and `PrintWindow` with configurable JPEG quality compression and multi-monitor bounds resolution.
  * **Advanced Audio Management**: `AdvancedAudioController.cs` implements COM interop for `IAudioSessionManager2`, `IAudioSessionControl2`, and `ISimpleAudioVolume` to adjust per-application audio session levels, switch default audio playback and capture endpoints via `IPolicyConfig`, and configure microphone gain and mute states.
  * **System Media Transport Controls (SMTC)**: `MediaSessionController.cs` integrates with WinRT `GlobalSystemMediaTransportControlsSessionManager` to extract real-time media title, artist, album, and Base64 thumbnail art, while providing play, pause, skip, and timeline seek controls with fallback to synthetic virtual media keys.
  * **STA Clipboard Listener**: `ClipboardController.cs` creates a hidden Win32 message-only window on a dedicated STA thread using `AddClipboardFormatListener`, syncing clipboard text bidirectionally with SHA-256 loop suppression and remote copy/paste simulation.
  * **Notification Forwarding and Toast Display**: `NotificationController.cs` reads Windows toast notifications via WinRT `UserNotificationListener` with remote dismissal support, and displays desktop toast alerts for mirrored Android notifications.
  * **Interactive Terminal Manager**: `TerminalSessionManager.cs` orchestrates background pseudoterminal sessions for PowerShell, cmd.exe, pwsh.exe, and WSL with UTF-8 redirected I/O streams and 500-line history buffers.
  * **Application and Window Management**: `ApplicationManager.cs` scans Start Menu shortcuts (`.lnk`), launches applications into the user session, and manages running top-level windows (`EnumWindows`, `SetForegroundWindow`, `SetWindowPos` snap, maximize, minimize, close, and force terminate).
  * **Lock Detection**: Registers for session notifications (`WTSRegisterSessionNotification`) to monitor workstation lock and unlock transitions.

### 4.3 Windows Administration Subsystem (`WindowsAdminManager.cs`)
Running in `Tether.CommunicationService` under `NT AUTHORITY\SYSTEM`, the administration subsystem exposes deep OS telemetry and management:
* **System Hardware Telemetry**: CPU load percentage via Performance Counters, physical RAM allocation, logical drive storage capacity, and network interface throughput.
* **ACPI Power Schemes**: Active scheme querying and switching across Windows power schemes (`powrprof.dll`).
* **Battery Wear Diagnostics**: WMI integration with `BatteryStaticData` and `BatteryFullChargedCapacity` to compute wear level percentages and hardware charge cycle counts.
* **Printer & Spooler Management**: Native enumeration of installed printers, ports, status flags, and queued print jobs via `winspool.drv`.
* **Connected USB Hardware**: Real-time peripheral inventory via WMI `Win32_PnPEntity`.
* **Windows Services Control**: Service query and state manipulation (start, stop, restart) via `ServiceController`.
* **Windows Update Integration**: Update inspection via the native Windows Update Agent COM API (`Microsoft.Update.Session`).

### 4.4 Automation Scheduler Engine (`AutomationEngine.cs`)
The automation subsystem hosts an in-memory scheduler persisted to `%ProgramData%\Tether\Workflows.json`:
* **Trigger Mechanisms**: Supports manual invocation, recurring time interval tickers, and scheduled 24-hour wall-clock timestamps.
* **Execution Condition Gate**: Evaluates workstation conditions before execution, including AC power status, minimum battery thresholds, and target process presence.
* **Action Pipelines**: Executes ordered sequences of commands (workstation locking, muting, application termination, system power transitions) with comprehensive result reporting.

### 4.5 Native Credential Provider (`TetherCredentialProvider`)
A native C++ Win32 COM DLL registered in `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{c8c8d282-f4f1-451d-96fc-a8b1f783117b}`:
* Implements `ICredentialProvider` and `ICredentialProviderCredential2`.
* Enumerates a custom logon tile on the Windows logon/unlock screen.
* Listens on named pipe signal events (`_hAppEvent`, `_hScreenEvent`).
* When an authenticated unlock command is received from the paired Android device, the provider decrypts the DPAPI-protected user credentials, populates `KERB_INTERACTIVE_UNLOCK_LOGON` structures, and serializes the credential to Winlogon for seamless desktop unlock.

---

## 5. Android Companion Architecture

### 5.1 Architecture & Layers
The Android companion app follows the modern Android architecture guidance:

```text
+-----------------------------------------------------------------+
|                       JETPACK COMPOSE UI                        |
|   MainScreens.kt | RemoteInputScreen.kt | PermissionsScreen.kt  |
+--------------------------------+--------------------------------+
                                 |
                                 v
+-----------------------------------------------------------------+
|                      VIEW MODEL & STATE                         |
|           UpdateViewModel.kt | LaptopState.kt                   |
+--------------------------------+--------------------------------+
                                 |
                                 v
+-----------------------------------------------------------------+
|                    FOREGROUND SERVICE & CORE                    |
|  TetherLanService.kt | ProductionSecurityEngine.kt | Discovery  |
+--------------------------------+--------------------------------+
                                 |
                                 v
+-----------------------------------------------------------------+
|                    ANDROID HARDWARE ENCLAVE                     |
|        AndroidKeyStore | StrongBox | BiometricPrompt            |
+-----------------------------------------------------------------+
```

### 5.2 Key Subsystems
* **`TetherLanService.kt`**: A foreground service with a persistent notification channel. Maintains background Wi-Fi connectivity, TLS TCP connection, keepalive heartbeats, and processes power/lock commands.
* **`ProductionSecurityEngine.kt`**:
  * Identity Key: Generates EC 256-bit key pair (`TetherIdentityKey_v1`) in `AndroidKeyStore`.
  * Storage Key: Generates AES-256-GCM key (`TetherStorageKey_v2`) for local storage encryption.
  * Signing & Verification: Signs handshake nonces using `SHA256withECDSA`.
  * Biometric Authentication: Wraps AES-GCM cipher in `BiometricPrompt.CryptoObject` for biometric-gated workstation unlock.
* **`DeviceIntegrityRegistry.kt`**: Audits mobile device security status before allowing sensitive operations:
  * Detects root binaries (`/system/xbin/su`, `/system/app/Superuser.apk`).
  * Checks for `test-keys` build tags.
  * Verifies hardware biometric availability and developer settings state.
* **`RemoteInputEngine.kt`**: Captures multi-touch trackpad gestures, two-finger scrolling, left/right clicks, and modifier keys (`Ctrl`, `Alt`, `Shift`, `Win`), packing them into binary frames for immediate transmission to Windows.

---

## 6. Visual Design System & UX Standards

Tether implements platform-native, highly responsive visual design systems on both Windows and Android:

### Design Dials
* **ENERGY: 1 (Calm & Professional)**: Clean, purposeful security dashboard aesthetic without unnecessary visual clutter or distracting animations.
* **RHYTHM: 2 (Structured Platform-Native)**: Clear information hierarchy, structured card containers, and standard platform navigation models.
* **MOTION: 1 (Subtle & Purposeful)**: Micro-interactions and subtle transitions indicating connection status, trust level shifts, and active input streams.

### Windows Desktop Theme (`Fluent UI`)
* Dark theme styled via `Themes/FluentTheme.xaml` and `Themes/ControlStyles.xaml`.
* Custom controls for real-time IPC telemetry log streaming, system audio/brightness sliders, and service status toggles.

### Android Companion Theme (`Material 3`)
* Dark theme defined in `ui/theme/Color.kt`, `Theme.kt`, and `Type.kt`.
* Dynamic atmospheric background canvas (`AtmosphericCanvas.kt`) providing subtle visual feedback for device connection state.
=======
# Tether — System Architecture & Security Design Specification

This specification documents the complete architectural design, cryptographic threat model, communication protocol, and subsystem breakdown for the **Tether** ecosystem across Windows and Android platforms.

---

## 1. System Goals & Design Philosophy

Tether is built to provide an adaptive personal trust and security framework linking an Android mobile device with a Windows 10/11 workstation.

### Key Architectural Pillars
1. **Local-First & Zero-Cloud Dependency**: Tether operates completely within local Wi-Fi/LAN networks. No cloud services, external identity providers, or third-party relays are used.
2. **Hardware-Backed Identity Enclaves**: Cryptographic key pairs are generated inside hardware security enclaves (`AndroidKeyStore` with StrongBox / TEE on Android, DPAPI system-bound entropy on Windows).
3. **Session 0 Privileged Isolation**: Windows background services operate in isolated Session 0, delegating interactive user operations to an ephemeral Session Helper inside active user desktop sessions.
4. **Instant Panic & Trust Revocation**: Workstation trust state can be dynamically downgraded or completely revoked instantly from the mobile companion app or Windows system events.

---

## 2. Threat Model & Security Invariants

Tether is designed to defend against network eavesdropping, local workstation tampering, relay attacks, and privilege escalation.

### Threat Matrix & Mitigations

| Threat Vector | Attack Scenario | Architectural Mitigation |
|---|---|---|
| **Local Network Interception** | Eavesdropping or MitM attacks on local Wi-Fi. | Mandatory **TLS 1.3** transport on direct TCP socket. Public keys pinned after initial pairing. |
| **Replay Attacks** | Capturing command frames and replaying them later. | Monotonically increasing `requestId`, UTC timestamp drift validation ($\le 30\text{s}$ window), and ephemeral nonces. |
| **Session 0 Privilege Escalation** | Rogue local processes attempting to hijack service IPC. | Named pipes (`TetherPipe`, `TetherUiPipe`, `Tether.InputPipe`) enforce strict Security Descriptors (ACLs) restricting access to Local System and authenticated user SIDs. |
| **Local Registry Secret Theft** | Unprivileged local malware reading stored credentials. | Credentials stored in `HKLM\SOFTWARE\Tether\Secrets` with `VaultDaclVersion=2` DACL restriction and encrypted via **DPAPI** using system-bound entropy (`Tether_System_Bound_Vault_v1`). |
| **Compromised Mobile Device** | Rooted Android device or malware attempting unauthorized unlock. | `DeviceIntegrityRegistry` performs hardware root checks (`su` binary, `test-keys`), audits developer options, and mandates **BiometricPrompt** cryptographic challenge. |
| **Credential Provider Exception Crashing** | Malicious input causing logon UI crashes in Winlogon. | Native C++ COM interface methods (`ICredentialProvider`, `ICredentialProviderCredential2`) catch all exceptions, log diagnostic errors, and clear secrets via `SecureZeroMemory()`. |
| **Credential Provider Restoration Tampering** | Rogue local processes or race conditions unhiding unauthorized or filtered third-party providers upon panic unlock. | `SafeCredentialFilterManager` captures pre-filter visibility, persists tracked states under `HKLM\SOFTWARE\Tether\State\CredentialFilter` (restricted to LocalSystem/Admin), and restores exclusively Tether-hidden providers while leaving pre-hidden providers suppressed. |

---

## 3. Communication Protocol & Network Architecture

Tether employs a dual-channel network architecture for control and high-throughput data transfer over local TCP/UDP.

```
+-----------------------------------------------------------------------+
|                       ANDROID COMPANION DEVICE                        |
|                                                                       |
|  +--------------------+   +-------------------+   +----------------+  |
|  |  Jetpack Compose   |   | ProductionSecurity|   | TetherLanSvc   |  |
|  |  MainScreens / UI  |   | Engine (KeyStore) |   | TLS Client     |  |
|  +---------+----------+   +---------+---------+   +-------+--------+  |
+------------|------------------------|---------------------|-----------+
             |                        |                     |
             | Local Wi-Fi / LAN      |                     |
             | TCP 37123 (TLS 1.3)    | UDP 37124 / 5353    | TCP 37124 (File HTTPS)
             v                        v                     v
+-----------------------------------------------------------------------+
|                         WINDOWS WORKSTATION                           |
|                                                                       |
|  +-----------------------------------------------------------------+  |
|  | Tether.CommunicationService (Worker Service - Session 0)        |  |
|  |                                                                 |  |
|  |  +----------------+  +-----------------+  +------------------+  |  |
|  |  | TetherTcpServer|  | UdpDiscovery /  |  | TrustStore /     |  |  |
|  |  | (TLS 1.3 37123)|  | MdnsAdvertiser  |  | DeviceManager    |  |  |
|  |  +-------+--------+  +-----------------+  +--------+---------+  |  |
|  |          |                                         |            |  |
|  |          +--------------------+--------------------+            |  |
|  |                               |                                 |  |
|  |                               v                                 |  |
|  |                   PacketRouter & Event Bus                      |  |
|  +-----------+---------------------------------------+-------------+  |
|              |                                       |                |
|              | Named Pipe (Tether.InputPipe)         | Pipe (TetherPipe)
|              v                                       v                |
|  +-----------------------+               +-------------------------+  |
|  | Tether.SessionHelper  |               | Tether.DesktopUI        |  |
|  | Active User Session   |               | WPF Management App      |  |
|  | (SendInput / Audio)   |               | (Telemetry & Settings)  |  |
|  +-----------------------+               +-------------------------+  |
|                                                                       |
|  +-----------------------------------------------------------------+  |
|  | TetherCredentialProvider (Win32 DLL in Winlogon / Logon UI)    |  |
|  +-----------------------------------------------------------------+  |
+-----------------------------------------------------------------------+

+-----------------------------------------------------------------------+
|                          LINUX WORKSTATION                            |
|                                                                       |
|  +-----------------------------------------------------------------+  |
|  | Tether.LinuxDaemon (systemd: tether.service)                    |  |
|  |                                                                 |  |
|  |  +----------------+  +-----------------+  +------------------+  |  |
|  |  | LinuxTcpServer |  | LinuxUdpDisc /  |  | LinuxTrustStore /|  |  |
|  |  | (TLS 1.3 37123)|  | MdnsAdvertiser  |  | DeviceManager    |  |  |
|  |  +-------+--------+  +-----------------+  +--------+---------+  |  |
|  |          |                                         |            |  |
|  |          +--------------------+--------------------+            |  |
|  |                               |                                 |  |
|  |                               v                                 |  |
|  |                LinuxPacketRouter & Event Bus                    |  |
|  |                               |                                 |  |
|  |   +---------------------------+---------------------------+     |  |
|  |   |                           |                           |     |  |
|  |   v                           v                           v     |  |
|  | LinuxHardwareExecutor   LinuxTerminalManager    LinuxMediaController|
|  | (PipeWire, sysfs,       (PTY / bash sessions    (playerctl, D-Bus,  |
|  |  loginctl, systemctl)    with security filter)   notify-send)       |
|  |   |                           |                           |     |  |
|  |   +---------------------------+---------------------------+     |  |
|  |                               |                                 |  |
|  |  +----------------------------+------------------------------+  |  |
|  |  | LinuxUinputInjector        | LinuxPamAuthServer           |  |  |
|  |  | (/dev/uinput mouse/kbd)    | (/run/tether/auth.sock)      |  |  |
|  |  +----------------------------+--------------+---------------+  |  |
|  +----------------------------------------------|------------------+  |
|                                                 | UNIX Socket         |
|                                                 | (SO_PEERCRED)       |
|  +----------------------------------------------v------------------+  |
|  | pam_tether.so (Native C PAM Module for GDM / SDDM / Lock Screen)|  |
|  +-----------------------------------------------------------------+  |
+-----------------------------------------------------------------------+
```

### Protocol Specifications
* **Control Channel**: TCP Port `37123` (Dual-stack IPv6/IPv4). Enforces TLS 1.3 with mutual public key pinning. Firewall rules scope inbound traffic to `remoteip=localsubnet profile=any`.
* **Discovery Channels**:
  * **mDNS**: Advertises service type `_tether._tcp.` over UDP Port `5353`.
  * **UDP Broadcast & Gateway Discovery**: Port `37124` for instant peer discovery on local subnets, directed subnet broadcasts, and default gateway/candidate client probing (supporting both standard Wi-Fi LANs and direct Android Mobile Hotspot networks without external routers). Inbound packets undergo strict RFC 1918 private IPv4 validation (rejecting CGNAT `100.64.0.0/10`, loopback, WAN), payload bounds enforcement (10 to 1024 bytes), bounded rate limiting via `DiscoveryRateLimiter` (5 probes/sec per IP, 30/sec global with bounded 256-entry source tracking and inactive entry eviction), strict control port verification (requiring TCP port `37123`), device ID validation, and interface filtering (excluding cellular and VPN adapters). Probing avoids global broadcast (`255.255.255.255`), instead dispatching directed subnet broadcasts and subnet-validated ARP candidates through interface-bound sockets. Android hotspot state is managed by `HotspotStateTracker` to guarantee clean activation/deactivation synchronization across broadcasts and interface lifecycles.
* **File Transfer Channel**: TCP Port `37124`. Driven by Kestrel HTTPS server with `FileTransferAuthMiddleware`, `TokenStore` short-lived token authorization, active console user profile path confinement (preventing cross-user confused deputy access), strict 4GB size limits, Win32 handle resolution to prevent symlink and reparse-point escape, resumable chunk upload validation, and public key certificate pinning (`TetherPinnedTrustManager`). Inbound firewall rules restrict access strictly to `remoteip=localsubnet`. Loopback `LOCAL_UI` tokens are restricted strictly to remote proxy and desktop preview endpoints.

### Frame Structure & Packet Codec
Network payloads are framed using length-prefixed encoding (`FrameCodec.cs`):

```text
+-----------------------+-------------------------------+
|  Length (4 Bytes)     |  Payload JSON (UTF-8 Encoded) |
|  Big-Endian Int32     |  Command or Event Payload     |
+-----------------------+-------------------------------+
```
The JSON payload contains standard routing attributes such as `type` (identifying the message opcode/command), `requestId`, and command-specific parameters.

### Pairing Handshake Lifecycle
1. **Discovery**: Android discovers Windows workstation via mDNS, UDP broadcast, or Hotspot gateway discovery.
2. **Session Initiation**: Android opens TCP TLS connection to Port `37123`.
3. **Short Authentication String (SAS)**: A 6-digit numeric pairing code is displayed on `Tether.DesktopUI`.
4. **Key Exchange & Signing**: Android sends its EC public key (`TetherIdentityKey_v1`). Windows verifies the SAS code, verifies its self-signed ECDSA P-256 identity certificate (`CN=Tether Windows Identity`), signs the handshake nonce, and stores the trusted device record in `TrustStore`.
5. **Fingerprint Verification**: Both devices compute and display a SHA-256 public key fingerprint formatted as `XX:XX:XX:...:XX`.

---

## 4. Windows Subsystem Architecture

### 4.1 Communication Service (`Tether.CommunicationService`)
The primary background Windows service (`TetherCommService`), running as `NT AUTHORITY\SYSTEM` in Session 0:
* **`Worker.cs`**: Orchestrates service lifecycle, firewall rule management via `netsh advfirewall`, and system power event integration (`PowerEventWatcher.cs`).
* **`TetherTcpServer.cs`**: Handles dual-mode TCP sockets, limits concurrent sessions (max 16), and instantiates `TetherSession` objects.
* **`PacketRouter.cs`**: Validates request sequence IDs, parses JSON packet frames, checks required capabilities (`CapabilityManager.cs`), and routes execution to `HardwareExecutor.cs` or the internal `InMemoryEventBus`.
* **`TrustStore.cs`**: Persists paired device records, public keys, and trust state to `HKLM\SOFTWARE\Tether\Secrets` with DPAPI system-bound protection (`Tether_System_Bound_Vault_v1`).

### 4.2 Interactive Session Helper (`Tether.SessionHelper`)
Because Session 0 is isolated from user desktop sessions:
* When an active console user session is detected (`WTSGetActiveConsoleSessionId`), `Tether.CommunicationService` obtains the user token (`WTSQueryUserToken`), duplicates it (`DuplicateTokenEx`), and spawns `Tether.SessionHelper.exe` using `CreateProcessAsUser`.
* `SessionHelper` operates a bidirectional named pipe (`\\.\pipe\Tether.InputPipe.{sessionId}`) to perform user-session operations:
  * **Synthetic Input Injection**: `InputInjector.cs` calls Win32 `SendInput` for mouse pointer movement, clicks, scrolling, and keyboard keystrokes.
  * **Screen Capture Engine**: `ScreenCaptureEngine.cs` captures desktop displays and individual HWND windows using GDI `BitBlt` and `PrintWindow` with configurable JPEG quality compression and multi-monitor bounds resolution.
  * **Advanced Audio Management**: `AdvancedAudioController.cs` implements COM interop for `IAudioSessionManager2`, `IAudioSessionControl2`, and `ISimpleAudioVolume` to adjust per-application audio session levels, switch default audio playback and capture endpoints via `IPolicyConfig`, and configure microphone gain and mute states.
  * **System Media Transport Controls (SMTC)**: `MediaSessionController.cs` integrates with WinRT `GlobalSystemMediaTransportControlsSessionManager` to extract real-time media title, artist, album, and Base64 thumbnail art, while providing play, pause, skip, and timeline seek controls with fallback to synthetic virtual media keys.
  * **Notification Forwarding and Toast Display**: `NotificationController.cs` reads Windows toast notifications via WinRT `UserNotificationListener` with remote dismissal support, and displays desktop toast alerts for mirrored Android notifications.
  * **Interactive Terminal Manager**: `TerminalSessionManager.cs` orchestrates background pseudoterminal sessions for PowerShell, cmd.exe, pwsh.exe, and WSL with UTF-8 redirected I/O streams and 500-line history buffers. Sessions are launched under limited user tokens (medium integrity) to decouple remote shell execution from elevated helper privileges, with locked session capacity and strict session ID routing.
  * **Application and Window Management**: `ApplicationManager.cs` scans Start Menu shortcuts (`.lnk`), launches applications into the user session, and manages running top-level windows (`EnumWindows`, `SetForegroundWindow`, `SetWindowPos` snap, maximize, minimize, close, and force terminate).
  * **Lock Detection**: Registers for session notifications (`WTSRegisterSessionNotification`) to monitor workstation lock and unlock transitions.

### 4.3 Windows Administration Subsystem (`WindowsAdminManager.cs`)
Running in `Tether.CommunicationService` under `NT AUTHORITY\SYSTEM`, the administration subsystem exposes deep OS telemetry and management:
* **System Hardware Telemetry**: CPU load percentage via Performance Counters, physical RAM allocation, logical drive storage capacity, and network interface throughput.
* **ACPI Power Schemes**: Active scheme querying and switching across Windows power schemes (`powrprof.dll`).
* **Battery Wear Diagnostics**: WMI integration with `BatteryStaticData` and `BatteryFullChargedCapacity` to compute wear level percentages and hardware charge cycle counts.
* **Printer & Spooler Management**: Native enumeration of installed printers, ports, status flags, and queued print jobs via `winspool.drv`.
* **Connected USB Hardware**: Real-time peripheral inventory via WMI `Win32_PnPEntity`.
* **Windows Services Control**: Service query and state manipulation (start, stop, restart) via `ServiceController`.
* **Windows Update Integration**: Update inspection via the native Windows Update Agent COM API (`Microsoft.Update.Session`).

### 4.4 Automation Scheduler Engine (`AutomationEngine.cs`)
The automation subsystem hosts an in-memory scheduler persisted to `%ProgramData%\Tether\Workflows.json`:
* **Trigger Mechanisms**: Supports manual invocation, recurring time interval tickers, and scheduled 24-hour wall-clock timestamps.
* **Execution Condition Gate**: Evaluates workstation conditions before execution, including AC power status, minimum battery thresholds, and target process presence.
* **Action Pipelines**: Executes ordered sequences of commands (workstation locking, muting, application termination, system power transitions) with comprehensive result reporting.

### 4.5 Native Credential Provider (`TetherCredentialProvider`)
A native C++ Win32 COM DLL registered in `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{c8c8d282-f4f1-451d-96fc-a8b1f783117b}`:
* Implements `ICredentialProvider` and `ICredentialProviderCredential2`.
* Enumerates a custom logon tile on the Windows logon/unlock screen.
* Listens on secure global synchronization events (`Global\TetherPhoneAppUnlocked`, `Global\TetherUnlockPromptRequested`), verifying LocalSystem and Builtin Administrators object ownership and enforcing strict SDDL DACLs to prevent pre-creation spoofing.
* When an authenticated unlock command is received from the paired Android device, the provider decrypts the DPAPI-protected user credentials, populates `KERB_INTERACTIVE_UNLOCK_LOGON` structures, and serializes the credential to Winlogon for seamless desktop unlock.

### 4.6 Panic Subsystem & Safe Credential Provider Restoration (`Tether.PanicEngine`)
The panic engine handles emergency lockdown and safe restoration:
* **`PanicManager.cs`**: Orchestrates workstation panic lockdown (locking session, muting audio, blanking displays) and initiates safe credential provider filtering.
* **`SafeCredentialFilterManager.cs`**: Implements Microsoft `ICredentialProviderFilter` lifecycle semantics:
  * Captures pre-filter visibility state of all enumerated providers before applying lockdown filters.
  * Tracks ownership of filtered tiles: only providers that were initially visible and explicitly suppressed by Tether are flagged for restoration.
  * Never unhides providers that were already suppressed by the user, Windows, or third-party group policies.
  * Persists tracking records across LogonUI re-enumeration, service restarts, and concurrent requests via atomic registry state under `HKLM\SOFTWARE\Tether\State\CredentialFilter` protected with strict LocalSystem/Administrator DACLs.
  * Guarantees idempotent restoration during repeated unlock attempts or abnormal session terminations.

---

## 5. Linux Subsystem Architecture

### 5.1 Linux Communication Daemon (`Tether.LinuxDaemon`)
The primary background Linux daemon supervised by systemd (`tether.service`):
* **`DaemonWorker.cs`**: Lifecycle host orchestrating TCP, UDP discovery, mDNS advertiser, Kestrel HTTPS file transfer, and PAM auth IPC.
* **`LinuxTcpServer.cs`**: High-performance dual-stack IPv4/IPv6 asynchronous TCP listener with TLS 1.3 protocol enforcement, connection limits, and per-IP rate limiting (exempting local loopback IPC).
* **`LinuxPacketRouter.cs`**: Canonical message routing and capability gating for all protocol frames (`PING`, `COMMAND_EXECUTE`, `TERMINAL_*`, `MEDIA_*`, `APP_*`, `ADMIN_TELEMETRY_*`, and binary `0x05` input events).
* **`LinuxTrustStore.cs`**: AES-256-GCM encrypted local trust vault storing paired device records, ECDSA public keys, and device nicknames at `/var/lib/tether/truststore.json`.
* **`LinuxIdentity.cs`**: Hardware/host-bound ECDSA NIST P-256 identity certificate (`/var/lib/tether/identity.pfx`).

### 5.2 Native Linux PAM Module (`pam_tether.so` & `LinuxPamAuthServer.cs`)
Provides seamless, cryptographically backed workstation unlock for Linux Display Managers (GDM, SDDM, LightDM) and screen lockers:
* **`LinuxPamAuthServer.cs`**: Listens on local UNIX domain socket `/run/tether/auth.sock` with `0600` permissions. Validates peer credentials using `SO_PEERCRED` to ensure only processes running with UID 0 (root) can query or consume unlock grants.
* **`pam_tether.c`**: Native C PAM module implementing `pam_sm_authenticate` and `pam_sm_setcred`. Connects to `/run/tether/auth.sock`, verifies active 30-second unlock grants for the authenticating username, logs structured audit events to syslog, and fails securely with `PAM_AUTH_ERR` if no valid grant exists.

### 5.3 Synthetic Input Injection Subsystem (`LinuxUinputInjector.cs`)
* Interacts directly with Linux kernel input subsystem via `/dev/uinput` ioctls (`UI_SET_EVBIT`, `UI_SET_KEYBIT`, `UI_SET_RELBIT`, `UI_DEV_SETUP`, `UI_DEV_CREATE`).
* Spawns a high-performance single-writer worker thread backed by a bounded 2048-capacity lockless channel (`Channel<LinuxInputEvent>`).
* Translates binary `0x05` input frames into kernel input events: relative cursor motion, multi-button clicks, vertical scroll wheels, standard virtual keycodes, and ASCII/Unicode text typing.
* Features fail-safe `ReleaseAllHeld()` cleanup to prevent sticky keys upon disconnection.

### 5.4 Linux Pseudoterminal Session Manager (`LinuxTerminalManager.cs`)
* Manages up to 8 concurrent pseudoterminal sessions (`/dev/ptmx` via `forkpty` or non-root `runuser -u <user>`).
* Isolates sessions by device owner ID.
* Maintains a 1000-line circular buffer per session with UTF-8 streaming standard output/error.
* Tracks working directory changes via shell prompt regex analysis.
* Enforces command security filtering, blocking dangerous privilege escalation attempts (`sudo`, `su`, `pkexec`, `doas`, `passwd`).

### 5.5 Hardware Execution & State Collection
* **`LinuxHardwareExecutor.cs`**: Interfaces with PipeWire (`wpctl`) and ALSA (`amixer`) for master volume and mute, sysfs `/sys/class/backlight` for hardware display brightness, `loginctl lock-session`/`unlock-session` for session state, and `systemctl` for power operations (shutdown, reboot, sleep).
* **`LinuxLaptopStateCollector.cs`**: Reads battery level and AC status from `/sys/class/power_supply/`, lock state from `loginctl show-session -p LockedHint`, and desktop wallpaper from GNOME `gsettings` or KDE configurations with local caching and resizing.

### 5.6 Media & Application Management
* **`LinuxMediaController.cs`**: D-Bus MPRIS2 and `playerctl` integration for remote media control (play, pause, next, previous, seek) and metadata extraction (title, artist, album, Base64 album art).
* **`LinuxNotificationController.cs`**: Active session notification forwarding using `notify-send` and desktop notification servers.
* **`LinuxApplicationManager.cs`**: Parses `.desktop` application launchers from `/usr/share/applications` and `~/.local/share/applications`, launches apps via `gtk-launch`, enumerates active windows via `wmctrl`, and supports window focus, minimization, maximization, and closing.

### 5.7 Administration & Telemetry Subsystem (`LinuxAdminManager.cs`)
Collects and serves deep Linux workstation health metrics:
* Real-time CPU utilization computed from `/proc/stat` delta jiffies.
* Physical RAM usage from `/proc/meminfo`.
* Logical filesystem usage across active mount points.
* Network interface throughput (KB/s) from `/proc/net/dev`.
* Systemd service status, starting, stopping, and restarting via `systemctl`.
* Available package updates via DNF and APT.
* Hardware specs from `/proc/cpuinfo` and `lspci`.
* CPU scaling governors from `/sys/devices/system/cpu/cpu*/cpufreq/scaling_governor`.

### 5.8 `tetherctl` CLI Management Utility
Dedicated administrator CLI tool (`tools/tetherctl/Program.cs`) communicating with the daemon via `/run/tether/auth.sock`:
* `tether status`: Complete system overview, active session info, and daemon health.
* `tether devices`: Lists paired mobile devices and their cryptographic fingerprints.
* `tether unpair <FINGERPRINT>`: Revokes trust and removes paired device.
* `tether lock`: Immediately locks the active user desktop.
* `tether unlock`: Arms a 30-second mobile unlock grant for the active session.
* `tether restart`: Restarts `tether.service`.
* `tether logs`: Tails live daemon service logs from journald.

---

## 6. Android Companion Architecture

### 5.1 Architecture & Layers
The Android companion app follows the modern Android architecture guidance:

```text
+-----------------------------------------------------------------+
|                       JETPACK COMPOSE UI                        |
|   MainScreens.kt | RemoteInputScreen.kt | PermissionsScreen.kt  |
+--------------------------------+--------------------------------+
                                 |
                                 v
+-----------------------------------------------------------------+
|                      VIEW MODEL & STATE                         |
|           UpdateViewModel.kt | LaptopState.kt                   |
+--------------------------------+--------------------------------+
                                 |
                                 v
+-----------------------------------------------------------------+
|                    FOREGROUND SERVICE & CORE                    |
|  TetherLanService.kt | ProductionSecurityEngine.kt | Discovery  |
+--------------------------------+--------------------------------+
                                 |
                                 v
+-----------------------------------------------------------------+
|                    ANDROID HARDWARE ENCLAVE                     |
|        AndroidKeyStore | StrongBox | BiometricPrompt            |
+-----------------------------------------------------------------+
```

### 5.2 Key Subsystems
* **`TetherLanService.kt`**: A foreground service with a persistent notification channel. Maintains background Wi-Fi connectivity, TLS TCP connection, keepalive heartbeats, and processes power/lock commands.
* **`ProductionSecurityEngine.kt`**:
  * Identity Key: Generates EC 256-bit key pair (`TetherIdentityKey_v1`) in `AndroidKeyStore`.
  * Storage Key: Generates AES-256-GCM key (`TetherStorageKey_v2`) for local storage encryption.
  * Signing & Verification: Signs handshake nonces using `SHA256withECDSA`.
  * Biometric Authentication: Wraps AES-GCM cipher in `BiometricPrompt.CryptoObject` for biometric-gated workstation unlock.
* **`DeviceIntegrityRegistry.kt`**: Audits mobile device security status before allowing sensitive operations:
  * Detects root binaries (`/system/xbin/su`, `/system/app/Superuser.apk`).
  * Checks for `test-keys` build tags.
  * Verifies hardware biometric availability and developer settings state.
* **`RemoteInputEngine.kt`**: Captures multi-touch trackpad gestures, two-finger scrolling, left/right clicks, and modifier keys (`Ctrl`, `Alt`, `Shift`, `Win`), packing them into binary frames for immediate transmission to Windows.

---

## 6. Visual Design System & UX Standards

Tether implements platform-native, highly responsive visual design systems on both Windows and Android:

### Design Dials
* **ENERGY: 1 (Calm & Professional)**: Clean, purposeful security dashboard aesthetic without unnecessary visual clutter or distracting animations.
* **RHYTHM: 2 (Structured Platform-Native)**: Clear information hierarchy, structured card containers, and standard platform navigation models.
* **MOTION: 1 (Subtle & Purposeful)**: Micro-interactions and subtle transitions indicating connection status, trust level shifts, and active input streams.

### Windows Desktop Theme (`Fluent UI`)
* Dark theme styled via `Themes/FluentTheme.xaml` and `Themes/ControlStyles.xaml`.
* Custom controls for real-time IPC telemetry log streaming, system audio/brightness sliders, and service status toggles.

### Android Companion Theme (`Material 3`)
* Dark theme defined in `ui/theme/Color.kt`, `Theme.kt`, and `Type.kt`.
* Dynamic atmospheric background canvas (`AtmosphericCanvas.kt`) providing subtle visual feedback for device connection state.
>>>>>>> 0e0026859da38e360e7ba0933439c0670b95d7a4
