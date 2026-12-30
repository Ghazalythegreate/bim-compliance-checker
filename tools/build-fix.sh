#!/usr/bin/env bash
# Builds BIM Fix (applies the ticked findings Excel in Civil 3D) for 2024, 2025 and 2026 and packs its installer zip.
#   tools/build-fix.sh <out-dir>
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
out="$(mkdir -p "$1" && cd "$1" && pwd)"
dotnet="${DOTNET:-dotnet}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
version="$(sed -n 's/.*Number = "\([^"]*\)".*/\1/p' "$here/src/BimChecker.Core/ToolVersion.cs")"
[ -n "$version" ] || { echo "No version number in ToolVersion.cs" >&2; exit 1; }
stage="$out/BimFix"
rm -rf "$stage"; mkdir -p "$stage"
for v in 2024 2025 2026; do
  "$dotnet" build "$here/src/BimFix.Civil3D" -c Release -p:C3DVersion=$v -nologo -v q
  mkdir -p "$stage/Civil3D$v"
  cp "$here/src/BimFix.Civil3D/bin/Release/Civil3D$v/BimFix.Civil3D.dll" "$stage/Civil3D$v/"
done
cp "$here/tools/fix-installer/"* "$stage/"
sed -i "s/@VERSION@/$version/g" "$stage/install.ps1" "$stage/README.txt"
(cd "$out" && rm -f BimFix-setup.zip && zip -qr BimFix-setup.zip BimFix)
echo "Built $out/BimFix-setup.zip (version $version)"
