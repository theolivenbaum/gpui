namespace Gpui.Renderer.Software;

/// <summary>One CPU atlas texture: 8-bit coverage (monochrome), premultiplied BGRA (polychrome) or B, G, R coverage (subpixel).</summary>
public sealed class AtlasTexture
{
    internal AtlasTexture(AtlasTextureId id, int size)
    {
        Id = id;
        Size = size;
        if (id.Kind is AtlasTextureKind.Polychrome or AtlasTextureKind.Subpixel)
        {
            Bgra = new uint[size * size];
        }
        else
        {
            Alpha = new byte[size * size];
        }
    }

    public AtlasTextureId Id { get; }

    public int Size { get; }

    public byte[]? Alpha { get; }

    public uint[]? Bgra { get; }

    internal ShelfAllocator Allocator { get; } = new();
}

/// <summary>
/// A shelf bin packer: rows of increasing y, each as tall as its tallest tile. Freed tiles go on a free list and are
/// handed to later tiles that fit in them (Rust's etagere allocator also reuses freed space).
/// </summary>
internal sealed class ShelfAllocator
{
    private readonly List<(int Y, int Height, int X)> _shelves = [];
    private readonly List<(int X, int Y, int Width, int Height)> _free = [];
    private int _nextY;

    /// <summary>Allocates a <paramref name="width"/> × <paramref name="height"/> slot; <paramref name="reused"/> when it was freed before (and may hold old pixels).</summary>
    public bool TryAllocate(int width, int height, int size, out int x, out int y, out bool reused)
    {
        reused = false;
        int best = -1;
        for (int i = 0; i < _free.Count; i++)
        {
            (_, _, int w, int h) = _free[i];
            // Like the shelves: a slot at most twice as tall, so small tiles don't take big ones.
            if (width <= w && height <= h && height >= h / 2 && (best < 0 || (w * h) < (_free[best].Width * _free[best].Height)))
            {
                best = i;
            }
        }
        if (best >= 0)
        {
            (x, y, _, _) = _free[best];
            _free.RemoveAt(best);
            reused = true;
            return true;
        }
        for (int i = 0; i < _shelves.Count; i++)
        {
            (int shelfY, int shelfHeight, int shelfX) = _shelves[i];
            if (height <= shelfHeight && height >= shelfHeight / 2 && shelfX + width <= size)
            {
                x = shelfX;
                y = shelfY;
                _shelves[i] = (shelfY, shelfHeight, shelfX + width);
                return true;
            }
        }
        if (_nextY + height <= size && width <= size)
        {
            _shelves.Add((_nextY, height, width));
            x = 0;
            y = _nextY;
            _nextY += height;
            return true;
        }
        x = y = 0;
        return false;
    }

    /// <summary>Returns a slot from <see cref="TryAllocate"/> for reuse.</summary>
    public void Free(int x, int y, int width, int height) => _free.Add((x, y, width, height));
}

/// <summary>A sprite atlas in CPU memory, used by <see cref="SoftwareRenderer"/>.</summary>
public sealed class SoftwareAtlas : IPlatformAtlas
{
    private const int TextureSize = 1024;
    private const int Padding = 1;
    private readonly Dictionary<AtlasKey, AtlasTile?> _tiles = [];
    private readonly List<AtlasTexture> _textures = [];
    private readonly Lock _lock = new();
    private uint _nextTileId;
    private long _bytesUploaded;

    public IReadOnlyList<AtlasTexture> Textures => _textures;

    public AtlasTexture Texture(AtlasTextureId id) => _textures[(int)id.Index];

    public AtlasTile? GetOrInsertWith(in AtlasKey key, Func<AtlasKey, RasterizedTile?> build)
    {
        lock (_lock)
        {
            if (_tiles.TryGetValue(key, out AtlasTile? cached))
            {
                return cached;
            }
            RasterizedTile? raster = build(key);
            AtlasTile? tile = raster is { } r && r.Size.Width.Value > 0 && r.Size.Height.Value > 0 ? Insert(key.TextureKind, r) : null;
            _tiles.Add(key, tile);
            return tile;
        }
    }

    public void Remove(in AtlasKey key)
    {
        lock (_lock)
        {
            if (_tiles.Remove(key, out AtlasTile? removed) && removed is { } tile && (int)tile.TextureId.Index < _textures.Count)
            {
                int padding = (int)tile.Padding;
                _textures[(int)tile.TextureId.Index].Allocator.Free(
                    tile.Bounds.Origin.X.Value - padding, tile.Bounds.Origin.Y.Value - padding,
                    tile.Bounds.Size.Width.Value + (2 * padding), tile.Bounds.Size.Height.Value + (2 * padding));
            }
        }
    }

