#!/usr/bin/env bash
# Shared Linux installation, PAM safety, and cleanup helpers for Tether.
# Sourced by install.sh, install_dev.sh, uninstall.sh, and test_installer_lifecycle.sh.

tether_detect_runtime_id() {
    case "$(uname -m)" in
        x86_64|amd64) echo "linux-x64" ;;
        aarch64|arm64) echo "linux-arm64" ;;
        *) return 1 ;;
    esac
}

tether_detect_distro() {
    if [[ -r /etc/os-release ]]; then
        # shellcheck disable=SC1091
        . /etc/os-release
        echo "${ID:-unknown}"
    else
        echo "unknown"
    fi
}

tether_detect_pam_dir() {
    local pam_multiarch
    pam_multiarch="$(gcc -print-multiarch 2>/dev/null || true)"
    local candidate
    for candidate in \
        "/usr/lib64/security" \
        "/usr/lib/${pam_multiarch}/security" \
        "/lib/${pam_multiarch}/security" \
        "/usr/lib/x86_64-linux-gnu/security" \
        "/lib/x86_64-linux-gnu/security" \
        "/usr/lib/aarch64-linux-gnu/security" \
        "/lib/aarch64-linux-gnu/security" \
        "/usr/lib/security" \
        "/lib/security"; do
        if [[ -n "${candidate}" && -d "${candidate}" ]]; then
            echo "${candidate}"
            return 0
        fi
    done
    return 1
}

# List of shared distribution-managed PAM files that Tether must NEVER modify directly.
tether_is_protected_pam_file() {
    local pam_name="$1"
    case "${pam_name}" in
        system-auth|password-auth|common-auth|common-account|common-session|common-password|system-login|system-local-login|system-remote-login|other)
            return 0
            ;;
        *)
            return 1
            ;;
    esac
}

# Verify a PAM service file has at least one valid non-Tether auth fallback mechanism
# so adding pam_tether.so never leaves the system without password authentication.
tether_validate_pam_has_auth_fallback() {
    local pam_file="$1"
    [[ -f "${pam_file}" && -s "${pam_file}" ]] || return 1

    grep -Eq '^[[:space:]]*[-@]?auth[[:space:]]+|^[[:space:]]*@include[[:space:]]+common-auth' "${pam_file}" || return 1
    # Require a genuine non-Tether authentication fallback. A stack whose only
    # remaining module is pam_deny.so must be rejected to avoid login lockout.
    grep -Ev '^[[:space:]]*#|pam_tether\.so' "${pam_file}" | \
        grep -Eq '(substack|include|@include|pam_unix\.so|pam_sss\.so|pam_systemd_home\.so|pam_fprintd\.so|pam_faillock\.so|pam_env\.so)' || return 1
    return 0
}

tether_pam_apply_security_context() {
    local pam_file="$1"
    if command -v restorecon >/dev/null 2>&1; then
        restorecon -F "${pam_file}" >/dev/null 2>&1 || true
    fi
}

tether_pam_publish_staged() {
    local staged="$1"
    local target="$2"
    # Preserve target ownership/mode when possible, with PAM configs always 0644.
    if [[ -f "${target}" ]]; then
        chmod --reference="${target}" "${staged}" 2>/dev/null || chmod 0644 "${staged}"
        chown --reference="${target}" "${staged}" 2>/dev/null || true
    else
        chmod 0644 "${staged}"
        chown root:root "${staged}" 2>/dev/null || true
    fi
    chmod 0644 "${staged}"
    mv -f -T "${staged}" "${target}"
    tether_pam_apply_security_context "${target}"
}

# Resolve upstream PAM service template across Fedora/RHEL (/usr/lib/pam.d),
# openSUSE (/usr/etc/pam.d), and Debian/Arch (/etc/pam.d).
tether_find_upstream_pam_file() {
    local pam_name="$1"
    local usr_pam_dir="${TETHER_USR_PAM_DIR:-/usr/lib/pam.d}"
    local candidate
    for candidate in "${usr_pam_dir}/${pam_name}" "/usr/etc/pam.d/${pam_name}"; do
        if [[ -f "${candidate}" ]]; then
            echo "${candidate}"
            return 0
        fi
    done
    return 1
}

