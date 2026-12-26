using System.Numerics;
using Gpui.Renderer.Vulkan;

namespace Gpui.Renderer.Metal;

/// <summary>Creates, writes and destroys atlas textures (Metal textures on macOS; memory in tests).</summary>
internal interface IAtlasTextureBackend
{
    /// <summary>A new <paramref name="size"/>² texture for <paramref name="kind"/>, its texels transparent.</summary>
    nint CreateTexture(AtlasTextureKind kind, int size);

    /// <summary>Writes rows <paramref name="stride"/> bytes apart into a rectangle of the texture (<c>replaceRegion:</c>).</summary>
    void Upload(nint texture, AtlasTextureKind kind, int x, int y, int width, int height, ReadOnlySpan<byte> pixels, int stride);

    void Destroy(nint texture);
}

/// <summary>
/// The sprite atlas in Metal textures (Rust's <c>MetalAtlas</c>): R8 coverage for monochrome tiles, BGRA8 for
/// polychrome (premultiplied) and subpixel (B, G, R coverage) tiles, packed on the CPU (<see cref="ShelfPacker"/>,
/// shared with the Vulkan atlas) with a transparent texel of padding. Textures use shared storage on Apple GPUs and
/// managed storage elsewhere, so tiles are written straight from the CPU (<c>replaceRegion:</c>) when inserted, as in
/// Rust; no upload pass is needed.
/// <para>
/// A removed tile's space can't be handed out while a frame that may sample it is still on the GPU: as Rust's
/// <c>pending_deallocations</c>, it is freed once every frame begun before the removal has completed
/// (<see cref="BeginFrame"/>/<see cref="EndFrame"/>). Texture ids are unique process-wide and never reused, so sprites
/// that refer to a texture evicted by <see cref="Clear"/> miss (<see cref="TryGetTexture"/>) instead of sampling the
/// wrong pixels.
/// </para>
/// </summary>
public sealed class MetalAtlas : IPlatformAtlas, IDisposable
{
    private const int DefaultTextureSize = 1024;
    private const int Padding = 1;

    /// <summary>The largest 2D texture Metal supports on Macs (Rust's <c>MAX_TEXTURE_SIZE</c>; Metal aborts on larger).</summary>
    public const int MaxTextureSize = 16384;

    private static uint s_nextTextureIndex;

    private readonly IAtlasTextureBackend _backend;
    private readonly Lock _lock = new();
    private readonly Dictionary<AtlasKey, AtlasTile?> _tiles = [];
    private readonly Dictionary<uint, Texture> _textures = [];
    private readonly List<Texture>[] _byKind = [[], [], []];
    private readonly List<ulong> _inFlight = [];
    private readonly List<PendingFree> _pendingFrees = [];
    private byte[] _scratch = [];
    private ulong _nextFrame;
    private uint _nextTileId;
    private long _bytesUploaded;
    private bool _disposed;

    private sealed class Texture(AtlasTextureId id, nint handle, int size)
    {
        public AtlasTextureId Id { get; } = id;
        public nint Handle { get; } = handle;
        public ShelfPacker Packer { get; } = new(size);
        public int Size { get; } = size;
    }

    /// <summary>A removed tile's padded slot, freed once frame <see cref="RequiredFrame"/> (and every earlier one) completed.</summary>
    private readonly record struct PendingFree(ulong RequiredFrame, uint TextureIndex, int X, int Y, int Width, int Height);

    internal MetalAtlas(IAtlasTextureBackend backend) => _backend = backend;

    /// <summary>Number of live textures (tests and diagnostics).</summary>
    public int TextureCount
    {
        get
        {
            lock (_lock)
            {
                return _textures.Count;
            }
        }
    }

    /// <summary>Bytes of pixels written so far, by inserts and updates (tests and diagnostics).</summary>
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

    /// <summary>Removed tiles whose space waits for in-flight frames (tests).</summary>
    internal int PendingFreeCount
    {
        get
        {
            lock (_lock)
            {
                return _pendingFrees.Count;
            }
        }
    }

