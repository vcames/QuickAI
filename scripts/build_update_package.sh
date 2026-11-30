#!/usr/bin/env bash
# Builds a QuickAI release package for the static update server.
#
# Usage:
#   ./build_update_package.sh <version> [publish_dir] [out_dir] [notes]
#
# Example:
#   dotnet publish -c Release -r win-x64 --self-contained true
#   ./build_update_package.sh 3.38.1
#
# Output layout (upload the whole out_dir to the nginx root of /update/):
#   dist/update/version.json
#   dist/update/files/<mirror of the publish folder>
#
# The app downloads version.json, compares SHA-256 against its own files, and only
# fetches the ones that differ. User data (appsettings.json, data/, Chatlogs/) is never
# part of the package, so an update can never overwrite a customer's configuration.

set -euo pipefail

VERSION="${1:-}"
PUBLISH_DIR="${2:-dist/release}"
OUT_DIR="${3:-dist/update}"
NOTES="${4:-QuickAI release ${VERSION}}"

if [ -z "$VERSION" ]; then
    echo "Usage: $0 <version> [publish_dir] [out_dir] [notes]" >&2
    echo "Example: $0 3.38.1" >&2
    exit 1
fi

if ! [[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    echo "ERROR: version must look like 3.38.1 (got '$VERSION')" >&2
    exit 1
fi

if [ ! -d "$PUBLISH_DIR" ]; then
    echo "ERROR: publish directory not found: $PUBLISH_DIR" >&2
    echo "       run: ./scripts/build_release.sh" >&2
    exit 1
fi

command -v sha256sum >/dev/null 2>&1 || { echo "ERROR: sha256sum not found" >&2; exit 1; }

echo "==> Packaging QuickAI $VERSION"
echo "    from: $PUBLISH_DIR"
echo "    to:   $OUT_DIR"

rm -rf "$OUT_DIR"
mkdir -p "$OUT_DIR/files"

files_json=""
first=1
count=0
total_bytes=0

while IFS= read -r -d '' file; do
    rel="${file#"$PUBLISH_DIR"/}"
    rel="${rel//\\//}"

    size=$(stat -c %s "$file")
    hash=$(sha256sum "$file" | cut -d' ' -f1)

    dest="$OUT_DIR/files/$rel"
    mkdir -p "$(dirname "$dest")"
    cp -p "$file" "$dest"

    if [ $first -eq 1 ]; then
        first=0
    else
        files_json+=","
    fi
    files_json+=$(printf '\n    {"path":"%s","size":%s,"sha256":"%s","url":"files/%s"}' \
        "$rel" "$size" "$hash" "$rel")

    count=$((count + 1))
    total_bytes=$((total_bytes + size))
done < <(find "$PUBLISH_DIR" -type f \
            ! -name '*.pdb' \
            ! -name 'appsettings.json' \
            ! -path '*/data/*' \
            ! -path '*/Chatlogs/*' \
            ! -path '*/updates/*' \
            ! -path '*/WebView2Cache/*' \
            -print0 | sort -z)

if [ "$count" -eq 0 ]; then
    echo "ERROR: no files were collected; check the publish directory" >&2
    exit 1
fi

escaped_notes="${NOTES//\\/\\\\}"
escaped_notes="${escaped_notes//\"/\\\"}"

cat > "$OUT_DIR/version.json" <<EOF
{
  "app": "QuickAI",
  "version": "$VERSION",
  "releasedAt": "$(date -u +%Y-%m-%dT%H:%M:%SZ)",
  "notes": "$escaped_notes",
  "minUpdaterVersion": "1.0.0",
  "files": [$files_json
  ]
}
EOF

human_size=$(numfmt --to=iec --suffix=B "$total_bytes" 2>/dev/null || echo "$total_bytes bytes")

echo
echo "==> Done: $count file(s), $human_size"
echo "    manifest: $OUT_DIR/version.json"
echo
echo "Next steps:"
echo "  1. Upload the contents of $OUT_DIR to the nginx root that serves /update/"
echo "       rsync -av --delete $OUT_DIR/ user@cloud:/var/www/quickai/update/"
echo "  2. Make sure nginx does not cache version.json (see scripts/nginx-update.conf.sample)"
echo "  3. Verify from a workstation:"
echo "       curl -k https://cloud:52252/update/version.json"
