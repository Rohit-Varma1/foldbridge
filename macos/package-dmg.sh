#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"

version="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' Info.plist)"
commit="$(git rev-parse --short=7 HEAD)"
architecture="$(uname -m)"
output="${1:-$PWD/dist/FoldBridge-v${version}-dev.${commit}-macOS-${architecture}.dmg}"

# The file name carries the commit, so it must describe exactly what is packaged.
if [[ -n "$(git status --porcelain -- .)" ]]; then
    echo "Commit the Mac companion before packaging; the DMG name records the commit." >&2
    exit 1
fi

if [[ -e "$output" ]]; then
    echo "Refusing to replace an existing disk image: $output" >&2
    exit 1
fi

./build-app.sh
mkdir -p "$(dirname "$output")"
staging="$(mktemp -d "$PWD/.build/dmg.XXXXXX")"
trap 'rm -rf "$staging"' EXIT

ditto dist/FoldBridge.app "$staging/FoldBridge.app"
ln -s /Applications "$staging/Applications"
cp Install.txt "$staging/Read Me.txt"
codesign --verify --strict "$staging/FoldBridge.app"

hdiutil create -volname FoldBridge -srcfolder "$staging" -format UDZO -fs HFS+ "$output"
hdiutil verify "$output"
shasum -a 256 "$output"
echo "Packaged: $output"