# Configure a single PAM display-manager service safely.
# Respects TETHER_ETC_PAM_DIR, TETHER_USR_PAM_DIR, and TETHER_PAM_MODULE_PATH for testing.
tether_configure_pam_service() {
    local pam_name="$1"
    local etc_pam_dir="${TETHER_ETC_PAM_DIR:-/etc/pam.d}"
    local pam_file="${etc_pam_dir}/${pam_name}"
    local backup_file="${pam_file}.tether-orig"
    local symlink_record="${pam_file}.tether-orig-symlink"

    if tether_is_protected_pam_file "${pam_name}"; then
        echo "[ERROR] Refusing to modify protected distribution PAM file: ${pam_name}" >&2
        return 1
    fi

    # Verify pam_tether.so exists on disk before referencing it in PAM config.
    if [[ -n "${TETHER_PAM_MODULE_PATH:-}" ]]; then
        if [[ ! -s "${TETHER_PAM_MODULE_PATH}" ]]; then
            echo "[ERROR] PAM module missing at ${TETHER_PAM_MODULE_PATH}; refusing to edit ${pam_file}." >&2
            return 1
        fi
    elif [[ -n "${PAM_DIR:-}" && ! -s "${PAM_DIR}/pam_tether.so" ]]; then
        echo "[ERROR] PAM module missing at ${PAM_DIR}/pam_tether.so; refusing to edit ${pam_file}." >&2
        return 1
    fi

    # Handle symlinks safely: never mutate the symlink target (which may be distro-managed).
    if [[ -L "${pam_file}" ]]; then
        local target
        target="$(readlink "${pam_file}")"
        local resolved
        resolved="$(readlink -f "${pam_file}" 2>/dev/null || true)"
        if [[ -z "${resolved}" || ! -f "${resolved}" ]]; then
            echo "  [WARN] Skipping ${pam_file}: broken symlink (${target})."
            return 0
        fi
        if [[ ! -f "${symlink_record}" ]]; then
            printf '%s\n' "${target}" > "${symlink_record}"
        fi
        local tmp_copy
        tmp_copy="$(mktemp "${pam_file}.tether-tmp.XXXXXX")"
        cp -p "${resolved}" "${tmp_copy}"
        tether_pam_publish_staged "${tmp_copy}" "${pam_file}"
    elif [[ ! -f "${pam_file}" ]]; then
        local upstream_file
        if upstream_file="$(tether_find_upstream_pam_file "${pam_name}")"; then
            echo "  Copying upstream ${upstream_file} to ${pam_file}..."
            cp -p "${upstream_file}" "${pam_file}"
            chmod 0644 "${pam_file}"
        else
            return 0
        fi
    fi

    if [[ ! -f "${pam_file}" ]]; then
        return 0
    fi

    if grep -Eq '^[[:space:]]*[^#].*pam_tether\.so' "${pam_file}"; then
        echo "  [INFO] pam_tether.so already configured in ${pam_file}."
        return 0
    fi

    if ! tether_validate_pam_has_auth_fallback "${pam_file}"; then
        echo "  [WARN] Skipping ${pam_file}: missing recognized auth/password fallback stack (refusing unsafe PAM edit)." >&2
        return 0
    fi

    echo "  Configuring ${pam_file} for mobile authentication..."
    if [[ ! -f "${backup_file}" ]]; then
        cp -p "${pam_file}" "${backup_file}"
    fi

    local staged
    staged="$(mktemp "${pam_file}.tether-tmp.XXXXXX")"
    cp -p "${pam_file}" "${staged}"

    if grep -qE "auth.*substack.*(gdm-password-auth-substack|password-auth|system-auth)" "${staged}"; then
        sed -i '/auth.*substack.*\(gdm-password-auth-substack\|password-auth\|system-auth\)/i auth     sufficient    pam_tether.so' "${staged}"
    elif grep -qE "@include.*common-auth" "${staged}"; then
        sed -i '/@include.*common-auth/i auth     sufficient    pam_tether.so' "${staged}"
    elif grep -qE "^auth[[:space:]]+include[[:space:]]+(common-auth|system-login|system-local-login|system-auth|password-auth)" "${staged}"; then
        sed -i -E '/^auth[[:space:]]+include[[:space:]]+(common-auth|system-login|system-local-login|system-auth|password-auth)/i auth     sufficient    pam_tether.so' "${staged}"
    elif grep -qE "auth.*pam_unix\.so" "${staged}"; then
        sed -i '/auth.*pam_unix\.so/i auth     sufficient    pam_tether.so' "${staged}"
    else
        rm -f "${staged}"
        echo "  [WARN] Skipping ${pam_file}: no safe insertion point found." >&2
        return 0
    fi

    if ! grep -q "pam_tether\.so" "${staged}" || ! tether_validate_pam_has_auth_fallback "${staged}"; then
        rm -f "${staged}"
        echo "[ERROR] Staged PAM validation failed for ${pam_file}; original file left untouched." >&2
        return 1
    fi

    tether_pam_publish_staged "${staged}" "${pam_file}"
    echo "  Successfully configured ${pam_file}."
}

