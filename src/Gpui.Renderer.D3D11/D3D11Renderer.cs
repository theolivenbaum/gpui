using System.Runtime.Versioning;
using Gpui.Renderer.D3D11.Interop;
using Gpui.Renderer.Software;

namespace Gpui.Renderer.D3D11;

/// <summary>What <see cref="D3D11Renderer.Draw"/> did.</summary>
public enum D3D11DrawOutcome : byte
{
    /// <summary>The frame was drawn and presented.</summary>
    Presented,
    /// <summary>
    /// The device was lost and has been recreated: nothing was drawn, the atlas is empty, and the window must paint a
    /// new scene (cached views too, whose sprites refer to the old atlas).
    /// </summary>
    DeviceRecovered,
    /// <summary>The device is lost and couldn't be recreated yet: nothing was drawn; try again next frame.</summary>
    DeviceLost,
}

/// <summary>The color and depth targets of one size (Rust's <c>DirectXResources</c>), for a swap chain or offscreen.</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class TargetResources : IDisposable
{
    private ID3D11Texture2D* _target;
    private ID3D11RenderTargetView* _rtv;
    private ID3D11Texture2D* _depth;
    private ID3D11DepthStencilView* _dsv;

    /// <summary>
    /// Views of <paramref name="swapChain"/>'s buffer, or of a new offscreen texture when it is null (Rust's
    /// <c>create_resources</c>), and a D32 depth buffer of the same size.
    /// </summary>
    public TargetResources(D3D11Devices devices, IDXGISwapChain1* swapChain, uint width, uint height)
    {
        Width = width;
        Height = height;
        try
        {
            ID3D11Texture2D* target = null;
            if (swapChain is not null)
            {
                // SAFETY: out pointer on the stack; released in Dispose.
                Dxgi.GetBuffer(swapChain, 0, Iid.Id3d11Texture2D, (void**)&target).Check("IDXGISwapChain::GetBuffer");
            }
            else
            {
                var desc = new D3D11_TEXTURE2D_DESC
                {
                    Width = width,
                    Height = height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = DxgiFormat.B8G8R8A8Unorm,
                    SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
                    Usage = D3D11Const.UsageDefault,
                    BindFlags = D3D11Const.BindRenderTarget,
                };
                // SAFETY: stack locals for the call.
                D3DDevice.CreateTexture2D(devices.Device, &desc, null, &target).Check("CreateTexture2D (offscreen target)");
            }
            _target = target;
            ID3D11RenderTargetView* rtv = null;
            D3DDevice.CreateRenderTargetView(devices.Device, target, &rtv).Check("CreateRenderTargetView");
            _rtv = rtv;
            var depthDesc = new D3D11_TEXTURE2D_DESC
            {
                Width = width,
                Height = height,
                MipLevels = 1,
                ArraySize = 1,
                Format = DxgiFormat.D32Float,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
                Usage = D3D11Const.UsageDefault,
                BindFlags = D3D11Const.BindDepthStencil,
            };
            ID3D11Texture2D* depth = null;
            D3DDevice.CreateTexture2D(devices.Device, &depthDesc, null, &depth).Check("CreateTexture2D (depth)");
            _depth = depth;
            ID3D11DepthStencilView* dsv = null;
            D3DDevice.CreateDepthStencilView(devices.Device, depth, &dsv).Check("CreateDepthStencilView");
            _dsv = dsv;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public uint Width { get; }

    public uint Height { get; }

    public ID3D11Texture2D* Target => _target;

    public FrameTarget Frame => new(_target, _rtv, _dsv, Width, Height);

    public void Dispose()
    {
        Com.Release(ref _dsv);
        Com.Release(ref _depth);
        Com.Release(ref _rtv);
        Com.Release(ref _target);
    }
}

/// <summary>
/// Renders GPUI scenes into a window with Direct3D 11 (Rust's <c>D3D11Renderer</c>): a flip-model swap chain presented
/// through DirectComposition (the window needs <c>WS_EX_NOREDIRECTIONBITMAP</c>), or attached to the HWND when the
/// session disables composition. A lost device is replaced through the shared <see cref="D3D11Session"/>; the
/// renderer rebuilds its resources on the new one and reports <see cref="D3D11DrawOutcome.DeviceRecovered"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class D3D11Renderer : IDisposable
{
    private readonly D3D11Session _session;
    private readonly nint _hwnd;
    private readonly bool _composition;
    private D3D11Devices _devices;
    private int _generation;
    private D3D11SceneRenderer? _scene;
    private TargetResources? _resources;
    private IDXGISwapChain1* _swapChain;
    private IDCompositionDevice* _compDevice;
    private IDCompositionTarget* _compTarget;
    private IDCompositionVisual* _compVisual;
    private uint _width = 1;
    private uint _height = 1;
    private bool _disposed;

    /// <summary>Creates the renderer for <paramref name="hwnd"/> (Rust's <c>D3D11Session::create_renderer</c>).</summary>
    public D3D11Renderer(D3D11Session session, nint hwnd, bool useDirectComposition)
    {
        _session = session;
        _hwnd = hwnd;
        _composition = useDirectComposition && session.Devices.DxgiDevice is not null;
        _devices = session.Devices;
        _generation = session.Generation;
        Atlas = new D3D11Atlas(_devices);
        try
        {
            CreateDeviceResources();
        }
        catch
        {
            DestroyDeviceResources();
            Atlas.Dispose();
            throw;
        }
    }

    /// <summary>The sprite atlas (Rust's <c>sprite_atlas</c>).</summary>
    public D3D11Atlas Atlas { get; }

    /// <summary>Presents through DirectComposition (else a plain HWND swap chain).</summary>
    public bool UsesDirectComposition => _composition;

    /// <summary>The adapter (Rust's <c>gpu_specs</c>).</summary>
    public GpuSpecs GpuSpecs => _devices.GpuSpecs;

    /// <summary>Text rendering preferences of the glyph shaders.</summary>
    public FontRenderingParams FontRenderingParams { get; set; } = FontRenderingParams.Default;

    /// <summary>
    /// Background the frame is cleared to (premultiplied 0xAARRGGBB): white for opaque windows, transparent for
    /// transparent or blurred ones (Rust's <c>clear_color</c>).
    /// </summary>
    public uint ClearColor { get; set; } = 0xFFFFFFFF;

    /// <summary>How many opaque rectangles the last frame drew in its opaque pass (diagnostics).</summary>
    public int OpaqueQuadsDrawn => _scene?.OpaqueQuadsDrawn ?? 0;

    private void CreateDeviceResources()
    {
        _scene = new D3D11SceneRenderer(_devices, Atlas);
        var desc = new DXGI_SWAP_CHAIN_DESC1
        {
            Width = _width,
            Height = _height,
            Format = DxgiFormat.B8G8R8A8Unorm,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            BufferUsage = DxgiConst.UsageRenderTargetOutput,
            BufferCount = DxgiConst.BufferCount,
            SwapEffect = DxgiConst.SwapEffectFlipSequential,
        };
        IDXGISwapChain1* swapChain = null;
        if (_composition)
        {
            // Composition swap chains only support DXGI_SCALING_STRETCH.
            desc.Scaling = DxgiConst.ScalingStretch;
            desc.AlphaMode = DxgiConst.AlphaModePremultiplied;
            // SAFETY: stack locals for the call; released in DestroyDeviceResources.
            Dxgi.CreateSwapChainForComposition(_devices.Factory, _devices.Device, &desc, &swapChain).Check("CreateSwapChainForComposition");
            _swapChain = swapChain;
            IDCompositionDevice* compDevice = null;
            Guid iid = Iid.IdCompositionDevice;
            D3D11Api.DCompositionCreateDevice(_devices.DxgiDevice, &iid, (void**)&compDevice).Check("DCompositionCreateDevice");
            _compDevice = compDevice;
            IDCompositionTarget* target = null;
            DComp.CreateTargetForHwnd(compDevice, _hwnd, false, &target).Check("IDCompositionDevice::CreateTargetForHwnd");
            _compTarget = target;
            IDCompositionVisual* visual = null;
            DComp.CreateVisual(compDevice, &visual).Check("IDCompositionDevice::CreateVisual");
            _compVisual = visual;
            DComp.SetContent(visual, swapChain).Check("IDCompositionVisual::SetContent");
            DComp.SetRoot(target, visual).Check("IDCompositionTarget::SetRoot");
            DComp.Commit(compDevice).Check("IDCompositionDevice::Commit");
        }
        else
        {
            desc.Scaling = DxgiConst.ScalingNone;
            desc.AlphaMode = DxgiConst.AlphaModeIgnore;
            Dxgi.CreateSwapChainForHwnd(_devices.Factory, _devices.Device, _hwnd, &desc, &swapChain).Check("CreateSwapChainForHwnd");
            _swapChain = swapChain;
            Dxgi.MakeWindowAssociation(_devices.Factory, _hwnd, DxgiConst.MwaNoAltEnter).Check("MakeWindowAssociation");
        }
        _resources = new TargetResources(_devices, _swapChain, _width, _height);
    }

    private void DestroyDeviceResources()
    {
        _resources?.Dispose();
        _resources = null;
        _scene?.Dispose();
        _scene = null;
        Com.Release(ref _compVisual);
        Com.Release(ref _compTarget);
        Com.Release(ref _compDevice);
        Com.Release(ref _swapChain);
    }

    /// <summary>Resizes the swap chain's buffers (Rust's <c>try_resize</c>); a size of 0 is drawn as 1.</summary>
    private void Resize(uint width, uint height)
    {
        width = Math.Max(width, 1);
        height = Math.Max(height, 1);
        if (_width == width && _height == height && _resources is not null)
        {
            return;
        }
        _width = width;
        _height = height;
        // The swap chain's buffers can't resize while views of them exist or are bound.
        D3DContext.OMSetRenderTargets(_devices.Context, 0, null, null);
        _resources?.Dispose();
        _resources = null;
        Dxgi.ResizeBuffers(_swapChain, DxgiConst.BufferCount, width, height, DxgiFormat.B8G8R8A8Unorm, 0).Check("IDXGISwapChain::ResizeBuffers");
        _resources = new TargetResources(_devices, _swapChain, width, height);
    }

    /// <summary>
    /// Draws <paramref name="scene"/> at <paramref name="width"/> × <paramref name="height"/> device pixels and presents it.
    /// Throws <see cref="D3D11Exception"/> for failures other than a lost device (the window falls back to software).
    /// </summary>
    public D3D11DrawOutcome Draw(Scene scene, uint width, uint height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_session.Generation != _generation || _session.IsDeviceLost)
        {
            return Recover();
        }
        try
        {
            Resize(width, height);
            _scene!.FontRenderingParams = FontRenderingParams;
            _scene.Render(scene, _resources!.Frame, ClearColor);
            int hr = Dxgi.Present(_swapChain, 0, 0);
            if (hr is HResults.DxgiErrorDeviceRemoved or HResults.DxgiErrorDeviceReset)
            {
                return Recover();
            }
            hr.Check("IDXGISwapChain::Present");
            return D3D11DrawOutcome.Presented;
        }
        catch (D3D11Exception) when (_session.IsDeviceLost)
        {
            // Resizing or mapping fails once the device is removed (e.g. the window moved to another adapter's monitor).
            return Recover();
        }
    }

    /// <summary>Rebuilds every device resource on the session's (recreated) devices (Rust's <c>handle_device_lost</c>).</summary>
    private D3D11DrawOutcome Recover()
    {
        if (!_session.Recover(out _))
        {
            return D3D11DrawOutcome.DeviceLost;
        }
        DestroyDeviceResources();
        _devices = _session.Devices;
        _generation = _session.Generation;
        Atlas.HandleDeviceLost(_devices);
        CreateDeviceResources();
        return D3D11DrawOutcome.DeviceRecovered;
    }

    /// <summary>
    /// Renders <paramref name="scene"/> into the current back buffer without presenting and reads it back (Rust's
    /// <c>render_to_image</c>).
    /// </summary>
    public BgraImage RenderToImage(Scene scene, uint width, uint height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Resize(width, height);
        _scene!.FontRenderingParams = FontRenderingParams;
        _scene.Render(scene, _resources!.Frame, ClearColor);
        var framebuffer = new Framebuffer();
        framebuffer.Resize((int)width, (int)height);
        D3D11Readback.Read(_devices, _resources.Target, width, height, framebuffer);
        return D3D11Readback.ToBgraImage(framebuffer);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        DestroyDeviceResources();
        Atlas.Dispose();
    }
}

/// <summary>Copies a BGRA8 texture into a <see cref="Framebuffer"/> through a staging texture (Rust's <c>read_render_target</c>).</summary>
[SupportedOSPlatform("windows")]
internal static unsafe class D3D11Readback
{
    public static void Read(D3D11Devices devices, ID3D11Texture2D* texture, uint width, uint height, Framebuffer target)
    {
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormat.B8G8R8A8Unorm,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            Usage = D3D11Const.UsageStaging,
            CPUAccessFlags = D3D11Const.CpuAccessRead,
        };
        ID3D11Texture2D* staging = null;
        // SAFETY: stack locals for each call; the staging texture is released below.
        D3DDevice.CreateTexture2D(devices.Device, &desc, null, &staging).Check("CreateTexture2D (staging)");
        try
        {
            D3DContext.CopyResource(devices.Context, staging, texture);
            D3D11_MAPPED_SUBRESOURCE mapped;
            D3DContext.Map(devices.Context, staging, 0, D3D11Const.MapRead, 0, &mapped).Check("Map (staging)");
            Span<byte> pixels = target.Bytes;
            int rowBytes = (int)width * 4;
            for (int row = 0; row < height; row++)
            {
                // SAFETY: Map returned RowPitch ≥ rowBytes bytes per row for `height` rows, readable until Unmap.
                new ReadOnlySpan<byte>((byte*)mapped.pData + ((long)row * mapped.RowPitch), rowBytes).CopyTo(pixels.Slice(row * rowBytes, rowBytes));
            }
            D3DContext.Unmap(devices.Context, staging, 0);
        }
        finally
        {
            Com.Release(ref staging);
        }
    }

    /// <summary>Straight-alpha BGRA, as the software renderer's <c>RenderToImage</c> converts its premultiplied pixels.</summary>
    public static BgraImage ToBgraImage(Framebuffer framebuffer)
    {
        byte[] rgba = framebuffer.ToRgbaBytes();
        for (int i = 0; i < rgba.Length; i += 4)
        {
            (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        }
        return new BgraImage(new Size<DevicePixels>(framebuffer.Width, framebuffer.Height), rgba);
    }
}
