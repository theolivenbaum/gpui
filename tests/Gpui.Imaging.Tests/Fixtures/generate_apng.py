"""Generates the APNG fixtures (run from this directory: python -I generate_apng.py).

The references come from the `image` crate GPUI uses (0.25.10 with png 0.18.1): `name.apng.z`
holds what its ApngDecoder yields (zlib of: width, height, frame count as little-endian uint32,
then per frame its delay in whole milliseconds and straight RGBA8 pixels), `name.rgba.z` the
still image GPUI decodes. Build the oracle in ../tools/imgoracle (`cargo build --release`) and pass
it as IMGORACLE=path; without it only the PNG files are written.
"""
import os, struct, subprocess, sys, tempfile, zlib


def chunk(t, d):
    c = struct.pack('>I', len(d)) + t + d
    return c + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)


def raw(rows):
    return zlib.compress(b''.join(b'\0' + bytes(r) for r in rows), 9)


def fctl(seq, w, h, x, y, num, den, dispose, blend):
    return chunk(b'fcTL', struct.pack('>IIIIIHHBB', seq, w, h, x, y, num, den, dispose, blend))


class Apng:
    def __init__(self, w, h, color=6, depth=8, plays=0):
        self.w, self.h, self.color, self.depth, self.plays = w, h, color, depth, plays
        self.out = b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, depth, color, 0, 0, 0))
        self.seq = 0
        self.frames = 0

    def actl(self, frames):
        self.out += chunk(b'acTL', struct.pack('>II', frames, self.plays))

    def extra(self, data):
        self.out += data

    def default(self, rows, control=None):
        if control is not None:
            self.out += fctl(self.seq, self.w, self.h, 0, 0, *control)
            self.seq += 1
        self.out += chunk(b'IDAT', raw(rows))

    def frame(self, rows, x, y, num, den, dispose, blend, split=False):
        w, h = len(rows[0]) // self.bpp(), len(rows)
        self.out += fctl(self.seq, w, h, x, y, num, den, dispose, blend)
        self.seq += 1
        data = raw(rows)
        parts = [data[:len(data) // 2], data[len(data) // 2:]] if split else [data]
        for part in parts:
            self.out += chunk(b'fdAT', struct.pack('>I', self.seq) + part)
            self.seq += 1

    def bpp(self):
        return {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[self.color] * self.depth // 8

    def save(self, name):
        open(name + '.png', 'wb').write(self.out + chunk(b'IEND', b''))


def solid(w, h, px):
    return [list(px) * w for _ in range(h)]


def pattern(w, h, f):
    return [[c for x in range(w) for c in f(x, y)] for y in range(h)]


W, H = 12, 9

# Blending over and source, every dispose op, a thumbnail default image, split fdAT data.
a = Apng(W, H, plays=3)
a.actl(4)
a.default(pattern(W, H, lambda x, y: (255, 255, 255, 255)))  # not part of the animation
a.frame(pattern(W, H, lambda x, y: (x * 20, y * 28, 128, 255)), 0, 0, 10, 100, 1, 0)
a.frame(pattern(6, 5, lambda x, y: (255, 0, 0, 60 + x * 30)), 2, 1, 1, 0, 2, 1)
a.frame(pattern(5, 4, lambda x, y: (0, 200, 0, 120)), 5, 4, 33, 1000, 0, 1, split=True)
a.frame(pattern(4, 4, lambda x, y: (0, 0, 255, 255 if (x + y) % 2 else 0)), 7, 3, 7, 3, 1, 0)
a.save('apng_ops')

# The default image is the first frame; palette with transparency.
p = Apng(8, 6, color=3)
p.extra(chunk(b'PLTE', bytes([255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 0])))
p.extra(chunk(b'tRNS', bytes([255, 128, 0])))
p.actl(2)
p.default([[(x + y) % 4 for x in range(8)] for y in range(6)], control=(1, 10, 0, 0))
p.frame([[1, 2, 3], [3, 2, 1]], 2, 2, 2, 10, 0, 1)
p.save('apng_palette')

# Grayscale with alpha, dispose to previous after an over-blended frame.
g = Apng(10, 7, color=4)
g.actl(3)
g.default(pattern(10, 7, lambda x, y: (x * 25, 255)), control=(5, 100, 0, 0))
g.frame(pattern(4, 3, lambda x, y: (200, 100)), 3, 2, 5, 100, 2, 1)
g.frame(pattern(3, 3, lambda x, y: (0, 255)), 0, 0, 5, 100, 0, 0)
g.save('apng_gray_previous')

# acTL announces more frames than there are: the frames before the missing one decode.
m = Apng(6, 6, color=2)
m.actl(3)
m.default(solid(6, 6, (10, 20, 30)), control=(1, 1, 0, 0))
m.frame(solid(2, 2, (250, 0, 0)), 1, 1, 1, 1, 0, 0)
m.save('apng_missing')

# Without acTL the fcTL/fdAT chunks are ignored: a still image without frames.
s = Apng(5, 5, color=2)
s.default(solid(5, 5, (1, 2, 3)))
s.frame(solid(2, 2, (9, 9, 9)), 0, 0, 1, 1, 0, 0)
s.save('apng_no_actl')

oracle = os.environ.get('IMGORACLE')
if oracle:
    for name in ['apng_ops', 'apng_palette', 'apng_gray_previous', 'apng_missing', 'apng_no_actl']:
        for mode, ext in [(['--apng'], '.apng.z'), ([], '.rgba.z')]:
            with tempfile.NamedTemporaryFile(delete=False) as t:
                path = t.name
            subprocess.run([oracle, name + '.png', path] + mode, check=True)
            data = open(path, 'rb').read()
            os.unlink(path)
            if mode:
                open(name + ext, 'wb').write(zlib.compress(data, 9))
            else:
                w, h, n = struct.unpack('<III', data[:12])
                open(name + ext, 'wb').write(zlib.compress(struct.pack('<III', w, h, 1) + data[16:], 9))
