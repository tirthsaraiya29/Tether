#!/usr/bin/env bash
set -euo pipefail

# Tether Linux Development Installer
# Safely transitions from an existing production (or previous dev) installation
# to a development installation with isolated /var/lib/tether-dev trust state.

echo "=== Tether Linux Development Installer (TETHER_DEV_BUILD) ==="

if [[ $EUID -ne 0 ]]; then
   echo "[ERROR] This installer must be run as root. Use: sudo ./install_dev.sh [DEV_BUNDLE_DIR]"
   exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
# shellcheck source=lib_tether_linux.sh
source "${SCRIPT_DIR}/lib_tether_linux.sh"

RUNTIME_ID="$(tether_detect_runtime_id)" || { echo "[ERROR] Unsupported Linux architecture: $(uname -m)"; exit 1; }
PAM_DIR="$(tether_detect_pam_dir)" || { echo "[ERROR] Could not locate system PAM module directory."; exit 1; }
command -v systemctl >/dev/null 2>&1 || { echo "[ERROR] systemd is required."; exit 1; }

BUNDLE_DIR="${1:-${TETHER_DEV_BUNDLE_DIR:-}}"
if [[ -z "${BUNDLE_DIR}" ]]; then
    # Auto-detect the newest dev bundle in dist/
    BUNDLE_DIR="$(ls -dt "${REPO_ROOT}/dist/linux-dev-${RUNTIME_ID}-"* 2>/dev/null | head -n1 || true)"
fi
if [[ -z "${BUNDLE_DIR}" || ! -d "${BUNDLE_DIR}" ]]; then
    echo "[ERROR] No development bundle found. Build one first with: ./installer/linux/build_dev.sh"
    exit 1
fi
BUNDLE_DIR="$(cd "${BUNDLE_DIR}" && pwd -P)"

echo "[1/6] Verifying development bundle integrity and profile..."
[[ -f "${BUNDLE_DIR}/RUNTIME_ID" ]] || { echo "[ERROR] Bundle missing RUNTIME_ID."; exit 1; }
[[ "$(tr -d '\r\n' < "${BUNDLE_DIR}/RUNTIME_ID")" == "${RUNTIME_ID}" ]] || {
    echo "[ERROR] Bundle architecture does not match host (${RUNTIME_ID})."; exit 1;
}
[[ -s "${BUNDLE_DIR}/SHA256SUMS" ]] || { echo "[ERROR] Bundle missing SHA256SUMS."; exit 1; }
(cd "${BUNDLE_DIR}" && sha256sum --check --status SHA256SUMS) || {
    echo "[ERROR] Development bundle SHA256 verification failed."; exit 1;
}
tether_verify_bundle_profile "${BUNDLE_DIR}" "development"

INSTALLED_PROFILE="$(tether_get_installed_profile)"
if [[ "${INSTALLED_PROFILE}" != "none" ]]; then
    echo "[2/6] Detected existing '${INSTALLED_PROFILE}' Tether installation — performing clean transition to development..."
    echo "      (Production trust store /var/lib/tether is preserved; dev will use /var/lib/tether-dev)"
    tether_cleanup_installation --purge-dev
else
    echo "[2/6] No existing Tether installation detected."
fi

OPT_DIR="/opt/tether"
BIN_DIR="/usr/local/bin"
DATA_DIR="/var/lib/tether-dev"
RUN_DIR="/run/tether"
LOG_DIR="/var/log/tether-dev"
ETC_DIR="/etc/tether"

echo "[3/6] Installing development binaries, config, and PAM module..."
getent group tether >/dev/null 2>&1 || groupadd -r tether
mkdir -p "${OPT_DIR}" "${DATA_DIR}" "${RUN_DIR}" "${LOG_DIR}" "${ETC_DIR}"
chmod 0700 "${DATA_DIR}" "${LOG_DIR}"
chmod 0755 "${RUN_DIR}" "${ETC_DIR}"

cp -a "${BUNDLE_DIR}/daemon" "${OPT_DIR}/daemon"
cp -a "${BUNDLE_DIR}/cli" "${OPT_DIR}/cli"
cp -f "${BUNDLE_DIR}/BUILD_PROFILE" "${OPT_DIR}/BUILD_PROFILE"

