#!/usr/bin/env bash
set -euo pipefail

# Tether Linux Production Installer
# Supported: glibc + systemd + PAM on linux-x64 and linux-arm64 (Fedora, RHEL, Ubuntu, Debian, Arch).

echo "=== Tether Linux Installer (glibc/systemd, x64/arm64) ==="

if [[ $EUID -ne 0 ]]; then
   echo "[ERROR] This installer must be run as root. Use: sudo ./install.sh"
   exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

case "$(uname -m)" in
    x86_64|amd64) RUNTIME_ID="linux-x64" ;;
    aarch64|arm64) RUNTIME_ID="linux-arm64" ;;
    *) echo "[ERROR] Unsupported Linux architecture: $(uname -m)"; exit 1 ;;
esac

echo "[1/7] Checking installation inputs..."
PREBUILT_DIR="${TETHER_PREBUILT_DIR:-}"
if [[ -n "${PREBUILT_DIR}" ]]; then
    [[ -d "${PREBUILT_DIR}" ]] || { echo "[ERROR] TETHER_PREBUILT_DIR does not exist."; exit 1; }
    PREBUILT_DIR="$(cd "${PREBUILT_DIR}" && pwd -P)"
    [[ -f "${PREBUILT_DIR}/RUNTIME_ID" ]] || { echo "[ERROR] Release bundle is missing RUNTIME_ID."; exit 1; }
    [[ "$(tr -d '\r\n' < "${PREBUILT_DIR}/RUNTIME_ID")" == "${RUNTIME_ID}" ]] || {
        echo "[ERROR] Release bundle architecture does not match this host (${RUNTIME_ID})."; exit 1;
    }
    [[ -x "${PREBUILT_DIR}/daemon/Tether.LinuxDaemon" ]] || { echo "[ERROR] Release bundle daemon is missing or not executable."; exit 1; }
    [[ -x "${PREBUILT_DIR}/cli/tetherctl" ]] || { echo "[ERROR] Release bundle CLI is missing or not executable."; exit 1; }
    [[ -s "${PREBUILT_DIR}/pam_tether.so" ]] || { echo "[ERROR] Release bundle PAM module is missing."; exit 1; }
    [[ -s "${PREBUILT_DIR}/SHA256SUMS" ]] || { echo "[ERROR] Release bundle integrity manifest is missing."; exit 1; }
    (cd "${PREBUILT_DIR}" && sha256sum --check --status SHA256SUMS) || {
        echo "[ERROR] Release bundle integrity verification failed."; exit 1;
    }
else
    echo "[INFO] No prebuilt bundle supplied; using the developer/source build path."
    command -v dotnet >/dev/null 2>&1 || { echo "[ERROR] .NET 10 SDK is required for source builds. For release installs, set TETHER_PREBUILT_DIR to a matching release bundle."; exit 1; }
    dotnet --list-sdks | grep -Eq '^10\.' || { echo "[ERROR] .NET 10 SDK is required for source builds."; exit 1; }
    command -v gcc >/dev/null 2>&1 || { echo "[ERROR] gcc is required to compile PAM for source builds."; exit 1; }
    command -v make >/dev/null 2>&1 || { echo "[ERROR] make is required to compile PAM for source builds."; exit 1; }
    [[ -f /usr/include/security/pam_modules.h ]] || { echo "[ERROR] PAM development headers are missing (install libpam0g-dev, pam-devel, or the distro equivalent)."; exit 1; }
fi
command -v systemctl >/dev/null 2>&1 || { echo "[ERROR] systemd is required for this installer."; exit 1; }

# Build everything in a private staging directory before touching the running service.
BUILD_DIR="$(mktemp -d /tmp/tether-release.XXXXXX)"
chmod 0700 "${BUILD_DIR}"
DEPLOYMENT_STARTED=0
INSTALL_SUCCEEDED=0
SERVICE_WAS_ACTIVE=0
SERVICE_WAS_ENABLED=0
PREVIOUS_DAEMON="${OPT_DIR:-/opt/tether}/daemon.previous"
PREVIOUS_CLI="${OPT_DIR:-/opt/tether}/cli.previous"
PAM_STACK_BACKUP="${BUILD_DIR}/pam-stack-backup"
mkdir -p "${PAM_STACK_BACKUP}"

