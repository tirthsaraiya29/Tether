#!/usr/bin/env bash
set -euo pipefail

# Fail if canonical communication core files or renamed copies appear under services/.
FORBIDDEN_FILENAMES=(
  "PakeProtocol.cs"
  "FrameCodec.cs"
  "TetherMessages.cs"
  "DiscoveryRateLimiter.cs"
  "ReplayGuard.cs"
)

# Distinctive implementation signatures that must live only in shared/Tether.Shared/.
FORBIDDEN_SIGNATURES=(
  'TETHER-PAIRING-JPAKE-v5-CNSA2-MLKEM1024-MLDSA87'
  'JPakePrimeOrderGroups\.NIST_3072'
  'const int MaxFrameBytes\s*=\s*1024\s*\*\s*1024'
  'const int MaxTrackedRequests\s*=\s*2048'
  'const string PairingPending\s*=\s*"PAIRING_PENDING"'
  'const string ProbeMessageType\s*=\s*"TETHER_DISCOVERY_PROBE"'
  'DefaultMaxPerIpPerSecond'
  '"TETHER-HOST:"\s*\+'
  '"TETHER-PHONE:"\s*\+'
  '\brecord\s+(HandshakeInit|HandshakeResponse|CommandExecute|ConfirmCommand|LaptopStateFrame)\b'
  '\bclass\s+\w*(FrameCodec|PakeProtocol|ReplayGuard|DiscoveryRateLimiter)\b'
)

FOUND=0

for pattern in "${FORBIDDEN_FILENAMES[@]}"; do
  matches=$(find services -type f -name "*${pattern}" 2>/dev/null || true)
  if [[ -n "$matches" ]]; then
    echo "ERROR: Duplicated communication core filename(s) under services/:"
    echo "$matches"
    FOUND=1
  fi
done

for regex in "${FORBIDDEN_SIGNATURES[@]}"; do
  matches=$(grep -rnE --include='*.cs' --exclude-dir='bin' --exclude-dir='obj' "$regex" services/ 2>/dev/null || true)
  if [[ -n "$matches" ]]; then
    echo "ERROR: Duplicated communication core signature under services/ (pattern: $regex):"
    echo "$matches"
    FOUND=1
  fi
done

if [[ "$FOUND" -ne 0 ]]; then
  echo "Consolidate shared communication logic in shared/Tether.Shared/ instead of duplicating it under services/."
  exit 1
fi

echo "OK: no duplicated communication core files or signatures under services/."
