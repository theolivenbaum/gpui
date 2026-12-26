using System.Runtime.Versioning;
using Gpui.Renderer.D3D11;
using Gpui.Renderer.D3D11.Interop;

namespace Gpui.Platform.Windows;

/// <summary>Which renderer new windows use.</summary>
internal enum Win32RendererKind : byte
{
    /// <summary>Direct3D 11, the default (as in Rust).</summary>
    D3D11,
    /// <summary>The software renderer with <c>SetDIBitsToDevice</c> (<c>GPUI_RENDERER=software</c>).</summary>
    Software,
}

/// <summary>
/// Direct3D 11 presentation for <see cref="Win32Window"/>: draws scenes into a swap chain on the process-wide
/// <see cref="D3D11Session"/>, through DirectComposition unless <c>GPUI_DISABLE_DIRECT_COMPOSITION=1</c>. Creation returns
/// null, and the window keeps its software renderer, when <c>GPUI_RENDERER=software</c> or Direct3D 11 can't start. A
/// lost device is recreated in place; the window falls back to software only if drawing fails otherwise or the device
/// stays lost.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Win32D3D11Presenter : IDisposable
{
    /// <summary>Frames to keep retrying a lost device before switching to software (about two seconds at 60 Hz).</summary>
    internal const int MaxLostFrames = 120;

    /// <summary>WS_EX_NOREDIRECTIONBITMAP: the window shows only its DirectComposition content (no GDI surface).</summary>
    internal const uint WsExNoRedirectionBitmap = 0x00200000;

    private readonly D3D11Renderer _renderer;
    private int _lostFrames;

    private Win32D3D11Presenter(D3D11Renderer renderer) => _renderer = renderer;

    /// <summary><c>GPUI_RENDERER</c>: <c>software</c> forces the CPU renderer; anything else (or unset) means Direct3D 11.</summary>
    internal static Win32RendererKind Requested(string? value) =>
        string.Equals(value, "software", StringComparison.OrdinalIgnoreCase) ? Win32RendererKind.Software : Win32RendererKind.D3D11;

    /// <summary>The session windows draw with, or null (software) when it was turned off or can't start.</summary>
    public static D3D11Session? Session()
    {
        if (Requested(Environment.GetEnvironmentVariable("GPUI_RENDERER")) == Win32RendererKind.Software)
        {
            return null;
        }
        D3D11Session? session = D3D11Session.Shared(out string? error);
        if (session is null)
        {
            Console.Error.WriteLine($"GPUI: Direct3D 11 unavailable ({error}); using the software renderer.");
        }
        return session;
    }

    public IPlatformAtlas Atlas => _renderer.Atlas;

    public GpuSpecs GpuSpecs => _renderer.GpuSpecs;

    public bool UsesDirectComposition => _renderer.UsesDirectComposition;

    /// <summary>
    /// The renderer for <paramref name="hwnd"/>; with composition (the window has <c>WS_EX_NOREDIRECTIONBITMAP</c>) a
    /// composition swap chain, falling back to one attached to the window. Null when neither can be made.
    /// </summary>
    public static Win32D3D11Presenter? TryCreate(D3D11Session session, nint hwnd)
    {
        if (session.UsesDirectComposition && TryCreate(session, hwnd, composition: true) is { } composed)
        {
            return composed;
        }
        return TryCreate(session, hwnd, composition: false);
    }

    private static Win32D3D11Presenter? TryCreate(D3D11Session session, nint hwnd, bool composition)
    {
        try
        {
            return new Win32D3D11Presenter(new D3D11Renderer(session, hwnd, composition));
        }
        catch (Exception e) when (e is D3D11Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            Console.Error.WriteLine($"GPUI: Direct3D 11 {(composition ? "DirectComposition" : "HWND")} presentation unavailable ({e.Message}); "
                + (composition ? "trying an HWND swap chain." : "using the software renderer."));
            return null;
        }
    }

    /// <summary>
    /// Draws and presents; false when Direct3D failed and the window should switch to software. <paramref name="repaint"/>
    /// is set when nothing was drawn and the window must paint a new scene: the device was recreated with a new atlas,
    /// or is still lost and is retried next frame.
    /// </summary>
    public bool TryDraw(Scene scene, int width, int height, out bool repaint)
    {
        repaint = false;
        try
        {
            switch (_renderer.Draw(scene, (uint)width, (uint)height))
            {
                case D3D11DrawOutcome.Presented:
                    _lostFrames = 0;
                    return true;
                case D3D11DrawOutcome.DeviceRecovered:
                    Console.Error.WriteLine($"GPUI: Direct3D device lost; recreated it in place ({_renderer.GpuSpecs.DeviceName}).");
                    _lostFrames = 0;
                    repaint = true;
                    return true;
                case D3D11DrawOutcome.DeviceLost:
                    repaint = true;
                    if (++_lostFrames < MaxLostFrames)
                    {
                        return true;
                    }
                    Console.Error.WriteLine("GPUI: the Direct3D device stays lost; switching to the software renderer.");
                    return false;
            }
            return true;
        }
        catch (D3D11Exception e)
        {
            Console.Error.WriteLine($"GPUI: Direct3D rendering failed ({e.Message}); switching to the software renderer.");
            return false;
        }
    }

    /// <summary>Renders offscreen without presenting (Rust's <c>render_to_image</c>).</summary>
    public BgraImage RenderToImage(Scene scene, int width, int height) => _renderer.RenderToImage(scene, (uint)width, (uint)height);

    public void Dispose() => _renderer.Dispose();
}
