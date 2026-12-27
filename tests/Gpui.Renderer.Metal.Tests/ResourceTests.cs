namespace Gpui.Renderer.Metal.Tests;

/// <summary>Fake GPU resources for the renderer's bookkeeping, which runs the same on every OS.</summary>
internal sealed class NativeAllocator : IInstanceBufferAllocator
{
    public List<NativeInstanceBuffer> Allocated { get; } = [];

    public IInstanceBuffer Allocate(int size)
    {
        var buffer = new NativeInstanceBuffer(size);
        Allocated.Add(buffer);
        return buffer;
    }
}

internal sealed class FakeTextures : IAtlasTextureBackend
{
    public List<(nint Texture, int X, int Y, int Width, int Height, byte[] Pixels)> Uploads { get; } = [];

    public HashSet<nint> Live { get; } = [];

    private nint _next = 1;

    public nint CreateTexture(AtlasTextureKind kind, int size)
    {
        nint texture = _next++;
        Live.Add(texture);
        return texture;
    }

    public void Upload(nint texture, AtlasTextureKind kind, int x, int y, int width, int height, ReadOnlySpan<byte> pixels, int stride)
    {
        int bpp = MetalAtlas.BytesPerPixel(kind);
        var copy = new byte[width * height * bpp];
        for (int row = 0; row < height; row++)
        {
            pixels.Slice(row * stride, width * bpp).CopyTo(copy.AsSpan(row * width * bpp));
        }
        Uploads.Add((texture, x, y, width, height, copy));
    }

    public void Destroy(nint texture) => Assert.True(Live.Remove(texture));
}

public sealed class InstanceBufferTests
{
    [Fact]
    public void ArraysStartOn256ByteBoundaries()
    {
        var allocator = new NativeAllocator();
        using var pool = new InstanceBufferPool(allocator);
        var writer = new InstanceBufferWriter();
        writer.Begin(pool);
        InstanceBinding a = writer.Write<Vector4>([new(1, 2, 3, 4)]);
        InstanceBinding b = writer.Write<Vector4>([new(5, 6, 7, 8), new(9, 10, 11, 12)]);
        InstanceBinding empty = writer.Write<Vector4>([]);
        InstanceBinding c = writer.Write<uint>([42]);
        Assert.Equal(0, a.Offset);
        Assert.Equal(256, b.Offset);
        Assert.Equal(512, c.Offset);
        // An empty array still binds a valid offset and takes no space.
        Assert.Equal(0, empty.Offset);
        Assert.Same(a.Buffer, c.Buffer);
        unsafe
        {
            var bytes = (byte*)a.Buffer.Contents;
            Assert.Equal(new Vector4(5, 6, 7, 8), *(Vector4*)(bytes + 256));
            Assert.Equal(new Vector4(9, 10, 11, 12), *(Vector4*)(bytes + 256 + 16));
            Assert.Equal(42u, *(uint*)(bytes + 512));
        }
        var filled = new List<IInstanceBuffer>();
        IInstanceBuffer buffer = writer.Finish(filled, unifiedMemory: false);
        Assert.Empty(filled);
        // Managed storage: the written range is published.
        Assert.Equal(516, ((NativeInstanceBuffer)buffer).Modified);
        Assert.Equal(InstanceBufferPool.DefaultBufferSize, buffer.Size);
    }

    [Fact]
    public void AFrameThatOverflowsGrowsThePoolAndContinuesInANewBuffer()
    {
        var allocator = new NativeAllocator();
        using var pool = new InstanceBufferPool(allocator);
        var writer = new InstanceBufferWriter();
        writer.Begin(pool);
        var big = new Vector4[(InstanceBufferPool.DefaultBufferSize / 16) - 1];
        InstanceBinding first = writer.Write<Vector4>(big);
        InstanceBinding second = writer.Write<Vector4>(big);
        Assert.NotSame(first.Buffer, second.Buffer);
        Assert.Equal(0, second.Offset);
        Assert.Equal(2 * InstanceBufferPool.DefaultBufferSize, pool.BufferSize);
        Assert.Equal(2 * InstanceBufferPool.DefaultBufferSize, second.Buffer.Size);

        var filled = new List<IInstanceBuffer>();
        IInstanceBuffer last = writer.Finish(filled, unifiedMemory: true);
        Assert.Same(second.Buffer, last);
        Assert.Same(first.Buffer, Assert.Single(filled));
        // With unified memory nothing needs publishing.
        Assert.Equal(0, ((NativeInstanceBuffer)last).Modified);

        // Only buffers of the current size come back to the pool.
        pool.Release(first.Buffer);
        Assert.True(((NativeInstanceBuffer)first.Buffer).Disposed);
        pool.Release(last);
        Assert.Equal(1, pool.FreeCount);
        writer.Begin(pool);
        Assert.Same(last, writer.Allocate(16).Buffer);
    }

