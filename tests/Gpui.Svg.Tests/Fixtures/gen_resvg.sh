#!/usr/bin/env bash
# Renders references for the given fixtures with the resvg CLI at the version GPUI uses
# (Cargo.lock: resvg 0.51.0; `cargo install resvg --version 0.51.0`), with the repository's fonts
# so text fixtures match: 12x zoom, box-filtered to 3x in premultiplied space as generate.py does.
#   RESVG=/path/to/resvg ./gen_resvg.sh text_*.svg
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
fonts="$here/../../../.references/gpui/assets/fonts"
for svg in "$@"; do
  out="$(mktemp --suffix .png)"
  "${RESVG:-resvg}" --skip-system-fonts --use-fonts-dir "$fonts/ibm-plex-sans" --use-fonts-dir "$fonts/lilex" \
    --sans-serif-family "IBM Plex Sans" --serif-family "IBM Plex Sans" --monospace-family Lilex \
    --font-family "IBM Plex Sans" --zoom 12 "$svg" "$out"
  python3 -I -c '
import sys
from PIL import Image
big = Image.open(sys.argv[1]).convert("RGBa")
big.resize((big.width // 4, big.height // 4), Image.BOX).convert("RGBA").save(sys.argv[2], optimize=True)
' "$out" "${svg%.svg}.ref.png"
  rm -f "$out"
done
