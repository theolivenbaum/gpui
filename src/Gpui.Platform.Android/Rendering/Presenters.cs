using System.Runtime.Versioning;
using Gpui.Platform.Android.Native;
using Gpui.Renderer.Software;
using Gpui.Renderer.Vulkan;
using Gpui.Renderer.Vulkan.Interop;

namespace Gpui.Platform.Android.Rendering;

/// <summary>Which renderer draws a window's frames.</summary>
public enum AndroidRendererKind : byte
{
    /// <summary>The Vulkan renderer on a <c>VK_KHR_android_surface</c> swapchain.</summary>
    Vulkan,
    /// <summary>The SIMD software renderer, copied into the window with <c>ANativeWindow_lock</c>/<c>unlockAndPost</c>.</summary>
    Software,
}

/// <summary>
/// Picks the renderer. Android guarantees only CPU access to a window (<c>ANativeWindow_lock</c>, every API level); Vulkan
/// is optional before Android 10, and from Android 10 (API 29) the CDD requires Vulkan 1.1 of 64-bit devices, which is
/// what the Vulkan renderer needs. So Vulkan is the default from API 29 and software below, and a device or emulator whose
/// Vulkan can't create the surface or swapchain falls back to software at run time. <c>GPUI_RENDERER</c> (or the system
/// property <c>debug.gpui.renderer</c>, set with <c>adb shell setprop</c>) forces <c>vulkan</c> or <c>software</c>.
/// </summary>
public static class AndroidRendererChoice
{
    /// <summary>Android 10, where Vulkan 1.1 becomes a requirement of 64-bit devices.</summary>
    public const int VulkanApiLevel = 29;

    public static AndroidRendererKind Choose(string? requested, int apiLevel) => requested?.Trim().ToLowerInvariant() switch
    {
        "vulkan" => AndroidRendererKind.Vulkan,
        "software" or "cpu" => AndroidRendererKind.Software,
        _ => apiLevel >= VulkanApiLevel ? AndroidRendererKind.Vulkan : AndroidRendererKind.Software,
    };

    /// <summary>What the user asked for: <c>GPUI_RENDERER</c>, else the <c>debug.gpui.renderer</c> property.</summary>
    [SupportedOSPlatform("android")]
    public static string? Requested() =>
        Environment.GetEnvironmentVariable("GPUI_RENDERER") is { Length: > 0 } env ? env : SystemProperties.Get("debug.gpui.renderer");
}

/// <summary>How a presented frame went.</summary>
public enum PresentResult : byte
{
    Presented,
    /// <summary>The GPU device was lost and recreated with an empty atlas: nothing was shown, render everything again.</summary>
    Repaint,
    /// <summary>The renderer failed for good: switch to the software renderer and render everything again.</summary>
    Failed,
}

/// <summary>Draws scenes into a window's surface.</summary>
public interface IAndroidPresenter : IDisposable
{
    AndroidRendererKind Kind { get; }

    IPlatformAtlas Atlas { get; }

    GpuSpecs GpuSpecs { get; }

    PresentResult Present(Scene scene, int width, int height);
}

/// <summary>Creates presenters for a surface's <c>ANativeWindow*</c>; tests substitute their own.</summary>
public interface IAndroidSurfaceBackend
{
    /// <summary>A Vulkan presenter, or null (with the reason) when Vulkan can't present to this window.</summary>
    IAndroidPresenter? CreateVulkan(nint nativeWindow, out string? error);

    IAndroidPresenter CreateSoftware(nint nativeWindow, SoftwareRenderer renderer);

    /// <summary>Drops the reference <c>ANativeWindow_fromSurface</c> took.</summary>
    void Release(nint nativeWindow);
}

/// <summary>The real backend: the NDK's native window API and the Vulkan renderer.</summary>
[SupportedOSPlatform("android")]
public sealed class NdkSurfaceBackend : IAndroidSurfaceBackend
{
    public static readonly NdkSurfaceBackend Instance = new();

