"""Renders reference images for the SVG fixtures with resvg (pip install resvg-py pillow).

    python -I generate.py

Writes `name.ref.png`: RGBA at 3x the intrinsic size, rendered at 12x and box-filtered down
(in premultiplied space), so the reference coverage is close to exact rather than resvg's
16-level anti-aliasing.
"""
import glob, io
import resvg_py
from PIL import Image

for path in sorted(glob.glob('*.svg')):
    svg = open(path).read()
    big = Image.open(io.BytesIO(bytes(resvg_py.svg_to_bytes(svg_string=svg, zoom=12.0)))).convert('RGBa')
    small = big.resize((big.width // 4, big.height // 4), Image.BOX).convert('RGBA')
    small.save(path[:-4] + '.ref.png', optimize=True)
print('ok')
