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

OPT_DIR="/opt/tether"
BIN_DIR="/usr/local/bin"
DATA_DIR="/var/lib/tether-dev"
RUN_DIR="/run/tether-dev"
LOG_DIR="/var/log/tether-dev"
ETC_DIR="/etc/tether"

DEV_BUILD_DIR="$(mktemp -d /tmp/tether-dev-install.XXXXXX)"
chmod 0700 "${DEV_BUILD_DIR}"
DEV_DEPLOY_STARTED=0
DEV_INSTALL_SUCCEEDED=0
DEV_SERVICE_WAS_ACTIVE=0
DEV_SERVICE_WAS_ENABLED=0
cp -a "${BUNDLE_DIR}/pam_tether.so" "${DEV_BUILD_DIR}/pam_tether.so"
mkdir -p "${DEV_BUILD_DIR}/pam-backup"
for pam_name in gdm-password sddm lightdm; do
    if [[ -f "/etc/pam.d/${pam_name}" ]]; then
        cp -a "/etc/pam.d/${pam_name}" "${DEV_BUILD_DIR}/pam-backup/${pam_name}"
    else
        touch "${DEV_BUILD_DIR}/pam-backup/${pam_name}.was-absent"
    fi
done
if [[ -d "${OPT_DIR}" ]]; then
    cp -a "${OPT_DIR}" "${DEV_BUILD_DIR}/opt.previous"
    touch "${DEV_BUILD_DIR}/opt.had"
fi
if [[ -f /etc/systemd/system/tether.service ]]; then
    cp -a /etc/systemd/system/tether.service "${DEV_BUILD_DIR}/service.previous"
    touch "${DEV_BUILD_DIR}/service.had"
fi
if systemctl is-enabled --quiet tether.service; then DEV_SERVICE_WAS_ENABLED=1; fi
if systemctl is-active --quiet tether.service; then DEV_SERVICE_WAS_ACTIVE=1; fi

rollback_dev_install() {
    local exit_code=$?
    trap - EXIT
    if [[ "${DEV_DEPLOY_STARTED}" -eq 1 && "${DEV_INSTALL_SUCCEEDED}" -eq 0 ]]; then
        echo "[ROLLBACK] Development installation did not complete; restoring previous state."
        systemctl stop tether.service >/dev/null 2>&1 || true
        if [[ -f "${DEV_BUILD_DIR}/opt.had" && -d "${DEV_BUILD_DIR}/opt.previous" ]]; then
            rm -rf -- "${OPT_DIR}"
            cp -a "${DEV_BUILD_DIR}/opt.previous" "${OPT_DIR}"
        else
            rm -rf -- "${OPT_DIR}"
            rm -f -- "${BIN_DIR}/tether-daemon" "${BIN_DIR}/tetherctl" "${BIN_DIR}/tether"
        fi
        for pam_name in gdm-password sddm lightdm; do
            if [[ -f "${DEV_BUILD_DIR}/pam-backup/${pam_name}" ]]; then
                cp -a "${DEV_BUILD_DIR}/pam-backup/${pam_name}" "/etc/pam.d/${pam_name}"
            elif [[ -f "${DEV_BUILD_DIR}/pam-backup/${pam_name}.was-absent" ]]; then
                rm -f -- "/etc/pam.d/${pam_name}"
            fi
        done
        if [[ -f "${DEV_BUILD_DIR}/service.had" ]]; then
            cp -a "${DEV_BUILD_DIR}/service.previous" /etc/systemd/system/tether.service
        else
            rm -f -- /etc/systemd/system/tether.service
        fi
        systemctl daemon-reload >/dev/null 2>&1 || true
        if [[ "${DEV_SERVICE_WAS_ENABLED}" -eq 1 ]]; then
            systemctl enable tether.service >/dev/null 2>&1 || true
        else
            systemctl disable tether.service >/dev/null 2>&1 || true
        fi
        if [[ "${DEV_SERVICE_WAS_ACTIVE}" -eq 1 ]]; then
            systemctl start tether.service >/dev/null 2>&1 || true
        fi
    fi
    rm -rf -- "${DEV_BUILD_DIR}"
    exit "${exit_code}"
}
trap rollback_dev_install EXIT

INSTALLED_PROFILE="$(tether_get_installed_profile)"
if [[ "${INSTALLED_PROFILE}" != "none" ]]; then
    echo "[2/6] Detected existing '${INSTALLED_PROFILE}' Tether installation — performing clean transition to development..."
    echo "      (Production trust store /var/lib/tether is preserved; dev will use /var/lib/tether-dev)"
    DEV_DEPLOY_STARTED=1
    tether_cleanup_installation --purge-dev
