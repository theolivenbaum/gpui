using Gpui.Renderer.Software;
using Gpui.Scheduler;

namespace Gpui.Tests;

/// <summary>
/// The software renderer draws the frame in horizontal bands, on the background executor when it
/// has one. Every pixel's math depends only on its own coordinates, so any band height and any
/// number of threads must produce byte-identical frames.
/// </summary>
public class SoftwareRendererBandTests
{
    private const int Width = 517, Height = 389;

    private static ContentMask<ScaledPixels> Mask(float w = Width, float h = Height, float x = 0, float y = 0) => new(Rect(x, y, w, h));

    private static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    /// <summary>Every primitive kind, many of them straddling band boundaries, plus paths larger than the frame.</summary>
    private static Scene BuildScene(IPlatformAtlas atlas)
    {
        var scene = new Scene();
        AtlasTile glyph = atlas.GetOrInsertWith(AtlasKey.ForSvg(1, new(new(12), new(12))), _ => Ring(12))!.Value;
        AtlasTile svg2x = atlas.GetOrInsertWith(AtlasKey.ForSvg(2, new(new(24), new(24))), _ => Ring(24))!.Value;
        AtlasTile image = atlas.GetOrInsertWith(AtlasKey.ForImage(3, 0), _ => Checker(10, 7))!.Value;
        var random = new Random(7);
        scene.Insert(new Quad { Bounds = Rect(0, 0, Width, Height), ContentMask = Mask(), Background = LinearGradient(30, LinearColorStop(Rgb(0xf0f0ff), 0), LinearColorStop(Rgb(0xfff0e0), 1)) });
        using (var big = new PathBuilder())
        {
            // A 1,500-point area chart taller than the frame (binned per band) and a star.
            big.MoveTo(new(new(-10), new(Height + 40)));
            float y = Height / 2f;
            for (int i = 0; i < 1500; i++)
            {
                y = Math.Clamp(y + (((float)random.NextDouble() - 0.5f) * 30f), -30, Height + 30);
                big.LineTo(new(new(-10 + (i * (Width + 20) / 1499f)), new(y)));
            }
            big.LineTo(new(new(Width + 10), new(Height + 40)));
            big.Close();
            scene.InsertPath(big.Vertices.AsReadOnlySpan(), big.ContourEnds.AsReadOnlySpan(), Rgba(0x3366cc55), FillRule.NonZero, Mask());
        }
        for (int i = 0; i < 260; i++)
        {
            float x = random.Next(-10, Width), yy = random.Next(-10, Height);
            switch (i % 9)
            {
                case 0:
                    scene.Insert(new Quad { Bounds = Rect(x + 0.3f, yy + 0.6f, 40, 27.5f), ContentMask = Mask(), Background = Hsla(i % 13 / 13f, 0.7f, 0.5f, 0.8f), CornerRadii = Corners<ScaledPixels>.All(new(i % 9)), BorderColor = Black(), BorderWidths = Edges<ScaledPixels>.All(new(i % 3)) });
                    break;
                case 1:
                    scene.Insert(new MonochromeSprite { Tile = glyph, Bounds = Rect(x, yy, 12, 12), ContentMask = Mask(), Color = Hsla(i % 11 / 11f, 1, 0.3f, 1), Transformation = TransformationMatrix.Unit });
                    break;
                case 2:
                    scene.Insert(new Underline { Bounds = Rect(x, yy, 60, 6), ContentMask = Mask(), Color = Rgb(0x006600), Thickness = new(1.5f), Wavy = i % 4 == 0 });
                    break;
                case 3:
                    scene.Insert(new PolychromeSprite { Tile = image, Bounds = Rect(x, yy, 30, 21), ContentMask = Mask(300, 300, 40.5f, 20.25f), Opacity = 0.8f, Grayscale = i % 2 == 0, CornerRadii = Corners<ScaledPixels>.All(new(i % 6)) });
                    break;
                case 4:
                    scene.Insert(new Shadow { Bounds = Rect(x - 8, yy - 8, 46, 46), ContentMask = Mask(), Color = Rgba(0x00000040), BlurRadius = new(3), ShapeBounds = Rect(x, yy, 30, 30), ShapeCornerRadii = Corners<ScaledPixels>.All(new(4)), Inset = i % 2 == 1 });
                    break;
                case 5:
                    scene.Insert(new MonochromeSprite { Tile = svg2x, Bounds = Rect(x + 0.5f, yy, 12, 12), ContentMask = Mask(), Color = Rgb(0x880000), Transformation = TransformationMatrix.Unit });
                    break;
                case 6:
                    TransformationMatrix spin = TransformationMatrix.Translation(x + 12, yy + 12)
                        .Compose(TransformationMatrix.Rotation(new Radians(i * 0.1f)))
                        .Compose(TransformationMatrix.Translation(-(x + 12), -(yy + 12)));
                    scene.Insert(new MonochromeSprite { Tile = svg2x, Bounds = Rect(x, yy, 24, 24), ContentMask = Mask(), Color = Rgb(0x222288), Transformation = spin });
                    break;
                case 7:
                    scene.Insert(new Quad { Bounds = Rect(x, yy, 50, 33), ContentMask = Mask(), Background = i % 2 == 0 ? PatternSlash(Rgb(0x444444), 2.5f, 4.5f) : Checkerboard(Rgba(0x00000060), 4.5f), BorderStyle = BorderStyle.Dashed, BorderColor = Rgb(0xcc0000), BorderWidths = Edges<ScaledPixels>.All(new(2)) });
                    break;
                default:
                    using (var tri = new PathBuilder { FillRule = FillRule.EvenOdd })
                    {
                        tri.MoveTo(new(new(x), new(yy))).LineTo(new(new(x + 38), new(yy + 7))).LineTo(new(new(x + 9), new(yy + 41))).Close();
                        tri.MoveTo(new(new(x + 10), new(yy + 10))).LineTo(new(new(x + 20), new(yy + 12))).LineTo(new(new(x + 12), new(yy + 22))).Close();
                        scene.InsertPath(tri.Vertices.AsReadOnlySpan(), tri.ContourEnds.AsReadOnlySpan(),
                            LinearGradient(90, LinearColorStop(Rgb(0x9900cc), 0), LinearColorStop(Rgb(0x00cc99), 1)), FillRule.EvenOdd, Mask(400, 300, 20.5f, 30.25f));
                    }
                    break;
            }
        }
        scene.Finish();
        return scene;
    }