# Idempotently restore a single PAM service file, removing only Tether entries/backups.
tether_restore_pam_service() {
    local pam_name="$1"
    local etc_pam_dir="${TETHER_ETC_PAM_DIR:-/etc/pam.d}"
    local pam_file="${etc_pam_dir}/${pam_name}"
    local backup_file="${pam_file}.tether-orig"
    local symlink_record="${pam_file}.tether-orig-symlink"

    if tether_is_protected_pam_file "${pam_name}"; then
        return 0
    fi

    if [[ -f "${symlink_record}" ]]; then
        local orig_target
        orig_target="$(tr -d '\r\n' < "${symlink_record}")"
        if [[ -n "${orig_target}" ]]; then
            echo "  Restoring original PAM symlink ${pam_file} -> ${orig_target}..."
            local tmplink="${pam_file}.tether-link.$$"
            rm -f "${tmplink}"
            ln -s "${orig_target}" "${tmplink}"
            mv -f -T "${tmplink}" "${pam_file}"
            rm -f "${backup_file}" "${symlink_record}"
            tether_pam_apply_security_context "${pam_file}"
            return 0
        fi
        rm -f "${symlink_record}"
    fi

    if [[ -f "${backup_file}" ]]; then
        # If the distro replaced the PAM file since our backup, do not overwrite its
        # newer security updates with the stale .tether-orig snapshot.
        if [[ -f "${pam_file}" ]] && [[ ! -L "${pam_file}" ]] && ! grep -Eq '^[[:space:]]*[^#].*pam_tether\.so' "${pam_file}"; then
            echo "  [INFO] ${pam_file} was replaced by the distribution; discarding stale backup."
            rm -f "${backup_file}"
        else
            echo "  Restoring pristine backup ${backup_file} -> ${pam_file}..."
            local restore_tmp
            restore_tmp="$(mktemp "${pam_file}.tether-tmp.XXXXXX")"
            cp -p "${backup_file}" "${restore_tmp}"
            tether_pam_publish_staged "${restore_tmp}" "${pam_file}"
            rm -f "${backup_file}"
        fi
    elif [[ -f "${pam_file}" ]] && [[ ! -L "${pam_file}" ]] && grep -Eq '^[[:space:]]*[^#].*pam_tether\.so' "${pam_file}"; then
        echo "  Cleaning pam_tether.so line from ${pam_file}..."
        local staged
        staged="$(mktemp "${pam_file}.tether-tmp.XXXXXX")"
        grep -v "pam_tether\.so" "${pam_file}" > "${staged}" || true
        if [[ ! -s "${staged}" ]]; then
            rm -f "${staged}"
            echo "[ERROR] Refusing to empty ${pam_file} during PAM cleanup." >&2
            return 1
        fi
        tether_pam_publish_staged "${staged}" "${pam_file}"
    fi
}

tether_restore_all_pam_services() {
    local pam_name
    for pam_name in gdm-password sddm lightdm; do
        tether_restore_pam_service "${pam_name}"
    done
}

