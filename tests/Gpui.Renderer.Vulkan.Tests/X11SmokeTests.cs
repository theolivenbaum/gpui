using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;
using Gpui.Text;
using HarfBuzz.Collection;
using static Gpui.Renderer.Vulkan.Tests.RenderComparison;

namespace Gpui.Renderer.Vulkan.Tests;

/// <summary>A private Xvfb server for the X11 tests, started with <c>-displayfd</c> so we read its display once it is ready.</summary>
public sealed class XvfbFixture : IDisposable
{
    private readonly Process? _process;

    public XvfbFixture()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/Xvfb"))
        {
            Error = "Xvfb is not installed";
            return;
        }
        try
        {
            var info = new ProcessStartInfo("/usr/bin/Xvfb", "-displayfd 1 -screen 0 640x480x24 -nolisten tcp")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            _process = Process.Start(info)!;
            _process.ErrorDataReceived += (_, _) => { };
            _process.BeginErrorReadLine();
            // Xvfb writes the display number once it accepts connections.
            string? line = _process.StandardOutput.ReadLine();
            if (int.TryParse(line, out int number))
            {
                Display = $":{number}";
            }
            else
            {
                Error = "Xvfb did not report a display";
            }
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Error = e.Message;
        }
    }

    public string? Display { get; }

    public string? Error { get; }

    public void Dispose()
    {
        if (_process is { HasExited: false })
        {
            _process.Kill();
            _process.WaitForExit();
        }
        _process?.Dispose();
    }
}

/// <summary>Opens real X11 windows under Xvfb and presents through VK_KHR_xlib_surface (lavapipe supports it).</summary>
[SupportedOSPlatform("linux")]
public sealed unsafe partial class X11SmokeTests(VulkanFixture vulkan, XvfbFixture xvfb, ITestOutputHelper output) : IClassFixture<XvfbFixture>
{
    private const string LibX11 = "libX11.so.6";

