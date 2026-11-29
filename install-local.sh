#!/bin/bash
# Put the current build into a metalport mod profile, laid out like a normal install so the dashboard and mp-mods list it.
#   usage: ./install-local.sh [profile name, default vanilla-plus-dev]      (close the game first; run ./build-mac.sh before)
set -eu
cd "$(dirname "$0")"
PROFILE_NAME="${1:-vanilla-plus-dev}"
PACKAGE="zeriaxdev-LiveRadio"
BASE="$HOME/Library/Application Support/metalport/mods/local.repo.port"
if [ "$PROFILE_NAME" = "default" ]; then PROFILE="$BASE"; else PROFILE="$BASE/profiles/$PROFILE_NAME"; fi

[ -d "$PROFILE/BepInEx" ] || { echo "No such profile: $PROFILE_NAME"; exit 1; }
[ -f build/LiveRadio.dll ] || { echo "Run ./build-mac.sh first."; exit 1; }
if ps -axo command= | grep -q '[/]Contents/MacOS/REPO'; then echo "Close R.E.P.O. first."; exit 1; fi

VERSION=$(sed -n 's/.*"version_number": *"\([^"]*\)".*/\1/p' manifest.json)
PLUGINS="$PROFILE/BepInEx/plugins/$PACKAGE"
INFO="$PROFILE/packages/$PACKAGE"
mkdir -p "$PLUGINS" "$INFO"

cp build/LiveRadio.dll "$PLUGINS/LiveRadio.dll"
cp manifest.json icon.png README.md CHANGELOG.md "$INFO/"
cp LiveRadio/NLayer/LICENSE.txt "$PLUGINS/LICENSE-NLayer.txt"
cp LiveRadio/SharpJaad/LICENSE.txt "$PLUGINS/LICENSE-SharpJaad.txt"
printf '{"version": "%s", "dependencies": ["BepInEx-BepInExPack-5.4.2305", "REPOModding-MenuLib-2.6.3"]}\n' "$VERSION" > "$INFO/metalport.json"

echo "Installed $PACKAGE $VERSION into profile '$PROFILE_NAME'."