# Warn if any live process currently has pam_tether.so memory-mapped.
tether_check_active_pam_processes() {
    local maps_hits
    maps_hits="$(grep -l "pam_tether\.so" /proc/[0-9]*/maps 2>/dev/null || true)"
    if [[ -n "${maps_hits}" ]]; then
        echo "  [WARN] Active process(es) currently map pam_tether.so; PAM config entries were removed first so new logins use standard password auth."
    fi
}

tether_remove_pam_binaries() {
    tether_check_active_pam_processes
    rm -f /usr/lib64/security/pam_tether.so
    rm -f /lib/x86_64-linux-gnu/security/pam_tether.so
    rm -f /usr/lib/x86_64-linux-gnu/security/pam_tether.so
    rm -f /lib/aarch64-linux-gnu/security/pam_tether.so
    rm -f /usr/lib/aarch64-linux-gnu/security/pam_tether.so
    rm -f /usr/lib/security/pam_tether.so
    rm -f /lib/security/pam_tether.so
    if command -v semodule >/dev/null 2>&1; then
        semodule -r tether_pam >/dev/null 2>&1 || true
    fi
}

tether_configure_firewall() {
    local action="$1" # add or remove
    if command -v firewall-cmd >/dev/null 2>&1 && systemctl is-active --quiet firewalld; then
        local flag="--${action}-port"
        # Scope openings to the trusted/LAN zone instead of the public default zone.
        firewall-cmd --permanent --zone=trusted "${flag}=37123/tcp" >/dev/null 2>&1 || true
        firewall-cmd --permanent --zone=trusted "${flag}=37124/tcp" >/dev/null 2>&1 || true
        firewall-cmd --permanent --zone=trusted "${flag}=37124/udp" >/dev/null 2>&1 || true
        firewall-cmd --permanent --zone=trusted "${flag}=5353/udp" >/dev/null 2>&1 || true
        firewall-cmd --reload >/dev/null 2>&1 || true
    elif command -v ufw >/dev/null 2>&1 && ufw status 2>/dev/null | grep -q "Status: active"; then
        if [[ "${action}" == "add" ]]; then
            for cidr in 192.168.0.0/16 10.0.0.0/8 172.16.0.0/12; do
                ufw allow from "${cidr}" to any port 37123 proto tcp >/dev/null 2>&1 || true
                ufw allow from "${cidr}" to any port 37124 proto tcp >/dev/null 2>&1 || true
                ufw allow from "${cidr}" to any port 37124 proto udp >/dev/null 2>&1 || true
                ufw allow from "${cidr}" to any port 5353 proto udp >/dev/null 2>&1 || true
            done
        else
            for cidr in 192.168.0.0/16 10.0.0.0/8 172.16.0.0/12; do
                ufw delete allow from "${cidr}" to any port 37123 proto tcp >/dev/null 2>&1 || true
                ufw delete allow from "${cidr}" to any port 37124 proto tcp >/dev/null 2>&1 || true
                ufw delete allow from "${cidr}" to any port 37124 proto udp >/dev/null 2>&1 || true
                ufw delete allow from "${cidr}" to any port 5353 proto udp >/dev/null 2>&1 || true
            done
        fi
    fi
}

tether_get_installed_profile() {
    local profile_file="/opt/tether/BUILD_PROFILE"
    if [[ -f "${profile_file}" ]]; then
        tr -d '[:space:]' < "${profile_file}"
        return 0
    fi
    if [[ -x /opt/tether/daemon/Tether.LinuxDaemon ]] || [[ -f /etc/systemd/system/tether.service ]] || [[ -L /usr/local/bin/tether-daemon ]]; then
        # Legacy installations predating BUILD_PROFILE are production installations.
        # Do not execute an older daemon binary with --print-profile because it would start the host.
        echo "production"
        return 0
    fi
    echo "none"
}

