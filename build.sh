#!/bin/sh
# Builds "~/Applications/RAMTree.app". Needs Xcode or its command line tools.
# Installed next to StorageTree, outside this folder, so iCloud tags cannot break its signature.
set -e
cd "$(dirname "$0")"
app="$HOME/Applications/RAMTree.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp AppIcon.icns "$app/Contents/Resources/"
cat > "$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleIdentifier</key><string>local.ramtree</string>
<key>CFBundleName</key><string>RAMTree</string>
<key>CFBundleExecutable</key><string>RAMTree</string>
<key>CFBundleIconFile</key><string>AppIcon</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>1.0</string>
<key>CFBundleVersion</key><string>1</string>
<key>LSMinimumSystemVersion</key><string>14.0</string>
<key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
swiftc -swift-version 5 -O -wmo -target "$(uname -m)-apple-macos14.0" -Xlinker -dead_strip main.swift -o "$app/Contents/MacOS/RAMTree"
strip -x "$app/Contents/MacOS/RAMTree"
# Signed with your own identity if there is one, otherwise ad hoc ("-").
id=$(security find-identity -v -p codesigning | awk '/Apple Development|Developer ID/ {print $2; exit}')
codesign --force --options runtime --sign "${id:--}" "$app"
echo "Built $app"