    private static uint[] Render(SoftwareRenderer renderer)
    {
        Scene scene = BuildScene(renderer.Atlas);
        var target = new Framebuffer();
        target.Resize(Width, Height);
        renderer.Draw(scene, target);
        return target.Pixels.ToArray();
    }

    private static void AssertIdentical(uint[] expected, uint[] actual, string label)
    {
        Assert.Equal(expected.Length, actual.Length);
        int first = -1;
        for (int i = 0; i < expected.Length && first < 0; i++)
        {
            if (expected[i] != actual[i])
            {
                first = i;
            }
        }
        Assert.True(first < 0, $"{label}: first difference at ({first % Width}, {first / Width}): {expected[Math.Max(0, first)]:X8} vs {actual[Math.Max(0, first)]:X8}");
    }

    [Fact]
    public void BandHeightDoesNotChangeAPixel()
    {
        uint[] whole = Render(new SoftwareRenderer { BandHeight = Height });
        Assert.Contains(whole, p => p != whole[0]);
        foreach (int band in new[] { 1, 7, 32, 64 })
        {
            AssertIdentical(whole, Render(new SoftwareRenderer { BandHeight = band }), $"band height {band}");
        }
    }

    [Fact]
    public void BinnedPathEdgesMatchUnbinnedEdges()
    {
        uint[] unbinned = Render(new SoftwareRenderer { BandHeight = 16, PathBinningMinEdges = int.MaxValue });
        AssertIdentical(unbinned, Render(new SoftwareRenderer { BandHeight = 16, PathBinningMinEdges = 0 }), "binned");
    }

