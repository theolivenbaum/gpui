using Gpui.Renderer.D3D11;

[assembly: AssemblyFixture(typeof(Gpui.VisualTests.D3D11RendererFixture))]

namespace Gpui.VisualTests;

/// <summary>One Direct3D 11 offscreen renderer for the assembly (Windows only); tests skip without one.</summary>
public sealed class D3D11RendererFixture : IDisposable
{
    public D3D11RendererFixture()
    {
        if (!OperatingSystem.IsWindows())
        {
            Error = "Direct3D 11 needs Windows";
        }
        else if (D3D11Session.TryCreate(out D3D11Session? session, out string? error, disableDirectComposition: true))
        {
            Session = session;
        }
        else
        {
            Error = error;
        }
    }

    public D3D11Session? Session { get; }

    public string? Error { get; }

    /// <summary>Serializes use of the device's immediate context across test classes.</summary>
    public Lock Lock { get; } = new();

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Session?.Dispose();
        }
    }
}

/// <summary>
/// Renders every catalog scene with the Direct3D 11 renderer and compares it with the same committed reference the
/// software renderer must match, with the Vulkan renderer's tolerance (GPU rasterization of antialiased edges may
/// differ by a few levels). Windows only; skips elsewhere.
/// </summary>
public sealed class D3D11VisualTests(D3D11RendererFixture fixture, ITestOutputHelper output)
{
    private const int Tolerance = 3;

    private const double MaxDifferingFraction = 0.002;

    [Theory]
    [MemberData(nameof(Catalog.Cases), MemberType = typeof(Catalog))]
    public void D3D11RenderMatchesTheReference(string scene, float scale, Backdrop backdrop)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Direct3D 11 needs Windows");
        Assert.SkipWhen(fixture.Session is null, $"No Direct3D 11 device: {fixture.Error}");
        Assert.SkipWhen(ReferenceImages.Updating, "updating references from the software renderer");
        SceneSpec spec = Catalog.Find(scene);
        Assert.SkipWhen(spec.NeedsCjkFont && !SceneRenderer.HasCjkFont, SceneRenderer.MissingCjkFont);
        List<RenderedImage> images;
        lock (fixture.Lock)
        {
            // A renderer per case: every scene's sprites go into a fresh atlas, as in a new window.
            using var renderer = new D3D11OffscreenRenderer(fixture.Session!) { ClearColor = 0xFFFFFFFF };
            images = SceneRenderer.Render(spec, new Variant(scale, backdrop), renderer.Atlas, renderer.Draw);
        }
        var failures = new List<string>();
        foreach (RenderedImage image in images)
        {
            Framebuffer? expected = ReferenceImages.Load(image.FileStem);
            Assert.SkipWhen(expected is null, $"no reference for {image.FileStem}");
            ImageDiff diff = ReferenceImages.Compare(expected!, image.Pixels, Tolerance);
            output.WriteLine($"{image.FileStem} (d3d11): {diff}");
            if (diff.SizeMismatch || diff.DifferingFraction > MaxDifferingFraction)
            {
                failures.Add($"{image.FileStem}: {diff} (saved {ReferenceImages.SaveFailure(image.FileStem + ".d3d11", image.Pixels, expected)})");
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