    public int MaxTextureDimension => MaxTextureSize;

    /// <summary>A frame that may sample the atlas starts on the GPU (Rust's <c>begin_frame</c>); end it with <see cref="EndFrame"/> once it completed.</summary>
    internal ulong BeginFrame()
    {
        lock (_lock)
        {
            ulong frame = ++_nextFrame;
            _inFlight.Add(frame);
            Reclaim();
            return frame;
        }
    }

    /// <summary>Frame <paramref name="frame"/> completed (or was dropped): tiles removed while it was in flight may be reused.</summary>
    internal void EndFrame(ulong frame)
    {
        lock (_lock)
        {
            _inFlight.Remove(frame);
            Reclaim();
        }
    }

    private void Reclaim()
    {
        // Tiles removed while frames up to RequiredFrame were in flight: free once the oldest in-flight frame is later.
        ulong? oldest = _inFlight.Count > 0 ? _inFlight[0] : null;
        for (int i = _pendingFrees.Count - 1; i >= 0; i--)
        {
            PendingFree free = _pendingFrees[i];
            if (oldest is null || free.RequiredFrame < oldest.Value)
            {
                if (_textures.TryGetValue(free.TextureIndex, out Texture? texture))
                {
                    texture.Packer.Free(free.X, free.Y, free.Width, free.Height);
                }
                _pendingFrees.RemoveAt(i);
            }
        }
    }

