using Gpui.Renderer.Metal.Tests;

[assembly: AssemblyFixture(typeof(MetalFixture))]

namespace Gpui.Renderer.Metal.Tests
{
    /// <summary>One shared offscreen Metal renderer for the assembly (pipelines compile once); tests skip without Metal (any OS but macOS).</summary>
    public sealed class MetalFixture : IDisposable
    {
        private MetalRenderer? _renderer;
        private string? _error;
        private bool _tried;

        /// <summary>Guards the shared renderer, which tests in different classes use in parallel.</summary>
        public static Lock RendererLock { get; } = new();

        public MetalRenderer SharedRenderer()
        {
            lock (RendererLock)
            {
                if (!_tried)
                {
                    _tried = true;
                    if (!OperatingSystem.IsMacOS())
                    {
                        _error = "Metal needs macOS";
                    }
                    else if (MetalRenderer.TryCreate(out MetalRenderer? renderer, out string? error))
                    {
                        _renderer = renderer;
                    }
                    else
                    {
                        _error = error;
                    }
                }
                Assert.SkipWhen(_renderer is null, $"No Metal device: {_error}");
                return _renderer!;
            }
        }

        /// <summary>Metal reports errors through command buffer status (MetalRenderer.Draw throws), so there is nothing to collect.</summary>
        public void AssertNoValidationErrors()
        {
        }

        public void Dispose()
        {
            if (OperatingSystem.IsMacOS())
            {
                _renderer?.Dispose();
            }
        }
    }
}

namespace Gpui.Renderer.Vulkan.Tests
{
    using Gpui.Renderer.Metal.Tests;

    /// <summary>
    /// The harness the shared parity scenes (../Gpui.Renderer.Vulkan.Tests/PixelParityTests.cs) expect, rendering with
    /// Metal instead of Vulkan: each scene is built once per renderer (sprites need tiles in each renderer's atlas), drawn
    /// by the software and Metal renderers, and compared per channel. Scenes with port-only effect layers or backdrop
    /// filters skip: the Metal renderer doesn't draw them yet.
    /// </summary>
    public sealed class RenderComparison(MetalFixture fixture, ITestOutputHelper output)
    {
        public static ContentMask<ScaledPixels> Mask(float w, float h, float x = 0, float y = 0) => new(Rect(x, y, w, h));

        public static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

        public DiffStats AssertMatches(string name, int width, int height, Action<Scene, IPlatformAtlas> build,
            int tolerance = 3, double maxDifferingFraction = 0.005, uint clearColor = 0xFFFFFFFF, Action<MetalRenderer>? onDrawn = null) =>
            AssertMatchesScene(name, width, height, atlas =>
            {
                var scene = new Scene();
                build(scene, atlas);
                scene.Finish();
                return scene;
            }, tolerance, maxDifferingFraction, clearColor, onDrawn: onDrawn);

        public DiffStats AssertMatchesScene(string name, int width, int height, Func<IPlatformAtlas, Scene> sceneFor,
            int tolerance = 3, double maxDifferingFraction = 0.005, uint clearColor = 0xFFFFFFFF, bool subpixelBgr = false,
            Action<MetalRenderer>? onDrawn = null)
        {
            MetalRenderer metal = fixture.SharedRenderer();
            var software = new SoftwareRenderer { ClearColor = clearColor, SubpixelLayoutIsBgr = subpixelBgr };
            var expected = new Framebuffer();
            expected.Resize(width, height);
            Scene softwareScene = sceneFor(software.Atlas);
            Assert.SkipWhen(softwareScene.EffectLayers.Count > 0 || softwareScene.Backdrops.Count > 0,
                "the Metal renderer doesn't draw CSS filters and backdrop filters yet");
            software.Draw(softwareScene, expected);

            var actual = new Framebuffer();
            actual.Resize(width, height);
            lock (MetalFixture.RendererLock)
            {
                if (!OperatingSystem.IsMacOS())
                {
                    return default;
                }
                metal.ClearColor = clearColor;
                metal.SubpixelLayoutIsBgr = subpixelBgr;
                try
                {
                    metal.Draw(sceneFor(metal.Atlas), actual);
                    onDrawn?.Invoke(metal);
                }
                finally
                {
                    metal.SubpixelLayoutIsBgr = false;
                }
            }
            fixture.AssertNoValidationErrors();

            DiffStats stats = DiffStats.Compute(expected, actual, tolerance);
            output.WriteLine($"{name}: {stats}");
            if (stats.DifferingFraction > maxDifferingFraction || Environment.GetEnvironmentVariable("GPUI_SAVE_RENDERS") is not null)
            {
                string dir = Path.Combine(AppContext.BaseDirectory, "renders");
                Directory.CreateDirectory(dir);
                using (FileStream file = File.Create(Path.Combine(dir, $"{name}.software.png")))
                {
                    PngWriter.Write(file, expected);
                }
                using (FileStream file = File.Create(Path.Combine(dir, $"{name}.metal.png")))
                {
                    PngWriter.Write(file, actual);
                }
                output.WriteLine($"saved renders to {dir}");
            }
            Assert.True(stats.DifferingFraction <= maxDifferingFraction, $"{name}: {stats}");
            return stats;
        }
    }

    /// <summary>The Vulkan harness's opaque-pass helpers, answered by the Metal renderer's <see cref="SceneInstances"/>.</summary>
    internal static class SceneRenderer
    {
        public static bool IsOpaqueRectangle(in GpuQuad quad, uint width, uint height) => SceneInstances.IsOpaqueRectangle(quad, width, height);

        public static float DepthScale(int quadCount) => SceneInstances.DepthScaleFor(quadCount);
    }

    /// <summary>Per-channel comparison of two BGRA framebuffers (as the Vulkan tests').</summary>
    public readonly record struct DiffStats(int Pixels, int Differing, int MaxChannelDelta, double MeanChannelDelta)
    {
        public double DifferingFraction => Pixels == 0 ? 0 : (double)Differing / Pixels;

        public override string ToString() =>
            $"{Differing}/{Pixels} pixels differ by more than the tolerance ({DifferingFraction:P3}); max channel delta {MaxChannelDelta}, mean {MeanChannelDelta:0.000}";

        public static DiffStats Compute(Framebuffer a, Framebuffer b, int tolerance)
        {
            Assert.Equal(a.Width, b.Width);
            Assert.Equal(a.Height, b.Height);
            ReadOnlySpan<uint> pa = a.Pixels;
            ReadOnlySpan<uint> pb = b.Pixels;
            int differing = 0, max = 0;
            long sum = 0;
            for (int i = 0; i < pa.Length; i++)
            {
                int worst = 0;
                for (int shift = 0; shift < 32; shift += 8)
                {
                    int d = Math.Abs((int)((pa[i] >> shift) & 0xFF) - (int)((pb[i] >> shift) & 0xFF));
                    worst = Math.Max(worst, d);
                    sum += d;
                }
                max = Math.Max(max, worst);
                if (worst > tolerance)
                {
                    differing++;
                }
            }
            return new DiffStats(pa.Length, differing, max, sum / (4.0 * pa.Length));
        }
    }
}