    [Fact]
    public void InstanceDataBeyondTheMaximumThrows()
    {
        var writer = new InstanceBufferWriter();
        using var pool = new InstanceBufferPool(new NativeAllocator());
        writer.Begin(pool);
        Assert.Throws<InvalidOperationException>(() => writer.Allocate(InstanceBufferPool.MaxBufferSize + 1));
    }
}

public sealed class FramesInFlightTests
{
    [Fact]
    public void CompletedFramesGiveTheirBuffersBackInAnyOrder()
    {
        var allocator = new NativeAllocator();
        using var pool = new InstanceBufferPool(allocator);
        var atlas = new MetalAtlas(new FakeTextures());
        var frames = new FramesInFlight(pool, atlas);
        var released = new List<nint>();
        var done = new HashSet<nint>();

        IInstanceBuffer b1 = pool.Acquire(), b2 = pool.Acquire();
        List<IInstanceBuffer> filled = frames.RentList();
        var extra = (NativeInstanceBuffer)allocator.Allocate(64);
        filled.Add(extra);
        frames.Add(1, b1, filled, atlas.BeginFrame());
        frames.Add(2, b2, frames.RentList(), atlas.BeginFrame());

        frames.RetireCompleted(cb => done.Contains(cb), released.Add);
        Assert.Equal(2, frames.Count);

        done.Add(2);
        frames.RetireCompleted(cb => done.Contains(cb), released.Add);
        Assert.Equal([2], released);
        Assert.Equal(1, pool.FreeCount);
        Assert.False(extra.Disposed);

        frames.RetireOldest(cb => done.Add(cb), released.Add);
        Assert.Equal([2, 1], released);
        Assert.Equal(0, frames.Count);
        Assert.Equal(2, pool.FreeCount);
        // A frame's filled (outgrown) buffers are destroyed with it.
        Assert.True(extra.Disposed);
    }
}

public sealed class MetalAtlasTests
{
    private static AtlasKey Key(ulong id) => AtlasKey.ForImage(id, 0);

    private static RasterizedTile Pixels(int w, int h, byte value)
    {
        var bytes = new byte[w * h * 4];
        bytes.AsSpan().Fill(value);
        return new RasterizedTile(new(new(w), new(h)), bytes);
    }

    [Fact]
    public void TilesAreCachedPaddedAndWritten()
    {
        var textures = new FakeTextures();
        using var atlas = new MetalAtlas(textures);
        AtlasTile tile = atlas.GetOrInsertWith(Key(1), _ => Pixels(4, 3, 7))!.Value;
        Assert.Equal(AtlasTextureKind.Polychrome, tile.TextureId.Kind);
        Assert.Equal(1u, tile.Padding);
        Assert.Equal(new Point<DevicePixels>(1, 1), tile.Bounds.Origin);
        (nint _, int x, int y, int w, int h, byte[] px) = Assert.Single(textures.Uploads);
        Assert.Equal((1, 1, 4, 3), (x, y, w, h));
        Assert.All(px, b => Assert.Equal(7, b));
        // Cached: the builder isn't called again.
        Assert.Equal(tile, atlas.GetOrInsertWith(Key(1), _ => throw new InvalidOperationException())!.Value);
        Assert.True(atlas.TryGetTexture(tile.TextureId, out nint texture));
        Assert.Contains(texture, textures.Live);
        Assert.Equal(48, atlas.BytesUploaded);
    }

    [Fact]
    public void ARemovedTilesSpaceWaitsForTheFramesThatMaySampleIt()
    {
        var textures = new FakeTextures();
        using var atlas = new MetalAtlas(textures);
        AtlasTile first = atlas.GetOrInsertWith(Key(1), _ => Pixels(16, 16, 1))!.Value;
        ulong frame = atlas.BeginFrame();
        atlas.Remove(Key(1));
        Assert.Equal(1, atlas.PendingFreeCount);
        // While the frame is in flight the slot isn't handed out again.
        AtlasTile second = atlas.GetOrInsertWith(Key(2), _ => Pixels(16, 16, 2))!.Value;
        Assert.NotEqual(first.Bounds.Origin, second.Bounds.Origin);

        atlas.EndFrame(frame);
        Assert.Equal(0, atlas.PendingFreeCount);
        AtlasTile third = atlas.GetOrInsertWith(Key(3), _ => Pixels(16, 16, 3))!.Value;
        Assert.Equal(first.Bounds.Origin, third.Bounds.Origin);
        // A reused slot is rewritten whole, its padding transparent.
        (nint _, int x, int y, int w, int h, byte[] px) = textures.Uploads[^1];
        Assert.Equal((0, 0, 18, 18), (x, y, w, h));
        Assert.Equal(0, px[0]);
        Assert.Equal(3, px[(18 + 1) * 4]);
    }

