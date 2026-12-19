using Gpui.Imaging;

namespace Gpui.VisualTests;

/// <summary>
/// Compares the port's software renders with the original Rust GPUI's renders of the same scenes
/// (<c>Original/</c>, 1x on the light backdrop, written by <c>scripts/render-original-scenes.sh</c>).
/// The two never match exactly (swash vs HarfBuzz.Net glyph rasterization, wgpu vs the software
/// renderer's antialiasing), so this uses upstream's cross-platform metric: the share of pixels
/// in which some channel differs by more than 32. A scene fails when that share grew by more than
/// upstream's margin (0.1% of the image) over the share recorded in <see cref="OriginalBudgets"/>,
/// which is what made the port less faithful.
/// </summary>
public sealed class OriginalParityTests(ITestOutputHelper output)
{
    /// <summary>The per-channel difference beyond which a pixel differs (upstream's <c>cross_platform</c> tolerance).</summary>
    public const int ChannelTolerance = 32;

    /// <summary>How much the share of differing pixels may grow over its recorded value (upstream's <c>cross_platform_margin</c>).</summary>
    public const double Margin = 0.001;

    public static string OriginalDirectory { get; } = Path.Combine(Path.GetDirectoryName(ReferenceImages.Directory)!, "Original");

    /// <summary>Every original render, by file stem (<c>scene[.frame]@1x-light</c>).</summary>
    public static TheoryData<string> Stems() => [.. OriginalStems()];

    private static IEnumerable<string> OriginalStems() =>
        Directory.GetFiles(OriginalDirectory, "*.png").Select(path => Path.GetFileNameWithoutExtension(path)!).Order(StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(Stems))]
    public void PortStaysAsCloseToTheOriginalAsRecorded(string stem)
    {
        Assert.SkipWhen(ReferenceImages.Updating || ImportDirectory is not null, "updating images");
        SceneSpec spec = SceneFor(stem);
        Assert.SkipWhen(spec.NeedsCjkFont && !SceneRenderer.HasCjkFont, SceneRenderer.MissingCjkFont);
        var renderer = new SoftwareRenderer { ClearColor = 0xFFFFFFFF };
        RenderedImage image = SceneRenderer.Render(spec, new Variant(1, Backdrop.Light), renderer.Atlas, renderer.Draw)
            .Single(rendered => rendered.FileStem == stem);
        Framebuffer original = Load(Path.Combine(OriginalDirectory, stem + ".png"));
        ImageDiff diff = ReferenceImages.Compare(original, image.Pixels, ChannelTolerance);
        Assert.False(diff.SizeMismatch, $"{stem}: the port's image is {image.Pixels.Width}×{image.Pixels.Height}, the original's {original.Width}×{original.Height}");
        double share = diff.DifferingFraction;
        double rounded = Math.Ceiling(share * 10_000) / 100;
        Assert.True(OriginalBudgets.Shares.TryGetValue(stem, out double recorded), $"{stem}: no recorded share; add {rounded:F2} to {nameof(OriginalBudgets)}");
        output.WriteLine($"{stem}: {share * 100:F2}% of pixels differ by more than {ChannelTolerance} (recorded {recorded:F2}%)");
        if (share * 100 < recorded - (Margin * 100))
        {
            output.WriteLine($"  closer to the original than recorded: lower its entry in {nameof(OriginalBudgets)} to {rounded:F2}");
        }
        Assert.True(share <= (recorded / 100) + Margin,
            $"{stem}: {share * 100:F2}% of pixels differ from the original by more than {ChannelTolerance}, more than the recorded {recorded:F2}% + {Margin * 100:F1}% (saved {ReferenceImages.SaveFailure(stem + ".vs-original", image.Pixels, original)})");
    }

    [Fact]
    public void EveryOriginalRenderHasARecordedShare()
    {
        string[] stems = [.. OriginalStems()];
        Assert.NotEmpty(stems);
        Assert.Equal(stems.Order(StringComparer.Ordinal), OriginalBudgets.Shares.Keys.Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// With <c>GPUI_IMPORT_ORIGINAL_RENDERS=dir</c> (set by <c>scripts/render-original-scenes.sh</c>),
    /// rewrites <c>Original/</c> from the Rust renders in <c>dir</c> as compact RGB PNGs.
    /// </summary>
    [Fact]
    public void ImportOriginalRenders()
    {
        Assert.SkipWhen(ImportDirectory is null, "set GPUI_IMPORT_ORIGINAL_RENDERS to a directory of render_scenes output");
        string[] renders = Directory.GetFiles(ImportDirectory!, "*@1x-light.png");
        Assert.NotEmpty(renders);
        Directory.CreateDirectory(OriginalDirectory);
        foreach (string stale in Directory.GetFiles(OriginalDirectory, "*.png"))
        {
            File.Delete(stale);
        }
        foreach (string render in renders)
        {
            string target = Path.Combine(OriginalDirectory, Path.GetFileName(render));
            ReferenceImages.Write(target, Load(render));
            output.WriteLine($"wrote {target}");
        }
    }

    private static string? ImportDirectory => Environment.GetEnvironmentVariable("GPUI_IMPORT_ORIGINAL_RENDERS") is { Length: > 0 } dir ? dir : null;

    private static SceneSpec SceneFor(string stem)
    {
        string name = stem[..stem.IndexOf('@', StringComparison.Ordinal)];
        return Catalog.Scenes.FirstOrDefault(scene => scene.Name == name)
            ?? Catalog.Scenes.Single(scene => name.StartsWith(scene.Name + ".", StringComparison.Ordinal));
    }

    private static Framebuffer Load(string path)
    {
        ImageFrame frame = ImageDecoder.Decode(File.ReadAllBytes(path)).Frames[0];
        var framebuffer = new Framebuffer();
        framebuffer.Resize(frame.Width, frame.Height);
        frame.Pixels.AsSpan().CopyTo(framebuffer.Bytes);
        return framebuffer;
    }
}
