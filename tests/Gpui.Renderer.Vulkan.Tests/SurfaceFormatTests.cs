using Gpui.Renderer.Vulkan.Interop;

namespace Gpui.Renderer.Vulkan.Tests;

/// <summary>Swapchain format choice, ported from gpui_renderer_wgpu's <c>SurfaceFormats::choose</c> tests.</summary>
public sealed class SurfaceFormatTests
{
    private static VkSurfaceFormatKhr F(VkFormat format) => new() { Format = format, ColorSpace = VkColorSpaceKhr.SrgbNonlinear };

    [Fact]
    public void Prefers8BitNonSrgbFormats()
    {
        Assert.Equal(new SurfaceFormats(F(VkFormat.R8G8B8A8Unorm), VkFormat.R8G8B8A8Unorm),
            SurfaceFormats.Choose([F(VkFormat.B8G8R8A8Srgb), F(VkFormat.A2B10G10R10UnormPack32), F(VkFormat.R8G8B8A8Unorm)], true));
        Assert.Equal(new SurfaceFormats(F(VkFormat.A2B10G10R10UnormPack32), VkFormat.A2B10G10R10UnormPack32),
            SurfaceFormats.Choose([F(VkFormat.B8G8R8A8Srgb), F(VkFormat.A2B10G10R10UnormPack32)], true));
        SurfaceFormats? plain = SurfaceFormats.Choose([F(VkFormat.B8G8R8A8Unorm)], false);
        Assert.False(plain!.Value.NeedsMutableFormat);
        Assert.Null(SurfaceFormats.Choose([], true));
    }

    [Fact]
    public void SrgbOnlySurfacesDrawThroughANonSrgbView()
    {
        SurfaceFormats? chosen = SurfaceFormats.Choose([F(VkFormat.B8G8R8A8Srgb), F(VkFormat.R8G8B8A8Srgb)], true);
        Assert.Equal(new SurfaceFormats(F(VkFormat.B8G8R8A8Srgb), VkFormat.B8G8R8A8Unorm), chosen);
        Assert.True(chosen!.Value.NeedsMutableFormat);
        Assert.False(chosen.Value.EncodesTwice);

        // Without VK_KHR_swapchain_mutable_format the view stays sRGB (colors too light, as in Rust).
        SurfaceFormats? fallback = SurfaceFormats.Choose([F(VkFormat.B8G8R8A8Srgb)], false);
        Assert.Equal(new SurfaceFormats(F(VkFormat.B8G8R8A8Srgb), VkFormat.B8G8R8A8Srgb), fallback);
        Assert.True(fallback!.Value.EncodesTwice);
    }

    [Fact]
    public void AnUndefinedFormatMeansAnyFormat() =>
        Assert.Equal(VkFormat.B8G8R8A8Unorm, SurfaceFormats.Choose([F(VkFormat.Undefined)], false)!.Value.View);
}