    [Fact]
    public void AFrameBegunAfterTheRemovalDoesNotHoldItBack()
    {
        using var atlas = new MetalAtlas(new FakeTextures());
        atlas.GetOrInsertWith(Key(1), _ => Pixels(8, 8, 1));
        ulong older = atlas.BeginFrame();
        atlas.Remove(Key(1));
        ulong newer = atlas.BeginFrame();
        atlas.EndFrame(older);
        // Rust's rule: freed once every frame up to the removal completed, later frames don't matter.
        Assert.Equal(0, atlas.PendingFreeCount);
        atlas.EndFrame(newer);
    }

    [Fact]
    public void UpdateTileWritesOnlyInsideTheTile()
    {
        var textures = new FakeTextures();
        using var atlas = new MetalAtlas(textures);
        AtlasTile tile = atlas.GetOrInsertWith(Key(1), _ => Pixels(8, 8, 1))!.Value;
        byte[] patch = new byte[2 * 2 * 4];
        var region = new Bounds<DevicePixels>(new Point<DevicePixels>(6, 6), new Size<DevicePixels>(2, 2));
        Assert.True(atlas.UpdateTile(Key(1), region, patch, 8));
        Assert.Equal((tile.Bounds.Origin.X.Value + 6, tile.Bounds.Origin.Y.Value + 6, 2, 2), (textures.Uploads[^1].X, textures.Uploads[^1].Y, textures.Uploads[^1].Width, textures.Uploads[^1].Height));
        Assert.False(atlas.UpdateTile(Key(1), region with { Origin = new Point<DevicePixels>(7, 7) }, patch, 8));
        Assert.False(atlas.UpdateTile(Key(2), region, patch, 8));
    }

    [Fact]
    public void ClearedTexturesMissAndIdsAreNeverReused()
    {
        var textures = new FakeTextures();
        var atlas = new MetalAtlas(textures);
        AtlasTile tile = atlas.GetOrInsertWith(Key(1), _ => Pixels(8, 8, 1))!.Value;
        atlas.Clear();
        Assert.Empty(textures.Live);
        Assert.False(atlas.TryGetTexture(tile.TextureId, out _));
        AtlasTile again = atlas.GetOrInsertWith(Key(1), _ => Pixels(8, 8, 1))!.Value;
        Assert.NotEqual(tile.TextureId.Index, again.TextureId.Index);
        using var other = new MetalAtlas(new FakeTextures());
        Assert.NotEqual(again.TextureId.Index, other.GetOrInsertWith(Key(1), _ => Pixels(8, 8, 1))!.Value.TextureId.Index);
        atlas.Dispose();
        Assert.Empty(textures.Live);
    }

    [Fact]
    public void TilesBeyondMetalsLimitAreRefused()
    {
        using var atlas = new MetalAtlas(new FakeTextures());
        Assert.Equal(16384, atlas.MaxTextureDimension);
        Assert.Null(atlas.GetOrInsertWith(Key(1), _ => Pixels(16384, 1, 0)));
    }
}

public sealed class MetalDeviceSelectionTests
{
    [Fact]
    public void BuiltInLowPowerGpusComeFirst()
    {
        // Intel Mac with an integrated and a discrete GPU, plus an eGPU.
        Assert.Equal(1, MetalDeviceSelection.Choose([(false, false), (false, true), (true, true)]));
        // Built-in before removable, even if the removable one is low power.
        Assert.Equal(1, MetalDeviceSelection.Choose([(true, true), (false, false)]));
        // Ties keep the first (Rust's min_by_key).
        Assert.Equal(0, MetalDeviceSelection.Choose([(false, true), (false, true)]));
        Assert.Equal(-1, MetalDeviceSelection.Choose([]));
    }

    // Rust: iOS has no managed storage (and its simulator may report a non-unified host GPU), so CPU-written buffers
    // and textures are always shared there; on macOS they follow the device.
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void IosAlwaysUsesSharedStorage(bool isIos, bool deviceSaysShared, bool expected) =>
        Assert.Equal(expected, MetalDeviceSelection.UsesSharedStorage(isIos, deviceSaysShared));
}
