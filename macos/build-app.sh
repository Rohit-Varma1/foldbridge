#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
python3 Scripts/signing.py check
swift build -c release
binary_dir="$(swift build -c release --show-bin-path)"
app_dir="$PWD/dist/FoldBridge.app"
mkdir -p "$app_dir/Contents/MacOS" "$app_dir/Contents/Resources"
cp "$binary_dir/FoldBridgeMac" "$app_dir/Contents/MacOS/FoldBridgeMac"
cp Info.plist "$app_dir/Contents/Info.plist"
# The Mac icon uses the same artwork as the Windows companion.
iconset=.build/FoldBridge.iconset
rm -rf "$iconset" && mkdir -p "$iconset"
for size in 16 32 128 256 512; do
    sips -z "$size" "$size" ../windows/FoldBridge.Windows.App/Assets/FoldBridge-icon.png \
        --out "$iconset/icon_${size}x${size}.png" >/dev/null
    sips -z "$((size * 2))" "$((size * 2))" ../windows/FoldBridge.Windows.App/Assets/FoldBridge-icon.png \
        --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil --convert icns --output "$app_dir/Contents/Resources/FoldBridge.icns" "$iconset"
python3 Scripts/signing.py sign "$app_dir"
echo "Built: $app_dir"
