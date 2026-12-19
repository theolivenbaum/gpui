using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// <c>GPUI_RENDERER=vulkan</c> on Wayland: frames go through a VK_KHR_wayland_surface swapchain
/// (lavapipe's software WSI uses wl_shm), checked through Weston's screenshooter.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandVulkanTests(HeadlessWeston weston) : IClassFixture<HeadlessWeston>
{
    private static Scene EmptyScene()
    {
        var scene = new Scene();
        scene.Finish();
        return scene;
    }

    [Fact]
    public async Task AppWindowPresentsThroughVulkan()
    {
        using WaylandPlatform platform = Connect(weston);
        if (Gpui.Renderer.Vulkan.VulkanDevice.Shared(out string? error) is null)
        {
            Assert.Skip($"No Vulkan device: {error}");
        }
        platform.UseVulkan = true;
        var app = new App(platform);
        RunUntil(platform,
            () => platform.Windows.FirstOrDefault()?.CommittedFrames > 0,
            () => app.Updating(() => app.OpenWindow(new WindowOptions(), (_, a) => a.New(() => new ProbeView()))),
            describe: weston.ReadLog);
        WaylandWindow window = Assert.Single(platform.Windows);
        Assert.True(window.UsesVulkan);
        Assert.Null(window.LastCommittedBuffer);
        Assert.IsType<Gpui.Renderer.Vulkan.VulkanAtlas>(window.SpriteAtlas);

        // The screenshot comes first: after its awaits the test may continue on another thread, where
        // pumping the platform's main-thread queue isn't allowed.
        var (exit, output, png) = TakeScreenshot(platform);

        // Frame pacing still works: the frame callback requested before vkQueuePresentKHR belongs to
        // the commit Mesa makes, so the compositor answers it and the next frame can be drawn.
        int frames = window.CommittedFrames;
        RunUntil(platform, () => !window.FrameCallbackPending);
        window.Callbacks.RequestFrame = () => window.Draw(EmptyScene());
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > frames && !window.FrameCallbackPending);

        await CheckScreenshot(exit, output, png);
    }

    private (int Exit, string Output, string? ShotDir) TakeScreenshot(WaylandPlatform platform)
    {
        if (CompositorFixture.FindOnPath("weston-screenshooter") is null || CompositorFixture.FindOnPath("convert") is null)
        {
            return (0, "", null);
        }
        string shotDir = Directory.CreateTempSubdirectory("gpui-wl-vk-").FullName;
        var (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("sh", ["-c", "cd \"$0\" && exec weston-screenshooter", shotDir]));
        return (exit, output, shotDir);
    }

    private async Task CheckScreenshot(int exit, string output, string? shotDir)
    {
        if (shotDir is null)
        {
            return;
        }
        try
        {
            Assert.True(exit == 0, output);
            string png = Assert.Single(Directory.GetFiles(shotDir, "*.png"));
            Assert.Equal(0xFF0000u, await PngPixelAsync(weston, png, 5, 5));
            Assert.Equal(0x0000FFu, await PngPixelAsync(weston, png, 20, 20));
            Assert.Equal(0xFF0000u, await PngPixelAsync(weston, png, 600, 400));
        }
        finally
        {
            Directory.Delete(shotDir, recursive: true);
        }
    }
}
