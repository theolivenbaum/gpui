#!/usr/bin/env bash
# Renders references for the given fixtures with the resvg CLI at the version GPUI uses
# (Cargo.lock: resvg 0.51.0; `cargo install resvg --version 0.51.0`), with the repository's fonts
# so text fixtures match: 12x zoom, box-filtered to 3x in premultiplied space as generate.py does.
# Fixtures under exact/ are rendered at their own size instead (EXACT=1 is implied there), so the
# filter kernels can be compared pixel for pixel.
#   RESVG=/path/to/resvg ./gen_resvg.sh text_*.svg exact/f_*.svg
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
fonts="$here/../../../.references/gpui/assets/fonts"
for svg in "$@"; do
  out="$(mktemp --suffix .png)"
  zoom=12
  case "$svg" in exact/*|*/exact/*) zoom=1 ;; esac
  "${RESVG:-resvg}" --skip-system-fonts --use-fonts-dir "$fonts/ibm-plex-sans" --use-fonts-dir "$fonts/lilex" \
    --sans-serif-family "IBM Plex Sans" --serif-family "IBM Plex Sans" --monospace-family Lilex \
    --font-family "IBM Plex Sans" --zoom "$zoom" "$svg" "$out"
  if [ "$zoom" = 1 ]; then
    cp "$out" "${svg%.svg}.ref.png"
  else
    python3 -I -c '
import sys
from PIL import Image
big = Image.open(sys.argv[1]).convert("RGBa")
big.resize((big.width // 4, big.height // 4), Image.BOX).convert("RGBA").save(sys.argv[2], optimize=True)
' "$out" "${svg%.svg}.ref.png"
  fi
  rm -f "$out"
done