rollback_install() {
    local exit_code=$?
    trap - EXIT
    if [[ "${DEPLOYMENT_STARTED}" -eq 1 && "${INSTALL_SUCCEEDED}" -eq 0 ]]; then
        echo "[ROLLBACK] Installation did not complete; restoring the previous Tether installation."
        systemctl stop tether.service >/dev/null 2>&1 || true

        if [[ -d "${PREVIOUS_DAEMON}" ]]; then
            rm -rf -- "${OPT_DIR}/daemon"
            mv "${PREVIOUS_DAEMON}" "${OPT_DIR}/daemon"
        else
            rm -rf -- "${OPT_DIR}/daemon"
            rm -f -- "${BIN_DIR}/tether-daemon"
        fi
        if [[ -d "${PREVIOUS_CLI}" ]]; then
            rm -rf -- "${OPT_DIR}/cli"
            mv "${PREVIOUS_CLI}" "${OPT_DIR}/cli"
        else
            rm -rf -- "${OPT_DIR}/cli"
            rm -f -- "${BIN_DIR}/tetherctl" "${BIN_DIR}/tether"
        fi

        if [[ -f "${BUILD_DIR}/pam_tether.previous.so" ]]; then
            install -o root -g root -m 0755 "${BUILD_DIR}/pam_tether.previous.so" "${PAM_DIR}/pam_tether.so"
        elif [[ -f "${BUILD_DIR}/pam_tether.was-absent" ]]; then
            rm -f -- "${PAM_DIR}/pam_tether.so"
        fi

        if [[ -f "${BUILD_DIR}/tether.service.previous" ]]; then
            cp -a "${BUILD_DIR}/tether.service.previous" /etc/systemd/system/tether.service
        elif [[ -f "${BUILD_DIR}/tether.service.was-absent" ]]; then
            rm -f -- /etc/systemd/system/tether.service
        fi

        if [[ -f "${BUILD_DIR}/udev.previous" ]]; then
            cp -a "${BUILD_DIR}/udev.previous" /etc/udev/rules.d/99-tether-uinput.rules
        elif [[ -f "${BUILD_DIR}/udev.was-absent" ]]; then
            rm -f -- /etc/udev/rules.d/99-tether-uinput.rules
        fi

        for pam_name in gdm-password sddm lightdm; do
            if [[ -f "${PAM_STACK_BACKUP}/${pam_name}" ]]; then
                cp -a "${PAM_STACK_BACKUP}/${pam_name}" "/etc/pam.d/${pam_name}"
            elif [[ -f "${PAM_STACK_BACKUP}/${pam_name}.was-absent" ]]; then
                rm -f -- "/etc/pam.d/${pam_name}"
            fi
        done

        systemctl daemon-reload >/dev/null 2>&1 || true
        udevadm control --reload-rules >/dev/null 2>&1 || true
        if [[ "${SERVICE_WAS_ENABLED}" -eq 1 ]]; then
            systemctl enable tether.service >/dev/null 2>&1 || true
        else
            systemctl disable tether.service >/dev/null 2>&1 || true
        fi
        if [[ "${SERVICE_WAS_ACTIVE}" -eq 1 ]]; then
            systemctl start tether.service >/dev/null 2>&1 || true
        fi
    fi
    rm -rf -- "${BUILD_DIR}"
    exit "${exit_code}"
}
trap rollback_install EXIT

# Target directories
OPT_DIR="/opt/tether"
BIN_DIR="/usr/local/bin"
PAM_DIR=""
PAM_MULTIARCH="$(gcc -print-multiarch 2>/dev/null || true)"
for candidate in \
    "/usr/lib64/security" \
    "/usr/lib/${PAM_MULTIARCH}/security" \
    "/lib/${PAM_MULTIARCH}/security" \
    "/usr/lib/security" \
    "/lib/security"; do
    if [[ -n "${candidate}" && -d "${candidate}" ]]; then
        PAM_DIR="${candidate}"
        break
    fi
done
if [[ -z "${PAM_DIR}" ]]; then
    echo "[ERROR] Could not locate the system PAM module directory. Install the PAM runtime/development package first."
    exit 1
fi

DATA_DIR="/var/lib/tether"
RUN_DIR="/run/tether"
LOG_DIR="/var/log/tether"

echo "[2/7] Preparing directory structure and service group..."
getent group tether >/dev/null 2>&1 || groupadd -r tether
mkdir -p "${OPT_DIR}"
mkdir -p "${DATA_DIR}" "${RUN_DIR}" "${LOG_DIR}"
chmod 0700 "${DATA_DIR}" "${LOG_DIR}"
chmod 0755 "${RUN_DIR}"