    [LibraryImport(LibX11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XOpenDisplay(string? name);

    [LibraryImport(LibX11)]
    private static partial int XCloseDisplay(nint display);

    [LibraryImport(LibX11)]
    private static partial int XDefaultScreen(nint display);

    [LibraryImport(LibX11)]
    private static partial nuint XRootWindow(nint display, int screen);

    [LibraryImport(LibX11)]
    private static partial nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint borderWidth, nuint border, nuint background);

    [LibraryImport(LibX11)]
    private static partial int XMapWindow(nint display, nuint window);

    [LibraryImport(LibX11)]
    private static partial int XResizeWindow(nint display, nuint window, uint width, uint height);

    [LibraryImport(LibX11)]
    private static partial int XDestroyWindow(nint display, nuint window);

    [LibraryImport(LibX11)]
    private static partial int XSync(nint display, int discard);

    [LibraryImport(LibX11)]
    private static partial nint XGetImage(nint display, nuint drawable, int x, int y, uint width, uint height, nuint planeMask, int format);

    [LibraryImport(LibX11)]
    private static partial int XDestroyImage(nint image);

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int setenv(string name, string value, int overwrite);

    private const int ZPixmap = 2;

    private (VulkanDevice Device, string Display) Require()
    {
        VulkanDevice device = vulkan.Require();
        Assert.SkipWhen(xvfb.Display is null, $"No Xvfb: {xvfb.Error}");
        Assert.SkipUnless(device.SupportsSwapchain && device.InstanceExtensions.Contains("VK_KHR_xlib_surface"), "No VK_KHR_xlib_surface");
        return (device, xvfb.Display!);
    }

    /// <summary>
    /// Connects to the private Xvfb. A connection is occasionally refused while the server is
    /// still tearing down the previous test's clients, so retry a few times before failing.
    /// </summary>
    private static nint OpenDisplay(string name)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            nint display = XOpenDisplay(name);
            if (display != 0)
            {
                return display;
            }
            Thread.Sleep(20);
        }
        return 0;
    }

    /// <summary>Reads one pixel (0x00RRGGBB) of a drawable; null if the read failed.</summary>
    private static uint? ReadPixel(nint display, nuint drawable, int x, int y)
    {
        XSync(display, 0);
        nint image = XGetImage(display, drawable, x, y, 1, 1, ~(nuint)0, ZPixmap);
        if (image == 0)
        {
            return null;
        }
        // SAFETY: XImage begins with int width, height, xoffset, format; char* data (offset 16);
        // ... bits_per_pixel at offset 48. A 24-bit TrueColor visual uses 32 bits per pixel.
        byte* data = *(byte**)(image + 16);
        int bitsPerPixel = *(int*)(image + 48);
        uint pixel = bitsPerPixel == 32 ? *(uint*)data & 0xFFFFFF : 0xDEADBEEF;
        XDestroyImage(image);
        return pixel;
    }

    private static Scene TwoQuads(float w, float h)
    {
        var scene = new Scene();
        scene.Insert(new Quad { Bounds = Rect(0, 0, w / 2, h), ContentMask = Mask(w, h), Background = Rgb(0xff0000) });
        scene.Insert(new Quad { Bounds = Rect(w / 2, 0, w / 2, h), ContentMask = Mask(w, h), Background = Rgb(0x0000ff), CornerRadii = Corners<ScaledPixels>.All(new(4)) });
        scene.Finish();
        return scene;
    }

    /// <summary>Presents frames until the X server shows <paramref name="expected"/>, bounded (presentation is asynchronous).</summary>
    private static bool PresentUntil(Func<PresentOutcome> draw, Func<uint?> read, uint expected)
    {
        for (int frame = 0; frame < 30; frame++)
        {
            if (draw() == PresentOutcome.Presented && read() == expected)
            {
                return true;
            }
        }
        return false;
    }

    [Fact]
    public void PresentsToAnXlibWindowAndRecreatesTheSwapchainOnResize()
    {
        (VulkanDevice device, string displayName) = Require();
        nint display = OpenDisplay(displayName);
        Assert.NotEqual(0, display);
        try
        {
            nuint root = XRootWindow(display, XDefaultScreen(display));
            nuint window = XCreateSimpleWindow(display, root, 0, 0, 100, 80, 0, 0, 0xFFFFFF);
            XMapWindow(display, window);
            XSync(display, 0);
            using (var presenter = VulkanSurfacePresenter.CreateXlib(device, display, window))
            {
                Scene small = TwoQuads(100, 80);
                Assert.True(PresentUntil(() => presenter.Draw(small, 100, 80), () => ReadPixel(display, window, 10, 10), 0xFF0000), "red half never appeared");
                Assert.Equal(0x0000FFu, ReadPixel(display, window, 90, 40));
                Assert.Equal((100u, 80u), presenter.Extent);
                int generation = presenter.SwapchainGeneration;

                XResizeWindow(display, window, 160, 120);
                XSync(display, 0);
                Scene large = TwoQuads(160, 120);
                Assert.True(PresentUntil(() => presenter.Draw(large, 160, 120), () => ReadPixel(display, window, 150, 110), 0x0000FF), "resized frame never appeared");
                Assert.Equal(0xFF0000u, ReadPixel(display, window, 70, 110));
                Assert.Equal((160u, 120u), presenter.Extent);
                Assert.True(presenter.SwapchainGeneration > generation, "swapchain was not recreated");
                output.WriteLine($"format {presenter.Format}, swapchain generations {presenter.SwapchainGeneration}");
            }
            XDestroyWindow(display, window);
        }
        finally
        {
            XCloseDisplay(display);
        }
        vulkan.AssertNoValidationErrors();
    }

    [Fact]
    public void SrgbOnlySurfacesDrawThroughAUnormView()
    {
        (VulkanDevice device, string displayName) = Require();
        Assert.SkipUnless(device.SupportsMutableSwapchainFormat, "No VK_KHR_swapchain_mutable_format");
        nint display = OpenDisplay(displayName);
        Assert.NotEqual(0, display);
        try
        {
            nuint root = XRootWindow(display, XDefaultScreen(display));
            nuint window = XCreateSimpleWindow(display, root, 0, 0, 64, 32, 0, 0, 0xFFFFFF);
            XMapWindow(display, window);
            XSync(display, 0);
            using (var presenter = VulkanSurfacePresenter.CreateXlib(device, display, window))
            {
                // Pretend the surface offers only sRGB formats, as some drivers do.
                presenter.SurfaceFormatFilter = f => SurfaceFormats.IsSrgb(f.Format);
                var scene = new Scene();
                scene.Insert(new Quad { Bounds = Rect(0, 0, 64, 32), ContentMask = Mask(64, 32), Background = Rgb(0x808040) });
                scene.Finish();
                // Through an sRGB view, 0x80 would be encoded again to about 0xBC.
                Assert.True(PresentUntil(() => presenter.Draw(scene, 64, 32), () => ReadPixel(display, window, 30, 15), 0x808040),
                    $"mid gray came out as {ReadPixel(display, window, 30, 15):X6}");
                Assert.True(SurfaceFormats.IsSrgb(presenter.Format), $"swapchain format {presenter.Format}");
                Assert.False(SurfaceFormats.IsSrgb(presenter.ViewFormat), $"view format {presenter.ViewFormat}");
            }
            XDestroyWindow(display, window);
        }
        finally
        {
            XCloseDisplay(display);
        }
        vulkan.AssertNoValidationErrors();
    }

    [Fact]
    public void ALostDeviceIsRecreatedInPlace()
    {
        (VulkanDevice device, string displayName) = Require();
        nint display = OpenDisplay(displayName);
        Assert.NotEqual(0, display);
        try
        {
            nuint root = XRootWindow(display, XDefaultScreen(display));
            nuint window = XCreateSimpleWindow(display, root, 0, 0, 64, 32, 0, 0, 0xFFFFFF);
            XMapWindow(display, window);
            XSync(display, 0);
            using (var presenter = VulkanSurfacePresenter.CreateXlib(device, display, window))
            {
                // A sprite from the atlas (solid coverage) next to a quad.
                Scene Paint(VulkanAtlas atlas, uint color)
                {
                    AtlasTile tile = atlas.GetOrInsertWith(AtlasKey.ForSvg(7, new(new(16), new(16))), _ => new RasterizedTile(new(new(16), new(16)), Enumerable.Repeat((byte)255, 256).ToArray()))!.Value;
                    var scene = new Scene();
                    scene.Insert(new Quad { Bounds = Rect(0, 0, 64, 32), ContentMask = Mask(64, 32), Background = Rgb(color) });
                    scene.Insert(new MonochromeSprite { Tile = tile, Bounds = Rect(40, 8, 16, 16), ContentMask = Mask(64, 32), Color = Rgb(0x000000), Transformation = TransformationMatrix.Unit });
                    scene.Finish();
                    return scene;
                }
                Scene before = Paint(presenter.Atlas, 0x00ff00);
                Assert.True(PresentUntil(() => presenter.Draw(before, 64, 32), () => ReadPixel(display, window, 10, 10), 0x00FF00), "first frame never appeared");
                VulkanAtlas oldAtlas = presenter.Atlas;

                presenter.SimulateDeviceLoss();
                Assert.Equal(PresentOutcome.DeviceRecovered, presenter.Draw(before, 64, 32));
                Assert.Equal(1, presenter.DeviceRecoveries);
                Assert.NotSame(device, presenter.Device);
                Assert.NotSame(oldAtlas, presenter.Atlas);

                // The window paints again with the new atlas: both the quad and the sprite show.
                Scene after = Paint(presenter.Atlas, 0xff00ff);
                Assert.True(PresentUntil(() => presenter.Draw(after, 64, 32), () => ReadPixel(display, window, 10, 10), 0xFF00FF), "no frame after recovery");
                Assert.Equal(0x000000u, ReadPixel(display, window, 48, 16));
                // A scene still referring to the old atlas draws without its sprites, not with wrong ones.
                Assert.True(PresentUntil(() => presenter.Draw(before, 64, 32), () => ReadPixel(display, window, 48, 16), 0x00FF00), "stale sprites were drawn");
                Assert.Empty(presenter.Device.ValidationErrors);
            }
            XDestroyWindow(display, window);
        }
        finally
        {
            XCloseDisplay(display);
        }
        vulkan.AssertNoValidationErrors();
    }

    private sealed class Hello : IRender<Hello>
    {
        public IIntoElement Render(Window window, Context<Hello> cx) => Div().Size(Px(120)).Bg(Rgb(0x00ff00));
    }

    [Fact]
    public void X11WindowUsesVulkanWhenRequested()
    {
        (_, string displayName) = Require();
        // X11Platform opens $DISPLAY through Xlib, which reads the native environment.
        setenv("DISPLAY", displayName, 1);
        Environment.SetEnvironmentVariable("DISPLAY", displayName);
        Environment.SetEnvironmentVariable("GPUI_RENDERER", "vulkan");
        try
        {
            var fonts = new FontCollection();
            fonts.AddFile(Path.Combine(System.AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
            using var platform = new X11Platform(new OpenTypeTextSystem(fonts));
            var bounds = new Bounds<Pixels>(new Point<Pixels>(new(20), new(30)), new Size<Pixels>(new(120), new(90)));
            IPlatformWindow window = platform.OpenWindow(new WindowId(1), new WindowParams(bounds, new WindowOptions()));
            try
            {
                Assert.IsType<VulkanAtlas>(window.SpriteAtlas);
                // Rust's gpu_specs, from the adapter: lavapipe is a CPU device with driver properties.
                GpuSpecs specs = Assert.IsType<GpuSpecs>(window.GpuSpecs);
                VulkanDevice device = vulkan.Require();
                Assert.Equal((device.DeviceType == Gpui.Renderer.Vulkan.Interop.VkPhysicalDeviceType.Cpu, device.DeviceName), (specs.IsSoftwareEmulated, specs.DeviceName));
                Assert.Equal(device.DriverName, specs.DriverName);
                if (device.DeviceName.Contains("llvmpipe", StringComparison.Ordinal))
                {
                    Assert.True(specs.IsSoftwareEmulated);
                    Assert.False(string.IsNullOrEmpty(specs.DriverName), "lavapipe reports its driver name (Vulkan 1.2+)");
                }
                // A glyph-free scene drawn through the window's Draw (the path GPUI's Window uses).
                var scene = new Scene();
                scene.Insert(new Quad { Bounds = Rect(0, 0, 120, 90), ContentMask = Mask(120, 90), Background = Rgb(0x00ff00) });
                scene.Finish();
                nint display = OpenDisplay(displayName);
                try
                {
                    nuint root = XRootWindow(display, XDefaultScreen(display));
                    bool shown = PresentUntil(() =>
                    {
                        window.Draw(scene);
                        return PresentOutcome.Presented;
                    }, () => ReadPixel(display, root, 20 + 60, 30 + 45), 0x00FF00);
                    Assert.True(shown, "the Vulkan-presented frame never appeared on the root window");
                }
                finally
                {
                    XCloseDisplay(display);
                }
            }
            finally
            {
                window.Dispose();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GPUI_RENDERER", null);
        }
        vulkan.AssertNoValidationErrors();
    }
}
