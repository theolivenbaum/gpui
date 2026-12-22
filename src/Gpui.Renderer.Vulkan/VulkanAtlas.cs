using System.Numerics;
using Gpui.Renderer.Vulkan.Interop;

namespace Gpui.Renderer.Vulkan;

/// <summary>
/// A shelf bin packer: rows of increasing y, each as tall as its tallest tile. Freed tiles go on a free list and are
/// handed to later tiles that fit in them (Rust's etagere allocator also reuses freed space).
/// </summary>
internal sealed class ShelfPacker(int size)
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
internal sealed class VulkanAtlasTexture(AtlasTextureId id, GpuImage image, VkDescriptorSet set, int size) : IDisposable
{
    public AtlasTextureId Id { get; } = id;

    public GpuImage Image { get; } = image;

    public VkDescriptorSet DescriptorSet { get; } = set;

    public ShelfPacker Packer { get; } = new(size);

    /// <summary>Not yet cleared to transparent (GPU memory starts undefined).</summary>
    public bool NeedsClear { get; set; } = true;

    /// <summary>Has queued uploads.</summary>
    public bool Dirty { get; set; }

    public void Dispose() => Image.Dispose();
}

/// <summary>
/// A sprite atlas in GPU textures. Tiles are packed on the CPU; pixels are queued and copied
/// through a staging buffer at the start of the next frame (<see cref="FlushUploads"/>), before
/// any draw that samples them. Texture ids are never reused, so a sprite that refers to a
/// texture evicted by <see cref="Clear"/> misses instead of sampling the wrong pixels.
/// </summary>
public sealed unsafe class VulkanAtlas : IPlatformAtlas, IDisposable
{
    private const int DefaultTextureSize = 1024;
    private const int Padding = 1;
    private const uint SetsPerPool = 64;

    private readonly VulkanDevice _device;
    private readonly Lock _lock = new();
    private readonly Dictionary<AtlasKey, AtlasTile?> _tiles = [];
    private readonly Dictionary<uint, VulkanAtlasTexture> _textures = [];
    private readonly List<VulkanAtlasTexture>[] _byKind = [[], [], []];
    private readonly List<VkDescriptorPool> _pools = [];
    private readonly List<PendingUpload> _pending = [];
    private uint _setsInPool = SetsPerPool;
    /// <summary>Texture ids are unique across every atlas of the process, so a scene painted for an atlas that was replaced (device loss) misses instead of sampling another atlas's texture.</summary>
    private static uint s_nextTextureIndex;
    private uint _nextTileId;
    private bool _disposed;
    private bool _dirty;

    /// <summary>A copy into a texture: from <paramref name="Bytes"/>, or from <see cref="_staged"/> at <paramref name="Offset"/> when null.</summary>
    private readonly record struct PendingUpload(VulkanAtlasTexture Texture, int X, int Y, int Width, int Height, byte[]? Bytes, int Offset, int Length);

    /// <summary>Pixels copied out of callers' buffers for queued uploads (in-place updates, cleared reused slots); reused every frame.</summary>
    private byte[] _staged = [];
    private int _stagedLength;
    private long _bytesUploaded;