echo "[3/7] Preparing Tether Linux Daemon, CLI, and PAM module..."
if [[ -n "${PREBUILT_DIR}" ]]; then
    # Release installs consume self-contained, CI-produced artifacts and do not require
    # the .NET SDK or a native compiler on the target machine.
    cp -a "${PREBUILT_DIR}/daemon" "${BUILD_DIR}/daemon"
    cp -a "${PREBUILT_DIR}/cli" "${BUILD_DIR}/cli"
    install -m 0644 "${PREBUILT_DIR}/pam_tether.so" "${BUILD_DIR}/pam_tether.so"
else
    dotnet publish "${REPO_ROOT}/services/communication-service/Tether.LinuxDaemon/Tether.LinuxDaemon.csproj" \
        -c Release -r "${RUNTIME_ID}" --self-contained true -o "${BUILD_DIR}/daemon" --nologo -v q
    dotnet publish "${REPO_ROOT}/tools/tetherctl/Tether.Cli.csproj" \
        -c Release -r "${RUNTIME_ID}" --self-contained true -o "${BUILD_DIR}/cli" --nologo -v q

    echo "[4/7] Compiling native PAM module..."
    make -C "${REPO_ROOT}/services/pam-tether" clean >/dev/null
    make -C "${REPO_ROOT}/services/pam-tether" pam_tether.so >/dev/null
    [[ -s "${REPO_ROOT}/services/pam-tether/pam_tether.so" ]] || { echo "[ERROR] Native PAM module build did not produce pam_tether.so."; exit 1; }
    install -m 0644 "${REPO_ROOT}/services/pam-tether/pam_tether.so" "${BUILD_DIR}/pam_tether.so"
fi

# Verify the release apphosts before stopping or replacing the installed service.
[[ -x "${BUILD_DIR}/daemon/Tether.LinuxDaemon" ]] || { echo "[ERROR] Daemon publish did not produce an executable apphost."; exit 1; }
[[ -x "${BUILD_DIR}/cli/tetherctl" ]] || { echo "[ERROR] CLI publish did not produce an executable apphost."; exit 1; }
[[ -s "${BUILD_DIR}/pam_tether.so" ]] || { echo "[ERROR] PAM module is missing from the build output."; exit 1; }

# Prepare complete replacement directories on the target filesystem before stopping
# the service. Replacing directories instead of overlay-copying prevents stale vulnerable DLLs.
rm -rf -- "${OPT_DIR}/daemon.next" "${OPT_DIR}/cli.next" "${PREVIOUS_DAEMON}" "${PREVIOUS_CLI}"
cp -a "${BUILD_DIR}/daemon" "${OPT_DIR}/daemon.next"
cp -a "${BUILD_DIR}/cli" "${OPT_DIR}/cli.next"

# Snapshot files that the installer mutates so a failed service start can be rolled back.
for pam_name in gdm-password sddm lightdm; do
    if [[ -f "/etc/pam.d/${pam_name}" ]]; then
        cp -a "/etc/pam.d/${pam_name}" "${PAM_STACK_BACKUP}/${pam_name}"
    else
        touch "${PAM_STACK_BACKUP}/${pam_name}.was-absent"
    fi
done
if [[ -f "${PAM_DIR}/pam_tether.so" ]]; then
    cp -a "${PAM_DIR}/pam_tether.so" "${BUILD_DIR}/pam_tether.previous.so"
else
    touch "${BUILD_DIR}/pam_tether.was-absent"
fi
if [[ -f /etc/systemd/system/tether.service ]]; then
    cp -a /etc/systemd/system/tether.service "${BUILD_DIR}/tether.service.previous"
else
    touch "${BUILD_DIR}/tether.service.was-absent"
fi
if [[ -f /etc/udev/rules.d/99-tether-uinput.rules ]]; then
    cp -a /etc/udev/rules.d/99-tether-uinput.rules "${BUILD_DIR}/udev.previous"
else
    touch "${BUILD_DIR}/udev.was-absent"
fi

# Preserve the prior enabled/active state for transactional rollback.
if systemctl is-enabled --quiet tether.service; then
    SERVICE_WAS_ENABLED=1
fi

# Stop only after every build and snapshot has succeeded.
if systemctl is-active --quiet tether.service; then
    SERVICE_WAS_ACTIVE=1
    systemctl stop tether.service
