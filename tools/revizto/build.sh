#!/usr/bin/env bash
# Builds the Revizto search set check zips for Windows and Mac:  tools/revizto/build.sh <out-dir>
set -euo pipefail
here="$(cd "$(dirname "$0")/../.." && pwd)"
out="$(mkdir -p "$1" && cd "$1" && pwd)"; name="Revizto search set check"; tool="$here/tools/revizto"
for r in win-x64 osx-arm64 osx-x64; do
  dotnet publish "$here/src/BimRevizto" -c Release -r $r --self-contained true -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "$out/publish/$r" -nologo -v q
done
win="$out/win/$name"; mac="$out/mac/$name"; mkdir -p "$win/windows" "$mac/mac-apple-silicon" "$mac/mac-intel"
cp "$out/publish/win-x64/ReviztoSearchSetCheck.exe" "$win/windows/"; cp "$tool/Start search set check.cmd" "$tool/README.txt" "$win/"
cp "$out/publish/osx-arm64/ReviztoSearchSetCheck" "$mac/mac-apple-silicon/"; cp "$out/publish/osx-x64/ReviztoSearchSetCheck" "$mac/mac-intel/"
cp "$tool/Start search set check.command" "$tool/README.txt" "$mac/"; chmod +x "$mac"/*.command "$mac"/mac-*/*
(cd "$out/win" && rm -f "../$name for Windows.zip" && zip -qr "../$name for Windows.zip" "$name")
(cd "$out/mac" && rm -f "../$name for Mac.zip" && zip -qry "../$name for Mac.zip" "$name")