ln -sf "${OPT_DIR}/daemon/Tether.LinuxDaemon" "${BIN_DIR}/tether-daemon"
ln -sf "${OPT_DIR}/cli/tetherctl" "${BIN_DIR}/tetherctl"
ln -sf "${OPT_DIR}/cli/tetherctl" "${BIN_DIR}/tether"

cat << 'EOF' > "${ETC_DIR}/tether.dev.conf"
{
  "dataDir": "/var/lib/tether-dev",
  "runDir": "/run/tether",
  "logDir": "/var/log/tether-dev",
  "pamSocketPath": "/run/tether/auth.sock",
  "allowPairing": true,
  "allowDevelopmentPairing": true,
  "requireBiometrics": true,
  "autoStartSessionHelper": true
}
EOF
chmod 0640 "${ETC_DIR}/tether.dev.conf"

mkdir -p "${PAM_DIR}"
install -o root -g root -m 0755 "${BUNDLE_DIR}/pam_tether.so" "${PAM_DIR}/pam_tether.so"

echo "[4/6] Configuring PAM, SELinux, and udev..."
tether_configure_pam_service "gdm-password"
tether_configure_pam_service "sddm"
tether_configure_pam_service "lightdm"

if command -v semodule >/dev/null 2>&1 && command -v selinuxenabled >/dev/null 2>&1 && selinuxenabled; then
    if command -v checkmodule >/dev/null 2>&1 && command -v semodule_package >/dev/null 2>&1; then
        SELINUX_TMP=$(mktemp -d /tmp/tether_selinux.XXXXXX)
        checkmodule -M -m -o "${SELINUX_TMP}/tether_pam.mod" "${REPO_ROOT}/installer/linux/selinux/tether_pam.te" >/dev/null 2>&1 || true
        if [[ -f "${SELINUX_TMP}/tether_pam.mod" ]]; then
            semodule_package -o "${SELINUX_TMP}/tether_pam.pp" -m "${SELINUX_TMP}/tether_pam.mod" >/dev/null 2>&1 || true
            [[ -f "${SELINUX_TMP}/tether_pam.pp" ]] && semodule -i "${SELINUX_TMP}/tether_pam.pp" >/dev/null 2>&1 || true
        fi
        rm -rf "${SELINUX_TMP}"
    fi
    if command -v restorecon >/dev/null 2>&1; then
        restorecon -RF "${OPT_DIR}" "${BIN_DIR}/tether-daemon" "${BIN_DIR}/tetherctl" "${BIN_DIR}/tether" "${PAM_DIR}/pam_tether.so" "${DATA_DIR}" "${RUN_DIR}" >/dev/null 2>&1 || true
    fi
fi

cat << 'EOF' > /etc/udev/rules.d/99-tether-uinput.rules
KERNEL=="uinput", MODE="0660", GROUP="tether"
EOF
udevadm control --reload-rules >/dev/null 2>&1 || true
udevadm trigger --name-match=uinput >/dev/null 2>&1 || true

echo "[5/6] Installing and starting systemd service (tether.service)..."
cp -f "${REPO_ROOT}/services/communication-service/Tether.LinuxDaemon/systemd/tether.service" /etc/systemd/system/tether.service
systemctl daemon-reload
systemctl enable --now tether.service

for _ in {1..10}; do
    if systemctl is-active --quiet tether.service; then
        break
    fi
    sleep 1
done
systemctl is-active --quiet tether.service || {
    echo "[ERROR] Development daemon failed to start! Check: journalctl -u tether.service -n 50"
    exit 1
}

echo "[6/6] Configuring firewall..."
tether_configure_firewall add

echo ""
echo "=== Tether Linux DEVELOPMENT Build Installed and Started! ==="
echo "  Profile:      development (TETHER_DEV_BUILD)"
echo "  Config:       ${ETC_DIR}/tether.dev.conf"
echo "  Trust Store:  ${DATA_DIR}/trust.dev.json"
echo "  Status:       tether status"
echo "  Logs:         tether logs -f"
echo "  Switch back:  sudo ${SCRIPT_DIR}/install.sh"
