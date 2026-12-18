#!/usr/bin/env bash
set -euo pipefail

# Tether Linux Development Build Script (Linux equivalent of build_debug.bat)
# Builds:
#   1. Tether.LinuxDaemon (Debug + TETHER_DEV_BUILD)
#   2. tetherctl CLI (Debug + TETHER_DEV_BUILD)
#   3. pam_tether.so (native PAM module)
#   4. Optionally: Android Debug APK (normalDebug -> Tether_debug_<commit>.apk)

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
# shellcheck source=lib_tether_linux.sh
source "${SCRIPT_DIR}/lib_tether_linux.sh"

SKIP_ANDROID=0
for arg in "$@"; do
    case "${arg}" in
        --skip-android) SKIP_ANDROID=1 ;;
        -h|--help)
            echo "Usage: $0 [--skip-android]"
            exit 0
            ;;
        *)
            echo "[ERROR] Unknown argument: ${arg}" >&2
            exit 1
            ;;
    esac
done

RUNTIME_ID="$(tether_detect_runtime_id)" || { echo "[ERROR] Unsupported Linux architecture: $(uname -m)"; exit 1; }
COMMIT_HASH="$(git -C "${REPO_ROOT}" rev-parse --short=7 HEAD 2>/dev/null || echo "unknown")"
BUNDLE_DIR="${REPO_ROOT}/dist/linux-dev-${RUNTIME_ID}-${COMMIT_HASH}"

echo "============================================================================"
echo "  Tether Linux - Development Build (TETHER_DEV_BUILD)"
echo "============================================================================"
echo "  Architecture: ${RUNTIME_ID}"
echo "  Commit:       ${COMMIT_HASH}"
echo "  Output Dir:   ${BUNDLE_DIR}"
echo ""

echo "[1/4] Validating Linux build prerequisites..."
command -v dotnet >/dev/null 2>&1 || { echo "[ERROR] .NET 10 SDK is required."; exit 1; }
dotnet --list-sdks | grep -Eq '^10\.' || { echo "[ERROR] .NET 10 SDK is required."; exit 1; }
command -v gcc >/dev/null 2>&1 || { echo "[ERROR] gcc is required to compile PAM."; exit 1; }
command -v make >/dev/null 2>&1 || { echo "[ERROR] make is required to compile PAM."; exit 1; }
[[ -f /usr/include/security/pam_modules.h ]] || {
    echo "[ERROR] PAM development headers missing (/usr/include/security/pam_modules.h). Install pam-devel or libpam0g-dev."
    exit 1
}

echo "[2/4] Building Tether.LinuxDaemon & tetherctl (Debug + TETHER_DEV_BUILD)..."
rm -rf -- "${BUNDLE_DIR}"
mkdir -p "${BUNDLE_DIR}/daemon" "${BUNDLE_DIR}/cli"

dotnet publish "${REPO_ROOT}/services/communication-service/Tether.LinuxDaemon/Tether.LinuxDaemon.csproj" \
    -c Debug -p:TetherDevBuild=true -r "${RUNTIME_ID}" --self-contained true \
    -o "${BUNDLE_DIR}/daemon" --nologo -v q

dotnet publish "${REPO_ROOT}/tools/tetherctl/Tether.Cli.csproj" \
    -c Debug -p:TetherDevBuild=true -r "${RUNTIME_ID}" --self-contained true \
    -o "${BUNDLE_DIR}/cli" --nologo -v q

[[ -x "${BUNDLE_DIR}/daemon/Tether.LinuxDaemon" ]] || { echo "[ERROR] Daemon dev build missing executable."; exit 1; }
[[ -x "${BUNDLE_DIR}/cli/tetherctl" ]] || { echo "[ERROR] CLI dev build missing executable."; exit 1; }

DAEMON_PROFILE="$("${BUNDLE_DIR}/daemon/Tether.LinuxDaemon" --print-profile)"
if [[ "${DAEMON_PROFILE}" != "development" ]]; then
    echo "[ERROR] Built daemon reported unexpected profile '${DAEMON_PROFILE}' (expected 'development')."
    exit 1
fi

