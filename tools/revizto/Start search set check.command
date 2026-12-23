#!/bin/bash
# Starts the Revizto search set check on a Mac. Keep this window open while you use it.
cd "$(dirname "$0")"
if [ "$(uname -m)" = "arm64" ]; then BIN="mac-apple-silicon/ReviztoSearchSetCheck"; else BIN="mac-intel/ReviztoSearchSetCheck"; fi
# Files from the internet are blocked by macOS until cleared; the program also needs a local signature.
xattr -dr com.apple.quarantine . 2>/dev/null
chmod +x "$BIN"
codesign --force --sign - "$BIN" >/dev/null 2>&1
exec "./$BIN"
