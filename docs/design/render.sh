#!/usr/bin/env bash
# Renders the cover (docs/design/cover.html) to PNG with headless Chromium.
# Usage: CHROME=/caminho/chrome-headless-shell ./docs/design/render.sh
set -euo pipefail
cd "$(dirname "$0")/../.."
CHROME="${CHROME:-$(ls ~/.cache/ms-playwright/chromium_headless_shell-*/chrome-headless-shell-linux64/chrome-headless-shell 2>/dev/null | sort | tail -1)}"
SRC="file://$PWD/docs/design/cover.html"
mkdir -p docs/images
common=(--headless --no-sandbox --disable-gpu --hide-scrollbars --window-size=1280,640 --virtual-time-budget=2000)
"$CHROME" "${common[@]}" --force-device-scale-factor=2 --screenshot="$PWD/docs/images/cover.png" "$SRC"
"$CHROME" "${common[@]}" --force-device-scale-factor=1 --screenshot="$PWD/docs/images/social-preview.png" "$SRC"
