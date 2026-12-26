namespace Gpui.VisualTests;

/// <summary>
/// Renders every catalog scene with the software renderer and compares it with its committed
/// reference PNG, allowing <see cref="ReferenceImages.Tolerance"/> per channel. Set
/// <c>GPUI_UPDATE_VISUAL_REFERENCES=1</c> to rewrite the references instead (then look at them).
/// </summary>
public sealed class VisualRegressionTests(ITestOutputHelper output)
{
    [Theory]
    [MemberData(nameof(Catalog.Cases), MemberType = typeof(Catalog))]
    public void SoftwareRenderMatchesTheReference(string scene, float scale, Backdrop backdrop)
    {
        SceneSpec spec = Catalog.Find(scene);
        Assert.SkipWhen(spec.NeedsCjkFont && !SceneRenderer.HasCjkFont, SceneRenderer.MissingCjkFont);
        var renderer = new SoftwareRenderer { ClearColor = 0xFFFFFFFF };
        List<RenderedImage> images = SceneRenderer.Render(spec, new Variant(scale, backdrop), renderer.Atlas, renderer.Draw);
        var failures = new List<string>();
        foreach (RenderedImage image in images)
        {
            if (ReferenceImages.Updating)
            {
                System.IO.Directory.CreateDirectory(ReferenceImages.Directory);
                ReferenceImages.Write(ReferenceImages.PathFor(image.FileStem), image.Pixels);
                output.WriteLine($"wrote {ReferenceImages.PathFor(image.FileStem)}");
                continue;
            }
            Framebuffer? expected = ReferenceImages.Load(image.FileStem);
            if (expected is null)
            {
                failures.Add($"{image.FileStem}: no reference image; run with GPUI_UPDATE_VISUAL_REFERENCES=1 to create it (saved {ReferenceImages.SaveFailure(image.FileStem, image.Pixels, null)})");
                continue;
            }
            ImageDiff diff = ReferenceImages.Compare(expected, image.Pixels, ReferenceImages.Tolerance);
            output.WriteLine($"{image.FileStem}: {diff}");
            if (diff.SizeMismatch || diff.Differing > 0)
            {
                failures.Add($"{image.FileStem}: {diff} (saved {ReferenceImages.SaveFailure(image.FileStem, image.Pixels, expected)})");
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void RenderingTwiceGivesIdenticalImages()
    {
        // Rust's first invariant: rendering is deterministic.
        foreach (string name in new[] { "kitchen_sink", "text_shaping", "sprites" })
        {
            SceneSpec spec = Catalog.Find(name);
            var variant = new Variant(1.5f, Backdrop.Light);
            var first = new SoftwareRenderer();
            var second = new SoftwareRenderer();
            List<RenderedImage> a = SceneRenderer.Render(spec, variant, first.Atlas, first.Draw);
            List<RenderedImage> b = SceneRenderer.Render(spec, variant, second.Atlas, second.Draw);
            for (int i = 0; i < a.Count; i++)
            {
                ImageDiff diff = ReferenceImages.Compare(a[i].Pixels, b[i].Pixels, 0);
                Assert.True(diff.Differing == 0 && !diff.SizeMismatch, $"{a[i].FileStem}: {diff}");
            }
        }
    }

    [Fact]
    public void EveryCatalogSceneHasItsReferences()
    {
        Assert.SkipWhen(ReferenceImages.Updating, "updating references");
        string[] missing = [.. Catalog.Scenes.SelectMany(scene => scene.Variants.Each()
                .Where(v => Catalog.ReferenceScales.Contains(v.Scale))
                .SelectMany(v => scene.Frames.Select(f => v.FileStem(scene, f))))
            .Where(stem => !File.Exists(ReferenceImages.PathFor(stem)))];
        Assert.True(missing.Length == 0, "missing references: " + string.Join(", ", missing));
    }
}
