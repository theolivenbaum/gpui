using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>Integer output scale: buffers in device pixels with wl_surface.set_buffer_scale.</summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandHiDpiTests(HiDpiWeston weston) : IClassFixture<HiDpiWeston>
{
    [Fact]
    public async Task WindowsOnAScale2OutputRenderDevicePixelBuffers()
    {
        using WaylandPlatform platform = Connect(weston);
        IPlatformDisplay display = Assert.Single(platform.Displays);
        Assert.Equal(2f, display.ScaleFactor);
        Assert.Equal(new Size<Pixels>(WestonFixture.OutputWidth, WestonFixture.OutputHeight), display.Bounds.Size);
        var app = new App(platform);
        // Weston's --width/--height are logical: the scale-2 output is 1280×960 device pixels.
        var logical = new Size<Pixels>(WestonFixture.OutputWidth, WestonFixture.OutputHeight);
        // The scale is known once the compositor says which output the surface entered, after the
        // first (scale 1) frame maps it; GPUI then redraws at scale 2.
        RunUntil(platform,
            () => platform.Windows.FirstOrDefault()?.LastCommittedBuffer is { Width: WestonFixture.OutputWidth * 2 },
            () => app.Updating(() => app.OpenWindow(new WindowOptions(), (_, a) => a.New(() => new ProbeView()))));

        WaylandWindow window = Assert.Single(platform.Windows);
        Assert.Equal(2f, window.ScaleFactor);
        Assert.Equal(logical, window.ContentSize);
        Window gpuiWindow = Assert.Single(app.Windows);
        Assert.Equal(2f, gpuiWindow.ScaleFactor);
        Assert.Equal(logical, gpuiWindow.ViewportSize);

        ShmBuffer buffer = window.LastCommittedBuffer!;
        Assert.Equal(WestonFixture.OutputHeight * 2, buffer.Height);
        // The blue square spans logical 10..30, device 20..60.
        Assert.Equal(0xFF0000u, buffer.Pixels[(18 * buffer.Width) + 18] & 0xFFFFFF);
        Assert.Equal(0x0000FFu, buffer.Pixels[(22 * buffer.Width) + 22] & 0xFFFFFF);
        Assert.Equal(0x0000FFu, buffer.Pixels[(58 * buffer.Width) + 58] & 0xFFFFFF);
        Assert.Equal(0xFF0000u, buffer.Pixels[(62 * buffer.Width) + 62] & 0xFFFFFF);

        if (WestonFixture.FindOnPath("weston-screenshooter") is null || WestonFixture.FindOnPath("convert") is null)
        {
            return;
        }
        string shotDir = Directory.CreateTempSubdirectory("gpui-wl-shot-").FullName;
        try
        {
            var (exit, _) = await weston.RunToolAsync("sh", ["-c", "cd \"$0\" && exec weston-screenshooter", shotDir]);
            Assert.Equal(0, exit);
            string png = Assert.Single(Directory.GetFiles(shotDir, "*.png"));
            // A buffer scale mistake would show the square at 2× or ½× size.
            Assert.Equal(0x0000FFu, await PngPixelAsync(weston, png, 58, 58));
            Assert.Equal(0xFF0000u, await PngPixelAsync(weston, png, 62, 62));
            Assert.Equal(0xFF0000u, await PngPixelAsync(weston, png, 18, 18));
        }
        finally
        {
            Directory.Delete(shotDir, recursive: true);
        }
    }
}
