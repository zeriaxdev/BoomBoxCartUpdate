#!/bin/bash
# Build the mod on macOS without Visual Studio or NuGet: compile the sources with the .NET SDK's own C# compiler (Roslyn)
# against the game's own libraries and BepInEx. Output: build/BoomBoxCartUpgradeMod.dll
#   usage: ./build-mac.sh [path/to/Managed] [path/to/BepInEx/core]
set -eu
cd "$(dirname "$0")"
MANAGED="${1:-/Applications/R.E.P.O.app/Contents/Resources/Data/Managed}"
CORE="${2:-$HOME/Library/Application Support/metalport/mods/local.repo.port/profiles/vanilla-plus-dev/BepInEx/core}"
CSC=$(ls -d /usr/local/share/dotnet/sdk/*/Roslyn/bincore/csc.dll 2>/dev/null | sort -V | tail -1 || true)
[ -n "$CSC" ] || { echo "No .NET SDK found (need csc.dll under /usr/local/share/dotnet/sdk)"; exit 1; }
[ -f "$MANAGED/Assembly-CSharp.dll" ] || { echo "Game libraries not found in: $MANAGED"; exit 1; }
[ -f "$CORE/BepInEx.dll" ] || { echo "BepInEx core not found in: $CORE"; exit 1; }

REFS=()
for f in mscorlib netstandard System System.Core System.Xml System.Xml.Linq System.Data System.Numerics System.Net.Http System.IO.Compression System.IO.Compression.FileSystem Newtonsoft.Json Assembly-CSharp \
         Photon3Unity3D PhotonRealtime PhotonUnityNetworking PhotonUnityNetworking.Utilities Unity.InputSystem Unity.InputSystem.ForUI; do
  [ -f "$MANAGED/$f.dll" ] && REFS+=("-reference:$MANAGED/$f.dll")
done
for f in "$MANAGED"/UnityEngine.dll "$MANAGED"/UnityEngine.*Module.dll; do REFS+=("-reference:$f"); done
REFS+=("-reference:$CORE/BepInEx.dll" "-reference:$CORE/0Harmony.dll")

mkdir -p build
SOURCES=()
while IFS= read -r f; do SOURCES+=("$f"); done < <(find BoomBoxCartMod -name '*.cs' ! -path '*/obj/*' ! -path '*/bin/*')
dotnet "$CSC" -nologo -nostdlib+ -noconfig -target:library -langversion:latest -nullable:disable -unsafe -warn:0 \
  -out:build/BoomBoxCartUpgradeMod.dll "${REFS[@]}" "${SOURCES[@]}"
echo "built build/BoomBoxCartUpgradeMod.dll"