    public VulkanAtlas(VulkanDevice device)
    {
        _device = device;
        VkDeviceApi api = device.Api;
        var samplerInfo = new VkSamplerCreateInfo
        {
            SType = VkStructureType.SamplerCreateInfo,
            MagFilter = VkConst.FilterLinear,
            MinFilter = VkConst.FilterLinear,
            AddressModeU = VkConst.SamplerAddressModeClampToEdge,
            AddressModeV = VkConst.SamplerAddressModeClampToEdge,
            AddressModeW = VkConst.SamplerAddressModeClampToEdge,
            MaxAnisotropy = 1,
        };
        VkSampler sampler;
        // SAFETY: stack locals for each create call; handles are destroyed in Dispose.
        api.CreateSampler(device.Device, &samplerInfo, null, &sampler).Check("vkCreateSampler");
        Sampler = sampler;
        var binding = new VkDescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorType = VkDescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = VkShaderStageFlags.Vertex | VkShaderStageFlags.Fragment,
        };
        var layoutInfo = new VkDescriptorSetLayoutCreateInfo
        {
            SType = VkStructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1,
            PBindings = &binding,
        };
        VkDescriptorSetLayout layout;
        api.CreateDescriptorSetLayout(device.Device, &layoutInfo, null, &layout).Check("vkCreateDescriptorSetLayout");
        TextureSetLayout = layout;
    }

    internal VkSampler Sampler { get; }

    /// <summary>Set 1 of the renderer's pipeline layout: one combined image sampler.</summary>
    internal VkDescriptorSetLayout TextureSetLayout { get; }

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
            if (_tiles.Remove(key, out AtlasTile? removed) && removed is { } tile && _textures.TryGetValue(tile.TextureId.Index, out VulkanAtlasTexture? texture))
            {
                // Uploads into the slot are recorded after the barrier that waits for earlier frames' reads.
                int padding = (int)tile.Padding;
                texture.Packer.Free(tile.Bounds.Origin.X.Value - padding, tile.Bounds.Origin.Y.Value - padding,
                    tile.Bounds.Size.Width.Value + (2 * padding), tile.Bounds.Size.Height.Value + (2 * padding));
            }
        }
    }

    /// <summary>Bytes of pixels queued for upload so far, by inserts and updates (for tests and diagnostics).</summary>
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
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_tiles.TryGetValue(key, out AtlasTile? cached) || cached is not { } tile
                || !_textures.TryGetValue(tile.TextureId.Index, out VulkanAtlasTexture? texture)
                || region.IsEmpty || region.Origin.X.Value < 0 || region.Origin.Y.Value < 0
                || region.Origin.X.Value + region.Size.Width.Value > tile.Bounds.Size.Width.Value
                || region.Origin.Y.Value + region.Size.Height.Value > tile.Bounds.Size.Height.Value)
            {
                return false;
            }
            int bytesPerPixel = BytesPerPixel(tile.TextureId.Kind);
            int width = region.Size.Width.Value, height = region.Size.Height.Value, rowBytes = width * bytesPerPixel;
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

    private static int BytesPerPixel(AtlasTextureKind kind) => kind switch
    {
        AtlasTextureKind.Monochrome => 1,
        AtlasTextureKind.Polychrome or AtlasTextureKind.Subpixel => 4,
    };

    /// <summary>Reserves <paramref name="length"/> bytes of <see cref="_staged"/>, growing it (only until the busiest frame fits).</summary>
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
        upload.Texture.Dirty = true;
        _dirty = true;
    }

    /// <summary>Evicts every tile and destroys the textures. Sprites that still refer to them miss.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            // Textures may be in use by frames in flight.
            _device.WaitIdle();
            _tiles.Clear();
            _pending.Clear();
            _stagedLength = 0;
            foreach (VulkanAtlasTexture texture in _textures.Values)
            {
                texture.Dispose();
            }
            _textures.Clear();
            foreach (List<VulkanAtlasTexture> list in _byKind)
            {
                list.Clear();
            }
            DestroyPools();
        }
    }

    /// <summary>Looks up a texture's descriptor set; false when the texture was evicted or never existed.</summary>
    internal bool TryGetTexture(AtlasTextureId id, out VulkanAtlasTexture? texture)
    {
        lock (_lock)
        {
            return _textures.TryGetValue(id.Index, out texture) && texture.Id.Kind == id.Kind;
        }
    }

    internal bool HasPendingUploads
    {
        get
        {
            lock (_lock)
            {
                return _dirty;
            }
        }
    }

    /// <summary>
    /// Records clears of new textures and copies of queued tiles into <paramref name="cmd"/>,
    /// staging the bytes in <paramref name="staging"/> (which must not be in use by the GPU).
    /// Leaves every texture in SHADER_READ_ONLY_OPTIMAL. Call outside a render pass.
    /// </summary>
    internal void FlushUploads(VkCommandBuffer cmd, GrowableBuffer staging)
    {
        lock (_lock)
        {
            if (!_dirty)
            {
                return;
            }
            _dirty = false;
            ulong bytes = 0;
            foreach (PendingUpload upload in _pending)
            {
                bytes = AlignUp(bytes + (ulong)upload.Length, 16);
            }
            if (bytes > 0)
            {
                staging.Ensure(bytes);
            }
            VkDeviceApi api = _device.Api;
            // Move every touched texture to TRANSFER_DST, clearing new ones.
            foreach (VulkanAtlasTexture texture in _textures.Values)
            {
                if (!texture.NeedsClear && !texture.Dirty)
                {
                    continue;
                }
                texture.Dirty = false;
                VkImageLayout from = texture.NeedsClear ? VkImageLayout.Undefined : texture.Image.Layout;
                Barriers.Image(_device, cmd, texture.Image.Image, from, VkImageLayout.TransferDstOptimal,
                    texture.NeedsClear ? VkAccessFlags.None : VkAccessFlags.ShaderRead, VkAccessFlags.TransferWrite,
                    texture.NeedsClear ? VkPipelineStageFlags.TopOfPipe : VkPipelineStageFlags.FragmentShader | VkPipelineStageFlags.VertexShader,
                    VkPipelineStageFlags.Transfer);
                if (texture.NeedsClear)
                {
                    var clear = new VkClearColorValue();
                    var range = VkImageSubresourceRange.Color;
                    // SAFETY: clear and range are stack locals; the image is in TRANSFER_DST.
                    api.CmdClearColorImage(cmd, texture.Image.Image, VkImageLayout.TransferDstOptimal, &clear, 1, &range);
                    texture.NeedsClear = false;
                    if (_pending.Count > 0)
                    {
                        // Order the clear before the copies into the same image.
                        Barriers.Image(_device, cmd, texture.Image.Image, VkImageLayout.TransferDstOptimal, VkImageLayout.TransferDstOptimal,
                            VkAccessFlags.TransferWrite, VkAccessFlags.TransferWrite, VkPipelineStageFlags.Transfer, VkPipelineStageFlags.Transfer);
                    }
                }
                texture.Image.Layout = VkImageLayout.TransferDstOptimal;
            }

            ulong offset = 0;
            byte* mapped = staging.Current.Mapped;
            foreach (PendingUpload upload in _pending)
            {
                fixed (byte* src = upload.Bytes ?? _staged)
                {
                    // SAFETY: Ensure made the staging buffer at least `bytes` long, which covers this range; the source
                    // range lies inside its array (Insert and UpdateTile checked the lengths).
                    Buffer.MemoryCopy(src + upload.Offset, mapped + offset, (long)(staging.Current.Size - offset), upload.Length);
                }
                var region = new VkBufferImageCopy
                {
                    BufferOffset = offset,
                    ImageSubresource = VkImageSubresourceLayers.Color,
                    ImageOffset = new VkOffset3D { X = upload.X, Y = upload.Y },
                    ImageExtent = new VkExtent3D { Width = (uint)upload.Width, Height = (uint)upload.Height, Depth = 1 },
                };
                // SAFETY: region is a stack local; the staging buffer outlives the command buffer's execution
                // (the caller waits for this frame's fence before reusing it).
                api.CmdCopyBufferToImage(cmd, staging.Current.Buffer, upload.Texture.Image.Image, VkImageLayout.TransferDstOptimal, 1, &region);
                offset = AlignUp(offset + (ulong)upload.Length, 16);
            }
            _pending.Clear();
            _stagedLength = 0;

            foreach (VulkanAtlasTexture texture in _textures.Values)
            {
                if (texture.Image.Layout == VkImageLayout.TransferDstOptimal)
                {
                    Barriers.Image(_device, cmd, texture.Image.Image, VkImageLayout.TransferDstOptimal, VkImageLayout.ShaderReadOnlyOptimal,
                        VkAccessFlags.TransferWrite, VkAccessFlags.ShaderRead,
                        VkPipelineStageFlags.Transfer, VkPipelineStageFlags.VertexShader | VkPipelineStageFlags.FragmentShader);
                    texture.Image.Layout = VkImageLayout.ShaderReadOnlyOptimal;
                }
            }
        }
    }

    private static ulong AlignUp(ulong value, ulong alignment) => (value + alignment - 1) & ~(alignment - 1);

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
        VulkanAtlasTexture? texture = null;
        int x = 0, y = 0;
        bool reused = false;
        foreach (VulkanAtlasTexture candidate in _byKind[(int)kind])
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
            if (size > _device.MaxImageDimension2D)
            {
                return null;
            }
            texture = CreateTexture(kind, size);
            if (!texture.Packer.TryAllocate(paddedWidth, paddedHeight, out x, out y, out reused))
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

    private VulkanAtlasTexture CreateTexture(AtlasTextureKind kind, int size)
    {
        VkFormat format = kind switch
        {
            AtlasTextureKind.Monochrome => VkFormat.R8Unorm,
            AtlasTextureKind.Polychrome or AtlasTextureKind.Subpixel => VkFormat.B8G8R8A8Unorm,
        };
        var image = new GpuImage(_device, (uint)size, (uint)size, format, VkImageUsageFlags.Sampled | VkImageUsageFlags.TransferDst);
        VkDescriptorSet set;
        try
        {
            set = AllocateSet();
        }
        catch
        {
            image.Dispose();
            throw;
        }
        var imageInfo = new VkDescriptorImageInfo { Sampler = Sampler, ImageView = image.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
        var write = new VkWriteDescriptorSet
        {
            SType = VkStructureType.WriteDescriptorSet,
            DstSet = set,
            DescriptorCount = 1,
            DescriptorType = VkDescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfo,
        };
        // SAFETY: the set was just allocated and no command buffer uses it yet.
        _device.Api.UpdateDescriptorSets(_device.Device, 1, &write, 0, null);
        var id = new AtlasTextureId(Interlocked.Increment(ref s_nextTextureIndex) - 1, kind);
        var texture = new VulkanAtlasTexture(id, image, set, size);
        _textures.Add(id.Index, texture);
        _dirty = true;
        _byKind[(int)kind].Add(texture);
        return texture;
    }

    private VkDescriptorSet AllocateSet()
    {
        VkDeviceApi api = _device.Api;
        if (_setsInPool == SetsPerPool)
        {
            var size = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = SetsPerPool };
            var info = new VkDescriptorPoolCreateInfo
            {
                SType = VkStructureType.DescriptorPoolCreateInfo,
                MaxSets = SetsPerPool,
                PoolSizeCount = 1,
                PPoolSizes = &size,
            };
            VkDescriptorPool pool;
            // SAFETY: stack locals for the call.
            api.CreateDescriptorPool(_device.Device, &info, null, &pool).Check("vkCreateDescriptorPool");
            _pools.Add(pool);
            _setsInPool = 0;
        }
        VkDescriptorSetLayout layout = TextureSetLayout;
        var alloc = new VkDescriptorSetAllocateInfo
        {
            SType = VkStructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _pools[^1],
            DescriptorSetCount = 1,
            PSetLayouts = &layout,
        };
        VkDescriptorSet set;
        // SAFETY: stack locals for the call; the pool has room (counted by _setsInPool).
        api.AllocateDescriptorSets(_device.Device, &alloc, &set).Check("vkAllocateDescriptorSets");
        _setsInPool++;
        return set;
    }

    private void DestroyPools()
    {
        foreach (VkDescriptorPool pool in _pools)
        {
            // SAFETY: the device is idle (callers wait) and every set from the pool is dropped with it.
            _device.Api.DestroyDescriptorPool(_device.Device, pool, null);
        }
        _pools.Clear();
        _setsInPool = SetsPerPool;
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
            _device.WaitIdle();
            foreach (VulkanAtlasTexture texture in _textures.Values)
            {
                texture.Dispose();
            }
            _textures.Clear();
            DestroyPools();
            // SAFETY: device idle; nothing uses the layout or sampler any more.
            _device.Api.DestroyDescriptorSetLayout(_device.Device, TextureSetLayout, null);
            _device.Api.DestroySampler(_device.Device, Sampler, null);
        }
    }
}
