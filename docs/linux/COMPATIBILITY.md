# Tether Linux Operating System & Client Compatibility Matrix

This matrix describes implementation coverage visible in the repository. **Implemented**, **automated-test-covered**, **built in CI**, **published**, and **validated on a real distribution/desktop** are different states. A unit test does not establish end-to-end compatibility on every listed environment.

## Hardware-backed Linux requirements

- **TPM:** a usable TPM 2.0 device exposed as `/dev/tpmrm0` or `/dev/tpm0`.
- **systemd:** version **250 or later**. `systemd-creds` TPM2 support was introduced in systemd 250; Tether checks this before attempting the TPM self-test.
- **Failure behavior:** if the TPM, device node, or TPM2-capable `systemd-creds` is unavailable, the daemon refuses to start. There is no production software-key fallback.
- **Distribution note:** stock Ubuntu 22.04 ships systemd 249 and does not meet this requirement. Use Ubuntu 24.04 or later, or another distribution with systemd 250+.

## Platform Comparison

| Feature Category | Windows Implementation | Linux Implementation | Android Companion Parity | Status |
| :--- | :--- | :--- | :--- | :--- |
| **Daemon / Service** | Windows Service (`Tether.CommunicationService`) | systemd Service (`Tether.LinuxDaemon`) | Full parity across both | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Mutual TLS 1.3** | Schannel / CNG ECDSA P-256 | OpenSSL / SslStream ECDSA P-256 | Android KeyStore ECDSA P-256 | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Discovery** | mDNS + UDP Broadcast (Port 37124) | mDNS + UDP Broadcast (Port 37124) | Dual discovery listener | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **First-Time Pairing** | 6-digit Out-of-Band SAS Commitment | 6-digit Out-of-Band SAS Commitment | Seamless pairing handshake | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Trust Store** | NTFS ACL `C:\ProgramData\Tether\trust.json` | POSIX `0700 /var/lib/tether/trust.json` | EncryptedSharedPreferences | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Login Experience** | Windows Credential Provider Tile | Libadwaita Greeter Tile (`tether-greeter`) + PAM (`pam_tether.so`) | Mobile biometric unlock gesture | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Display Managers** | Winlogon | GDM, SDDM, LightDM | Display agnostic | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Password Fallback** | Native Password Tile switch | Seamless `PAM_AUTHINFO_UNAVAIL` -> `pam_unix` | Automatic fallback | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Synthetic Input** | Win32 `SendInput` API | Linux `/dev/uinput` kernel interface | Touchpad, Mouse, Keyboard | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Screen Streaming** | Desktop Duplication API (DXGI) | MJPEG Stream (`/api/desktop/stream`) over X11 or Wayland | `RemoteDesktopScreen` | `IMPLEMENTED (scope/limitations noted)` (X11 via `ffmpeg x11grab`; Wayland up to 5 FPS via GNOME Shell D-Bus / `xdg-desktop-portal` Screenshot / `gnome-screenshot`/`spectacle`/`grim`) |
| **Screen Capture** | GDI / Direct3D JPEG | Snapshot (`/api/desktop/screenshot`) via `ffmpeg x11grab` or Wayland portal/utility | Remote desktop viewer | `IMPLEMENTED (scope/limitations noted)` |
| **Window Listing** | Win32 `EnumWindows` | `wmctrl -l` (native X11 only) | `RemoteDesktopScreen` windows list | `IMPLEMENTED (scope/limitations noted)` (native X11 only; Wayland windows are not enumerable by design) |
| **Window Control** | `SetForegroundWindow` / Close | `wmctrl -i -a` / `wmctrl -i -c` / Process Kill | Close and switch windows | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Audio Controls** | CoreAudio / WASAPI Endpoints | PipeWire / WirePlumber (`wpctl`) + `pactl` | Master volume, mic gain, mute | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Audio Devices** | IMMDeviceEnumerator endpoints | `wpctl status` Sinks & Sources | Device selector list | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Panic Lockdown** | Win32 `LockWorkStation` + Mute | `loginctl lock-session` + `wpctl` Mute | Panic button trigger | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **File Transfer** | HTTPS TLS 1.3 upload/download | HTTPS TLS 1.3 chunked upload/download | Shared file transfer client | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Remote Terminal** | ConPTY + PowerShell | POSIX PTY (`script` on /dev/ptmx) to the active user login shell from `/etc/passwd` (bash/zsh/sh/fish/dash/ksh; never PowerShell unless explicitly requested and installed) | Terminal screen & keyboard | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **System Telemetry** | WMI / Performance Counters | `/proc`, `/sys/class`, `NetworkInterface`; disks via `DriveInfo` | Admin page: CPU, RAM, disks, NICs, GPU, uptime | `IMPLEMENTED (see tests; deployment validation is environment-specific)` |
| **Power Profiles** | `powercfg` schemes | `powerprofilesctl` (power-profiles-daemon) → ACPI `platform_profile` → validated cpufreq governors; apply is confirmed by re-reading state | Power tab | `IMPLEMENTED (scope/limitations noted)` (unit-tested fallbacks) |
| **Updates** | Windows Update Agent | Distro detection: apt, dnf, zypper, pacman (read-only checks; no root, no install) | Updates card | `IMPLEMENTED (scope/limitations noted)` (unit-tested contract) |
| **Services** | SCM | `systemctl` with name validation and a protected-unit denylist; requires systemd | Services tab | `IMPLEMENTED (scope/limitations noted)` (unit-tested rejections) |
| **Battery Report** | `powercfg /batteryreport` | sysfs `power_supply` (design/full capacity, cycles, charge state); honest "no battery" result | Battery report | `IMPLEMENTED (scope/limitations noted)` (unit-tested contract) |

---

## Display Server & Desktop Environment Compatibility

| Desktop Environment | Display Server | Greeter / PAM Support | Screen Capture | Input Injection | Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **GNOME 45+** | Wayland | GDM (`gdm-password`) | GNOME Shell / `xdg-desktop-portal` / utility (5 FPS) | `/dev/uinput` | Input/terminal/audio full; pure-Wayland capture uses 5 FPS D-Bus/portal/utility; window listing is X11-only |
| **GNOME 40+** | X11 | GDM (`gdm-password`) | Direct X11 / ffmpeg | `/dev/uinput` | Full support |
| **KDE Plasma 5/6** | Wayland | SDDM (`sddm`) | `xdg-desktop-portal` / `spectacle` / `grim` (5 FPS) | `/dev/uinput` | Input/terminal/audio full; pure-Wayland capture uses 5 FPS portal/utility; window listing is X11-only |
| **KDE Plasma 5** | X11 | SDDM (`sddm`) | Direct X11 / ffmpeg | `/dev/uinput` | Full support |
| **XFCE / MATE** | X11 | LightDM (`lightdm`) | Direct X11 / xwd | `/dev/uinput` | Full support on Debian, Mint, Arch |


## Validation scope

- Linux release/install support is constrained by the architecture, libc, systemd and PAM requirements documented in [INSTALLATION.md](INSTALLATION.md).
- Pure Wayland screen capture uses up to 5 FPS D-Bus/portal (`org.freedesktop.portal.Screenshot`) and desktop-utility fallbacks (`gnome-screenshot`, `spectacle`, `grim`); window enumeration/control remains native X11-only and behavior must not be generalized to all Wayland sessions.
- Capability presence in the Android UI or protocol is not proof of host support or authorization. Check the Linux router and capability manager.
- Before calling a combination supported, validate the actual release artifact on that distribution, display manager, desktop session and hardware.
