#!/usr/bin/env bash
set -euo pipefail

# Tether Linux Uninstaller (Production & Development)

echo "=== Tether Linux Uninstaller ==="

if [[ $EUID -ne 0 ]]; then
   echo "[ERROR] This uninstaller must be run as root. Use: sudo ./uninstall.sh"
   exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=lib_tether_linux.sh
source "${SCRIPT_DIR}/lib_tether_linux.sh"

INSTALLED_PROFILE="$(tether_get_installed_profile)"
echo "[INFO] Detected installed profile: ${INSTALLED_PROFILE}"

tether_cleanup_installation "$@"

echo ""
echo "=== Tether Linux Successfully Uninstalled ==="
echo "Note: Production paired devices and configuration in /var/lib/tether were preserved (unless --purge-all was passed)."
echo "To purge all state: sudo ./uninstall.sh --purge-all"
