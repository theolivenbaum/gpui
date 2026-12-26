"""Generates the WebP decoder fixtures with Pillow's libwebp. Run from this directory:

    python -I generate_webp.py

Each `name.webp` gets a reference `name.rgba.z` (same format as generate.py's) decoded by
libwebp through Pillow: straight RGBA frames, animations composited on the canvas.
"""
import struct, zlib, random
from PIL import Image, ImageDraw

random.seed(4321)
ICON = '../../../.references/gpui/crates/gpui/examples/image/app-icon.png'


def write_ref(name, frames):
    w, h = frames[0].size
    out = struct.pack('<III', w, h, len(frames))
    for f in frames:
        out += f.convert('RGBA').tobytes()
    open(name + '.rgba.z', 'wb').write(zlib.compress(out, 9))


def frames_of(path):
    img = Image.open(path)
    frames = []
    for i in range(getattr(img, 'n_frames', 1)):
        img.seek(i)
        frames.append(img.convert('RGBA').copy())
    return frames


def photo(w, h, alpha=False):
    """The app icon scaled to an odd size, with hard edges and a gradient over it."""
    img = Image.open(ICON).convert('RGBA').resize((w, h), Image.LANCZOS)
    draw = ImageDraw.Draw(img)
    draw.rectangle([w // 5, h // 4, w // 2, h // 2], fill=(220, 40, 30, 255))
    draw.line([0, h - 1, w - 1, 0], fill=(255, 255, 255, 255), width=2)
    for x in range(w):
        img.putpixel((x, h - 1), (x * 255 // w, 128, 255 - x * 255 // w, 255))
    if not alpha:
        flat = Image.new('RGBA', (w, h), (240, 240, 230, 255))
        flat.alpha_composite(img)
        return flat.convert('RGB')
    return img


def save(name, img, **kw):
    img.save(name + '.webp', 'WEBP', **kw)
    write_ref(name, frames_of(name + '.webp'))


save('webp_lossless', photo(48, 40, alpha=True), lossless=True, method=6, exact=True)
save('webp_lossless_fast', photo(33, 17), lossless=True, method=0, quality=0)
palette4 = Image.new('RGBA', (37, 21))
colors4 = [(255, 0, 0, 255), (0, 128, 255, 255), (255, 255, 255, 0), (20, 200, 60, 128)]
for y in range(21):
    for x in range(37):
        palette4.putpixel((x, y), colors4[(x // 3 + y // 2) % 4])
save('webp_lossless_palette4', palette4, lossless=True, exact=True)
palette2 = Image.new('RGB', (19, 13))
for y in range(13):
    for x in range(19):
        palette2.putpixel((x, y), (0, 0, 0) if (x * 7 + y * 3) % 5 < 2 else (250, 210, 0))
save('webp_lossless_palette2', palette2, lossless=True)
palette40 = Image.new('RGB', (30, 30))
for y in range(30):
    for x in range(30):
        palette40.putpixel((x, y), ((x * 40 // 30) * 6, 100, ((y * 40 // 30) % 7) * 30))
save('webp_lossless_palette_large', palette40, lossless=True)

save('webp_lossy', photo(61, 45), quality=75, method=4)
save('webp_lossy_q10', photo(50, 34), quality=10, method=6)
save('webp_lossy_q100', photo(23, 19), quality=100, method=2)
save('webp_lossy_alpha', photo(45, 37, alpha=True), quality=80, alpha_quality=100)
save('webp_lossy_alpha_q50', photo(31, 29, alpha=True), quality=60, alpha_quality=50, alpha_filter='best')

anim = []
for i in range(3):
    f = Image.new('RGBA', (32, 24), (0, 0, 0, 0))
    d = ImageDraw.Draw(f)
    d.rectangle([2 + i * 6, 3, 12 + i * 6, 14], fill=(30 + i * 90, 120, 200, 255))
    d.ellipse([16, 8 + i * 3, 30, 20 + i], fill=(250, 200, 0, 160))
    anim.append(f)
anim[0].save('webp_animated.webp', 'WEBP', save_all=True, append_images=anim[1:], duration=[70, 140, 210], loop=2, lossless=True)
write_ref('webp_animated', frames_of('webp_animated.webp'))
photo_frames = [photo(40, 30)] + [photo(40, 30).rotate(10 * i) for i in (1, 2)]
photo_frames[0].save('webp_animated_lossy.webp', 'WEBP', save_all=True, append_images=photo_frames[1:], duration=100, loop=0, quality=70, minimize_size=True)
write_ref('webp_animated_lossy', frames_of('webp_animated_lossy.webp'))
