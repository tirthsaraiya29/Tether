#!/usr/bin/env bash
set -euo pipefail

# Guard against reintroducing duplicated core communication files under services/.
FORBIDDEN_PATTERNS=(
  "PakeProtocol.cs"
  "FrameCodec.cs"
  "TetherMessages.cs"
  "DiscoveryRateLimiter.cs"
  "ReplayGuard.cs"
)

FOUND=0
for pattern in "${FORBIDDEN_PATTERNS[@]}"; do
  matches=$(find services -type f -name "*${pattern}" 2>/dev/null || true)
  if [[ -n "$matches" ]]; then
    echo "ERROR: Duplicated communication core file(s) found under services/:"
    echo "$matches"
    FOUND=1
  fi
done

if [[ "$FOUND" -ne 0 ]]; then
  echo "Move shared communication logic to shared/Tether.Shared/ instead."
  exit 1
fi

echo "OK: no duplicated communication core files under services/."
