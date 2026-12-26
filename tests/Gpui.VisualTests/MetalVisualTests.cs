using Gpui.Renderer.Metal;

namespace Gpui.VisualTests;

/// <summary>
/// Renders every catalog scene with the Metal renderer (macOS) and compares it with the committed reference the
/// software renderer must match, with the Vulkan tests' tolerance. Skips on other OSes, and for scenes with port-only
/// CSS filters or backdrop filters, which the Metal renderer doesn't draw yet.
/// </summary>
public sealed class MetalVisualTests(ITestOutputHelper output)
{
    private const int Tolerance = 3;
    private const double MaxDifferingFraction = 0.002;

    private static readonly Lock s_lock = new();
    private static MetalDevice? s_device;
    private static string? s_error;

    [Theory]
    [MemberData(nameof(Catalog.Cases), MemberType = typeof(Catalog))]
    public void MetalRenderMatchesTheReference(string scene, float scale, Backdrop backdrop)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Metal needs macOS");
        Assert.SkipWhen(ReferenceImages.Updating, "updating references from the software renderer");
        SceneSpec spec = Catalog.Find(scene);
        Assert.SkipWhen(spec.NeedsCjkFont && !SceneRenderer.HasCjkFont, SceneRenderer.MissingCjkFont);
        List<RenderedImage> images;
        bool hadEffects = false;
        lock (s_lock)
        {
            s_device ??= s_error is null ? MetalDevice.Shared(out s_error) : null;
            Assert.SkipWhen(s_device is null, $"No Metal device: {s_error}");
            // A renderer per case: every scene's sprites go into a fresh atlas, as in a new window.
            using var renderer = new MetalRenderer(s_device!) { ClearColor = 0xFFFFFFFF };
            images = SceneRenderer.Render(spec, new Variant(scale, backdrop), renderer.Atlas, (s, target) =>
            {
                hadEffects |= s.EffectLayers.Count > 0 || s.Backdrops.Count > 0;
                renderer.Draw(s, target);
            });
        }
        Assert.SkipWhen(hadEffects, "the Metal renderer doesn't draw CSS filters and backdrop filters yet");
        var failures = new List<string>();
        foreach (RenderedImage image in images)
        {
            Framebuffer? expected = ReferenceImages.Load(image.FileStem);
            Assert.SkipWhen(expected is null, $"no reference for {image.FileStem}");
            ImageDiff diff = ReferenceImages.Compare(expected!, image.Pixels, Tolerance);
            output.WriteLine($"{image.FileStem} (metal): {diff}");
            if (diff.SizeMismatch || diff.DifferingFraction > MaxDifferingFraction)
            {
                failures.Add($"{image.FileStem}: {diff} (saved {ReferenceImages.SaveFailure(image.FileStem + ".metal", image.Pixels, expected)})");
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
