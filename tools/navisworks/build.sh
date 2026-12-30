#!/usr/bin/env bash
# Builds the Navisworks reader for 2024, 2025 and 2026 and packs the installer zip:  tools/navisworks/build.sh <out-dir>
# DOTNET overrides the dotnet command (needs the full .NET 8 SDK).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="$(mkdir -p "$1" && cd "$1" && pwd)"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
stage="$out/Navisworks reader"; bundle="$stage/BimCheckerNavisworks.bundle"
rm -rf "$stage"; mkdir -p "$bundle"
for v in 2024 2025 2026; do
  # The versions share an obj folder, so a leftover build must not be reused.
  "${DOTNET:-dotnet}" build "$here/../../src/BimChecker.Navisworks" -c Release -p:NavisVersion=$v -nologo -v q --no-incremental
  mkdir -p "$bundle/Contents/$v"
  cp "$here/../../src/BimChecker.Navisworks/bin/Release/Navisworks$v/BimChecker.Navisworks.dll" "$bundle/Contents/$v/"
done
cp "$here/PackageContents.xml" "$bundle/"
cp "$here/"{install.ps1,Install.cmd,Uninstall.cmd,README.txt} "$stage/"
(cd "$out" && rm -f navisworks-reader.zip && zip -qr navisworks-reader.zip "Navisworks reader")
echo "Built $out/navisworks-reader.zip"
