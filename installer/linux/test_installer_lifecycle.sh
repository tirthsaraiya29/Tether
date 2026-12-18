#!/usr/bin/env bash
set -euo pipefail

# Automated Test Suite for Tether Linux Installer, PAM Safety, and Profile Lifecycle
# Sources lib_tether_linux.sh directly so production and test logic never drift.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
# shellcheck source=lib_tether_linux.sh
source "${SCRIPT_DIR}/lib_tether_linux.sh"

echo "=== Testing Tether Linux Installer, PAM Safety & Lifecycle ==="

TEST_DIR="$(mktemp -d /tmp/tether_pam_test.XXXXXX)"
trap 'rm -rf -- "${TEST_DIR}"' EXIT

MOCK_ETC_PAM="${TEST_DIR}/etc/pam.d"
MOCK_USR_PAM="${TEST_DIR}/usr/lib/pam.d"
MOCK_PAM_SO="${TEST_DIR}/pam_tether.so"
mkdir -p "${MOCK_ETC_PAM}" "${MOCK_USR_PAM}"
printf 'ELF-MOCK-PAM\n' > "${MOCK_PAM_SO}"

export TETHER_ETC_PAM_DIR="${MOCK_ETC_PAM}"
export TETHER_USR_PAM_DIR="${MOCK_USR_PAM}"
export TETHER_PAM_MODULE_PATH="${MOCK_PAM_SO}"

# 1. Fedora-style upstream GDM file
cat << 'EOF' > "${MOCK_USR_PAM}/gdm-password"
auth     [success=done ignore=ignore default=bad] pam_selinux_permit.so
auth     substack      gdm-password-auth-substack
-auth    optional      pam_gnome_keyring.so
account  include       password-auth
password substack      gdm-password-auth-substack
session  include       password-auth
EOF

# 2. Existing SDDM file (Fedora/Arch style)
cat << 'EOF' > "${MOCK_ETC_PAM}/sddm"
auth     include       system-auth
account  include       system-auth
password include       system-auth
session  include       system-auth
EOF

# 3. Existing LightDM file (Debian/Ubuntu style with @include common-auth)
cat << 'EOF' > "${MOCK_ETC_PAM}/lightdm"
@include common-auth
@include common-account
@include common-session
EOF

# 4. Protected distro-managed files (must NEVER be modified)
cat << 'EOF' > "${MOCK_ETC_PAM}/system-auth"
auth     required      pam_env.so
auth     sufficient    pam_unix.so nullok
EOF
cat << 'EOF' > "${MOCK_ETC_PAM}/common-auth"
auth     [success=1 default=ignore] pam_unix.so nullok
EOF

echo "[Test 1] Configure PAM on Fedora/Debian/Arch mock files..."
tether_configure_pam_service "gdm-password"
tether_configure_pam_service "sddm"
tether_configure_pam_service "lightdm"

grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/gdm-password" || { echo "FAIL: gdm-password missing pam_tether.so"; exit 1; }
grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/sddm" || { echo "FAIL: sddm missing pam_tether.so"; exit 1; }
grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/lightdm" || { echo "FAIL: lightdm missing pam_tether.so"; exit 1; }
[[ -f "${MOCK_ETC_PAM}/gdm-password.tether-orig" ]] || { echo "FAIL: gdm-password.tether-orig missing"; exit 1; }
if grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/gdm-password.tether-orig"; then
    echo "FAIL: backup contaminated with pam_tether.so"; exit 1;
fi
echo "  -> Passed: Initial PAM configuration and pristine backups."

echo "[Test 2] Idempotency: repeated configure calls must not duplicate lines..."
tether_configure_pam_service "gdm-password"
tether_configure_pam_service "sddm"
tether_configure_pam_service "lightdm"
for svc in gdm-password sddm lightdm; do
    cnt="$(grep -c "pam_tether\.so" "${MOCK_ETC_PAM}/${svc}" || true)"
    [[ "${cnt}" -eq 1 ]] || { echo "FAIL: Duplicate pam_tether.so in ${svc} (count=${cnt})"; exit 1; }
done
echo "  -> Passed: Idempotency verified."

echo "[Test 3] Protected distribution PAM files must never be modified..."
if tether_configure_pam_service "system-auth" 2>/dev/null; then
    echo "FAIL: tether_configure_pam_service allowed modifying system-auth!"; exit 1;
fi
if tether_configure_pam_service "common-auth" 2>/dev/null; then
    echo "FAIL: tether_configure_pam_service allowed modifying common-auth!"; exit 1;
fi
if grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/system-auth" || grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/common-auth"; then
    echo "FAIL: Protected PAM file was modified!"; exit 1;
fi
echo "  -> Passed: Protected PAM files preserved."

