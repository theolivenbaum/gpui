"""Generates the decoder fixtures. Run from this directory with Pillow installed:

    python -I generate.py        (WebP fixtures: python -I generate_webp.py)

Each fixture `name.ext` gets a reference `name.rgba.z`: zlib-compressed straight RGBA8 frames
(width, height and frame count as little-endian uint32 header). PNG references come from the
samples the custom encoder wrote; the others come from Pillow's decoder.
"""
import io, struct, zlib, random
from PIL import Image, ImageOps

random.seed(1234)
W, H = 19, 13  # odd sizes exercise partial MCUs, bit packing and Adam7 edge passes


def write_ref(name, frames):
    w, h = frames[0].size
    out = struct.pack('<III', w, h, len(frames))
    for f in frames:
        out += f.convert('RGBA').tobytes()
    open(name + '.rgba.z', 'wb').write(zlib.compress(out, 9))


# ---- PNG: custom encoder for every color type / depth / filter / interlace -------------------

def chunk(t, d):
    c = struct.pack('>I', len(d)) + t + d
    return c + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)


def paeth(a, b, c):
    p = a + b - c
    pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
    return a if pa <= pb and pa <= pc else (b if pb <= pc else c)


def filter_rows(rows, bpp):
    out = b''
    prev = bytes(len(rows[0])) if rows else b''
    for i, row in enumerate(rows):
        ft = i % 5
        f = bytearray(len(row))
        for x in range(len(row)):
            a = row[x - bpp] if x >= bpp else 0
            b = prev[x]
            c = prev[x - bpp] if x >= bpp else 0
            v = row[x]
            f[x] = (v - [0, a, b, (a + b) // 2, paeth(a, b, c)][ft]) & 0xff
        out += bytes([ft]) + bytes(f)
        prev = row
    return out


def pack_row(samples, depth):
    if depth == 8:
        return bytes(samples)
    if depth == 16:
        return b''.join(struct.pack('>H', s) for s in samples)
    out = bytearray()
    acc = 0
    n = 0
    for s in samples:
        acc = (acc << depth) | s
        n += depth
        if n == 8:
            out.append(acc); acc = 0; n = 0
    if n:
        out.append(acc << (8 - n))
    return bytes(out)


ADAM7 = [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)]


def png(name, color_type, depth, pixels, interlace=False, plte=None, trns=None):
    """pixels: H rows of W tuples of raw samples."""
    channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[color_type]
    bpp = max(1, channels * depth // 8)

    def rows_for(xs, ys):
        return [pack_row([s for x in xs for s in pixels[y][x]], depth) for y in ys]

    raw = b''
    if interlace:
        for x0, y0, dx, dy in ADAM7:
            xs = list(range(x0, W, dx)); ys = list(range(y0, H, dy))
            if xs and ys:
                raw += filter_rows(rows_for(xs, ys), bpp)
    else:
        raw = filter_rows(rows_for(range(W), range(H)), bpp)
    data = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', W, H, depth, color_type, 0, 0, int(interlace)))
    if plte:
        data += chunk(b'PLTE', b''.join(bytes(c) for c in plte))
    if trns is not None:
        data += chunk(b'tRNS', trns)
    comp = zlib.compress(raw, 9)
    # Split IDAT to exercise concatenation.
    half = len(comp) // 2
    data += chunk(b'IDAT', comp[:half]) + chunk(b'IDAT', comp[half:]) + chunk(b'IEND', b'')
    open(name + '.png', 'wb').write(data)


def to8(v, depth):
    # 16-bit samples round to 8 bits as the image crate does: round(v * 255 / 65535).
    return (v + 128) // 257 if depth == 16 else v * 255 // ((1 << depth) - 1)


def ref_from_samples(name, color_type, depth, pixels, plte=None, trns_key=None, palette_alpha=None):
    img = Image.new('RGBA', (W, H))
    for y in range(H):
        for x in range(W):
            s = pixels[y][x]
            if color_type == 0:
                g = to8(s[0], depth); a = 0 if trns_key == s[0] else 255
                img.putpixel((x, y), (g, g, g, a))
            elif color_type == 2:
                r, g, b = (to8(v, depth) for v in s); a = 0 if trns_key == tuple(s) else 255
                img.putpixel((x, y), (r, g, b, a))
            elif color_type == 3:
                r, g, b = plte[s[0]]; a = palette_alpha[s[0]] if palette_alpha and s[0] < len(palette_alpha) else 255
                img.putpixel((x, y), (r, g, b, a))
            elif color_type == 4:
                g, a = (to8(v, depth) for v in s); img.putpixel((x, y), (g, g, g, a))
            else:
                img.putpixel((x, y), tuple(to8(v, depth) for v in s))
    write_ref(name, [img])


def gen_png(name, ct, depth, interlace=False, with_trns=False):
    maxv = (1 << depth) - 1
    channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[ct]
    if ct == 3:
        n = 1 << depth
        plte = [(random.randrange(256), random.randrange(256), random.randrange(256)) for _ in range(n)]
        pixels = [[(random.randrange(n),) for x in range(W)] for y in range(H)]
        alpha = [random.randrange(256) for _ in range(n // 2 + 1)] if with_trns else None
        png(name, ct, depth, pixels, interlace, plte, bytes(alpha) if alpha else None)
        ref_from_samples(name, ct, depth, pixels, plte, palette_alpha=alpha)
        return
    pixels = [[tuple(((x * 37 + y * 101 + c * 59) * (maxv // 31 + 1) + random.randrange(maxv // 8 + 1)) % (maxv + 1) for c in range(channels)) for x in range(W)] for y in range(H)]
    trns = None; key = None
    if with_trns:
        key = pixels[3][5] if ct == 2 else pixels[3][5][0]
        trns = b''.join(struct.pack('>H', v) for v in (key if ct == 2 else (key,)))
    png(name, ct, depth, pixels, interlace, trns=trns)
    ref_from_samples(name, ct, depth, pixels, trns_key=key)


for d in (1, 2, 4, 8, 16):
    gen_png(f'png_gray{d}', 0, d)
gen_png('png_gray8_trns', 0, 8, with_trns=True)
gen_png('png_gray2_trns', 0, 2, with_trns=True)
gen_png('png_rgb8', 2, 8)
gen_png('png_rgb16', 2, 16)
gen_png('png_rgb8_trns', 2, 8, with_trns=True)
gen_png('png_rgb16_trns', 2, 16, with_trns=True)
for d in (1, 2, 4, 8):
    gen_png(f'png_pal{d}', 3, d, with_trns=d != 2)
gen_png('png_graya8', 4, 8)
gen_png('png_graya16', 4, 16)
gen_png('png_rgba8', 6, 8)
gen_png('png_rgba16', 6, 16)
gen_png('png_rgba8_interlaced', 6, 8, interlace=True)
gen_png('png_pal4_interlaced', 3, 4, interlace=True, with_trns=True)
gen_png('png_gray1_interlaced', 0, 1, interlace=True)
gen_png('png_rgb16_interlaced', 2, 16, interlace=True)

# ---- JPEG via Pillow (libjpeg-turbo) --------------------------------------------------------

def photo(w, h):
    img = Image.new('RGB', (w, h))
    for y in range(h):
        for x in range(w):
            img.putpixel((x, y), (int(127 + 120 * ((x / w) - 0.5) * 2) & 255, (x * y) % 256, int(255 * y / h)))
    return img


src = photo(45, 31)
for name, kw in [
    ('jpeg_444', dict(subsampling=0, quality=92)),
    ('jpeg_422', dict(subsampling=1, quality=92)),
    ('jpeg_420', dict(subsampling=2, quality=92)),
    ('jpeg_420_progressive', dict(subsampling=2, quality=85, progressive=True)),
    ('jpeg_444_progressive', dict(subsampling=0, quality=95, progressive=True, optimize=True)),
    ('jpeg_420_restart', dict(subsampling=2, quality=90, restart_marker_blocks=3)),
    ('jpeg_progressive_restart', dict(subsampling=1, quality=80, progressive=True, restart_marker_rows=1)),
]:
    src.save(name + '.jpg', 'JPEG', **kw)
    write_ref(name, [Image.open(name + '.jpg')])
src.convert('L').save('jpeg_gray.jpg', 'JPEG', quality=90)
write_ref('jpeg_gray', [Image.open('jpeg_gray.jpg')])
src.convert('L').save('jpeg_gray_progressive.jpg', 'JPEG', quality=90, progressive=True)
write_ref('jpeg_gray_progressive', [Image.open('jpeg_gray_progressive.jpg')])
src.convert('CMYK').save('jpeg_cmyk.jpg', 'JPEG', quality=95)
write_ref('jpeg_cmyk', [Image.open('jpeg_cmyk.jpg').convert('RGB')])
exif = Image.Exif(); exif[0x0112] = 6
src.save('jpeg_exif6.jpg', 'JPEG', quality=92, exif=exif.tobytes())
write_ref('jpeg_exif6', [ImageOps.exif_transpose(Image.open('jpeg_exif6.jpg'))])
exif[0x0112] = 3
src.save('jpeg_exif3.jpg', 'JPEG', quality=92, exif=exif.tobytes(), subsampling=0)
write_ref('jpeg_exif3', [ImageOps.exif_transpose(Image.open('jpeg_exif3.jpg'))])

# ---- GIF: frames built from exact palette colors ---------------------------------------------

colors = [(255, 0, 0), (0, 160, 0), (0, 0, 255), (250, 220, 20), (255, 255, 255)]
frames = []
for i in range(4):
    f = Image.new('RGBA', (24, 16), (0, 0, 0, 0))
    for y in range(16):
        for x in range(24):
            if (x + i * 3) % 8 < 5 and y > i:
                f.putpixel((x, y), colors[(x // 4 + i) % len(colors)] + (255,))
    frames.append(f)
frames[0].save('gif_animated.gif', save_all=True, append_images=frames[1:], duration=[50, 120, 200, 80], loop=0, disposal=2, transparency=0)
write_ref('gif_animated', frames)
# Disposal 1 (keep): later frames draw on top of earlier ones.
keep = [Image.new('RGBA', (16, 16), (0, 0, 0, 0))]
for i in range(3):
    f = keep[-1].copy()
    for y in range(4 * i, 4 * i + 4):
        for x in range(16):
            f.putpixel((x, y), colors[i] + (255,))
    keep.append(f)
keep = keep[1:]
keep[0].save('gif_keep.gif', save_all=True, append_images=keep[1:], duration=100, loop=3, disposal=1)
write_ref('gif_keep', keep)
still = photo(20, 12).quantize(32)
still.save('gif_still.gif', interlace=True)
write_ref('gif_still', [Image.open('gif_still.gif').convert('RGBA')])

# ---- BMP via Pillow --------------------------------------------------------------------------

bsrc = photo(21, 11)
bsrc.save('bmp_24.bmp')
write_ref('bmp_24', [Image.open('bmp_24.bmp')])
bsrc.quantize(200).save('bmp_8.bmp')
write_ref('bmp_8', [Image.open('bmp_8.bmp').convert('RGBA')])
bsrc.convert('1').save('bmp_1.bmp')
write_ref('bmp_1', [Image.open('bmp_1.bmp').convert('RGBA')])
rgba = bsrc.convert('RGBA'); rgba.putalpha(Image.linear_gradient('L').resize(bsrc.size))
rgba.save('bmp_32.bmp')
write_ref('bmp_32', [Image.open('bmp_32.bmp').convert('RGBA')])
# Top-down 24-bit: negate the height in the header and flip the rows.
data = bytearray(open('bmp_24.bmp', 'rb').read())
off = struct.unpack_from('<I', data, 10)[0]
h = struct.unpack_from('<i', data, 22)[0]
row = ((bsrc.size[0] * 24 + 31) // 32) * 4
rows = [data[off + i * row: off + (i + 1) * row] for i in range(h)]
data[off:off + row * h] = b''.join(reversed(rows))
struct.pack_into('<i', data, 22, -h)
open('bmp_24_topdown.bmp', 'wb').write(bytes(data))
write_ref('bmp_24_topdown', [bsrc])
print('ok')
