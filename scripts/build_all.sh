#!/usr/bin/env bash
#
# One-shot build for the local (non-CI) flow.
#
# Produces:
#   dist/release/                     portable program folder
#   dist/QuickAI-Setup-<version>.exe  full installer (embeds that folder)
#   dist/update/                      update package: version.json + files/
#
# Usage:
#   ./scripts/build_all.sh                 # version comes from QuickAI.csproj
#   ./scripts/build_all.sh --clean         # wipe bin/ obj/ dist/ first
#   ./scripts/build_all.sh --no-setup      # skip the installer
#   ./scripts/build_all.sh --no-update     # skip the update package
#
# Order matters and is enforced here:
#   1) release  publishes the app and the updater into dist/release
#   2) setup    copies the manual in, drops the pdb, then packs dist/release into
#               the installer payload
#   3) update   packs the very same folder, so the installer payload and the
#               update package always contain identical files

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

die() { echo "ERROR: $*" >&2; exit 1; }

usage() {
    sed -n '2,20p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

WANT_CLEAN=0
WANT_SETUP=1
WANT_UPDATE=1
VERSION_ARG=""

for arg in "$@"; do
    case "$arg" in
        --clean)     WANT_CLEAN=1 ;;
        --no-setup)  WANT_SETUP=0 ;;
        --no-update) WANT_UPDATE=0 ;;
        -h|--help)   usage; exit 0 ;;
        -*)          die "unknown option: $arg" ;;
        *)           VERSION_ARG="$arg" ;;
    esac
done

# ---------------------------------------------------------------- version
CS_VERSION="$(sed -n 's/.*<Version>[[:space:]]*\([^<]*\)[[:space:]]*<\/Version>.*/\1/p' QuickAI.csproj | head -n1)"
[ -n "$CS_VERSION" ] || die "cannot read <Version> from QuickAI.csproj"

VERSION="${VERSION_ARG:-$CS_VERSION}"

if [ "$VERSION" != "$CS_VERSION" ]; then
    die "version '$VERSION' does not match QuickAI.csproj ($CS_VERSION).
       Bump <Version> in QuickAI.csproj instead of passing a different value,
       otherwise the installed app keeps reporting the old version and every
       update check will look like a pending update."
fi

[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "version must look like 3.38.2 (got '$VERSION')"

# The setup project carries its own copy of the version; build_setup.sh overrides
# it with -p:Version, so a mismatch is only a maintenance smell, not a failure.
SETUP_VERSION="$(sed -n 's/.*<Version>[[:space:]]*\([^<]*\)[[:space:]]*<\/Version>.*/\1/p' QuickAI.Setup/QuickAI.Setup.csproj | head -n1)"
if [ -n "$SETUP_VERSION" ] && [ "$SETUP_VERSION" != "$VERSION" ]; then
    echo "WARN: QuickAI.Setup.csproj says $SETUP_VERSION but QuickAI.csproj says $VERSION."
    echo "      build_setup.sh overrides it, so the installer will still report $VERSION."
fi

echo "=============================================================="
echo " QuickAI $VERSION  (config: ${CONFIG:-Release} / ${RID:-win-x64})"
echo "=============================================================="

# ---------------------------------------------------------------- clean
if [ "$WANT_CLEAN" -eq 1 ]; then
    echo "==> Cleaning bin/ obj/ dist/"
    rm -rf bin obj dist
fi
mkdir -p dist

# ---------------------------------------------------------------- step 1
echo
echo "--------------------------------------------------------------"
echo " Step 1/3  Program package"
echo "--------------------------------------------------------------"
./scripts/build_release.sh dist/release

[ -f dist/release/QuickAI.exe ]         || die "dist/release/QuickAI.exe is missing"
[ -f dist/release/QuickAI.Updater.exe ] || die "dist/release/QuickAI.Updater.exe is missing"

FONT_FILES="$(find dist/release/fonts -type f 2>/dev/null | wc -l | tr -d ' ')"
[ "$FONT_FILES" -gt 0 ] || die "dist/release/fonts is empty; check the fonts item in QuickAI.csproj"
echo "    fonts: $FONT_FILES file(s)"

# ---------------------------------------------------------------- step 2
echo
echo "--------------------------------------------------------------"
echo " Step 2/3  Installer"
echo "--------------------------------------------------------------"
if [ "$WANT_SETUP" -eq 1 ]; then
    command -v python3 >/dev/null 2>&1 || die "python3 is required to pack the installer payload"
    [ -f installer/manual/QuickAI.Manual.pdf ] || die "installer/manual/QuickAI.Manual.pdf is missing"
    ./scripts/build_setup.sh "$VERSION" dist/release
    [ -f "dist/QuickAI-Setup-$VERSION.exe" ] || die "the installer was not produced"
else
    echo "    skipped (--no-setup)"
fi

# ---------------------------------------------------------------- step 3
echo
echo "--------------------------------------------------------------"
echo " Step 3/3  Update package"
echo "--------------------------------------------------------------"
if [ "$WANT_UPDATE" -eq 1 ]; then
    ./scripts/build_update_package.sh "$VERSION" dist/release dist/update "QuickAI $VERSION"
else
    echo "    skipped (--no-update)"
fi

# ---------------------------------------------------------------- verify
echo
echo "--------------------------------------------------------------"
echo " Verification"
echo "--------------------------------------------------------------"
if [ "$WANT_UPDATE" -eq 1 ]; then
    [ -f dist/update/version.json ] || die "dist/update/version.json is missing"

    MANIFEST_VERSION="$(sed -n 's/.*"version"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p' dist/update/version.json | head -n1)"
    [ "$MANIFEST_VERSION" = "$VERSION" ] || die "version.json reports '$MANIFEST_VERSION', expected '$VERSION'"

    UPDATE_FILES="$(find dist/update/files -type f | wc -l | tr -d ' ')"
    echo "    version.json : $MANIFEST_VERSION"
    echo "    update files : $UPDATE_FILES"
fi

if [ "$WANT_SETUP" -eq 1 ]; then
    echo "    installer    : dist/QuickAI-Setup-$VERSION.exe"
fi

# ---------------------------------------------------------------- summary
echo
echo "=============================================================="
echo " Artifacts"
echo "=============================================================="
printf '    %-42s %10s\n' "dist/release/" "$(du -sh dist/release | cut -f1)"
if [ "$WANT_SETUP" -eq 1 ]; then
    printf '    %-42s %10s\n' "dist/QuickAI-Setup-$VERSION.exe" "$(du -h "dist/QuickAI-Setup-$VERSION.exe" | cut -f1)"
fi
if [ "$WANT_UPDATE" -eq 1 ]; then
    printf '    %-42s %10s\n' "dist/update/" "$(du -sh dist/update | cut -f1)"
fi

cat <<EOF

Next steps
- Install on a clean machine:  dist/QuickAI-Setup-$VERSION.exe
- Publish the update feed:    rsync -av --delete dist/update/ user@cloud:/var/www/quickai/update/
- Verify the feed:            curl -k https://cloud:52252/update/version.json
EOF
