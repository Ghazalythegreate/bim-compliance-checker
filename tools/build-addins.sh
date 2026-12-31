#!/usr/bin/env bash
# Builds the Revit and Civil 3D add-ins for 2024, 2025 and 2026 and packs the installer zip.
#   tools/build-addins.sh <out-dir> [rules-or-profile.json ...]
# The rule sets and profiles given are packed into Rules/ (client files stay out of the repo).
# Needs the full .NET 8 SDK (Windows, or Linux with the Microsoft.NET.Sdk.WindowsDesktop targets). DOTNET overrides the dotnet command.
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
out="$(mkdir -p "$1" && cd "$1" && pwd)"; shift
dotnet="${DOTNET:-dotnet}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
stage="$out/BimChecker"
version="$(sed -n 's/.*Number = "\([^"]*\)".*/\1/p' "$here/src/BimChecker.Core/ToolVersion.cs")"
[ -n "$version" ] || { echo "No version number in ToolVersion.cs" >&2; exit 1; }
rm -rf "$stage"; mkdir -p "$stage/Rules"

for v in 2024 2025 2026; do
  "$dotnet" build "$here/src/BimChecker.Revit" -c Release -p:RevitVersion=$v -nologo -v q
  mkdir -p "$stage/Revit$v"
  cp "$here/src/BimChecker.Revit/bin/Release/Revit$v/"*.dll "$stage/Revit$v/"
  "$dotnet" build "$here/src/BimChecker.Civil3D" -c Release -p:C3DVersion=$v -nologo -v q
  mkdir -p "$stage/Civil3D$v"
  cp "$here/src/BimChecker.Civil3D/bin/Release/Civil3D$v/"*.dll "$stage/Civil3D$v/"
  # The engine for Civil 3D's Core Console lives beside the add-in: same helper files, and a folder Civil 3D trusts.
  "$dotnet" build "$here/src/BimChecker.Civil3D.Engine" -c Release -p:C3DVersion=$v -nologo -v q
  cp "$here/src/BimChecker.Civil3D.Engine/bin/Release/Civil3D$v/BimChecker.Civil3D.Engine.dll" "$stage/Civil3D$v/"
done
# The app and the program that reads drawings in the background, in one folder: they share the .NET that is inside.
"$dotnet" publish "$here/src/BimChecker.App" -c Release -r win-x64 -o "$stage/App" -nologo -v q
"$dotnet" publish "$here/src/BimChecker.Reader" -c Release -r win-x64 -o "$stage/App" -nologo -v q
rm -f "$stage/App/"*.pdb
python3 "$here/tools/installer/make_icons.py" "$stage/Revit2024"
for v in 2025 2026; do cp "$stage/Revit2024/"check*.png "$stage/Revit$v/"; done

cp "$here/tools/installer/"{install.ps1,uninstall.ps1,Install.cmd,Uninstall.cmd,README.txt} "$stage/"
sed -i "s/@VERSION@/$version/g" "$stage/install.ps1" "$stage/README.txt"
for f in "$@"; do cp "$f" "$stage/Rules/"; done
(cd "$out" && rm -f BimChecker-setup.zip && zip -qr BimChecker-setup.zip BimChecker)
echo "Built $out/BimChecker-setup.zip (version $version)"