    public AtlasTile? GetOrInsertWith(in AtlasKey key, Func<AtlasKey, RasterizedTile?> build)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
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
            if (!_tiles.Remove(key, out AtlasTile? removed) || removed is not { } tile || !_textures.TryGetValue(tile.TextureId.Index, out Texture? texture))
            {
                return;
            }
            int padding = (int)tile.Padding;
            int x = tile.Bounds.Origin.X.Value - padding, y = tile.Bounds.Origin.Y.Value - padding;
            int width = tile.Bounds.Size.Width.Value + (2 * padding), height = tile.Bounds.Size.Height.Value + (2 * padding);
            if (_inFlight.Count == 0)
            {
                texture.Packer.Free(x, y, width, height);
            }
            else
            {
                _pendingFrees.Add(new PendingFree(_inFlight[^1], tile.TextureId.Index, x, y, width, height));
            }
        }
    }

    public bool UpdateTile(in AtlasKey key, Bounds<DevicePixels> region, ReadOnlySpan<byte> pixels, int sourceStride)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_tiles.TryGetValue(key, out AtlasTile? cached) || cached is not { } tile
                || !_textures.TryGetValue(tile.TextureId.Index, out Texture? texture)
                || region.IsEmpty || region.Origin.X.Value < 0 || region.Origin.Y.Value < 0
                || region.Origin.X.Value + region.Size.Width.Value > tile.Bounds.Size.Width.Value
                || region.Origin.Y.Value + region.Size.Height.Value > tile.Bounds.Size.Height.Value)
            {
                return false;
            }
            int width = region.Size.Width.Value, height = region.Size.Height.Value;
            int bytesPerPixel = BytesPerPixel(tile.TextureId.Kind);
            if (pixels.Length < ((height - 1) * sourceStride) + (width * bytesPerPixel))
            {
                return false;
            }
            // Written in place like Rust's uploads: a frame still on the GPU may sample the new texels (an animation
            // frame early), never another tile's.
            _backend.Upload(texture.Handle, tile.TextureId.Kind, tile.Bounds.Origin.X.Value + region.Origin.X.Value, tile.Bounds.Origin.Y.Value + region.Origin.Y.Value,
                width, height, pixels, sourceStride);
            _bytesUploaded += width * height * bytesPerPixel;
            return true;
        }
    }

    internal static int BytesPerPixel(AtlasTextureKind kind) => kind switch
    {
        AtlasTextureKind.Monochrome => 1,
        AtlasTextureKind.Polychrome or AtlasTextureKind.Subpixel => 4,
    };

    /// <summary>The native texture of <paramref name="id"/>; false when it was evicted or never existed.</summary>
    internal bool TryGetTexture(AtlasTextureId id, out nint texture)
    {
        lock (_lock)
        {
            if (_textures.TryGetValue(id.Index, out Texture? t) && t.Id.Kind == id.Kind)
            {
                texture = t.Handle;
                return true;
            }
            texture = 0;
            return false;
        }
    }

    /// <summary>Evicts every tile and destroys the textures (the caller waits for frames using them first). Sprites that still refer to them miss.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _tiles.Clear();
            _pendingFrees.Clear();
            foreach (Texture texture in _textures.Values)
            {
                _backend.Destroy(texture.Handle);
            }
            _textures.Clear();
            foreach (List<Texture> list in _byKind)
            {
                list.Clear();
            }
        }
    }

    private AtlasTile? Insert(AtlasTextureKind kind, RasterizedTile raster)
    {
        int width = raster.Size.Width.Value;
        int height = raster.Size.Height.Value;
        int bytesPerPixel = BytesPerPixel(kind);
        if (raster.Bytes.Length < width * height * bytesPerPixel)
        {
            return null;
        }
        int paddedWidth = width + (2 * Padding);
        int paddedHeight = height + (2 * Padding);
        if (paddedWidth > MaxTextureSize || paddedHeight > MaxTextureSize)
        {
            return null;
        }
        Texture? texture = null;
        int x = 0, y = 0;
        bool reused = false;
        foreach (Texture candidate in _byKind[(int)kind])
        {
            if (candidate.Packer.TryAllocate(paddedWidth, paddedHeight, out x, out y, out reused))
            {
                texture = candidate;
                break;
            }
        }
        if (texture is null)
        {
            int size = Math.Max(DefaultTextureSize, (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(paddedWidth, paddedHeight)));
            texture = CreateTexture(kind, Math.Min(size, MaxTextureSize));
            if (!texture.Packer.TryAllocate(paddedWidth, paddedHeight, out x, out y, out reused))
            {
                return null;
            }
        }
        if (reused)
        {
            // A freed slot keeps the old tile's texels: write the tile with a transparent border over the whole slot,
            // so sampling at its edges stays transparent.
            int rowBytes = paddedWidth * bytesPerPixel, length = rowBytes * paddedHeight, tileRow = width * bytesPerPixel;
            if (_scratch.Length < length)
            {
                _scratch = new byte[Math.Max(length, _scratch.Length * 2)];
            }
            Span<byte> slot = _scratch.AsSpan(0, length);
            slot.Clear();
            for (int row = 0; row < height; row++)
            {
                raster.Bytes.AsSpan(row * tileRow, tileRow).CopyTo(slot[(((row + Padding) * rowBytes) + (Padding * bytesPerPixel))..]);
            }
            _backend.Upload(texture.Handle, kind, x, y, paddedWidth, paddedHeight, slot, rowBytes);
        }
        else
        {
            _backend.Upload(texture.Handle, kind, x + Padding, y + Padding, width, height, raster.Bytes, width * bytesPerPixel);
        }
        _bytesUploaded += width * height * bytesPerPixel;
        x += Padding;
        y += Padding;
        return new AtlasTile(texture.Id, new TileId(_nextTileId++), Padding,
            new Bounds<DevicePixels>(new Point<DevicePixels>(x, y), new Size<DevicePixels>(width, height)));
    }

    private Texture CreateTexture(AtlasTextureKind kind, int size)
    {
        nint handle = _backend.CreateTexture(kind, size);
        var id = new AtlasTextureId(Interlocked.Increment(ref s_nextTextureIndex) - 1, kind);
        var texture = new Texture(id, handle, size);
        _textures.Add(id.Index, texture);
        _byKind[(int)kind].Add(texture);
        return texture;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }
        Clear();
    }
}
