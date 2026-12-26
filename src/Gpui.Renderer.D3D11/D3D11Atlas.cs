using System.Buffers;
using System.Numerics;
using System.Runtime.Versioning;
using Gpui.Renderer.D3D11.Interop;

namespace Gpui.Renderer.D3D11;

/// <summary>
/// A shelf bin packer: rows of increasing y, each as tall as its tallest tile. Freed tiles go on a free list and are
/// handed to later tiles that fit in them (Rust's etagere allocator also reuses freed space). Same policy as the
/// Vulkan atlas's packer, so both GPU atlases place tiles alike.
/// </summary>
internal sealed class AtlasShelfPacker(int size)
{
    private readonly List<(int Y, int Height, int X)> _shelves = [];
    private readonly List<(int X, int Y, int Width, int Height)> _free = [];
    private int _nextY;

    public int Size { get; } = size;

    /// <summary>Allocates a slot; <paramref name="reused"/> when it was freed before (and may hold old pixels).</summary>
    public bool TryAllocate(int width, int height, out int x, out int y, out bool reused)
    {
        reused = false;
        int best = -1;
        for (int i = 0; i < _free.Count; i++)
        {
            (_, _, int w, int h) = _free[i];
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
            if (height <= shelfHeight && height >= shelfHeight / 2 && shelfX + width <= Size)
            {
                x = shelfX;
                y = shelfY;
                _shelves[i] = (shelfY, shelfHeight, shelfX + width);
                return true;
            }
        }
        if (_nextY + height <= Size && width <= Size)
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

/// <summary>One atlas texture: R8 coverage (monochrome), premultiplied BGRA8 (polychrome) or B, G, R coverage in BGRA8 (subpixel).</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class D3D11AtlasTexture : IDisposable
{
    private ID3D11Texture2D* _texture;
    private ID3D11ShaderResourceView* _view;

    public D3D11AtlasTexture(AtlasTextureId id, ID3D11Texture2D* texture, ID3D11ShaderResourceView* view, int size)
    {
        Id = id;
        _texture = texture;
        _view = view;
        Packer = new AtlasShelfPacker(size);
    }

    public AtlasTextureId Id { get; }

    public ID3D11Texture2D* Texture => _texture;

    public ID3D11ShaderResourceView* View => _view;

    public AtlasShelfPacker Packer { get; }

    public void Dispose()
    {
        Com.Release(ref _view);
        Com.Release(ref _texture);
    }
}

/// <summary>
/// The sprite atlas in Direct3D 11 textures (Rust's <c>DirectXAtlas</c>). Tiles are packed on the CPU; pixels are
/// queued and copied with <c>UpdateSubresource</c> at the start of the next frame (<see cref="FlushUploads"/>), on the
/// thread that draws, since the immediate context isn't thread-safe (Rust uploads at insertion, on its single UI
/// thread). Texture ids are never reused, so a sprite that refers to a texture evicted by <see cref="Clear"/> or a
/// device loss misses instead of sampling the wrong pixels.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class D3D11Atlas : IPlatformAtlas, IDisposable
{
    private const int DefaultTextureSize = 1024;
    private const int Padding = 1;

    private readonly Lock _lock = new();
    private readonly Dictionary<AtlasKey, AtlasTile?> _tiles = [];
    private readonly Dictionary<uint, D3D11AtlasTexture> _textures = [];
    private readonly List<D3D11AtlasTexture>[] _byKind = [[], [], []];
    private readonly List<PendingUpload> _pending = [];
    /// <summary>Unique across every atlas of the process (see the class remarks).</summary>
    private static uint s_nextTextureIndex;
    private uint _nextTileId;
    private D3D11Devices _devices;
    private bool _disposed;

    /// <summary>A copy into a texture: from <paramref name="Bytes"/>, or from <see cref="_staged"/> at <paramref name="Offset"/> when null.</summary>
    private readonly record struct PendingUpload(D3D11AtlasTexture Texture, int X, int Y, int Width, int Height, byte[]? Bytes, int Offset, int Length);

    /// <summary>Pixels copied out of callers' buffers for queued uploads; reused every frame.</summary>
    private byte[] _staged = [];
    private int _stagedLength;
    private long _bytesUploaded;

    internal D3D11Atlas(D3D11Devices devices) => _devices = devices;

    /// <summary>The largest tile side (Rust's <c>max_texture_dimension</c>): 16384 at feature level 11, 8192 at 10.1.</summary>
    public int MaxTextureDimension => _devices.FeatureLevel >= D3D11Const.FeatureLevel11_0 ? D3D11Const.MaxTextureDimension : 8192;

    /// <summary>Number of live textures (for tests and diagnostics).</summary>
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

    /// <summary>Bytes of pixels queued for upload so far (for tests and diagnostics).</summary>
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
            if (_tiles.Remove(key, out AtlasTile? removed) && removed is { } tile && _textures.TryGetValue(tile.TextureId.Index, out D3D11AtlasTexture? texture))
            {
                int padding = (int)tile.Padding;
                texture.Packer.Free(tile.Bounds.Origin.X.Value - padding, tile.Bounds.Origin.Y.Value - padding,
                    tile.Bounds.Size.Width.Value + (2 * padding), tile.Bounds.Size.Height.Value + (2 * padding));
            }
        }
    }

