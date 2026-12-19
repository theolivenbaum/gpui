using Gpui.Renderer.Vulkan;

[assembly: AssemblyFixture(typeof(Gpui.VisualTests.VulkanDeviceFixture))]

namespace Gpui.VisualTests;

/// <summary>One Vulkan device for the assembly (lavapipe in CI containers); tests skip without one.</summary>
public sealed class VulkanDeviceFixture : IDisposable
{
    public VulkanDeviceFixture()
    {
        if (VulkanDevice.TryCreate(new VulkanDeviceOptions(), out VulkanDevice? device, out string? error))
        {
            Device = device;
        }
        else
        {
            Error = error;
        }
    }

    public VulkanDevice? Device { get; }

    public string? Error { get; }

    /// <summary>Serializes use of the device's queue across test classes.</summary>
    public Lock Lock { get; } = new();

    public void Dispose() => Device?.Dispose();
}

/// <summary>
/// Renders every catalog scene with the Vulkan renderer and compares it with the same committed
/// reference the software renderer must match. GPU rasterization of antialiased edges may differ
/// by a few levels, so a small share of pixels may differ by more than the tolerance.
/// </summary>
public sealed class VulkanVisualTests(VulkanDeviceFixture fixture, ITestOutputHelper output)
{
    /// <summary>The largest per-channel difference that counts as a match against the software reference.</summary>
    private const int Tolerance = 3;

    /// <summary>The share of pixels allowed past <see cref="Tolerance"/>.</summary>
    private const double MaxDifferingFraction = 0.002;

    /// <summary>
    /// Scenes with a known difference between the renderers. The slash pattern packs its stripe
    /// width and gap into one float (as GPUI's shaders do); the shader's <c>fmod</c> recovers the
    /// gap less precisely than the software renderer's exact <c>%</c>, so fractional stripes
    /// antialias differently (max delta ~26).
    /// </summary>
    private static readonly Dictionary<string, double> s_knownDifferences = new() { ["patterns"] = 0.03 };

    [Theory]
    [MemberData(nameof(Catalog.Cases), MemberType = typeof(Catalog))]
    public void VulkanRenderMatchesTheReference(string scene, float scale, Backdrop backdrop)
    {
        Assert.SkipWhen(fixture.Device is null, $"No Vulkan device: {fixture.Error}");
        Assert.SkipWhen(ReferenceImages.Updating, "updating references from the software renderer");
        SceneSpec spec = Catalog.Find(scene);
        List<RenderedImage> images;
        lock (fixture.Lock)
        {
            // A renderer per case: every scene's sprites go into a fresh atlas, as in a new window.
            using var renderer = new VulkanRenderer(fixture.Device!) { ClearColor = 0xFFFFFFFF };
            images = SceneRenderer.Render(spec, new Variant(scale, backdrop), renderer.Atlas, renderer.Draw);
        }
        var failures = new List<string>();
        foreach (RenderedImage image in images)
        {
            Framebuffer? expected = ReferenceImages.Load(image.FileStem);
            Assert.SkipWhen(expected is null, $"no reference for {image.FileStem}");
            ImageDiff diff = ReferenceImages.Compare(expected!, image.Pixels, Tolerance);
            output.WriteLine($"{image.FileStem} (vulkan): {diff}");
            if (diff.SizeMismatch || diff.DifferingFraction > s_knownDifferences.GetValueOrDefault(scene, MaxDifferingFraction))
            {
                failures.Add($"{image.FileStem}: {diff} (saved {ReferenceImages.SaveFailure(image.FileStem + ".vulkan", image.Pixels, expected)})");
            }
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