tether_verify_bundle_profile() {
    local bundle_dir="$1"
    local expected_profile="$2"
    local profile_file="${bundle_dir}/BUILD_PROFILE"

    if [[ ! -f "${profile_file}" ]]; then
        echo "[ERROR] Bundle at '${bundle_dir}' is missing BUILD_PROFILE metadata; refusing installation." >&2
        return 1
    fi
    local actual_profile
    actual_profile="$(tr -d '[:space:]' < "${profile_file}")"
    if [[ "${actual_profile}" != "${expected_profile}" ]]; then
        echo "[ERROR] Profile mismatch: expected '${expected_profile}' bundle, got '${actual_profile}'." >&2
        return 1
    fi

    if [[ -x "${bundle_dir}/daemon/Tether.LinuxDaemon" ]]; then
        local binary_profile
        binary_profile="$(timeout 5s "${bundle_dir}/daemon/Tether.LinuxDaemon" --print-profile 2>/dev/null || echo "unknown")"
        if [[ "${binary_profile}" != "${expected_profile}" ]]; then
            echo "[ERROR] Daemon binary compiled profile ('${binary_profile}') does not match expected '${expected_profile}'." >&2
            return 1
        fi
    fi
    return 0
}

# Full idempotent cleanup of installed Tether service, binaries, PAM entries, udev, firewall, and runtime state.
# Preserves /var/lib/tether unless --purge-prod-data or --purge-all is specified.
tether_cleanup_installation() {
    local purge_dev=0
    local purge_prod=0
    local arg
    for arg in "$@"; do
        case "${arg}" in
            --purge-dev) purge_dev=1 ;;
            --purge-prod-data) purge_prod=1 ;;
            --purge-all) purge_dev=1; purge_prod=1 ;;
        esac
    done

    echo "[1/6] Stopping and disabling tether.service..."
    systemctl stop tether.service >/dev/null 2>&1 || true
    systemctl disable tether.service >/dev/null 2>&1 || true
    systemctl reset-failed tether.service >/dev/null 2>&1 || true
    rm -f /etc/systemd/system/tether.service
    systemctl daemon-reload >/dev/null 2>&1 || true

    echo "[2/6] Restoring PAM configuration (before removing PAM binary)..."
    tether_restore_all_pam_services
    tether_remove_pam_binaries

    echo "[3/6] Removing installed binaries, desktop launchers, and staging files..."
    rm -f /usr/local/bin/tether-daemon
    rm -f /usr/local/bin/tetherctl
    rm -f /usr/local/bin/tether
    rm -f /usr/local/bin/tether-greeter
    rm -f /usr/share/applications/tether-greeter.desktop
    rm -rf /opt/tether

    echo "[4/6] Removing udev rules and input permissions..."
    rm -f /etc/udev/rules.d/99-tether-uinput.rules
    udevadm control --reload-rules >/dev/null 2>&1 || true
    udevadm trigger --name-match=uinput >/dev/null 2>&1 || true

    echo "[5/6] Cleaning firewall rules..."
    tether_configure_firewall remove

    echo "[6/6] Cleaning runtime sockets..."
    # Never glob-delete /tmp as root; installer staging directories are removed by their own trap.
    rm -rf /run/tether

    if [[ "${purge_dev}" -eq 1 ]]; then
        rm -rf /var/lib/tether-dev /var/log/tether-dev /etc/tether/tether.dev.conf
    fi
    if [[ "${purge_prod}" -eq 1 ]]; then
        rm -rf /var/lib/tether /var/log/tether /etc/tether/tether.conf
        rmdir /etc/tether >/dev/null 2>&1 || true
    fi
}

tether_apt_update_once() {
    if [[ "${_TETHER_APT_UPDATED:-0}" -eq 0 ]]; then
        DEBIAN_FRONTEND=noninteractive apt-get update -qq || true
        _TETHER_APT_UPDATED=1
    fi
}