echo "[Test 4] Symlinked PAM service preservation & restoration..."
ln -s "${MOCK_USR_PAM}/gdm-password" "${MOCK_ETC_PAM}/gdm-symlink-test"
tether_configure_pam_service "gdm-symlink-test"
grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/gdm-symlink-test" || { echo "FAIL: symlinked PAM file not configured"; exit 1; }
if grep -q "pam_tether\.so" "${MOCK_USR_PAM}/gdm-password"; then
    echo "FAIL: Upstream symlink target was mutated!"; exit 1;
fi
tether_restore_pam_service "gdm-symlink-test"
[[ -L "${MOCK_ETC_PAM}/gdm-symlink-test" ]] || { echo "FAIL: Original symlink was not restored!"; exit 1; }
echo "  -> Passed: Symlinked PAM service safely isolated and restored."

echo "[Test 5] Missing/malformed PAM configuration & missing pam_tether.so..."
: > "${MOCK_ETC_PAM}/empty-dm"
printf 'session required pam_unix.so\n' > "${MOCK_ETC_PAM}/no-auth-dm"
tether_configure_pam_service "empty-dm" 2>/dev/null || true
tether_configure_pam_service "no-auth-dm" 2>/dev/null || true
if grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/empty-dm" || grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/no-auth-dm"; then
    echo "FAIL: Malformed PAM file was modified!"; exit 1;
fi
TETHER_PAM_MODULE_PATH="${TEST_DIR}/missing_pam_tether.so"
if tether_configure_pam_service "nonexistent-dm" 2>/dev/null; then
    echo "FAIL: Should fail when pam_tether.so is missing!"; exit 1;
fi
export TETHER_PAM_MODULE_PATH="${MOCK_PAM_SO}"
echo "  -> Passed: Malformed/missing PAM & missing module handled safely."

echo "[Test 6] Pristine restoration, idempotent repeated cleanup, and fallback strip..."
tether_restore_all_pam_services
tether_restore_all_pam_services # idempotent second call
for svc in gdm-password sddm lightdm; do
    if grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/${svc}"; then
        echo "FAIL: pam_tether.so still present in ${svc}"; exit 1;
    fi
    [[ ! -f "${MOCK_ETC_PAM}/${svc}.tether-orig" ]] || { echo "FAIL: Backup not removed for ${svc}"; exit 1; }
done
grep -q "auth     include       system-auth" "${MOCK_ETC_PAM}/sddm" || { echo "FAIL: SDDM password fallback damaged"; exit 1; }
grep -q "@include common-auth" "${MOCK_ETC_PAM}/lightdm" || { echo "FAIL: LightDM password fallback damaged"; exit 1; }

cat << 'EOF' > "${MOCK_ETC_PAM}/sddm"
auth     sufficient    pam_tether.so
auth     include       system-auth
account  include       system-auth
EOF
tether_restore_pam_service "sddm"
! grep -q "pam_tether\.so" "${MOCK_ETC_PAM}/sddm" || { echo "FAIL: Fallback strip failed"; exit 1; }
grep -q "auth     include       system-auth" "${MOCK_ETC_PAM}/sddm" || { echo "FAIL: Content damaged during fallback strip"; exit 1; }
echo "  -> Passed: Restoration, idempotency, and password fallback verified."

echo "[Test 7] Bundle profile mismatch rejection..."
PROD_BUNDLE="${TEST_DIR}/bundle-prod"
DEV_BUNDLE="${TEST_DIR}/bundle-dev"
mkdir -p "${PROD_BUNDLE}" "${DEV_BUNDLE}"
printf 'production\n' > "${PROD_BUNDLE}/BUILD_PROFILE"
printf 'development\n' > "${DEV_BUNDLE}/BUILD_PROFILE"
tether_verify_bundle_profile "${PROD_BUNDLE}" "production"
tether_verify_bundle_profile "${DEV_BUNDLE}" "development"
if tether_verify_bundle_profile "${PROD_BUNDLE}" "development" 2>/dev/null; then
    echo "FAIL: Accepted production bundle as development!"; exit 1;
fi
if tether_verify_bundle_profile "${DEV_BUNDLE}" "production" 2>/dev/null; then
    echo "FAIL: Accepted development bundle as production!"; exit 1;
fi
echo "  -> Passed: Bundle profile verification enforced."

