#!/usr/bin/env bash
# Builds the queue against the game's own DLLs and puts it into the app's sources. Usage: build.sh <the game's data_GamesByMalcs... folder>
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
app="$here/../../src/Melvor.Host/GameQueue"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cp "$here"/*.cs "$here"/ForemanQueue.csproj "$work"/
(cd "$work" && dotnet build -c Release -p:GameData="$(cd "$1" && pwd)" -v q)
cp "$work/bin/Release/net10.0/ForemanQueue.dll" "$app/ForemanQueue.dll"
(cd "$here" && LC_ALL=C ls ./*.cs | xargs cat | tr -d '\r' | sha256sum | cut -d' ' -f1) > "$app/ForemanQueue.source.sha256"
