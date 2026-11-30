#!/usr/bin/env bash
# Writes the localized app name that Finder, the Dock and Launchpad show. The bundle on disk is SuperCelik.app, and macOS
# uses a localized name only when the unlocalized CFBundleDisplayName in Info.plist matches that file name (otherwise it
# shows the file name). So Info.plist says "SuperCelik" and these InfoPlist.strings carry the real name.
# The languages are those of CFBundleLocalizations. Russian matches the name on the App Store.
# Usage: bash scripts/localize-mac-name.sh <Contents/Resources directory>
set -euo pipefail
RES="${1:?output directory}"
for lang in ru en sr hu sq sk ro hr uk be; do
  name="Super Čelik"
  [ "$lang" = ru ] && name="Супер Челик"
  mkdir -p "$RES/$lang.lproj"
  printf '"CFBundleDisplayName" = "%s";\n"CFBundleName" = "%s";\n' "$name" "$name" > "$RES/$lang.lproj/InfoPlist.strings"
  plutil -lint -s "$RES/$lang.lproj/InfoPlist.strings"
done