fi

DEPLOYMENT_STARTED=1
if [[ -d "${OPT_DIR}/daemon" ]]; then mv "${OPT_DIR}/daemon" "${PREVIOUS_DAEMON}"; fi
if [[ -d "${OPT_DIR}/cli" ]]; then mv "${OPT_DIR}/cli" "${PREVIOUS_CLI}"; fi
mv "${OPT_DIR}/daemon.next" "${OPT_DIR}/daemon"
mv "${OPT_DIR}/cli.next" "${OPT_DIR}/cli"

ln -sf "${OPT_DIR}/daemon/Tether.LinuxDaemon" "${BIN_DIR}/tether-daemon"
ln -sf "${OPT_DIR}/cli/tetherctl" "${BIN_DIR}/tetherctl"
ln -sf "${OPT_DIR}/cli/tetherctl" "${BIN_DIR}/tether"

mkdir -p "${PAM_DIR}"
install -o root -g root -m 0755 "${BUILD_DIR}/pam_tether.so" "${PAM_DIR}/pam_tether.so"

# Safely configure PAM service files with backup, multi-DM support, and idempotency
configure_pam_service() {
    local pam_name="$1"
    local pam_file="/etc/pam.d/${pam_name}"
    local upstream_file="/usr/lib/pam.d/${pam_name}"
    local backup_file="${pam_file}.tether-orig"

    # If file doesn't exist in /etc/pam.d, check if upstream exists in /usr/lib/pam.d
    if [[ ! -f "${pam_file}" ]] && [[ -f "${upstream_file}" ]]; then
        echo "  Copying upstream ${upstream_file} to ${pam_file}..."
        cp "${upstream_file}" "${pam_file}"
    fi

    if [[ -f "${pam_file}" ]]; then
        if grep -q "pam_tether\.so" "${pam_file}"; then
            echo "  [INFO] pam_tether.so already configured in ${pam_file}."
        else
            echo "  Configuring ${pam_file} for mobile authentication..."
            # Save pristine backup only if not already saved
            if [[ ! -f "${backup_file}" ]]; then
                cp -p "${pam_file}" "${backup_file}"
            fi

# Determine PAM insertion point across Fedora/RHEL, Debian/Ubuntu, openSUSE, and Arch/Manjaro
            if grep -qE "auth.*substack.*(gdm-password-auth-substack|password-auth|system-auth)" "${pam_file}"; then
                sed -i '/auth.*substack.*\(gdm-password-auth-substack\|password-auth\|system-auth\)/i auth     sufficient    pam_tether.so' "${pam_file}"
            elif grep -qE "@include.*common-auth" "${pam_file}"; then
                sed -i '/@include.*common-auth/i auth     sufficient    pam_tether.so' "${pam_file}"
            elif grep -qE "^auth[[:space:]]+include[[:space:]]+(common-auth|system-login|system-local-login)" "${pam_file}"; then
                sed -i -E '/^auth[[:space:]]+include[[:space:]]+(common-auth|system-login|system-local-login)/i auth     sufficient    pam_tether.so' "${pam_file}"
            elif grep -qE "auth.*pam_unix\.so" "${pam_file}"; then
                sed -i '/auth.*pam_unix\.so/i auth     sufficient    pam_tether.so' "${pam_file}"
            else
                sed -i '1i auth     sufficient    pam_tether.so' "${pam_file}"
            fi
            echo "  Successfully configured ${pam_file}."
        fi
    fi
}

# Configure known display managers (GDM, SDDM, LightDM)
configure_pam_service "gdm-password"
configure_pam_service "sddm"
configure_pam_service "lightdm"