tether_find_dotnet_10_root() {
    local existing_dotnet=""
    if command -v dotnet >/dev/null 2>&1; then
        existing_dotnet="$(readlink -f "$(command -v dotnet)" 2>/dev/null || command -v dotnet)"
    fi
    local sudo_home=""
    if [[ -n "${SUDO_USER:-}" && "${SUDO_USER}" != "root" ]]; then
        sudo_home="$(getent passwd "${SUDO_USER}" 2>/dev/null | cut -d: -f6 || true)"
    fi

    local candidate
    for candidate in \
        "${existing_dotnet:+$(dirname "${existing_dotnet}")}" \
        "/usr/local/share/dotnet" \
        "/usr/share/dotnet" \
        "/usr/lib/dotnet" \
        "/opt/dotnet" \
        "/root/.dotnet" \
        "${sudo_home:+${sudo_home}/.dotnet}"; do
        [[ -n "${candidate}" && -x "${candidate}/dotnet" ]] || continue
        if "${candidate}/dotnet" --list-sdks 2>/dev/null | grep -Eq '^10\.'; then
            echo "${candidate}"
            return 0
        fi
    done
    return 1
}

tether_ensure_build_deps() {
    local need_deps=0
    local need_selinux_tools=0
    local have_dotnet_10=0

    if tether_find_dotnet_10_root >/dev/null 2>&1; then
        have_dotnet_10=1
    fi

    command -v gcc >/dev/null 2>&1 || need_deps=1
    command -v make >/dev/null 2>&1 || need_deps=1
    [[ -f /usr/include/security/pam_modules.h ]] || need_deps=1
    command -v tar >/dev/null 2>&1 || need_deps=1
    command -v gzip >/dev/null 2>&1 || need_deps=1
    if [[ "${have_dotnet_10}" -eq 0 ]]; then
        need_deps=1
    fi
    if ! command -v curl >/dev/null 2>&1 && ! command -v wget >/dev/null 2>&1; then
        need_deps=1
    fi
    if command -v selinuxenabled >/dev/null 2>&1 && selinuxenabled; then
        if ! command -v checkmodule >/dev/null 2>&1 || ! command -v semodule_package >/dev/null 2>&1; then
            need_selinux_tools=1
            need_deps=1
        fi
    fi

    if [[ "${need_deps}" -eq 0 ]]; then
        return 0
    fi

    if [[ "${TETHER_SKIP_AUTO_DEPS:-0}" -eq 1 ]]; then
        echo "[WARN] Build dependencies are missing and TETHER_SKIP_AUTO_DEPS=1 is set."
        return 0
    fi

    echo "[INFO] Installing missing build dependencies (compiler, PAM headers, .NET prerequisites)..."
    if command -v apt-get >/dev/null 2>&1; then
        tether_apt_update_once
        local pkgs=(gcc make libpam0g-dev curl ca-certificates tar gzip libicu-dev libssl-dev zlib1g)
        if [[ "${need_selinux_tools}" -eq 1 ]]; then
            pkgs+=(checkpolicy policycoreutils)
        fi
        DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends "${pkgs[@]}" \
            || { echo "[ERROR] Failed to install build dependencies via apt-get." >&2; return 1; }
    elif command -v dnf >/dev/null 2>&1; then
        local pkgs=(gcc make pam-devel curl ca-certificates tar gzip libicu openssl-libs zlib)
        if [[ "${need_selinux_tools}" -eq 1 ]]; then
            pkgs+=(checkpolicy policycoreutils-python-utils)
        fi
        dnf install -y "${pkgs[@]}" \
            || { echo "[ERROR] Failed to install build dependencies via dnf." >&2; return 1; }
    elif command -v yum >/dev/null 2>&1; then
        local pkgs=(gcc make pam-devel curl ca-certificates tar gzip libicu openssl-libs zlib)
        if [[ "${need_selinux_tools}" -eq 1 ]]; then
            pkgs+=(checkpolicy policycoreutils-python-utils)
        fi
        yum install -y "${pkgs[@]}" \
            || { echo "[ERROR] Failed to install build dependencies via yum." >&2; return 1; }
    elif command -v pacman >/dev/null 2>&1; then
        local pkgs=(gcc make pam curl ca-certificates tar gzip icu openssl zlib)
        pacman -Sy --noconfirm --needed "${pkgs[@]}" \
            || { echo "[ERROR] Failed to install build dependencies via pacman." >&2; return 1; }
    elif command -v zypper >/dev/null 2>&1; then
        local pkgs=(gcc make pam-devel curl ca-certificates tar gzip libicu-devel openssl zlib)
        if [[ "${need_selinux_tools}" -eq 1 ]]; then
            pkgs+=(checkpolicy policycoreutils)
        fi
        zypper --non-interactive install "${pkgs[@]}" \
            || { echo "[ERROR] Failed to install build dependencies via zypper." >&2; return 1; }
    elif command -v apk >/dev/null 2>&1; then
        local pkgs=(gcc make musl-dev linux-pam-dev curl ca-certificates tar gzip icu-libs openssl zlib)
        apk add --no-cache "${pkgs[@]}" \
            || { echo "[ERROR] Failed to install build dependencies via apk." >&2; return 1; }
    else
        echo "[WARN] Unsupported package manager; ensure gcc, make, PAM headers, curl/wget, libicu, and libssl are installed."
    fi
}

