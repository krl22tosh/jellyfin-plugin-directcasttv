#!/usr/bin/env bash
# Keep the DirectCastTV weather-narration cache warm.
# Usage: directcast-narration-refresh.sh [jellyfin-base-url]
# Cron example (every 3 hours):  17 */3 * * * /path/to/directcast-narration-refresh.sh
# Without JELLYFIN_API_KEY this GETs the anonymous narration endpoint, which
# refreshes only when the cache is stale. With JELLYFIN_API_KEY set in the
# environment it forces regeneration via the authorized refresh endpoint.
set -euo pipefail

BASE="${1:-http://127.0.0.1:8096}"
BASE="${BASE%/}"

if [ -n "${JELLYFIN_API_KEY:-}" ]; then
  curl -fsS -m 40 -X POST \
    -H "X-Emby-Token: ${JELLYFIN_API_KEY}" \
    "${BASE}/DirectCastTV/narration/refresh"
else
  curl -fsS -m 40 "${BASE}/DirectCastTV/narration"
fi
echo
