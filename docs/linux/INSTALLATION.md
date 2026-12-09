# Tether Linux Installation & Deployment Guide

## Supported platforms

- **Architectures:** x86_64 (`linux-x64`) and AArch64 (`linux-arm64`).
- **Userspace:** glibc-based Linux distributions with systemd 250+ and PAM, including Fedora, RHEL/CentOS Stream 9+, Ubuntu 24.04+, Debian 12+, and Arch Linux. Stock Ubuntu 22.04 (systemd 249) is below the TPM2 systemd-creds requirement.
- **Display servers:** X11; Wayland capture depends on a supported desktop capture utility being installed (GNOME Screenshot, Spectacle, or grim).
- **Display managers:** GDM, SDDM, and LightDM PAM stacks are configured when present.

Alpine/musl, non-systemd distributions, other architectures, and non-listed display managers are not currently covered by the release bundles. Do not interpret “Linux” as every distribution/desktop combination.

## Recommended: install a self-contained CI release bundle

The cross-platform workflow publishes architecture-specific bundles containing the self-contained daemon, CLI, native PAM module, runtime identifier, and an internal SHA-256 manifest. Release installs do not require the .NET SDK or a native compiler on the target machine.

1. Download the matching `tether-linux-x64-release` or `tether-linux-arm64-release` artifact from a successful GitHub Actions run.
2. Verify the downloaded archive using its accompanying checksum file:

   ```bash
   sha256sum -c tether-linux-x64.tar.gz.sha256
   ```

   Use the ARM64 checksum filename for ARM64.
3. Extract the archive into a private directory:

   ```bash
   mkdir -m 0700 tether-release
   tar -xzf tether-linux-x64.tar.gz -C tether-release
   ```
4. Run the installer with the extracted bundle:

   ```bash
   sudo TETHER_PREBUILT_DIR="$PWD/tether-release" ./installer/linux/install.sh
   ```

The installer checks the bundle's runtime identifier and verifies every packaged file against `SHA256SUMS` before modifying the installed service.

## Developer/source installation

For a source installation, clone the repository and run:

```bash
git clone https://github.com/tirthsaraiya29/tether.git
cd tether
sudo ./installer/linux/install.sh
```

This path requires the .NET 10 SDK, GCC, Make, and PAM development headers (for example, `libpam0g-dev` or `pam-devel`). It publishes self-contained binaries for the host architecture and compiles the PAM module locally.

## What the installer does

1. Validates the host architecture, systemd availability, PAM module directory, and either a verified prebuilt bundle or the source-build toolchain.
2. Stages daemon, CLI, and PAM artifacts in a private temporary directory before touching the running service.
3. Prepares replacement directories and snapshots the existing service, PAM stacks, PAM module, and udev rule for rollback.
4. Installs the native PAM module and configures GDM, SDDM, and LightDM PAM stacks when present.
5. Installs the udev rule for `/dev/uinput`.
6. Installs and starts the systemd service, then verifies that it remains active before committing the upgrade.
7. Configures the discovery/control firewall ports when firewalld or ufw is active.

The installer preserves the previous daemon/CLI and service enabled/active state if deployment fails. Review the PAM and firewall changes before deploying to managed or high-assurance machines.

## Verifying the installation

```bash
sudo systemctl status tether.service
tether status
tetherctl recover
tether-greeter --status
```

## Operational notes

- The installer opens TCP 37123 (control), TCP 37124 (file transfer & desktop HTTPS), UDP 37124 (discovery), and UDP 5353 (mDNS) when a supported firewall (`firewalld` or `ufw`) is active. Review these rules against the host's network policy.
- Wayland screen capture is not a universal portal implementation: availability depends on the compositor and installed capture tool. A missing tool or unsupported desktop session fails closed instead of attempting privileged framebuffer capture.
- CI artifacts are build outputs, not automatically signed public releases. Before distributing a production release, publish them through the project's release process with an authenticated provenance/signature policy.
