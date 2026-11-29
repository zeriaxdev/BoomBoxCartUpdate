#!/bin/bash
# Build the mod on macOS without Visual Studio or NuGet: compile the sources with the .NET SDK's own C# compiler (Roslyn)
# against the game's own libraries, BepInEx and MenuLib. Output: build/LiveRadio.dll
#   usage: ./build-mac.sh [path/to/Managed] [path/to/BepInEx/core] [path/to/MenuLib.dll]
set -eu
cd "$(dirname "$0")"
MANAGED="${1:-/Applications/R.E.P.O.app/Contents/Resources/Data/Managed}"
CORE="${2:-$HOME/Library/Application Support/metalport/mods/local.repo.port/profiles/vanilla-plus-dev/BepInEx/core}"
PROFILE="$HOME/Library/Application Support/metalport/mods/local.repo.port/profiles/vanilla-plus-dev/BepInEx"
MENULIB="${3:-$PROFILE/plugins/REPOModding-MenuLib/MenuLib.dll}"
CSC=$(ls -d /usr/local/share/dotnet/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | sort -V | tail -1 || true)
[ -n "$CSC" ] || { echo "No .NET SDK found (need csc.dll under /usr/local/share/dotnet/sdk)"; exit 1; }
[ -f "$MANAGED/Assembly-CSharp.dll" ] || { echo "Game libraries not found in: $MANAGED"; exit 1; }
[ -f "$MENULIB" ] || { echo "MenuLib.dll not found: $MENULIB"; exit 1; }
[ -f "$CORE/BepInEx.dll" ] || { echo "BepInEx core not found in: $CORE"; exit 1; }

REFS=()
for f in mscorlib netstandard System System.Core System.Xml System.Xml.Linq System.Data System.Numerics System.Net.Http System.IO.Compression System.IO.Compression.FileSystem Newtonsoft.Json Assembly-CSharp \
         Photon3Unity3D PhotonRealtime PhotonUnityNetworking PhotonUnityNetworking.Utilities Unity.InputSystem Unity.InputSystem.ForUI Unity.TextMeshPro UnityEngine.UI System.Memory System.Runtime.CompilerServices.Unsafe System.Buffers; do
  [ -f "$MANAGED/$f.dll" ] && REFS+=("-reference:$MANAGED/$f.dll")
done
for f in "$MANAGED"/UnityEngine.dll "$MANAGED"/UnityEngine.*Module.dll; do REFS+=("-reference:$f"); done
REFS+=("-reference:$CORE/BepInEx.dll" "-reference:$CORE/0Harmony.dll" "-reference:$MENULIB")

mkdir -p build
SOURCES=()
while IFS= read -r f; do SOURCES+=("$f"); done < <(find LiveRadio -name '*.cs')
dotnet "$CSC" -nologo -nostdlib+ -noconfig -target:library -langversion:latest -nullable:disable -unsafe -warn:0 \
  -out:build/LiveRadio.dll "${REFS[@]}" "${SOURCES[@]}"
echo "built build/LiveRadio.dll"

# the Thunderstore package: manifest.json, icon.png, README.md, CHANGELOG.md, LICENSE and the DLL at the top level
VERSION=$(sed -n 's/.*"version_number": *"\([^"]*\)".*/\1/p' manifest.json)
rm -f "dist/LiveRadio-$VERSION.zip"
mkdir -p dist
cp LiveRadio/NLayer/LICENSE.txt build/LICENSE-NLayer.txt
cp LiveRadio/SharpJaad/LICENSE.txt build/LICENSE-SharpJaad.txt
zip -q -j "dist/LiveRadio-$VERSION.zip" manifest.json icon.png README.md CHANGELOG.md LICENSE.txt build/LICENSE-NLayer.txt build/LICENSE-SharpJaad.txt build/LiveRadio.dll
echo "packaged dist/LiveRadio-$VERSION.zip"
