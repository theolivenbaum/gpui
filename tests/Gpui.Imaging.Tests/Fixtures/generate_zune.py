"""Writes `name.zune.z` for every JPEG fixture: what the `image` crate GPUI uses (0.25.10, decoding JPEGs with
zune-jpeg 0.5.15) yields, as zlib of width, height, frame count (1) as little-endian uint32 and straight RGBA8
pixels, without EXIF orientation (the image crate leaves it to the caller). Build the oracle in ../tools/imgoracle
(`cargo build --release`) and run: python -I generate_zune.py path/to/imgoracle (from this directory).
"""
import glob, os, struct, subprocess, sys, tempfile, zlib

oracle = sys.argv[1]

# A larger 4:2:0 image of several MCU rows and columns, with an even size (so the last pixels' neighbors are padding) and strong chroma edges, so upsampling at
# MCU boundaries and against the padding is covered (made once; its libjpeg reference as generate.py writes them).
if not os.path.exists('jpeg_420_large.jpg'):
    import random
    from PIL import Image
    rnd = random.Random(420)
    img = Image.new('RGB', (202, 154))
    px = img.load()
    for y in range(154):
        for x in range(202):
            px[x, y] = ((x * 255) // 201 if (x // 13 + y // 11) % 2 else 255 - (y * 255) // 153,
                        rnd.randrange(256) if (x * y) % 7 == 0 else (x ^ y) & 255,
                        255 if (x - 101) ** 2 + (y - 77) ** 2 < 2500 else 0)
    img.save('jpeg_420_large.jpg', 'JPEG', quality=70, subsampling=2)
    ref = Image.open('jpeg_420_large.jpg').convert('RGBA')
    open('jpeg_420_large.rgba.z', 'wb').write(zlib.compress(struct.pack("<III", 202, 154, 1) + ref.tobytes(), 9))
for jpeg in sorted(glob.glob('*.jpg')):
    with tempfile.TemporaryDirectory() as tmp:
        out = os.path.join(tmp, 'out')
        subprocess.run([oracle, jpeg, out], check=True)
        data = open(out, 'rb').read()
    w, h, n = struct.unpack('<III', data[:12])
    pixels = data[16:16 + w * h * 4]
    open(jpeg[:-4] + '.zune.z', 'wb').write(zlib.compress(struct.pack('<III', w, h, 1) + pixels, 9))
    print(jpeg, w, h)
