#!/bin/sh
# Installs or updates RAMTree in ~/Applications. No Xcode or administrator rights needed.
#   curl -fsSL https://raw.githubusercontent.com/brandonchanfennimore/RamTree/main/install.sh | sh
set -eu

main() {
    url="${RAMTREE_URL:-https://github.com/brandonchanfennimore/RamTree/releases/latest/download/RAMTree-mac.zip}"
    # Update the copy that is already there, if it came from the .dmg.
    if [ -z "${DEST:-}" ] && [ -d /Applications/RAMTree.app ]; then DEST=/Applications; fi
    dir="${DEST:-$HOME/Applications}"
    app="$dir/RAMTree.app"

    [ "$(uname -s)" = Darwin ] || fail "This installer is for macOS. On Windows, use install.ps1."
    [ "$(sw_vers -productVersion | cut -d. -f1)" -ge 14 ] || fail "RAMTree needs macOS 14 or later."
    if pgrep -qx RAMTree; then fail "RAMTree is running. Quit it, then try again."; fi

    tmp=$(mktemp -d)
    trap 'rm -rf "$tmp"' EXIT
    echo "Downloading RAMTree..."
    curl -fL --progress-bar "$url" -o "$tmp/app.zip"
    ditto -x -k "$tmp/app.zip" "$tmp"
    # Check the new copy before touching the old one.
    codesign --verify --strict "$tmp/RAMTree.app" || fail "The download is damaged. Try again."

    mkdir -p "$dir"
    rm -rf "$app"
    ditto "$tmp/RAMTree.app" "$app"
    echo "Installed $app"
    [ -n "${RAMTREE_NO_OPEN:-}" ] || open "$app"
}
fail() { echo "$1" >&2; exit 1; }

main  # on the last line, so a download that is cut short runs nothing
