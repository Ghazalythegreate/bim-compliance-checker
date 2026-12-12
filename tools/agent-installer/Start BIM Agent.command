#!/bin/bash
# Starts the BIM Agent on a Mac. Double-click this file (the first time: right-click > Open > Open).
cd "$(dirname "$0")"
if [ "$(uname -m)" = "arm64" ]; then BIN="mac-apple-silicon/BimAgent"; else BIN="mac-intel/BimAgent"; fi
# Files downloaded from the internet are blocked by macOS until cleared; the program also needs a local signature.
xattr -dr com.apple.quarantine . 2>/dev/null
chmod +x "$BIN"
codesign --force --sign - "$BIN" >/dev/null 2>&1
echo "Starting the BIM Agent. Your browser will open in a moment."
echo "Keep this window open while you use it. Close it to stop the BIM Agent."
echo
exec "./$BIN"
