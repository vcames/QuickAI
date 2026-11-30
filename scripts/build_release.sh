#!/usr/bin/env bash
# Publishes QuickAI and the standalone updater into a single release folder.
#
# The update package is built from that folder afterwards:
#   ./scripts/build_release.sh
#   ./scripts/build_update_package.sh 3.38.1 dist/release

set -euo pipefail

CONFIG="${CONFIG:-Release}"
RID="${RID:-win-x64}"
OUT="${1:-dist/release}"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

echo "==> Publishing QuickAI ($CONFIG / $RID)"
rm -rf "$OUT" dist/updater
dotnet publish QuickAI.csproj -c "$CONFIG" -r "$RID" --self-contained true -o "$OUT"

echo
echo "==> Publishing QuickAI.Updater (self-contained, single file, trimmed)"
dotnet publish QuickAI.Updater/QuickAI.Updater.csproj \
    -c "$CONFIG" -r "$RID" --self-contained true \
    -p:PublishSingleFile=true \
    -p:PublishTrimmed=true \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -o dist/updater

if [ ! -f dist/updater/QuickAI.Updater.exe ]; then
    echo "ERROR: QuickAI.Updater.exe was not produced" >&2
    exit 1
fi

cp -f dist/updater/QuickAI.Updater.exe "$OUT/"
rm -rf dist/updater

echo
echo "==> Release folder ready: $OUT"
echo "    QuickAI.exe         $(stat -c %s "$OUT/QuickAI.exe" 2>/dev/null || echo '?') bytes"
echo "    QuickAI.Updater.exe $(stat -c %s "$OUT/QuickAI.Updater.exe" 2>/dev/null || echo '?') bytes"
echo
echo "Next: ./scripts/build_update_package.sh <version> $OUT"
