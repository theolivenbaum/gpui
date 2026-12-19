using System.Runtime.Versioning;
using Gpui.Renderer.Vulkan;
using Gpui.Renderer.Vulkan.Interop;

namespace Gpui.Platform.Linux.X11;

/// <summary>
/// Opt-in Vulkan presentation for <see cref="X11Window"/> (<c>GPUI_RENDERER=vulkan</c>): draws
/// scenes to a <c>VK_KHR_xlib_surface</c> swapchain on the process-wide <see cref="VulkanDevice"/>.
/// Creation returns null, and the window keeps its software renderer, when Vulkan isn't requested
/// or can't start. A lost device is recreated in place; the window falls back to software only if that fails.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class X11VulkanPresenter : IDisposable
{
    private readonly VulkanSurfacePresenter _presenter;

    private X11VulkanPresenter(VulkanSurfacePresenter presenter) => _presenter = presenter;

    public IPlatformAtlas Atlas => _presenter.Atlas;

    /// <summary>The device, as Rust's renderer reports its adapter (<c>gpu_specs</c>).</summary>
    public GpuSpecs GpuSpecs => new(
        _presenter.Device.DeviceType == Gpui.Renderer.Vulkan.Interop.VkPhysicalDeviceType.Cpu,
        _presenter.Device.DeviceName, _presenter.Device.DriverName, _presenter.Device.DriverInfo);

    /// <summary>The device can draw subpixel text (dual-source blending).</summary>
    public bool SupportsSubpixelRendering => _presenter.SupportsSubpixelRendering;

    public void SetSubpixelLayout(bool isBgr) => _presenter.SubpixelLayoutIsBgr = isBgr;

    public static bool Requested => string.Equals(Environment.GetEnvironmentVariable("GPUI_RENDERER"), "vulkan", StringComparison.OrdinalIgnoreCase);

    public static X11VulkanPresenter? TryCreate(nint display, nuint window)
    {
        if (!Requested)
        {
            return null;
        }
        VulkanDevice? device = VulkanDevice.Shared(out string? error);
        if (device is null)
        {
            Console.Error.WriteLine($"GPUI: Vulkan unavailable ({error}); using the software renderer.");
            return null;
        }
        try
        {
            return new X11VulkanPresenter(VulkanSurfacePresenter.CreateXlib(device, display, window));
        }
        catch (VulkanException e)
        {
            Console.Error.WriteLine($"GPUI: Vulkan presentation unavailable ({e.Message}); using the software renderer.");
            return null;
        }
    }

    /// <summary>
    /// Draws and presents; false when Vulkan failed and the window should switch to software.
    /// <paramref name="repaint"/> is set when the device was lost and recreated in place: nothing
    /// was drawn and the window must paint a new scene with the new atlas.
    /// </summary>
    public bool TryDraw(Scene scene, int width, int height, out bool repaint)
    {
        repaint = false;
        try
        {
            repaint = _presenter.Draw(scene, (uint)width, (uint)height) == PresentOutcome.DeviceRecovered;
            if (repaint)
            {
                Console.Error.WriteLine($"GPUI: Vulkan device lost; recreated it in place ({_presenter.Device.DeviceName}).");
            }
            return true;
        }
        catch (VulkanException e)
        {
            Console.Error.WriteLine($"GPUI: Vulkan rendering failed ({e.Message}); switching to the software renderer.");
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            _presenter.Dispose();
        }
        catch (VulkanException)
        {
            // A lost device can't be cleaned up further.
        }
    }
}