tether_ensure_dotnet_sdk() {
    local found_root
    if found_root="$(tether_find_dotnet_10_root)"; then
        export DOTNET_ROOT="${found_root}"
        export PATH="${found_root}:${PATH}"
        export DOTNET_CLI_TELEMETRY_OPTOUT=1
        export DOTNET_NOLOGO=1
        echo "[INFO] Using .NET 10 SDK at ${found_root}."
        return 0
    fi

    if [[ "${TETHER_SKIP_AUTO_DEPS:-0}" -eq 1 ]]; then
        echo "[ERROR] .NET 10 SDK is required for source builds and TETHER_SKIP_AUTO_DEPS=1 is set." >&2
        return 1
    fi

    echo "[INFO] .NET 10 SDK not found; installing via official Microsoft installer..."
    local install_dir="/usr/local/share/dotnet"
    local tmp_installer
    tmp_installer="$(mktemp /tmp/tether-dotnet-install.XXXXXX.sh)"

    if command -v curl >/dev/null 2>&1; then
        if ! curl -fsSL https://dot.net/v1/dotnet-install.sh -o "${tmp_installer}"; then
            rm -f -- "${tmp_installer}"
            echo "[ERROR] Failed to download dotnet-install.sh with curl." >&2
            return 1
        fi
    elif command -v wget >/dev/null 2>&1; then
        if ! wget -qO "${tmp_installer}" https://dot.net/v1/dotnet-install.sh; then
            rm -f -- "${tmp_installer}"
            echo "[ERROR] Failed to download dotnet-install.sh with wget." >&2
            return 1
        fi
    else
        rm -f -- "${tmp_installer}"
        echo "[ERROR] Neither curl nor wget is available to download .NET 10 SDK." >&2
        return 1
    fi

    chmod +x "${tmp_installer}"
    if ! bash "${tmp_installer}" --channel 10.0 --install-dir "${install_dir}"; then
        rm -f -- "${tmp_installer}"
        echo "[ERROR] Failed to install .NET 10 SDK via dotnet-install.sh." >&2
        return 1
    fi
    rm -f -- "${tmp_installer}"

    local had_system_dotnet=0
    if command -v dotnet >/dev/null 2>&1 && [[ "$(command -v dotnet)" != "/usr/local/bin/dotnet" ]]; then
        had_system_dotnet=1
    fi

    export DOTNET_ROOT="${install_dir}"
    export PATH="${install_dir}:${PATH}"
    export DOTNET_CLI_TELEMETRY_OPTOUT=1
    export DOTNET_NOLOGO=1

    if [[ "${had_system_dotnet}" -eq 0 ]]; then
        ln -sf "${install_dir}/dotnet" /usr/local/bin/dotnet
    fi

    if ! "${install_dir}/dotnet" --list-sdks 2>/dev/null | grep -Eq '^10\.'; then
        echo "[ERROR] .NET 10 SDK installation completed but no 10.x SDK was detected in ${install_dir}." >&2
        return 1
    fi
    echo "[INFO] Installed .NET 10 SDK to ${install_dir}."
}

