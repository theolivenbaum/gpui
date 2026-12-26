using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Renderer.D3D11.Interop;
using Gpui.Renderer.Vulkan;
using Gpui.Util.Pooling;

namespace Gpui.Renderer.D3D11;

/// <summary>A dynamic structured buffer (and its view) that grows to the next power of two (Rust's <c>StructuredBuffer</c>).</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class StructuredBuffer : IDisposable
{
    /// <summary>Rust's <c>MAX_INSTANCE_BUFFER_SIZE</c>.</summary>
    public const int MaxBytes = 256 * 1024 * 1024;

    private readonly D3D11Devices _devices;
    private readonly string _label;
    private ID3D11Buffer* _buffer;
    private ID3D11ShaderResourceView* _view;

    public StructuredBuffer(D3D11Devices devices, string label, int stride, int capacity)
    {
        _devices = devices;
        _label = label;
        Stride = stride;
        Create(capacity);
    }

    public int Stride { get; }

    public int Capacity { get; private set; }

    public ID3D11ShaderResourceView* View => _view;

    private void Create(int capacity)
    {
        var desc = new D3D11_BUFFER_DESC
        {
            ByteWidth = (uint)(capacity * Stride),
            Usage = D3D11Const.UsageDynamic,
            BindFlags = D3D11Const.BindShaderResource,
            CPUAccessFlags = D3D11Const.CpuAccessWrite,
            MiscFlags = D3D11Const.ResourceMiscBufferStructured,
            StructureByteStride = (uint)Stride,
        };
        ID3D11Buffer* buffer = null;
        ID3D11ShaderResourceView* view = null;
        // SAFETY: stack locals for each call; the old buffer and view are released after the new ones exist.
        D3DDevice.CreateBuffer(_devices.Device, &desc, null, &buffer).Check($"CreateBuffer ({_label})");
        int hr = D3DDevice.CreateShaderResourceView(_devices.Device, buffer, &view);
        if (hr < 0)
        {
            Com.Release(ref buffer);
            hr.Check($"CreateShaderResourceView ({_label})");
        }
        Com.Release(ref _view);
        Com.Release(ref _buffer);
        _buffer = buffer;
        _view = view;
        Capacity = capacity;
    }

    /// <summary>Uploads <paramref name="items"/> (replacing the contents), growing the buffer first if needed.</summary>
    public void Write<T>(ReadOnlySpan<T> items) where T : unmanaged
    {
        if (items.Length > Capacity)
        {
            long bytes = (long)items.Length * Stride;
            if (bytes > MaxBytes)
            {
                throw new D3D11Exception($"{_label} buffer needs {items.Length} elements of {Stride} bytes, above the maximum of {MaxBytes} bytes", HResults.DxgiErrorInvalidCall);
            }
            Create((int)Math.Min(BitOperations.RoundUpToPowerOf2((uint)items.Length), (uint)(MaxBytes / Stride)));
        }
        if (items.IsEmpty)
        {
            return;
        }
        D3D11_MAPPED_SUBRESOURCE mapped;
        // SAFETY: the buffer is dynamic with CPU write access; WRITE_DISCARD hands back Capacity * Stride writable bytes.
        D3DContext.Map(_devices.Context, _buffer, 0, D3D11Const.MapWriteDiscard, 0, &mapped).Check($"Map ({_label})");
        MemoryMarshal.AsBytes(items).CopyTo(new Span<byte>(mapped.pData, Capacity * Stride));
        D3DContext.Unmap(_devices.Context, _buffer, 0);
    }

    public void Dispose()
    {
        Com.Release(ref _view);
        Com.Release(ref _buffer);
    }
}

/// <summary>A render target texture with its views (effect images, offscreen targets).</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class RenderTexture : IDisposable
{
    private ID3D11Texture2D* _texture;
    private ID3D11RenderTargetView* _rtv;
    private ID3D11ShaderResourceView* _srv;

    public RenderTexture(D3D11Devices devices, uint width, uint height, bool shaderResource)
    {
        Width = width;
        Height = height;
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormat.B8G8R8A8Unorm,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            Usage = D3D11Const.UsageDefault,
            BindFlags = D3D11Const.BindRenderTarget | (shaderResource ? D3D11Const.BindShaderResource : 0),
        };
        ID3D11Texture2D* texture = null;
        // SAFETY: stack locals for each call; Dispose releases what was created.
        D3DDevice.CreateTexture2D(devices.Device, &desc, null, &texture).Check("CreateTexture2D (render target)");
        _texture = texture;
        ID3D11RenderTargetView* rtv = null;
        int hr = D3DDevice.CreateRenderTargetView(devices.Device, texture, &rtv);
        _rtv = rtv;
        if (hr >= 0 && shaderResource)
        {
            ID3D11ShaderResourceView* srv = null;
            hr = D3DDevice.CreateShaderResourceView(devices.Device, texture, &srv);
            _srv = srv;
        }
        if (hr < 0)
        {
            Dispose();
            hr.Check("CreateRenderTargetView/ShaderResourceView");
        }
    }

    public uint Width { get; }

    public uint Height { get; }

    public ID3D11Texture2D* Texture => _texture;

    public ID3D11RenderTargetView* Rtv => _rtv;

    public ID3D11ShaderResourceView* Srv => _srv;

    public void Dispose()
    {
        Com.Release(ref _srv);
        Com.Release(ref _rtv);
        Com.Release(ref _texture);
    }
}

