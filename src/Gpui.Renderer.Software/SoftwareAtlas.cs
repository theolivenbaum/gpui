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

/// <summary>A shelf bin packer: rows of increasing y, each as tall as its tallest tile.</summary>
internal sealed class ShelfAllocator
{
    private readonly List<(int Y, int Height, int X)> _shelves = [];
    private int _nextY;

    public bool TryAllocate(int width, int height, int size, out int x, out int y)
    {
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
            // Space is reclaimed only when the atlas is cleared; shelves don't free tiles.
            _tiles.Remove(key);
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
        foreach (AtlasTexture candidate in _textures)
        {
            if (candidate.Id.Kind == kind && candidate.Allocator.TryAllocate(paddedWidth, paddedHeight, candidate.Size, out x, out y))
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
            if (!texture.Allocator.TryAllocate(paddedWidth, paddedHeight, size, out x, out y))
            {
                return null;
            }
        }
        x += Padding;
        y += Padding;
        int stride = texture.Size;
        switch (kind)
        {
            case AtlasTextureKind.Monochrome:
                for (int row = 0; row < height; row++)
                {
                    raster.Bytes.AsSpan(row * width, width).CopyTo(texture.Alpha.AsSpan(((y + row) * stride) + x));
                }
                break;
            case AtlasTextureKind.Polychrome:
            case AtlasTextureKind.Subpixel:
                ReadOnlySpan<uint> source = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(raster.Bytes);
                for (int row = 0; row < height; row++)
                {
                    source.Slice(row * width, width).CopyTo(texture.Bgra.AsSpan(((y + row) * stride) + x));
                }
                break;
        }
        return new AtlasTile(texture.Id, new TileId(_nextTileId++), Padding,
            new Bounds<DevicePixels>(new Point<DevicePixels>(x, y), new Size<DevicePixels>(width, height)));
    }
}
