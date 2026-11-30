#!/usr/bin/env bash
# Build the single-file per-user installer.
#   ./scripts/build_release.sh
#   ./scripts/build_setup.sh 3.38.2 dist/release
set -euo pipefail
VERSION="${1:?usage: build_setup.sh <version> [release_dir]}"
OUT="${2:-dist/release}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

[ -f "$OUT/QuickAI.exe" ] || { echo "ERROR: run build_release.sh first" >&2; exit 1; }
[ -f installer/manual/QuickAI.Manual.pdf ] || { echo "ERROR: manual missing" >&2; exit 1; }

echo "==> Staging manual"
cp -f installer/manual/QuickAI.Manual.pdf "$OUT/QuickAI.Manual.pdf"
rm -f "$OUT/QuickAI.pdb"

echo "==> Packing payload.zip"
mkdir -p dist
rm -f dist/payload.zip
python3 - "$OUT" "$ROOT/dist/payload.zip" <<'PY'
import os, sys, zipfile
src, dst = sys.argv[1], sys.argv[2]
n = 0
with zipfile.ZipFile(dst, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for r, _, fs in os.walk(src):
        for f in fs:
            p = os.path.join(r, f)
            z.write(p, os.path.relpath(p, src))
            n += 1
print(f"    {n} files packed")
PY

echo "==> Publishing QuickAI.Setup"
dotnet publish QuickAI.Setup/QuickAI.Setup.csproj \
    -c Release -r win-x64 --self-contained true \
    -p:PublishSingleFile=true \
    -p:PublishTrimmed=false \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -p:EnableWindowsTargeting=true \
    -p:Version="$VERSION" \
    -o dist/setup

cp -f dist/setup/QuickAI.Setup.exe "dist/QuickAI-Setup-$VERSION.exe"
rm -rf dist/setup
echo
echo "==> Installer ready: dist/QuickAI-Setup-$VERSION.exe"
echo "    $(stat -c %s "dist/QuickAI-Setup-$VERSION.exe") bytes"