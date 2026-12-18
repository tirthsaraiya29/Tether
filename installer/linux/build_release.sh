#!/usr/bin/env bash
set -euo pipefail

# Tether Linux Production Release Builder
# Produces a self-contained, verified production bundle (no TETHER_DEV_BUILD).

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
# shellcheck source=lib_tether_linux.sh
source "${SCRIPT_DIR}/lib_tether_linux.sh"

RUNTIME_ID="$(tether_detect_runtime_id)" || { echo "[ERROR] Unsupported Linux architecture: $(uname -m)"; exit 1; }
VERSION="$(tr -d '[:space:]' < "${REPO_ROOT}/.version" 2>/dev/null || echo "2.0.0")"
VERSION="${VERSION#v}"
BUNDLE_DIR="${REPO_ROOT}/dist/linux-release-${RUNTIME_ID}-${VERSION}"
ARTIFACTS_DIR="$(mktemp -d /tmp/tether-rel-artifacts.XXXXXX)"
trap 'rm -rf -- "${ARTIFACTS_DIR}"' EXIT

echo "============================================================================"
echo "  Tether Linux - Production Release Build (v${VERSION}, ${RUNTIME_ID})"
echo "============================================================================"

command -v dotnet >/dev/null 2>&1 || { echo "[ERROR] .NET 10 SDK is required."; exit 1; }
dotnet --list-sdks | grep -Eq '^10\.' || { echo "[ERROR] .NET 10 SDK is required."; exit 1; }
command -v gcc >/dev/null 2>&1 || { echo "[ERROR] gcc is required."; exit 1; }
command -v make >/dev/null 2>&1 || { echo "[ERROR] make is required."; exit 1; }
[[ -f /usr/include/security/pam_modules.h ]] || { echo "[ERROR] PAM development headers missing."; exit 1; }

rm -rf -- "${BUNDLE_DIR}"
mkdir -p "${BUNDLE_DIR}/daemon" "${BUNDLE_DIR}/cli"

echo "[1/3] Publishing Tether.LinuxDaemon & tetherctl (Release, Production)..."
dotnet publish "${REPO_ROOT}/services/communication-service/Tether.LinuxDaemon/Tether.LinuxDaemon.csproj" \
    -c Release -r "${RUNTIME_ID}" --self-contained true --artifacts-path "${ARTIFACTS_DIR}" \
    -o "${BUNDLE_DIR}/daemon" --nologo -v q

dotnet publish "${REPO_ROOT}/tools/tetherctl/Tether.Cli.csproj" \
    -c Release -r "${RUNTIME_ID}" --self-contained true --artifacts-path "${ARTIFACTS_DIR}" \
    -o "${BUNDLE_DIR}/cli" --nologo -v q

[[ -x "${BUNDLE_DIR}/daemon/Tether.LinuxDaemon" ]] || { echo "[ERROR] Production daemon build missing executable."; exit 1; }
[[ -x "${BUNDLE_DIR}/cli/tetherctl" ]] || { echo "[ERROR] Production CLI build missing executable."; exit 1; }

DAEMON_PROFILE="$("${BUNDLE_DIR}/daemon/Tether.LinuxDaemon" --print-profile)"
if [[ "${DAEMON_PROFILE}" != "production" ]]; then
    echo "[ERROR] Production build reported unexpected profile '${DAEMON_PROFILE}'!"
    exit 1
fi

echo "[2/3] Compiling native pam_tether.so..."
make -C "${REPO_ROOT}/services/pam-tether" clean >/dev/null
make -C "${REPO_ROOT}/services/pam-tether" pam_tether.so >/dev/null
[[ -s "${REPO_ROOT}/services/pam-tether/pam_tether.so" ]] || { echo "[ERROR] pam_tether.so build failed."; exit 1; }
install -m 0644 "${REPO_ROOT}/services/pam-tether/pam_tether.so" "${BUNDLE_DIR}/pam_tether.so"

echo "[3/3] Staging release manifest and installer scripts..."
printf 'production\n' > "${BUNDLE_DIR}/BUILD_PROFILE"
printf '%s\n' "${RUNTIME_ID}" > "${BUNDLE_DIR}/RUNTIME_ID"
printf '%s\n' "${VERSION}" > "${BUNDLE_DIR}/VERSION"
cp -f "${SCRIPT_DIR}/install.sh" "${SCRIPT_DIR}/uninstall.sh" "${SCRIPT_DIR}/lib_tether_linux.sh" "${BUNDLE_DIR}/"
cp -f "${REPO_ROOT}/services/communication-service/Tether.LinuxDaemon/systemd/tether.service" "${BUNDLE_DIR}/tether.service"
cp -f "${REPO_ROOT}/tools/tether-greeter/tether-greeter" "${BUNDLE_DIR}/tether-greeter"
chmod +x "${BUNDLE_DIR}/install.sh" "${BUNDLE_DIR}/uninstall.sh" "${BUNDLE_DIR}/tether-greeter"
mkdir -p "${BUNDLE_DIR}/selinux"
cp -a "${REPO_ROOT}/installer/linux/selinux/." "${BUNDLE_DIR}/selinux/"

(cd "${BUNDLE_DIR}" && { find daemon cli selinux -type f; printf '%s\n' BUILD_PROFILE RUNTIME_ID VERSION install.sh uninstall.sh lib_tether_linux.sh pam_tether.so tether.service tether-greeter; } | sort | xargs -d '\n' sha256sum > SHA256SUMS)

echo ""
echo "============================================================================"
echo "  PRODUCTION RELEASE BUILD COMPLETE"
echo "============================================================================"
echo "  Bundle:   ${BUNDLE_DIR}"
echo "  Profile:  production"
echo "  Install:  sudo TETHER_PREBUILT_DIR=\"${BUNDLE_DIR}\" ${SCRIPT_DIR}/install.sh"
echo "============================================================================"