    public bool UpdateTile(in AtlasKey key, Bounds<DevicePixels> region, ReadOnlySpan<byte> pixels, int sourceStride)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_tiles.TryGetValue(key, out AtlasTile? cached) || cached is not { } tile
                || !_textures.TryGetValue(tile.TextureId.Index, out D3D11AtlasTexture? texture)
                || region.IsEmpty || region.Origin.X.Value < 0 || region.Origin.Y.Value < 0
                || region.Origin.X.Value + region.Size.Width.Value > tile.Bounds.Size.Width.Value
                || region.Origin.Y.Value + region.Size.Height.Value > tile.Bounds.Size.Height.Value)
            {
                return false;
            }
            int bytesPerPixel = BytesPerPixel(tile.TextureId.Kind);
            int width = region.Size.Width.Value, height = region.Size.Height.Value, rowBytes = width * bytesPerPixel;
            if (pixels.Length < ((height - 1) * sourceStride) + rowBytes)
            {
                return false;
            }
            int offset = Stage(rowBytes * height);
            for (int row = 0; row < height; row++)
            {
                pixels.Slice(row * sourceStride, rowBytes).CopyTo(_staged.AsSpan(offset + (row * rowBytes), rowBytes));
            }
            Queue(new PendingUpload(texture, tile.Bounds.Origin.X.Value + region.Origin.X.Value, tile.Bounds.Origin.Y.Value + region.Origin.Y.Value,
                width, height, null, offset, rowBytes * height));
            return true;
        }
    }

    internal static int BytesPerPixel(AtlasTextureKind kind) => kind switch
    {
        AtlasTextureKind.Monochrome => 1,
        AtlasTextureKind.Polychrome or AtlasTextureKind.Subpixel => 4,
    };

    private int Stage(int length)
    {
        int offset = _stagedLength;
        if (offset + length > _staged.Length)
        {
            Array.Resize(ref _staged, Math.Max(offset + length, _staged.Length * 2));
        }
        _stagedLength += length;
        return offset;
    }

    private void Queue(PendingUpload upload)
    {
        _pending.Add(upload);
        _bytesUploaded += upload.Length;
    }

    /// <summary>Evicts every tile and destroys the textures. Sprites that still refer to them miss.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            ClearLocked();
        }
    }

    private void ClearLocked()
    {
        _tiles.Clear();
        _pending.Clear();
        _stagedLength = 0;
        foreach (D3D11AtlasTexture texture in _textures.Values)
        {
            texture.Dispose();
        }
        _textures.Clear();
        foreach (List<D3D11AtlasTexture> list in _byKind)
        {
            list.Clear();
        }
    }

    /// <summary>Drops every tile and texture of a lost device and allocates on <paramref name="devices"/> from now on (Rust's <c>handle_device_lost</c>).</summary>
    internal void HandleDeviceLost(D3D11Devices devices)
    {
        lock (_lock)
        {
            ClearLocked();
            _devices = devices;
        }
    }

    /// <summary>The texture's view; false when the texture was evicted or never existed (its sprites are skipped).</summary>
    internal bool TryGetTexture(AtlasTextureId id, out D3D11AtlasTexture? texture)
    {
        lock (_lock)
        {
            return _textures.TryGetValue(id.Index, out texture) && texture.Id.Kind == id.Kind;
        }
    }

    /// <summary>Copies the queued tiles into their textures. Call on the drawing thread before drawing.</summary>
    internal void FlushUploads(ID3D11DeviceContext* context)
    {
        lock (_lock)
        {
            foreach (PendingUpload upload in _pending)
            {
                int bytesPerPixel = BytesPerPixel(upload.Texture.Id.Kind);
                var box = new D3D11_BOX
                {
                    Left = (uint)upload.X,
                    Top = (uint)upload.Y,
                    Front = 0,
                    Right = (uint)(upload.X + upload.Width),
                    Bottom = (uint)(upload.Y + upload.Height),
                    Back = 1,
                };
                fixed (byte* src = upload.Bytes ?? _staged)
                {
                    // SAFETY: the source holds Height rows of Width * bytesPerPixel bytes from Offset (checked when queued);
                    // UpdateSubresource copies them before returning.
                    D3DContext.UpdateSubresource(context, upload.Texture.Texture, 0, &box, src + upload.Offset, (uint)(upload.Width * bytesPerPixel), 0);
                }
            }
            _pending.Clear();
            _stagedLength = 0;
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
        D3D11AtlasTexture? texture = null;
        int x = 0, y = 0;
        bool reused = false;
        foreach (D3D11AtlasTexture candidate in _byKind[(int)kind])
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
            if (size > MaxTextureDimension)
            {
                return null;
            }
            texture = CreateTexture(kind, size);
            if (texture is null || !texture.Packer.TryAllocate(paddedWidth, paddedHeight, out x, out y, out reused))
            {
                return null;
            }
        }
        if (reused)
        {
            // A freed slot keeps the old tile's texels: upload the tile with a transparent border over the whole slot,
            // so sampling at its edges stays transparent.
            int rowBytes = paddedWidth * bytesPerPixel, length = rowBytes * paddedHeight, tileRow = width * bytesPerPixel;
            int offset = Stage(length);
            Span<byte> slot = _staged.AsSpan(offset, length);
            slot.Clear();
            for (int row = 0; row < height; row++)
            {
                raster.Bytes.AsSpan(row * tileRow, tileRow).CopyTo(slot[(((row + Padding) * rowBytes) + (Padding * bytesPerPixel))..]);
            }
            Queue(new PendingUpload(texture, x, y, paddedWidth, paddedHeight, null, offset, length));
        }
        else
        {
            Queue(new PendingUpload(texture, x + Padding, y + Padding, width, height, raster.Bytes, 0, width * height * bytesPerPixel));
        }
        x += Padding;
        y += Padding;
        return new AtlasTile(texture.Id, new TileId(_nextTileId++), Padding,
            new Bounds<DevicePixels>(new Point<DevicePixels>(x, y), new Size<DevicePixels>(width, height)));
    }

    /// <summary>A transparent texture of <paramref name="size"/>² texels; null when the device can't make one (lost: it is recreated later).</summary>
    private D3D11AtlasTexture? CreateTexture(AtlasTextureKind kind, int size)
    {
        if (_devices.Device is null)
        {
            // The session replaced lost devices and this atlas's renderer hasn't rebuilt on them yet.
            return null;
        }
        int bytesPerPixel = BytesPerPixel(kind);
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)size,
            Height = (uint)size,
            MipLevels = 1,
            ArraySize = 1,
            // Subpixel coverage is stored B, G, R like the Vulkan atlas (the shaders read .rgb as red, green, blue).
            Format = kind switch
            {
                AtlasTextureKind.Monochrome => DxgiFormat.R8Unorm,
                AtlasTextureKind.Polychrome or AtlasTextureKind.Subpixel => DxgiFormat.B8G8R8A8Unorm,
            },
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            Usage = D3D11Const.UsageDefault,
            BindFlags = D3D11Const.BindShaderResource,
        };
        // Starts transparent: D3D11 doesn't define the contents of a texture created without data.
        int length = size * size * bytesPerPixel;
        byte[] zeros = ArrayPool<byte>.Shared.Rent(length);
        ID3D11Texture2D* texture = null;
        ID3D11ShaderResourceView* view = null;
        try
        {
            zeros.AsSpan(0, length).Clear();
            fixed (byte* data = zeros)
            {
                var initial = new D3D11_SUBRESOURCE_DATA { pSysMem = data, SysMemPitch = (uint)(size * bytesPerPixel) };
                // SAFETY: desc and initial are stack locals; the data array is pinned for the call, which copies it.
                if (D3DDevice.CreateTexture2D(_devices.Device, &desc, &initial, &texture) < 0)
                {
                    return null;
                }
            }
            if (D3DDevice.CreateShaderResourceView(_devices.Device, texture, &view) < 0)
            {
                Com.Release(ref texture);
                return null;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(zeros);
        }
        var id = new AtlasTextureId(Interlocked.Increment(ref s_nextTextureIndex) - 1, kind);
        var atlasTexture = new D3D11AtlasTexture(id, texture, view, size);
        _textures.Add(id.Index, atlasTexture);
        _byKind[(int)kind].Add(atlasTexture);
        return atlasTexture;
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
            ClearLocked();
        }
    }
}