else
    echo "[2/6] No existing Tether installation detected."
fi

echo "[3/6] Installing development binaries, config, and PAM module..."
getent group tether >/dev/null 2>&1 || groupadd -r tether
mkdir -p "${OPT_DIR}" "${DATA_DIR}" "${RUN_DIR}" "${LOG_DIR}" "${ETC_DIR}"
chmod 0700 "${DATA_DIR}" "${LOG_DIR}"
chmod 0755 "${RUN_DIR}" "${ETC_DIR}"

DEV_DEPLOY_STARTED=1
rm -rf -- "${OPT_DIR}/daemon" "${OPT_DIR}/cli"
cp -a "${BUNDLE_DIR}/daemon" "${OPT_DIR}/daemon"
cp -a "${BUNDLE_DIR}/cli" "${OPT_DIR}/cli"
chown -R root:root "${OPT_DIR}/daemon" "${OPT_DIR}/cli"
chmod -R go-w "${OPT_DIR}/daemon" "${OPT_DIR}/cli"
cp -f "${BUNDLE_DIR}/BUILD_PROFILE" "${OPT_DIR}/BUILD_PROFILE"

ln -sf "${OPT_DIR}/daemon/Tether.LinuxDaemon" "${BIN_DIR}/tether-daemon"
ln -sf "${OPT_DIR}/cli/tetherctl" "${BIN_DIR}/tetherctl"
ln -sf "${OPT_DIR}/cli/tetherctl" "${BIN_DIR}/tether"

cat << 'EOF' > "${ETC_DIR}/tether.dev.conf"
{
  "dataDir": "/var/lib/tether-dev",
  "runDir": "/run/tether-dev",
  "logDir": "/var/log/tether-dev",
  "pamSocketPath": "/run/tether-dev/auth.sock",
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
    command -v checkmodule >/dev/null 2>&1 && command -v semodule_package >/dev/null 2>&1 || {
        echo "[ERROR] SELinux is active but checkmodule/semodule_package are unavailable." >&2; exit 1;
    }
    SELINUX_TMP=$(mktemp -d /tmp/tether_selinux.XXXXXX)
    checkmodule -M -m -o "${SELINUX_TMP}/tether_pam.mod" "${REPO_ROOT}/installer/linux/selinux/tether_pam.te" || { rm -rf "${SELINUX_TMP}"; echo "[ERROR] Failed to compile SELinux policy." >&2; exit 1; }
    if [[ -f "${REPO_ROOT}/installer/linux/selinux/tether_pam.fc" ]]; then
        semodule_package -o "${SELINUX_TMP}/tether_pam.pp" -m "${SELINUX_TMP}/tether_pam.mod" -f "${REPO_ROOT}/installer/linux/selinux/tether_pam.fc" || { rm -rf "${SELINUX_TMP}"; echo "[ERROR] Failed to package SELinux policy." >&2; exit 1; }
    else
        semodule_package -o "${SELINUX_TMP}/tether_pam.pp" -m "${SELINUX_TMP}/tether_pam.mod" || { rm -rf "${SELINUX_TMP}"; echo "[ERROR] Failed to package SELinux policy." >&2; exit 1; }
    fi
    semodule -i "${SELINUX_TMP}/tether_pam.pp" || { rm -rf "${SELINUX_TMP}"; echo "[ERROR] Failed to load SELinux policy." >&2; exit 1; }
    rm -rf "${SELINUX_TMP}"
    if command -v restorecon >/dev/null 2>&1; then
        restorecon -RF "${OPT_DIR}" "${BIN_DIR}/tether-daemon" "${BIN_DIR}/tetherctl" "${BIN_DIR}/tether" "${PAM_DIR}/pam_tether.so" "${DATA_DIR}" "${RUN_DIR}" "${LOG_DIR}" || { echo "[ERROR] restorecon failed." >&2; exit 1; }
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
sleep 3
systemctl is-active --quiet tether.service || {
    echo "[ERROR] Development daemon failed to start! Check: journalctl -u tether.service -n 50"
    exit 1
}

echo "[6/6] Configuring firewall..."
tether_configure_firewall add
DEV_INSTALL_SUCCEEDED=1

echo ""
echo "=== Tether Linux DEVELOPMENT Build Installed and Started! ==="
echo "  Profile:      development (TETHER_DEV_BUILD)"
echo "  Config:       ${ETC_DIR}/tether.dev.conf"
echo "  Trust Store:  ${DATA_DIR}/trust.dev.json"
echo "  Status:       tether status"
echo "  Logs:         tether logs -f"
echo "  Switch back:  sudo ${SCRIPT_DIR}/install.sh"
