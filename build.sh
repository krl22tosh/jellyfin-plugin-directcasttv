#!/usr/bin/env bash
set -euo pipefail

dotnet publish Jellyfin.Plugin.DirectCastTV/Jellyfin.Plugin.DirectCastTV.csproj \
  -c Release \
  -o ./dist

echo "Build complete."