echo "[3/4] Compiling native pam_tether.so..."
make -C "${REPO_ROOT}/services/pam-tether" clean >/dev/null
make -C "${REPO_ROOT}/services/pam-tether" pam_tether.so >/dev/null
[[ -s "${REPO_ROOT}/services/pam-tether/pam_tether.so" ]] || { echo "[ERROR] pam_tether.so build failed."; exit 1; }
install -m 0644 "${REPO_ROOT}/services/pam-tether/pam_tether.so" "${BUNDLE_DIR}/pam_tether.so"

printf 'development\n' > "${BUNDLE_DIR}/BUILD_PROFILE"
printf '%s\n' "${RUNTIME_ID}" > "${BUNDLE_DIR}/RUNTIME_ID"
printf '%s\n' "${COMMIT_HASH}" > "${BUNDLE_DIR}/COMMIT_HASH"
date -u +"%Y-%m-%dT%H:%M:%SZ" > "${BUNDLE_DIR}/BUILD_TIMESTAMP_UTC"
cp -f "${SCRIPT_DIR}/install_dev.sh" "${SCRIPT_DIR}/uninstall.sh" "${SCRIPT_DIR}/lib_tether_linux.sh" "${BUNDLE_DIR}/"
cp -f "${REPO_ROOT}/services/communication-service/Tether.LinuxDaemon/systemd/tether.service" "${BUNDLE_DIR}/tether.service"
cp -f "${REPO_ROOT}/tools/tether-greeter/tether-greeter" "${BUNDLE_DIR}/tether-greeter"
chmod +x "${BUNDLE_DIR}/install_dev.sh" "${BUNDLE_DIR}/uninstall.sh" "${BUNDLE_DIR}/tether-greeter"
mkdir -p "${BUNDLE_DIR}/selinux"
cp -a "${REPO_ROOT}/installer/linux/selinux/." "${BUNDLE_DIR}/selinux/"

(cd "${BUNDLE_DIR}" && { find daemon cli selinux -type f; printf '%s\n' BUILD_PROFILE RUNTIME_ID COMMIT_HASH BUILD_TIMESTAMP_UTC install_dev.sh uninstall.sh lib_tether_linux.sh pam_tether.so tether.service tether-greeter; } | sort | xargs -d '\n' sha256sum > SHA256SUMS)

echo "[4/4] Android Debug APK..."
if [[ "${SKIP_ANDROID}" -eq 1 ]]; then
    echo "  [SKIP] Android build skipped (--skip-android)."
else
    ANDROID_DIR="${REPO_ROOT}/apps/android-companion"
    if [[ -z "${JAVA_HOME:-}" ]]; then
        for jbr_candidate in \
            "${HOME}/.local/share/apps/android-studio/jbr" \
            "/usr/lib/jvm/java-25-openjdk" \
            "/usr/lib/jvm/java-21-openjdk"; do
            if [[ -x "${jbr_candidate}/bin/javac" ]]; then
                export JAVA_HOME="${jbr_candidate}"
                break
            fi
        done
    fi
    if [[ -z "${JAVA_HOME:-}" || ! -x "${JAVA_HOME}/bin/javac" ]]; then
        echo "  [WARN] No JDK with javac found (set JAVA_HOME). Skipping Android Debug APK."
    else
        (cd "${ANDROID_DIR}" && ./gradlew :app:assembleNormalDebug --no-daemon)
        BUILT_APK="${ANDROID_DIR}/app/build/outputs/apk/normal/debug/app-normal-debug.apk"
        if [[ -f "${BUILT_APK}" ]]; then
            FINAL_APK="${REPO_ROOT}/Tether_debug_${COMMIT_HASH}.apk"
            cp -f "${BUILT_APK}" "${FINAL_APK}"
            cp -f "${BUILT_APK}" "${BUNDLE_DIR}/Tether_debug_${COMMIT_HASH}.apk"
            echo "  Android Debug APK: ${FINAL_APK}"
        else
            echo "[ERROR] Expected debug APK not found at ${BUILT_APK}."
            exit 1
        fi
    fi
fi

echo ""
echo "============================================================================"
echo "  DEVELOPMENT BUILD COMPLETE"
echo "============================================================================"
echo "  Bundle:   ${BUNDLE_DIR}"
echo "  Profile:  development (TETHER_DEV_BUILD)"
echo "  Install:  sudo ${SCRIPT_DIR}/install_dev.sh ${BUNDLE_DIR}"
echo "============================================================================"