/// <summary>The target a frame is drawn into: a swap chain buffer or an offscreen texture, and the depth buffer of its size.</summary>
[SupportedOSPlatform("windows")]
internal readonly unsafe struct FrameTarget(ID3D11Texture2D* texture, ID3D11RenderTargetView* rtv, ID3D11DepthStencilView* dsv, uint width, uint height)
{
    public ID3D11Texture2D* Texture { get; } = texture;
    public ID3D11RenderTargetView* Rtv { get; } = rtv;
    public ID3D11DepthStencilView* Dsv { get; } = dsv;
    public uint Width { get; } = width;
    public uint Height { get; } = height;
}

/// <summary>
/// Executes a <see cref="FramePlan"/> on the immediate context: uploads the instance buffers, flushes atlas uploads,
/// draws the opaque pass and each batch in paint order (Rust's <c>D3D11Renderer::render</c>), and runs the port-only
/// effect passes. Owns the pipelines (Rust's <c>DirectXRenderPipelines</c>) and global elements of one device; shared
/// by the window and offscreen renderers.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class D3D11SceneRenderer : IDisposable
{
    private readonly D3D11Devices _devices;
    private readonly D3D11Atlas _atlas;
    private readonly FramePlan _plan = new();
    private readonly PooledList<FilterPass> _passes = new();

    private readonly ID3D11VertexShader*[] _vertex = new ID3D11VertexShader*[D3D11Shaders.Programs.Length];
    private readonly ID3D11PixelShader*[] _fragment = new ID3D11PixelShader*[D3D11Shaders.Programs.Length];
    private ID3D11BlendState* _blendPremultiplied;
    private ID3D11BlendState* _blendSubpixel;
    private ID3D11BlendState* _blendOpaque;
    private ID3D11DepthStencilState* _depthOff;
    private ID3D11DepthStencilState* _depthTest;
    private ID3D11DepthStencilState* _depthWrite;
    private ID3D11RasterizerState* _rasterizer;
    private ID3D11SamplerState* _sampler;
    private ID3D11Buffer* _globals;
    private ID3D11Buffer* _batch;
    private ID3D11Buffer* _filter;

    private readonly StructuredBuffer _quads, _shadows, _underlines, _mono, _poly, _paths, _pathEdges, _pathBands, _gradientStops, _filterParams;
    private EffectResources? _effects;
    private bool _disposed;

    public D3D11SceneRenderer(D3D11Devices devices, D3D11Atlas atlas)
    {
        _devices = devices;
        _atlas = atlas;
        try
        {
            CompiledShaders shaders = D3D11Shaders.Compiled();
            foreach (ShaderProgram program in D3D11Shaders.Programs)
            {
                _vertex[(int)program] = CreateVertexShader(shaders.Vertex(program));
                _fragment[(int)program] = CreatePixelShader(shaders.Fragment(program));
            }
            _blendPremultiplied = CreateBlend(PipelineBlend.Premultiplied);
            _blendSubpixel = CreateBlend(PipelineBlend.Subpixel);
            _blendOpaque = CreateBlend(PipelineBlend.Opaque);
            _depthOff = CreateDepth(DepthTest.Off);
            _depthTest = CreateDepth(DepthTest.Greater);
            _depthWrite = CreateDepth(DepthTest.GreaterWrite);
            _rasterizer = CreateRasterizer();
            _sampler = CreateSampler();
            _globals = CreateConstantBuffer<GlobalParams>();
            _batch = CreateConstantBuffer<BatchParams>();
            _filter = CreateConstantBuffer<FilterPassParams>();
            // Initial sizes as Rust's pipelines.
            _quads = new StructuredBuffer(devices, "quads", GpuQuad.Size, 64);
            _shadows = new StructuredBuffer(devices, "shadows", GpuShadow.Size, 4);
            _underlines = new StructuredBuffer(devices, "underlines", GpuUnderline.Size, 4);
            _mono = new StructuredBuffer(devices, "monochrome sprites", GpuMonoSprite.Size, 512);
            _poly = new StructuredBuffer(devices, "polychrome sprites", GpuPolySprite.Size, 16);
            _paths = new StructuredBuffer(devices, "paths", GpuPath.Size, 64);
            _pathEdges = new StructuredBuffer(devices, "path edges", 16, 256);
            _pathBands = new StructuredBuffer(devices, "path bands", GpuPathBand.Size, 64);
            _gradientStops = new StructuredBuffer(devices, "gradient stops", 16, 32);
            _filterParams = new StructuredBuffer(devices, "filter params", sizeof(float), 64);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public FontRenderingParams FontRenderingParams { get; set; } = FontRenderingParams.Default;

    /// <summary>How many opaque rectangles the last frame drew in its opaque pass (diagnostics and tests).</summary>
    public int OpaqueQuadsDrawn { get; private set; }

    /// <summary>The plan of the last frame (tests and diagnostics).</summary>
    internal FramePlan Plan => _plan;

    private ID3D11VertexShader* CreateVertexShader(byte[] code)
    {
        ID3D11VertexShader* shader = null;
        fixed (byte* p = code)
        {
            // SAFETY: the bytecode is pinned for the call, which copies it.
            D3DDevice.CreateVertexShader(_devices.Device, p, (nuint)code.Length, &shader).Check("CreateVertexShader");
        }
        return shader;
    }

    private ID3D11PixelShader* CreatePixelShader(byte[] code)
    {
        ID3D11PixelShader* shader = null;
        fixed (byte* p = code)
        {
            // SAFETY: as above.
            D3DDevice.CreatePixelShader(_devices.Device, p, (nuint)code.Length, &shader).Check("CreatePixelShader");
        }
        return shader;
    }

    /// <summary>
    /// The shaders output premultiplied color: ONE, INV_SRC_ALPHA (the original's shaders output straight color and
    /// blend SRC_ALPHA). Subpixel text blends per channel with dual-source factors and keeps the target's alpha.
    /// </summary>
    internal static D3D11_BLEND_DESC BlendDesc(PipelineBlend blend)
    {
        var desc = default(D3D11_BLEND_DESC);
        ref D3D11_RENDER_TARGET_BLEND_DESC rt = ref desc.RenderTarget[0];
        rt.BlendOp = D3D11Const.BlendOpAdd;
        rt.BlendOpAlpha = D3D11Const.BlendOpAdd;
        switch (blend)
        {
            case PipelineBlend.Opaque:
                rt.BlendEnable = 0;
                rt.SrcBlend = D3D11Const.BlendOne;
                rt.DestBlend = D3D11Const.BlendZero;
                rt.SrcBlendAlpha = D3D11Const.BlendOne;
                rt.DestBlendAlpha = D3D11Const.BlendZero;
                rt.RenderTargetWriteMask = D3D11Const.ColorWriteEnableAll;
                break;
            case PipelineBlend.Premultiplied:
                rt.BlendEnable = 1;
                rt.SrcBlend = D3D11Const.BlendOne;
                rt.DestBlend = D3D11Const.BlendInvSrcAlpha;
                rt.SrcBlendAlpha = D3D11Const.BlendOne;
                rt.DestBlendAlpha = D3D11Const.BlendInvSrcAlpha;
                rt.RenderTargetWriteMask = D3D11Const.ColorWriteEnableAll;
                break;
            case PipelineBlend.Subpixel:
                rt.BlendEnable = 1;
                rt.SrcBlend = D3D11Const.BlendSrc1Color;
                rt.DestBlend = D3D11Const.BlendInvSrc1Color;
                rt.SrcBlendAlpha = D3D11Const.BlendOne;
                rt.DestBlendAlpha = D3D11Const.BlendInvSrcAlpha;
                rt.RenderTargetWriteMask = D3D11Const.ColorWriteEnableRgb;
                break;
        }
        return desc;
    }

    private ID3D11BlendState* CreateBlend(PipelineBlend blend)
    {
        D3D11_BLEND_DESC desc = BlendDesc(blend);
        ID3D11BlendState* state = null;
        // SAFETY: stack locals for the call.
        D3DDevice.CreateBlendState(_devices.Device, &desc, &state).Check("CreateBlendState");
        return state;
    }

    internal static D3D11_DEPTH_STENCIL_DESC DepthDesc(DepthTest test)
    {
        var op = new D3D11_DEPTH_STENCILOP_DESC
        {
            StencilFailOp = D3D11Const.StencilOpKeep,
            StencilDepthFailOp = D3D11Const.StencilOpKeep,
            StencilPassOp = D3D11Const.StencilOpKeep,
            StencilFunc = D3D11Const.ComparisonAlways,
        };
        return new D3D11_DEPTH_STENCIL_DESC
        {
            DepthEnable = test switch { DepthTest.Off => 0, DepthTest.Greater or DepthTest.GreaterWrite => 1 },
            DepthWriteMask = test switch { DepthTest.GreaterWrite => D3D11Const.DepthWriteMaskAll, DepthTest.Off or DepthTest.Greater => D3D11Const.DepthWriteMaskZero },
            DepthFunc = D3D11Const.ComparisonGreater,
            StencilEnable = 0,
            StencilReadMask = 0xFF,
            StencilWriteMask = 0xFF,
            FrontFace = op,
            BackFace = op,
        };
    }

    private ID3D11DepthStencilState* CreateDepth(DepthTest test)
    {
        D3D11_DEPTH_STENCIL_DESC desc = DepthDesc(test);
        ID3D11DepthStencilState* state = null;
        // SAFETY: stack locals for the call.
        D3DDevice.CreateDepthStencilState(_devices.Device, &desc, &state).Check("CreateDepthStencilState");
        return state;
    }

    private ID3D11RasterizerState* CreateRasterizer()
    {
        var desc = new D3D11_RASTERIZER_DESC
        {
            FillMode = D3D11Const.FillSolid,
            CullMode = D3D11Const.CullNone,
            DepthClipEnable = 1,
            // Effect layers draw inside their slot only (the Vulkan renderer's render area).
            ScissorEnable = 1,
        };
        ID3D11RasterizerState* state = null;
        // SAFETY: stack locals for the call.
        D3DDevice.CreateRasterizerState(_devices.Device, &desc, &state).Check("CreateRasterizerState");
        return state;
    }

    private ID3D11SamplerState* CreateSampler()
    {
        var desc = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11Const.FilterMinMagMipLinear,
            AddressU = D3D11Const.TextureAddressClamp,
            AddressV = D3D11Const.TextureAddressClamp,
            AddressW = D3D11Const.TextureAddressClamp,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D11Const.ComparisonAlways,
            MaxLOD = float.MaxValue,
        };
        ID3D11SamplerState* state = null;
        // SAFETY: stack locals for the call.
        D3DDevice.CreateSamplerState(_devices.Device, &desc, &state).Check("CreateSamplerState");
        return state;
    }

    private ID3D11Buffer* CreateConstantBuffer<T>() where T : unmanaged
    {
        var desc = new D3D11_BUFFER_DESC
        {
            // Constant buffers are whole 16-byte registers.
            ByteWidth = (uint)((sizeof(T) + 15) & ~15),
            Usage = D3D11Const.UsageDynamic,
            BindFlags = D3D11Const.BindConstantBuffer,
            CPUAccessFlags = D3D11Const.CpuAccessWrite,
        };
        ID3D11Buffer* buffer = null;
        // SAFETY: stack locals for the call.
        D3DDevice.CreateBuffer(_devices.Device, &desc, null, &buffer).Check("CreateBuffer (constants)");
        return buffer;
    }

    private void UpdateConstants<T>(ID3D11Buffer* buffer, in T value) where T : unmanaged
    {
        D3D11_MAPPED_SUBRESOURCE mapped;
        // SAFETY: a dynamic constant buffer at least sizeof(T) bytes; WRITE_DISCARD returns writable memory.
        D3DContext.Map(_devices.Context, buffer, 0, D3D11Const.MapWriteDiscard, 0, &mapped).Check("Map (constants)");
        Unsafe.Write(mapped.pData, value);
        D3DContext.Unmap(_devices.Context, buffer, 0);
    }

    /// <summary>
    /// Draws <paramref name="scene"/> into <paramref name="target"/>, cleared to <paramref name="clearColor"/>
    /// (premultiplied 0xAARRGGBB, like <c>Framebuffer</c> pixels). Doesn't present.
    /// </summary>
    public void Render(Scene scene, FrameTarget target, uint clearColor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _plan.Build(scene, target.Width, target.Height);
        ID3D11DeviceContext* c = _devices.Context;
        _atlas.FlushUploads(c);
        Upload();
        BindFrameState();
        if (_plan.HasEffects)
        {
            _effects ??= new EffectResources(_devices);
            _effects.EnsureSize(target.Width, target.Height, (uint)_plan.ResultHeight);
            RecordEffectLayers(target);
        }

        float* clear = stackalloc float[4]
        {
            ((clearColor >> 16) & 0xFF) / 255f,
            ((clearColor >> 8) & 0xFF) / 255f,
            (clearColor & 0xFF) / 255f,
            (clearColor >> 24) / 255f,
        };
        D3DContext.ClearRenderTargetView(c, target.Rtv, clear);
        bool depth = _plan.OpaqueQuads > 0;
        if (depth)
        {
            // Depth starts at 0: everything is in front of the cleared target.
            D3DContext.ClearDepthStencilView(c, target.Dsv, D3D11Const.ClearDepth, 0, 0);
        }
        BeginScenePass(target.Rtv, depth ? target.Dsv : null, target.Width, target.Height, new D3D11_RECT { Right = (int)target.Width, Bottom = (int)target.Height });

        // The opaque pass: fully covered pixels of opaque rectangles, front to back, with their depth.
        if (depth)
        {
            int count = _plan.Scenes[0].Quads.Count;
            UpdateConstants(_batch, new BatchParams { StartIndex = (uint)(count - 1) });
            BindProgram(ShaderProgram.OpaqueQuad, _quads, _blendOpaque, _depthWrite);
            D3DContext.DrawInstanced(c, 4, (uint)count, 0, 0);
        }
        OpaqueQuadsDrawn = _plan.OpaqueQuads;
        RecordBatches(0, target, depth);
        if (depth && _devices.Context1 is not null && target.Dsv is not null)
        {
            // The depth buffer's contents aren't needed after the frame (Rust's discard_depth_buffer).
            D3DContext.DiscardView(_devices.Context1, target.Dsv);
        }
    }

    private void Upload()
    {
        _quads.Write(_plan.Quads.AsReadOnlySpan());
        _shadows.Write(_plan.Shadows.AsReadOnlySpan());
        _underlines.Write(_plan.Underlines.AsReadOnlySpan());
        _mono.Write(_plan.MonoSprites.AsReadOnlySpan());
        _poly.Write(_plan.PolySprites.AsReadOnlySpan());
        _paths.Write(_plan.Paths.AsReadOnlySpan());
        _pathEdges.Write(_plan.PathEdges.AsReadOnlySpan());
        _pathBands.Write(_plan.PathBands.AsReadOnlySpan());
        _gradientStops.Write(_plan.GradientStops.AsReadOnlySpan());
        _filterParams.Write(_plan.FilterParams.AsReadOnlySpan());
    }

    /// <summary>The state every pass shares: constant buffers, the per-frame buffers, the sampler, topology and rasterizer.</summary>
    private void BindFrameState()
    {
        ID3D11DeviceContext* c = _devices.Context;
        FontRenderingParams font = FontRenderingParams;
        var globals = new GlobalParams
        {
            GammaRatios = font.GammaRatios,
            ViewportSize = new(_plan.Width, _plan.Height),
            GrayscaleEnhancedContrast = font.GrayscaleEnhancedContrast,
            SubpixelEnhancedContrast = font.SubpixelEnhancedContrast,
            IsBgr = font.IsBgr ? 1u : 0u,
            DepthScale = _plan.DepthScale,
            QuadCount = (uint)_plan.TotalQuads,
        };
        UpdateConstants(_globals, globals);
        ID3D11Buffer** constants = stackalloc ID3D11Buffer*[3] { _globals, _batch, _filter };
        D3DContext.VSSetConstantBuffers(c, 0, 3, constants);
        D3DContext.PSSetConstantBuffers(c, 0, 3, constants);
        ID3D11ShaderResourceView** shared = stackalloc ID3D11ShaderResourceView*[3] { _pathEdges.View, _pathBands.View, _gradientStops.View };
        D3DContext.VSSetShaderResources(c, 2, 3, shared);
        D3DContext.PSSetShaderResources(c, 2, 3, shared);
        ID3D11ShaderResourceView* filterParams = _filterParams.View;
        D3DContext.PSSetShaderResources(c, 6, 1, &filterParams);
        ID3D11SamplerState* sampler = _sampler;
        D3DContext.PSSetSamplers(c, 0, 1, &sampler);
        D3DContext.IASetInputLayout(c, null);
        D3DContext.IASetPrimitiveTopology(c, D3D11Const.PrimitiveTopologyTriangleStrip);
        D3DContext.RSSetState(c, _rasterizer);
    }

    /// <summary>Binds a render target (and depth buffer, or none), its viewport and the scissor every scene pipeline expects.</summary>
    private void BeginScenePass(ID3D11RenderTargetView* rtv, ID3D11DepthStencilView* dsv, uint width, uint height, D3D11_RECT scissor)
    {
        ID3D11DeviceContext* c = _devices.Context;
        UnbindTextures();
        D3DContext.OMSetRenderTargets(c, 1, &rtv, dsv);
        var viewport = new D3D11_VIEWPORT { Width = width, Height = height, MaxDepth = 1 };
        D3DContext.RSSetViewports(c, 1, &viewport);
        D3DContext.RSSetScissorRects(c, 1, &scissor);
    }

    /// <summary>Clears t0 and t5, so no image is bound as a shader resource while it's a render target or copy destination.</summary>
    private void UnbindTextures()
    {
        ID3D11DeviceContext* c = _devices.Context;
        ID3D11ShaderResourceView* none = null;
        D3DContext.VSSetShaderResources(c, 0, 1, &none);
        D3DContext.PSSetShaderResources(c, 0, 1, &none);
        D3DContext.PSSetShaderResources(c, 5, 1, &none);
    }

    private void BindProgram(ShaderProgram program, StructuredBuffer instances, ID3D11BlendState* blend, ID3D11DepthStencilState* depth)
    {
        ID3D11DeviceContext* c = _devices.Context;
        ID3D11ShaderResourceView* view = instances.View;
        D3DContext.VSSetShaderResources(c, 1, 1, &view);
        D3DContext.PSSetShaderResources(c, 1, 1, &view);
        D3DContext.VSSetShader(c, _vertex[(int)program]);
        D3DContext.PSSetShader(c, _fragment[(int)program]);
        D3DContext.OMSetBlendState(c, blend);
        D3DContext.OMSetDepthStencilState(c, depth);
    }

    private void BindTexture(ID3D11ShaderResourceView* view)
    {
        ID3D11DeviceContext* c = _devices.Context;
        D3DContext.VSSetShaderResources(c, 0, 1, &view);
        D3DContext.PSSetShaderResources(c, 0, 1, &view);
    }

    private ShaderProgram ProgramFor(DrawPipeline pipeline, out StructuredBuffer instances, out ID3D11BlendState* blend)
    {
        blend = pipeline == DrawPipeline.SubpixelSprite ? _blendSubpixel : _blendPremultiplied;
        (ShaderProgram program, instances) = pipeline switch
        {
            DrawPipeline.Shadow => (ShaderProgram.Shadow, _shadows),
            DrawPipeline.Quad => (ShaderProgram.Quad, _quads),
            DrawPipeline.Path => (ShaderProgram.Path, _paths),
            DrawPipeline.Underline => (ShaderProgram.Underline, _underlines),
            DrawPipeline.MonochromeSprite => (ShaderProgram.MonochromeSprite, _mono),
            // Direct3D 10.1 and later always have dual-source blending.
            DrawPipeline.SubpixelSprite => (ShaderProgram.SubpixelSprite, _mono),
            DrawPipeline.PolychromeSprite => (ShaderProgram.PolychromeSprite, _poly),
        };
        return program;
    }

    /// <summary>Draws scene <paramref name="sceneIndex"/>'s batches in paint order into the bound target.</summary>
    private void RecordBatches(int sceneIndex, FrameTarget target, bool withDepth)
    {
        ID3D11DeviceContext* c = _devices.Context;
        foreach (ref readonly BatchDraw draw in _plan.Draws(sceneIndex))
        {
            switch (draw.Source)
            {
                case DrawSource.None:
                    break;
                case DrawSource.Atlas:
                    // An evicted texture (atlas cleared, device lost) misses: skip its sprites.
                    if (!_atlas.TryGetTexture(draw.TextureId, out D3D11AtlasTexture? texture))
                    {
                        continue;
                    }
                    BindTexture(texture!.View);
                    break;
                case DrawSource.EffectResults:
                    if (_effects?.Results is not { } results)
                    {
                        continue;
                    }
                    BindTexture(results.Srv);
                    break;
                case DrawSource.Backdrop:
                    // Port-only: filter a copy of what's drawn under the backdrop, then composite the result.
                    if (!RecordBackdrop(sceneIndex, draw.BackdropIndex, target, withDepth) || _effects?.Results is not { } backdropResults)
                    {
                        continue;
                    }
                    BindTexture(backdropResults.Srv);
                    break;
            }
            ShaderProgram program = ProgramFor(draw.Pipeline, out StructuredBuffer instances, out ID3D11BlendState* blend);
            BindProgram(program, instances, blend, draw.Occludable && withDepth ? _depthTest : _depthOff);
            UpdateConstants(_batch, new BatchParams { StartIndex = (uint)draw.First, Depth = draw.Depth });
            D3DContext.DrawInstanced(c, 4, (uint)draw.Count, 0, 0);
        }
    }

    // ---- Port-only effects (CSS filter, mask-image and backdrop-filter) ------------------------

    /// <summary>Draws, filters and stores every effect layer, innermost (last) first.</summary>
    private void RecordEffectLayers(FrameTarget target)
    {
        EffectResources fx = _effects!;
        Scene root = _plan.Scenes[0];
        float* transparent = stackalloc float[4];
        for (int i = root.EffectLayers.Count - 1; i >= 0; i--)
        {
            EffectSlot slot = _plan.LayerSlots[i];
            if (slot.IsEmpty)
            {
                continue;
            }
            var rect = new D3D11_RECT { Left = slot.X, Top = slot.Y, Right = slot.X + slot.Width, Bottom = slot.Y + slot.Height };
            // The content image is free again once each layer is copied out, so clearing all of it is clearing the slot.
            D3DContext.ClearRenderTargetView(_devices.Context, fx.Content!.Rtv, transparent);
            BeginScenePass(fx.Content.Rtv, null, target.Width, target.Height, rect);
            var contentTarget = new FrameTarget(fx.Content.Texture, fx.Content.Rtv, null, target.Width, target.Height);
            RecordBatches(i + 1, contentTarget, withDepth: false);
            // Filter a copy (the content image may be drawn into again by an outer layer).
            _passes.Clear();
            _passes.Add(new(FilterKind.Copy, EffectImage.Scratch0, EffectImage.Content, EffectImage.Content, slot.X, slot.Y, default, default));
            int result = FramePlan.AppendFilterPasses(slot, root.EffectLayers[i].Filter, root.EffectLayers[i].Scale, mirror: false, _passes);
            RunPasses(slot);
            int mask = _plan.MaskScenes[i];
            if (mask >= 0)
            {
                // Port-only CSS mask-image: draw the mask into the (now free) content image and multiply by its alpha.
                D3DContext.ClearRenderTargetView(_devices.Context, fx.Content.Rtv, transparent);
                BeginScenePass(fx.Content.Rtv, null, target.Width, target.Height, rect);
                RecordBatches(mask, contentTarget, withDepth: false);
                int masked = (result + 1) % 3;
                _passes.Clear();
                _passes.Add(new(FilterKind.Mask, FramePlan.Scratch(masked), FramePlan.Scratch(result), EffectImage.Content, slot.X, slot.Y, default, default));
                RunPasses(slot);
                result = masked;
            }
            StoreResult(slot, result);
        }
    }

    /// <summary>
    /// Port-only backdrop filter <paramref name="index"/> of scene <paramref name="sceneIndex"/>: copies what's drawn under
    /// it, filters the copy into the results image and rebinds <paramref name="target"/> (the caller then composites the
    /// result). False when it can't run (off screen).
    /// </summary>
    private bool RecordBackdrop(int sceneIndex, int index, FrameTarget target, bool withDepth)
    {
        EffectSlot slot = _plan.BackdropSlot(sceneIndex, index);
        if (slot.IsEmpty || _effects is not { } fx || target.Texture is null)
        {
            return false;
        }
        ID3D11DeviceContext* c = _devices.Context;
        UnbindTextures();
        var box = new D3D11_BOX { Left = (uint)slot.X, Top = (uint)slot.Y, Right = (uint)(slot.X + slot.Width), Bottom = (uint)(slot.Y + slot.Height), Back = 1 };
        // SAFETY: both textures are BGRA8 of the viewport's size, the box is inside both; neither is bound as a view here.
        D3DContext.CopySubresourceRegion(c, fx.Scratch[0].Texture, 0, (uint)slot.X, (uint)slot.Y, 0, target.Texture, 0, &box);
        BackdropFilter backdrop = _plan.Scenes[sceneIndex].Backdrops[index];
        _passes.Clear();
        int result = FramePlan.AppendFilterPasses(slot, backdrop.Filter, backdrop.Scale, mirror: true, _passes);
        RunPasses(slot);
        StoreResult(slot, result);
        BeginScenePass(target.Rtv, withDepth ? target.Dsv : null, target.Width, target.Height,
            new D3D11_RECT { Right = (int)target.Width, Bottom = (int)target.Height });
        return true;
    }

    /// <summary>Copies scratch image <paramref name="scratch"/>'s slot rectangle into the slot's place in the results image.</summary>
    private void StoreResult(EffectSlot slot, int scratch)
    {
        _passes.Clear();
        _passes.Add(new(FilterKind.Copy, EffectImage.Results, FramePlan.Scratch(scratch), FramePlan.Scratch(scratch), slot.X, slot.Y, default, default));
        RunPasses(slot);
    }

    private void RunPasses(EffectSlot slot)
    {
        foreach (ref readonly FilterPass pass in _passes.AsReadOnlySpan())
        {
            RunPass(pass, slot);
        }
        _passes.Clear();
    }

    private void RunPass(in FilterPass pass, EffectSlot slot)
    {
        EffectResources fx = _effects!;
        ID3D11DeviceContext* c = _devices.Context;
        RenderTexture destination = fx.Image(pass.Destination);
        FilterPassParams p = FramePlan.PassParams(pass, slot, fx.Width, fx.Height, fx.Results!.Width, fx.Results.Height);
        UpdateConstants(_filter, p);
        var area = new D3D11_RECT { Left = (int)p.DstRect.X, Top = (int)p.DstRect.Y, Right = (int)(p.DstRect.X + p.DstRect.Z), Bottom = (int)(p.DstRect.Y + p.DstRect.W) };
        BeginScenePass(destination.Rtv, null, destination.Width, destination.Height, area);
        ShaderProgram program = pass.Kind switch
        {
            FilterKind.Blur => ShaderProgram.FilterBlur,
            FilterKind.Matrix => ShaderProgram.FilterMatrix,
            FilterKind.Shadow => ShaderProgram.FilterShadow,
            FilterKind.Over => ShaderProgram.FilterOver,
            FilterKind.Copy => ShaderProgram.FilterCopy,
            FilterKind.Mask => ShaderProgram.FilterMask,
        };
        D3DContext.VSSetShader(c, _vertex[(int)program]);
        D3DContext.PSSetShader(c, _fragment[(int)program]);
        D3DContext.OMSetBlendState(c, _blendOpaque);
        D3DContext.OMSetDepthStencilState(c, _depthOff);
        ID3D11ShaderResourceView* source = fx.Image(pass.Source).Srv;
        ID3D11ShaderResourceView* second = fx.Image(pass.Second).Srv;
        D3DContext.PSSetShaderResources(c, 0, 1, &source);
        D3DContext.PSSetShaderResources(c, 5, 1, &second);
        D3DContext.DrawInstanced(c, 4, 1, 0, 0);
        UnbindTextures();
    }

    /// <summary>
    /// Port-only offscreen images of the effect passes, created on the first frame that needs them: the content image
    /// effect layers are drawn into, three scratch images the filter passes ping-pong between, and the results image
    /// composites sample.
    /// </summary>
    private sealed class EffectResources(D3D11Devices devices) : IDisposable
    {
        public uint Width { get; private set; }

        public uint Height { get; private set; }

        public RenderTexture? Content { get; private set; }

        public RenderTexture[] Scratch { get; } = new RenderTexture[3];

        public RenderTexture? Results { get; private set; }

        public RenderTexture Image(EffectImage image) => image switch
        {
            EffectImage.Scratch0 => Scratch[0],
            EffectImage.Scratch1 => Scratch[1],
            EffectImage.Scratch2 => Scratch[2],
            EffectImage.Content => Content!,
            EffectImage.Results => Results!,
        };

        /// <summary>(Re)creates the viewport-size images, and grows the results image to at least <paramref name="resultHeight"/> rows.</summary>
        public void EnsureSize(uint width, uint height, uint resultHeight)
        {
            if (Width != width || Height != height)
            {
                DestroyViewportImages();
                Width = width;
                Height = height;
                Content = new RenderTexture(devices, width, height, shaderResource: true);
                for (int i = 0; i < 3; i++)
                {
                    Scratch[i] = new RenderTexture(devices, width, height, shaderResource: true);
                }
                if (Results is { } r && r.Width != width)
                {
                    r.Dispose();
                    Results = null;
                }
            }
            resultHeight = Math.Max(Math.Max(resultHeight, height), 1);
            if (Results is { } results && results.Height >= resultHeight)
            {
                return;
            }
            uint size = Math.Max(resultHeight, (Results?.Height ?? 0) * 2);
            Results?.Dispose();
            Results = new RenderTexture(devices, Width, size, shaderResource: true);
        }

        private void DestroyViewportImages()
        {
            Content?.Dispose();
            Content = null;
            for (int i = 0; i < 3; i++)
            {
                Scratch[i]?.Dispose();
                Scratch[i] = null!;
            }
        }

        public void Dispose()
        {
            DestroyViewportImages();
            Results?.Dispose();
            Results = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _effects?.Dispose();
        _quads?.Dispose();
        _shadows?.Dispose();
        _underlines?.Dispose();
        _mono?.Dispose();
        _poly?.Dispose();
        _paths?.Dispose();
        _pathEdges?.Dispose();
        _pathBands?.Dispose();
        _gradientStops?.Dispose();
        _filterParams?.Dispose();
        for (int i = 0; i < _vertex.Length; i++)
        {
            Com.Release(ref _vertex[i]);
            Com.Release(ref _fragment[i]);
        }
        Com.Release(ref _blendPremultiplied);
        Com.Release(ref _blendSubpixel);
        Com.Release(ref _blendOpaque);
        Com.Release(ref _depthOff);
        Com.Release(ref _depthTest);
        Com.Release(ref _depthWrite);
        Com.Release(ref _rasterizer);
        Com.Release(ref _sampler);
        Com.Release(ref _globals);
        Com.Release(ref _batch);
        Com.Release(ref _filter);
    }
}

/// <summary>How a pipeline blends into the target.</summary>
internal enum PipelineBlend : byte
{
    /// <summary>ONE, INV_SRC_ALPHA (the shaders output premultiplied color).</summary>
    Premultiplied,
    /// <summary>Dual-source per-channel blending for subpixel text.</summary>
    Subpixel,
    /// <summary>No blending (the opaque pass and filter passes).</summary>
    Opaque,
}

/// <summary>The depth test of a draw against the opaque pass's depth.</summary>
internal enum DepthTest : byte
{
    Off,
    /// <summary>Tested GREATER, not written.</summary>
    Greater,
    /// <summary>Tested GREATER and written (the opaque pass).</summary>
    GreaterWrite,
}