    /// <summary>Bytes of pixels copied into the textures so far, by inserts and updates (for tests and diagnostics).</summary>
    public long BytesUploaded
    {
        get
        {
            lock (_lock)
            {
                return _bytesUploaded;
            }
        }
    }

    public bool UpdateTile(in AtlasKey key, Bounds<DevicePixels> region, ReadOnlySpan<byte> pixels, int sourceStride)
    {
        lock (_lock)
        {
            if (!_tiles.TryGetValue(key, out AtlasTile? cached) || cached is not { } tile
                || region.IsEmpty || region.Origin.X.Value < 0 || region.Origin.Y.Value < 0
                || region.Origin.X.Value + region.Size.Width.Value > tile.Bounds.Size.Width.Value
                || region.Origin.Y.Value + region.Size.Height.Value > tile.Bounds.Size.Height.Value)
            {
                return false;
            }
            AtlasTexture texture = _textures[(int)tile.TextureId.Index];
            int x = tile.Bounds.Origin.X.Value + region.Origin.X.Value, y = tile.Bounds.Origin.Y.Value + region.Origin.Y.Value;
            CopyRows(texture, x, y, region.Size.Width.Value, region.Size.Height.Value, pixels, sourceStride);
            return true;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _tiles.Clear();
            _textures.Clear();
        }
    }

    private AtlasTile? Insert(AtlasTextureKind kind, RasterizedTile raster)
    {
        int width = raster.Size.Width.Value;
        int height = raster.Size.Height.Value;
        int paddedWidth = width + (2 * Padding);
        int paddedHeight = height + (2 * Padding);
        AtlasTexture? texture = null;
        int x = 0, y = 0;
        bool reused = false;
        foreach (AtlasTexture candidate in _textures)
        {
            if (candidate.Id.Kind == kind && candidate.Allocator.TryAllocate(paddedWidth, paddedHeight, candidate.Size, out x, out y, out reused))
            {
                texture = candidate;
                break;
            }
        }
        if (texture is null)
        {
            int size = Math.Max(TextureSize, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(paddedWidth, paddedHeight)));
            texture = new AtlasTexture(new AtlasTextureId((uint)_textures.Count, kind), size);
            _textures.Add(texture);
            if (!texture.Allocator.TryAllocate(paddedWidth, paddedHeight, size, out x, out y, out reused))
            {
                return null;
            }
        }
        if (reused)
        {
            // A freed slot keeps the old tile's pixels: clear it, padding included, so sampling at the edges stays transparent.
            for (int row = 0; row < paddedHeight; row++)
            {
                int start = ((y + row) * texture.Size) + x;
                if (texture.Alpha is { } alpha)
                {
                    alpha.AsSpan(start, paddedWidth).Clear();
                }
                else
                {
                    texture.Bgra.AsSpan(start, paddedWidth).Clear();
                }
            }
        }
        x += Padding;
        y += Padding;
        int bytesPerPixel = kind == AtlasTextureKind.Monochrome ? 1 : 4;
        CopyRows(texture, x, y, width, height, raster.Bytes, width * bytesPerPixel);
        return new AtlasTile(texture.Id, new TileId(_nextTileId++), Padding,
            new Bounds<DevicePixels>(new Point<DevicePixels>(x, y), new Size<DevicePixels>(width, height)));
    }

    /// <summary>Copies <paramref name="height"/> rows of <paramref name="width"/> pixels to (<paramref name="x"/>, <paramref name="y"/>) of the texture.</summary>
    private void CopyRows(AtlasTexture texture, int x, int y, int width, int height, ReadOnlySpan<byte> source, int sourceStride)
    {
        int stride = texture.Size;
        switch (texture.Id.Kind)
        {
            case AtlasTextureKind.Monochrome:
                for (int row = 0; row < height; row++)
                {
                    source.Slice(row * sourceStride, width).CopyTo(texture.Alpha.AsSpan(((y + row) * stride) + x));
                }
                _bytesUploaded += (long)width * height;
                break;
            case AtlasTextureKind.Polychrome:
            case AtlasTextureKind.Subpixel:
                Span<byte> target = System.Runtime.InteropServices.MemoryMarshal.AsBytes(texture.Bgra.AsSpan());
                for (int row = 0; row < height; row++)
                {
                    source.Slice(row * sourceStride, width * 4).CopyTo(target[((((y + row) * stride) + x) * 4)..]);
                }
                _bytesUploaded += (long)width * height * 4;
                break;
        }
    }
}