    [Fact]
    public void ParallelBandsOnTheBackgroundExecutorAreByteIdenticalToSingleThreaded()
    {
        uint[] single = Render(new SoftwareRenderer { BandHeight = Height });
        var executor = new BackgroundExecutor(new MainThreadDispatcher());
        var parallel = new SoftwareRenderer(executor: executor) { BandHeight = 8, MaxParallelism = 4, MinParallelPixels = 0 };
        for (int frame = 0; frame < 20; frame++)
        {
            // Several frames: workers from an earlier frame may still be leaving when the next starts.
            AssertIdentical(single, Render(parallel), $"parallel frame {frame}");
        }
        Assert.True(parallel.ParallelFrames >= 20, $"{parallel.ParallelFrames} frames dispatched band workers");
    }

    [Fact]
    public void ParallelDrawNeverWaitsForQueuedWorkers()
    {
        // The deterministic test dispatcher only runs background work when the test ticks it: the
        // calling thread renders every band itself instead of waiting for workers that never start.
        var dispatcher = new TestDispatcher(3);
        var renderer = new SoftwareRenderer(executor: new BackgroundExecutor(dispatcher)) { BandHeight = 8, MaxParallelism = 4, MinParallelPixels = 0 };
        uint[] first = Render(renderer);
        Assert.True(dispatcher.HasPendingWork);
        dispatcher.RunUntilParked();
        AssertIdentical(Render(new SoftwareRenderer()), first, "test dispatcher");
        AssertIdentical(first, Render(renderer), "second frame");
        dispatcher.RunUntilParked();
    }

    [Fact]
    public void SingleThreadedFramesDoNotAllocate()
    {
        var renderer = new SoftwareRenderer { BandHeight = 16 };
        Scene scene = BuildScene(renderer.Atlas);
        var target = new Framebuffer();
        target.Resize(Width, Height);
        renderer.Draw(scene, target);
        renderer.Draw(scene, target);
        long before = GC.GetAllocatedBytesForCurrentThread();
        renderer.Draw(scene, target);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void SimdCoverageBlendIsBitIdenticalToScalar()
    {
        var random = new Random(11);
        ColorF[] colors = [new(1, 0, 0, 1), new(0.2f, 0.4f, 0.9f, 0.6f), new(0.5f, 0.5f, 0.5f, 0f), new(1.2f, -0.1f, 0.3f, 0.99f), new(0.03f, 0.97f, 0.51f, 0.01f)];
        foreach (ColorF color in colors)
        {
            // Every coverage value over premultiplied backgrounds, with an odd length for the scalar tail.
            byte[] coverage = new byte[259];
            uint[] dst = new uint[259];
            for (int i = 0; i < coverage.Length; i++)
            {
                coverage[i] = (byte)(i % 3 == 0 ? random.Next(256) : i);
                uint a = (uint)random.Next(256);
                dst[i] = (a << 24) | ((uint)random.Next((int)a + 1) << 16) | ((uint)random.Next((int)a + 1) << 8) | (uint)random.Next((int)a + 1);
            }
            coverage[4] = coverage[5] = coverage[6] = coverage[7] = 0;
            uint[] scalar = [.. dst], simd = [.. dst];
            Blend.OverRowWithCoverageScalar(scalar, coverage, color);
            Blend.OverRowWithCoverage(simd, coverage, color);
            Assert.Equal(scalar, simd);
        }
    }

    private static RasterizedTile Ring(int size)
    {
        var bytes = new byte[size * size];
        float c = size / 2f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float d = MathF.Sqrt(((x + 0.5f - c) * (x + 0.5f - c)) + ((y + 0.5f - c) * (y + 0.5f - c)));
                bytes[(y * size) + x] = (byte)(Math.Clamp(0.5f - MathF.Abs(d - (size * 0.35f)) + (size * 0.08f), 0, 1) * 255);
            }
        }
        return new RasterizedTile(new(new(size), new(size)), bytes);
    }

    private static RasterizedTile Checker(int w, int h)
    {
        var bytes = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            bool odd = ((i % w / 2) + (i / w / 2)) % 2 == 1;
            bytes[(i * 4) + 0] = odd ? (byte)200 : (byte)0;
            bytes[(i * 4) + 1] = (byte)Math.Min(i * 3 % 256, odd ? 255 : 128);
            bytes[(i * 4) + 2] = odd ? (byte)200 : (byte)60;
            bytes[(i * 4) + 3] = odd ? (byte)255 : (byte)128;
        }
        return new RasterizedTile(new(new(w), new(h)), bytes);
    }
}
