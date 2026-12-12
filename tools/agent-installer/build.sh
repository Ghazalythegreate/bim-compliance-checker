#!/usr/bin/env bash
# Builds the BIM Agent zips for Mac (Apple silicon + Intel in one) and Windows.
#   tools/agent-installer/build.sh <out-dir> <sample.bimpkg> [rules-or-profile.json ...]
# Rule sets and profiles given are packed into Rules/ (client files stay out of the repo).
set -euo pipefail
here="$(cd "$(dirname "$0")/../.." && pwd)"
out="$(mkdir -p "$1" && cd "$1" && pwd)"; sample="$2"; shift 2
pub="$out/publish"; rm -rf "$pub"
for r in osx-arm64 osx-x64 win-x64; do
  dotnet publish "$here/src/BimAgent" -c Release -r $r --self-contained true -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "$pub/$r" -nologo -v q
done
common() {
  mkdir -p "$1/Rules" "$1/Samples"
  cp "$here/tools/agent-installer/README.txt" "$1/"
  cp "$sample" "$1/Samples/"
  for f in "${rules[@]}"; do cp "$f" "$1/Rules/"; done
}
rules=("$@")
mac="$out/mac/BIM Agent"; rm -rf "$out/mac"; mkdir -p "$mac/mac-apple-silicon" "$mac/mac-intel"
cp "$pub/osx-arm64/BimAgent" "$mac/mac-apple-silicon/"; cp "$pub/osx-x64/BimAgent" "$mac/mac-intel/"
cp "$here/tools/agent-installer/Start BIM Agent.command" "$mac/"; chmod +x "$mac/Start BIM Agent.command" "$mac"/mac-*/BimAgent
common "$mac"
win="$out/win/BIM Agent"; rm -rf "$out/win"; mkdir -p "$win/windows"
cp "$pub/win-x64/BimAgent.exe" "$win/windows/"; cp "$here/tools/agent-installer/Start BIM Agent.cmd" "$win/"
common "$win"
(cd "$out/mac" && rm -f "../BIM Agent for Mac.zip" && zip -qry "../BIM Agent for Mac.zip" "BIM Agent")
(cd "$out/win" && rm -f "../BIM Agent for Windows.zip" && zip -qr "../BIM Agent for Windows.zip" "BIM Agent")
ls -la "$out"/*.zip
