namespace Gpui.Renderer.Vulkan.Tests;

/// <summary>Renders the same scene with the software and Vulkan renderers and compares the pixels.</summary>
public sealed class RenderComparison(VulkanFixture fixture, ITestOutputHelper output)
{
    private static Lock RendererLock => VulkanFixture.RendererLock;

    /// <summary>The shared offscreen renderer (pipelines compile once per test run).</summary>
    public VulkanRenderer Renderer => fixture.SharedRenderer();

    public static ContentMask<ScaledPixels> Mask(float w, float h, float x = 0, float y = 0) => new(Rect(x, y, w, h));

    public static Bounds<ScaledPixels> Rect(float x, float y, float w, float h) => new(new(new(x), new(y)), new(new(w), new(h)));

    /// <summary>
    /// Builds a scene for each renderer (sprites need tiles in each renderer's own atlas), renders
    /// both, and asserts that at most <paramref name="maxDifferingFraction"/> of the pixels differ
    /// by more than <paramref name="tolerance"/> in any channel.
    /// </summary>
    public DiffStats AssertMatches(string name, int width, int height, Action<Scene, IPlatformAtlas> build,
        int tolerance = 3, double maxDifferingFraction = 0.005, uint clearColor = 0xFFFFFFFF, Action<VulkanRenderer>? onDrawn = null) =>
        AssertMatchesScene(name, width, height, atlas =>
        {
            var scene = new Scene();
            build(scene, atlas);
            scene.Finish();
            return scene;
        }, tolerance, maxDifferingFraction, clearColor, onDrawn: onDrawn);

    /// <summary>As <see cref="AssertMatches"/>, for a finished scene produced per atlas (e.g. a window's).</summary>
    public DiffStats AssertMatchesScene(string name, int width, int height, Func<IPlatformAtlas, Scene> sceneFor,
        int tolerance = 3, double maxDifferingFraction = 0.005, uint clearColor = 0xFFFFFFFF, bool subpixelBgr = false,
        Action<VulkanRenderer>? onDrawn = null)
    {
        VulkanRenderer vulkan = Renderer;
        var software = new SoftwareRenderer { ClearColor = clearColor, SubpixelLayoutIsBgr = subpixelBgr };
        var expected = new Framebuffer();
        expected.Resize(width, height);
        software.Draw(sceneFor(software.Atlas), expected);

        var actual = new Framebuffer();
        actual.Resize(width, height);
        lock (RendererLock)
        {
            vulkan.ClearColor = clearColor;
            vulkan.SubpixelLayoutIsBgr = subpixelBgr;
            try
            {
                vulkan.Draw(sceneFor(vulkan.Atlas), actual);
                // Inside the lock: the renderer is shared with other tests.
                onDrawn?.Invoke(vulkan);
            }
            finally
            {
                vulkan.SubpixelLayoutIsBgr = false;
            }
        }
        fixture.AssertNoValidationErrors();

        DiffStats stats = DiffStats.Compute(expected, actual, tolerance);
        output.WriteLine($"{name}: {stats}");
        if (stats.DifferingFraction > maxDifferingFraction || Environment.GetEnvironmentVariable("GPUI_SAVE_RENDERS") is not null)
        {
            string dir = Path.Combine(System.AppContext.BaseDirectory, "renders");
            Directory.CreateDirectory(dir);
            using (FileStream file = File.Create(Path.Combine(dir, $"{name}.software.png")))
            {
                PngWriter.Write(file, expected);
            }
            using (FileStream file = File.Create(Path.Combine(dir, $"{name}.vulkan.png")))
            {
                PngWriter.Write(file, actual);
            }
            output.WriteLine($"saved renders to {dir}");
        }
        Assert.True(stats.DifferingFraction <= maxDifferingFraction, $"{name}: {stats}");
        return stats;
    }
}