tether_ensure_remote_desktop_deps() {
    # Persist and load the uinput kernel module so /dev/uinput is available across reboots.
    if [[ -d /etc/modules-load.d ]]; then
        printf 'uinput\n' > /etc/modules-load.d/tether-uinput.conf 2>/dev/null || true
    fi
    if [[ ! -e /dev/uinput ]] && command -v modprobe >/dev/null 2>&1; then
        modprobe uinput >/dev/null 2>&1 || true
    fi

    local missing=0
    if [[ ! -x /usr/bin/gst-launch-1.0 && ! -x /bin/gst-launch-1.0 ]]; then
        missing=1
    elif command -v gst-inspect-1.0 >/dev/null 2>&1; then
        gst-inspect-1.0 pipewiresrc >/dev/null 2>&1 || missing=1
        gst-inspect-1.0 jpegenc >/dev/null 2>&1 || missing=1
        gst-inspect-1.0 multipartmux >/dev/null 2>&1 || missing=1
        if ! gst-inspect-1.0 x264enc >/dev/null 2>&1 &&
           ! gst-inspect-1.0 openh264enc >/dev/null 2>&1 &&
           ! gst-inspect-1.0 vaapih264enc >/dev/null 2>&1; then
            missing=1
        fi
    fi

    if [[ ! -x /usr/bin/python3 && ! -x /bin/python3 ]]; then
        missing=1
    elif ! /usr/bin/python3 -c 'import gi; gi.require_version("Gio", "2.0"); gi.require_version("GLib", "2.0")' >/dev/null 2>&1; then
        missing=1
    fi

    if [[ ! -x /usr/bin/ffmpeg && ! -x /bin/ffmpeg ]]; then
        missing=1
    fi

    if [[ "${missing}" -eq 0 ]]; then
        return 0
    fi

    if [[ "${TETHER_SKIP_AUTO_DEPS:-0}" -eq 1 ]]; then
        echo "[WARN] Remote desktop dependencies are missing and TETHER_SKIP_AUTO_DEPS=1 is set."
        return 0
    fi

    echo "[INFO] Installing missing Linux Remote Desktop dependencies (GStreamer, PipeWire, FFmpeg, PyGObject)..."
    if command -v apt-get >/dev/null 2>&1; then
        tether_apt_update_once
        DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
            ffmpeg gstreamer1.0-tools gstreamer1.0-plugins-base gstreamer1.0-plugins-good \
            gstreamer1.0-plugins-ugly gstreamer1.0-pipewire python3-gi gir1.2-glib-2.0 x11-xserver-utils \
            || echo "[WARN] Some remote desktop packages could not be installed automatically via apt-get."
    elif command -v dnf >/dev/null 2>&1; then
        dnf install -y \
            gstreamer1 gstreamer1-plugins-base gstreamer1-plugins-good gstreamer1-plugins-bad-free \
            pipewire-gstreamer python3-gobject xrandr \
            || echo "[WARN] Some GStreamer/PipeWire packages could not be installed automatically via dnf."
        dnf install -y ffmpeg >/dev/null 2>&1 || true
    elif command -v pacman >/dev/null 2>&1; then
        pacman -Sy --noconfirm --needed \
            ffmpeg gstreamer gst-plugins-base gst-plugins-good gst-plugins-ugly \
            gst-plugin-pipewire python-gobject xorg-xrandr \
            || echo "[WARN] Some remote desktop packages could not be installed automatically via pacman."
    elif command -v zypper >/dev/null 2>&1; then
        zypper --non-interactive install \
            ffmpeg gstreamer gstreamer-plugins-base gstreamer-plugins-good gstreamer-plugins-ugly \
            gstreamer-plugin-pipewire python3-gobject xrandr \
            || echo "[WARN] Some remote desktop packages could not be installed automatically via zypper."
    elif command -v apk >/dev/null 2>&1; then
        apk add --no-cache \
            ffmpeg gstreamer gst-plugins-base gst-plugins-good gst-plugins-ugly \
            pipewire-gst py3-gobject3 xrandr \
            || echo "[WARN] Some remote desktop packages could not be installed automatically via apk."
    else
        echo "[WARN] Unsupported package manager; install ffmpeg, gstreamer + pipewire plugins, and python3-gi manually for Remote Desktop."
    fi
}