    public IAndroidPresenter? CreateVulkan(nint nativeWindow, out string? error)
    {
        VulkanDevice? device = VulkanDevice.Shared(out error);
        if (device is null)
        {
            return null;
        }
        try
        {
            return new VulkanAndroidPresenter(VulkanSurfacePresenter.CreateAndroid(device, nativeWindow));
        }
        catch (VulkanException e)
        {
            error = e.Message;
            return null;
        }
    }

    public IAndroidPresenter CreateSoftware(nint nativeWindow, SoftwareRenderer renderer) => new SoftwareAndroidPresenter(nativeWindow, renderer);

    public void Release(nint nativeWindow) => NativeWindow.Release(nativeWindow);
}

/// <summary>Vulkan presentation to an Android surface; a lost device is recreated in place (see <see cref="VulkanSurfacePresenter"/>).</summary>
internal sealed class VulkanAndroidPresenter(VulkanSurfacePresenter presenter) : IAndroidPresenter
{
    public AndroidRendererKind Kind => AndroidRendererKind.Vulkan;

    public IPlatformAtlas Atlas => presenter.Atlas;

    public GpuSpecs GpuSpecs => new(presenter.Device.DeviceType == VkPhysicalDeviceType.Cpu,
        presenter.Device.DeviceName, presenter.Device.DriverName, presenter.Device.DriverInfo);

    public PresentResult Present(Scene scene, int width, int height)
    {
        try
        {
            return presenter.Draw(scene, (uint)width, (uint)height) == PresentOutcome.DeviceRecovered ? PresentResult.Repaint : PresentResult.Presented;
        }
        catch (VulkanException e)
        {
            Console.Error.WriteLine($"gpui: Vulkan rendering failed ({e.Message}); switching to the software renderer.");
            return PresentResult.Failed;
        }
    }

    public void Dispose()
    {
        try
        {
            presenter.Dispose();
        }
        catch (VulkanException)
        {
            // A lost device can't be cleaned up further.
        }
    }
}

/// <summary>
/// Software presentation: renders into a framebuffer and copies it into the window's buffer, which Android guarantees in
/// <c>RGBA_8888</c> (red and blue swapped from the renderer's BGRA).
/// </summary>
[SupportedOSPlatform("android")]
internal sealed unsafe class SoftwareAndroidPresenter(nint nativeWindow, SoftwareRenderer renderer) : IAndroidPresenter
{
    private readonly Framebuffer _framebuffer = new();
    private (int Width, int Height) _geometry;

    public AndroidRendererKind Kind => AndroidRendererKind.Software;

    public IPlatformAtlas Atlas => renderer.Atlas;

    public GpuSpecs GpuSpecs => new(true, "GPUI software renderer", "ANativeWindow", "RGBA_8888");

    public PresentResult Present(Scene scene, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return PresentResult.Presented;
        }
        _framebuffer.Resize(width, height);
        renderer.Draw(scene, _framebuffer);
        if (_geometry != (width, height))
        {
            NativeWindow.SetBuffersGeometry(nativeWindow, width, height, NativeWindow.FormatRgba8888);
            _geometry = (width, height);
        }
        ANativeWindowBuffer buffer;
        // SAFETY: nativeWindow holds the reference ANativeWindow_fromSurface took until the window's surface is destroyed,
        // which disposes this presenter first; buffer is a stack out-parameter.
        if (NativeWindow.Lock(nativeWindow, &buffer, null) != 0)
        {
            return PresentResult.Presented;
        }
        try
        {
            int rows = Math.Min(buffer.Height, height);
            int columns = Math.Min(buffer.Width, width);
            for (int y = 0; y < rows; y++)
            {
                // SAFETY: the locked buffer has buffer.Height rows of buffer.Stride 32-bit pixels.
                var row = new Span<uint>((uint*)buffer.Bits + ((long)y * buffer.Stride), columns);
                PixelSwizzle.BgraToRgba(_framebuffer.Row(y)[..columns], row);
            }
        }
        finally
        {
            NativeWindow.UnlockAndPost(nativeWindow);
        }
        return PresentResult.Presented;
    }

    public void Dispose()
    {
    }
}
