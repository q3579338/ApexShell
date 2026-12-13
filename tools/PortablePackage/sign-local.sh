#!/bin/sh
# For a trusted local preview build on macOS. No Developer ID or notarization.
set -eu
[ "$(/usr/bin/uname -s)" = Darwin ] || { echo 'Run on macOS only.' >&2; exit 1; }
cd "$(dirname "$0")"
app=./ApexShell.app
fw="$app/Contents/Frameworks"
bridge="$app/Contents/Resources/bridge"
[ -x "$bridge/ApexShell.Bridge" ] && [ -x "$bridge/xray" ] && [ -x "$app/Contents/MacOS/ApexShell" ] ||
    { echo 'Keep this script next to the unpacked ApexShell.app.' >&2; exit 1; }

sign() {
    /usr/bin/codesign --force --timestamp=none --sign - "$1"
}

# Preserve valid upstream signatures on standalone runtimes and libraries.
for item in "$bridge/ApexShell.Bridge" "$bridge/xray" "$bridge/createdump" "$bridge"/*.dylib \
    "$fw"/*.framework/Versions/A/Libraries/*.dylib \
    "$fw"/*.framework/Versions/A/Helpers/* \
    "$fw"/*.framework/Versions/A/Resources/ShipIt
do
    [ -f "$item" ] || continue
    /usr/bin/codesign --verify --strict "$item" 2>/dev/null || sign "$item"
done
for item in "$fw"/*.framework "$fw"/ApexShell\ Helper*.app; do
    sign "$item"
done
sign "$app"
/usr/bin/codesign --verify --deep --strict --verbose=2 "$app"
/usr/bin/codesign --verify --strict "$bridge/ApexShell.Bridge"
/usr/bin/codesign --verify --strict "$bridge/xray"
