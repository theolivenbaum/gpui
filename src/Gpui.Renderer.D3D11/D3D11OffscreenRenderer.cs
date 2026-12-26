using System.Runtime.Versioning;
using Gpui.Renderer.D3D11.Interop;
using Gpui.Renderer.Software;

namespace Gpui.Renderer.D3D11;

/// <summary>
/// Renders <see cref="Scene"/>s into an offscreen texture and reads the pixels back into a <see cref="Framebuffer"/>
/// (premultiplied BGRA, the software renderer's format): Rust's <c>D3D11HeadlessRenderer</c>, used for tests,
/// screenshots and comparing against <see cref="SoftwareRenderer"/> (the Vulkan renderer's <c>VulkanRenderer</c>
/// counterpart). Headless renderers don't recover a lost device: drawing throws.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class D3D11OffscreenRenderer : IDisposable
{
    private readonly D3D11Session _session;
    private readonly bool _ownsSession;
    private readonly D3D11SceneRenderer _scene;
    private TargetResources? _target;
    private bool _disposed;

    public D3D11OffscreenRenderer(D3D11Session session, bool ownsSession = false)
    {
        _session = session;
        _ownsSession = ownsSession;
        Atlas = new D3D11Atlas(session.Devices);
        try
        {
            _scene = new D3D11SceneRenderer(session.Devices, Atlas);
        }
        catch
        {
            Atlas.Dispose();
            throw;
        }
    }

    /// <summary>Creates a renderer on a new device; false (with a reason) when Direct3D 11 is unavailable.</summary>
    public static bool TryCreate(out D3D11OffscreenRenderer? renderer, out string? error)
    {
        renderer = null;
        if (!D3D11Session.TryCreate(out D3D11Session? session, out error, disableDirectComposition: true))
        {
            return false;
        }
        try
        {
            renderer = new D3D11OffscreenRenderer(session!, ownsSession: true);
            return true;
        }
        catch (D3D11Exception e)
        {
            session!.Dispose();
            error = e.Message;
            return false;
        }
    }

    public D3D11Atlas Atlas { get; }

    /// <summary>The adapter (Rust's <c>gpu_specs</c>).</summary>
    public GpuSpecs GpuSpecs => _session.GpuSpecs;

    /// <summary>Background the target is cleared to (premultiplied 0xAARRGGBB), as <see cref="SoftwareRenderer.ClearColor"/>.</summary>
    public uint ClearColor { get; set; } = 0xFFFFFFFF;

    /// <summary>Text rendering preferences of the glyph shaders (gamma 1.8 by default, as the software renderer).</summary>
    public FontRenderingParams FontRenderingParams { get; set; } = FontRenderingParams.Default;

    /// <summary>How many opaque rectangles the last frame drew in its opaque pass.</summary>
    public int OpaqueQuadsDrawn => _scene.OpaqueQuadsDrawn;

    /// <summary>Renders <paramref name="scene"/> at <paramref name="target"/>'s size and reads the result into it.</summary>
    public void Draw(Scene scene, Framebuffer target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint width = (uint)target.Width;
        uint height = (uint)target.Height;
        if (width is 0 or > D3D11Const.MaxTextureDimension || height is 0 or > D3D11Const.MaxTextureDimension)
        {
            throw new ArgumentException($"invalid headless render target size: {width}x{height}", nameof(target));
        }
        if (_target is not { } t || t.Width != width || t.Height != height)
        {
            _target?.Dispose();
            _target = new TargetResources(_session.Devices, null, width, height);
        }
        _scene.FontRenderingParams = FontRenderingParams;
        _scene.Render(scene, _target.Frame, ClearColor);
        D3D11Readback.Read(_session.Devices, _target.Target, width, height, target);
        int reason = _session.Devices.DeviceRemovedReason;
        if (reason < 0)
        {
            throw new D3D11Exception("DirectX device was lost during headless rendering", reason);
        }
    }

    /// <summary>Renders <paramref name="scene"/> at <paramref name="size"/> into a straight-alpha image (Rust's <c>render_scene_to_image</c>).</summary>
    public BgraImage RenderToImage(Scene scene, Size<DevicePixels> size)
    {
        var target = new Framebuffer();
        target.Resize(size.Width.Value, size.Height.Value);
        Draw(scene, target);
        return D3D11Readback.ToBgraImage(target);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _target?.Dispose();
        _scene.Dispose();
        Atlas.Dispose();
        if (_ownsSession)
        {
            _session.Dispose();
        }
    }
}