echo "[Test 8] systemd unit file verification..."
UNIT_FILE="${REPO_ROOT}/services/communication-service/Tether.LinuxDaemon/systemd/tether.service"
grep -q '^ExecStart=/usr/local/bin/tether-daemon$' "${UNIT_FILE}" || { echo "FAIL: Missing ExecStart"; exit 1; }
grep -q '^Restart=on-failure$' "${UNIT_FILE}" || { echo "FAIL: Missing Restart=on-failure"; exit 1; }
grep -q '/var/lib/tether-dev' "${UNIT_FILE}" || { echo "FAIL: Missing /var/lib/tether-dev in ReadWritePaths"; exit 1; }
grep -q '^RuntimeDirectory=tether$' "${UNIT_FILE}" || { echo "FAIL: Missing RuntimeDirectory=tether"; exit 1; }
grep -q '^NoNewPrivileges=true$' "${UNIT_FILE}" || { echo "FAIL: Missing NoNewPrivileges=true"; exit 1; }
if grep -q 'CAP_SYS_ADMIN\|CAP_DAC_OVERRIDE\|char-input' "${UNIT_FILE}"; then
    echo "FAIL: Service retains forbidden over-privileged capabilities/devices"; exit 1;
fi
if command -v systemd-analyze >/dev/null 2>&1; then
    # Isolate the unit search path from host unit files while keeping strict
    # syntax, unknown-key, and directive validation. On clean runners where the
    # daemon is not installed, only the exact missing-ExecStart warning is allowed.
    SYSTEMD_UNIT_DIR="$(mktemp -d "${TEST_DIR}/systemd-units.XXXXXX")"
    cp "${UNIT_FILE}" "${SYSTEMD_UNIT_DIR}/tether.service"
    VERIFY_STATUS=0
    VERIFY_OUTPUT="$(SYSTEMD_UNIT_PATH="${SYSTEMD_UNIT_DIR}:/usr/lib/systemd/system:/lib/systemd/system" \
        systemd-analyze verify "${SYSTEMD_UNIT_DIR}/tether.service" 2>&1)" || VERIFY_STATUS=$?
    EXPECTED_MISSING_EXEC="tether.service: Command /usr/local/bin/tether-daemon is not executable: No such file or directory"
    if [[ -x /usr/local/bin/tether-daemon ]]; then
        if [[ "${VERIFY_STATUS}" -ne 0 || -n "${VERIFY_OUTPUT}" ]]; then
            echo "FAIL: systemd-analyze verify failed: ${VERIFY_OUTPUT}" >&2
            exit 1
        fi
    else
        UNEXPECTED_LINES="$(printf '%s\n' "${VERIFY_OUTPUT}" | grep -Fvx "${EXPECTED_MISSING_EXEC}" || true)"
        if [[ -n "${UNEXPECTED_LINES}" ||
              ( "${VERIFY_STATUS}" -ne 0 && "${VERIFY_OUTPUT}" != "${EXPECTED_MISSING_EXEC}" ) ]]; then
            echo "FAIL: systemd-analyze verify failed: ${VERIFY_OUTPUT}" >&2
            exit 1
        fi
    fi
fi
echo "  -> Passed: systemd unit verified."

echo "[Test 9] PAM safety validator rejects pam_deny-only stacks and preserves 0644..."
DENY_ONLY="${MOCK_ETC_PAM}/deny-only-dm"
cat << 'EOF' > "${DENY_ONLY}"
auth     required      pam_deny.so
EOF
chmod 0600 "${DENY_ONLY}"
tether_configure_pam_service "deny-only-dm" 2>/dev/null || true
if grep -q "^[[:space:]]*auth.*pam_tether\.so" "${DENY_ONLY}"; then
    echo "FAIL: Configured pam_tether into a pam_deny-only stack"; exit 1;
fi
cat << 'EOF' > "${DENY_ONLY}"
auth     required      pam_unix.so
auth     required      pam_deny.so
account  include       common-account
EOF
chmod 0600 "${DENY_ONLY}"
tether_configure_pam_service "deny-only-dm"
[[ "$(stat -c '%a' "${DENY_ONLY}")" == "644" ]] || { echo "FAIL: PAM file mode was not normalized to 0644"; exit 1; }
if grep -qE '^[[:space:]]*#.*pam_tether\.so' "${DENY_ONLY}"; then
    : # commented references do not count as configured below
fi
cat << 'EOF' > "${MOCK_ETC_PAM}/commented-dm"
# auth sufficient pam_tether.so
auth     required      pam_unix.so
account  include       common-account
EOF
tether_configure_pam_service "commented-dm"
if [[ "$(grep -c '^[[:space:]]*auth.*pam_tether\.so' "${MOCK_ETC_PAM}/commented-dm")" -ne 1 ]]; then
    echo "FAIL: Commented pam_tether.so line was mistaken for an active entry"; exit 1;
fi
if command -v restorecon >/dev/null 2>&1; then
    grep -q 'tether_pam_apply_security_context' "${SCRIPT_DIR}/lib_tether_linux.sh" || { echo "FAIL: restorecon hook missing"; exit 1; }
fi
echo "  -> Passed: PAM validator, mode preservation, and commented-line handling verified."

echo "=== All Installer, PAM Safety & Lifecycle Tests Passed! ==="