# Configure SELinux policy if SELinux is active
if command -v semodule >/dev/null 2>&1 && command -v selinuxenabled >/dev/null 2>&1 && selinuxenabled; then
    echo "  Configuring SELinux policy for PAM unlock..."
    if command -v checkmodule >/dev/null 2>&1 && command -v semodule_package >/dev/null 2>&1; then
        SELINUX_TMP=$(mktemp -d /tmp/tether_selinux.XXXXXX)
        checkmodule -M -m -o "${SELINUX_TMP}/tether_pam.mod" "${REPO_ROOT}/installer/linux/selinux/tether_pam.te" >/dev/null 2>&1 || true
        if [[ -f "${SELINUX_TMP}/tether_pam.mod" ]]; then
            semodule_package -o "${SELINUX_TMP}/tether_pam.pp" -m "${SELINUX_TMP}/tether_pam.mod" >/dev/null 2>&1 || true
            if [[ -f "${SELINUX_TMP}/tether_pam.pp" ]]; then
                semodule -i "${SELINUX_TMP}/tether_pam.pp" >/dev/null 2>&1 || true
                echo "  SELinux tether_pam policy module loaded."
            fi
        fi
        rm -rf "${SELINUX_TMP}"
    else
        echo "  [WARN] SELinux is active, but checkmodule/semodule_package are not installed; skipping custom policy compilation."
    fi
    if command -v restorecon >/dev/null 2>&1; then
        restorecon -RF "${OPT_DIR}" "${BIN_DIR}/tether-daemon" "${BIN_DIR}/tetherctl" "${BIN_DIR}/tether" "${PAM_DIR}/pam_tether.so" "${DATA_DIR}" "${RUN_DIR}" >/dev/null 2>&1 || true
    fi
fi

echo "[5/7] Configuring dedicated udev rules for synthetic input..."
cat << 'EOF' > /etc/udev/rules.d/99-tether-uinput.rules
KERNEL=="uinput", MODE="0660", GROUP="tether"
EOF
udevadm control --reload-rules >/dev/null 2>&1 || true
udevadm trigger --name-match=uinput >/dev/null 2>&1 || true


echo "[6/7] Installing systemd service..."
cp -f "${REPO_ROOT}/services/communication-service/Tether.LinuxDaemon/systemd/tether.service" /etc/systemd/system/tether.service

systemctl daemon-reload
systemctl enable --now tether.service

# Do not report success merely because systemd accepted the start job. Require the
# daemon to remain active through a short stabilization window; the EXIT trap restores
# the previous installation if it fails to reach a running state.
for attempt in {1..10}; do
    if systemctl is-active --quiet tether.service; then
        break
    fi
    sleep 1
done
systemctl is-active --quiet tether.service || {
    echo "[ERROR] Tether daemon did not become active; rolling back."
    exit 1
}

# Install tether-greeter visual login helper
if [[ -f "${REPO_ROOT}/tools/tether-greeter/tether-greeter" ]]; then
    cp -f "${REPO_ROOT}/tools/tether-greeter/tether-greeter" "${BIN_DIR}/tether-greeter"
    chmod 0755 "${BIN_DIR}/tether-greeter"
    mkdir -p /usr/share/applications
    cat << 'EOF' > /usr/share/applications/tether-greeter.desktop
[Desktop Entry]
Name=Tether Greeter
Comment=Tether Mobile Authentication Helper
Exec=/usr/local/bin/tether-greeter
Icon=system-lock-screen
Terminal=false
Type=Application
Categories=Utility;Security;System;
EOF
    chmod 0644 /usr/share/applications/tether-greeter.desktop
    echo "  Installed tether-greeter helper and desktop launcher."
fi


echo "[7/7] Configuring firewall..."
if command -v firewall-cmd >/dev/null 2>&1 && systemctl is-active --quiet firewalld; then
    firewall-cmd --permanent --add-port=37123/tcp >/dev/null 2>&1 || true
    firewall-cmd --permanent --add-port=37124/tcp >/dev/null 2>&1 || true
    firewall-cmd --permanent --add-port=37124/udp >/dev/null 2>&1 || true
    firewall-cmd --permanent --add-port=5353/udp >/dev/null 2>&1 || true
    firewall-cmd --reload >/dev/null 2>&1 || true
    echo "  firewalld rules configured."
elif command -v ufw >/dev/null 2>&1 && ufw status | grep -q "Status: active"; then
    ufw allow 37123/tcp >/dev/null 2>&1 || true
    ufw allow 37124/tcp >/dev/null 2>&1 || true
    ufw allow 37124/udp >/dev/null 2>&1 || true
    ufw allow 5353/udp >/dev/null 2>&1 || true
    echo "  ufw rules configured."
fi

# Commit the installation only after all required post-start configuration is complete.
INSTALL_SUCCEEDED=1
rm -rf -- "${PREVIOUS_DAEMON}" "${PREVIOUS_CLI}"

echo ""
echo "=== Tether Linux Successfully Installed and Started! ==="
echo "Check daemon status:   tether status"
echo "View daemon logs:      tether logs -f"
echo "CLI utility:           tetherctl --help"
