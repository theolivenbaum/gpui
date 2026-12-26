using System.Runtime.Versioning;
using Gpui.Renderer.D3D11.Interop;

namespace Gpui.Renderer.D3D11;

/// <summary>
/// The DXGI factory, adapter, device and immediate context (Rust's <c>DirectXDevices</c>), shared by every renderer
/// of a <see cref="D3D11Session"/>.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class D3D11Devices : IDisposable
{
    private IDXGIFactory2* _factory;
    private IDXGIAdapter1* _adapter;
    private ID3D11Device* _device;
    private ID3D11DeviceContext* _context;
    private ID3D11DeviceContext1* _context1;
    private IDXGIDevice* _dxgiDevice;

    private D3D11Devices(IDXGIFactory2* factory, IDXGIAdapter1* adapter, ID3D11Device* device, ID3D11DeviceContext* context, uint featureLevel)
    {
        _factory = factory;
        _adapter = adapter;
        _device = device;
        _context = context;
        FeatureLevel = featureLevel;
        ID3D11DeviceContext1* context1 = null;
        // Optional: DiscardView (Direct3D 11.1, every Windows 10).
        if (Com.QueryInterface(context, Iid.Id3d11DeviceContext1, (void**)&context1) >= 0)
        {
            _context1 = context1;
        }
        IDXGIDevice* dxgiDevice = null;
        // DirectComposition takes the device as an IDXGIDevice.
        if (Com.QueryInterface(device, Iid.IdxgiDevice, (void**)&dxgiDevice) >= 0)
        {
            _dxgiDevice = dxgiDevice;
        }
        DXGI_ADAPTER_DESC1 desc;
        if (Dxgi.GetDesc1(adapter, &desc) >= 0)
        {
            AdapterName = new string(desc.Description).TrimEnd('\0');
            VendorId = desc.VendorId;
            IsSoftware = (desc.Flags & DxgiConst.AdapterFlagSoftware) != 0;
        }
        long umd;
        DriverVersion = Dxgi.CheckInterfaceSupport(adapter, Iid.IdxgiDevice, &umd) >= 0
            ? $"{(umd >> 48) & 0xFFFF}.{(umd >> 32) & 0xFFFF}.{(umd >> 16) & 0xFFFF}.{umd & 0xFFFF}"
            : "Unknown Driver";
    }

    public IDXGIFactory2* Factory => _factory;

    public ID3D11Device* Device => _device;

    public ID3D11DeviceContext* Context => _context;

    /// <summary>Null on runtimes without Direct3D 11.1.</summary>
    public ID3D11DeviceContext1* Context1 => _context1;

    public IDXGIDevice* DxgiDevice => _dxgiDevice;

    public uint FeatureLevel { get; }

    public string AdapterName { get; } = "";

    public uint VendorId { get; }

    public bool IsSoftware { get; }

    public string DriverVersion { get; }

    /// <summary>The adapter as Rust's <c>gpu_specs</c> reports it.</summary>
    public GpuSpecs GpuSpecs => new(IsSoftware, AdapterName, VendorName(VendorId), DriverVersion);

    internal static string VendorName(uint vendorId) => vendorId switch
    {
        0x10DE => "NVIDIA Corporation",
        0x1002 => "AMD Corporation",
        0x8086 => "Intel Corporation",
        _ => $"Unknown Vendor (ID: {vendorId:X})",
    };

    /// <summary>S_OK, or why the device was removed (DXGI_ERROR_DEVICE_REMOVED and friends).</summary>
    public int DeviceRemovedReason => _device is null ? HResults.DxgiErrorDeviceRemoved : D3DDevice.GetDeviceRemovedReason(_device);

    /// <summary>
    /// Creates the devices on the first adapter that supports Direct3D feature level 10.1 with structured buffers
    /// (Rust's <c>DirectXDevices::new</c>). <c>GPUI_D3D11_DEBUG=1</c> turns on the debug layer when it is installed.
    /// </summary>
    public static D3D11Devices Create()
    {
        bool debug = Environment.GetEnvironmentVariable("GPUI_D3D11_DEBUG") == "1" && DebugLayerAvailable();
        IDXGIFactory2* factory = null;
        Guid factoryIid = Iid.IdxgiFactory2;
        // SAFETY: out pointer on the stack; released on failure or in Dispose.
        D3D11Api.CreateDXGIFactory2(debug ? DxgiConst.CreateFactoryDebug : 0, &factoryIid, (void**)&factory).Check("CreateDXGIFactory2");
        string? lastError = null;
        for (uint index = 0; ; index++)
        {
            IDXGIAdapter1* adapter = null;
            int hr = Dxgi.EnumAdapters1(factory, index, &adapter);
            if (hr == HResults.DxgiErrorNotFound)
            {
                break;
            }
            if (hr < 0)
            {
                lastError = $"EnumAdapters1 failed (HRESULT 0x{hr:X8})";
                continue;
            }
            if (TryCreateDevice(adapter, debug, out ID3D11Device* device, out ID3D11DeviceContext* context, out uint level, out string? error))
            {
                return new D3D11Devices(factory, adapter, device, context, level);
            }
            lastError = error;
            Com.Release(ref adapter);
        }
        Com.Release(ref factory);
        throw new D3D11Exception($"No adapter supports Direct3D 11 with structured buffers ({lastError ?? "no adapters"})", HResults.DxgiErrorNotFound);
    }

    private static bool DebugLayerAvailable()
    {
        void* queue = null;
        Guid iid = Iid.IdxgiInfoQueue;
        try
        {
            // SAFETY: out pointer on the stack, released at once.
            if (D3D11Api.DXGIGetDebugInterface1(0, &iid, &queue) < 0)
            {
                return false;
            }
            Com.Release(ref queue);
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static bool TryCreateDevice(IDXGIAdapter1* adapter, bool debug, out ID3D11Device* device, out ID3D11DeviceContext* context, out uint level, out string? error)
    {
        device = null;
        context = null;
        level = 0;
        error = null;
        // 4x MSAA (unused by the port, kept as Rust's floor) and structured buffers need feature level 10.1 or better.
        uint* levels = stackalloc uint[3] { D3D11Const.FeatureLevel11_1, D3D11Const.FeatureLevel11_0, D3D11Const.FeatureLevel10_1 };
        uint flags = D3D11Const.CreateDeviceBgraSupport | (debug ? D3D11Const.CreateDeviceDebug : 0);
        ID3D11Device* d = null;
        ID3D11DeviceContext* c = null;
        uint l = 0;
        // SAFETY: out pointers on the stack; released on failure.
        int hr = D3D11Api.D3D11CreateDevice(adapter, D3D11Const.DriverTypeUnknown, 0, flags, levels, 3, D3D11Const.SdkVersion, (void**)&d, &l, (void**)&c);
        if (hr < 0)
        {
            error = $"D3D11CreateDevice failed (HRESULT 0x{hr:X8})";
            return false;
        }
        var options = default(D3D11_FEATURE_DATA_D3D10_X_HARDWARE_OPTIONS);
        hr = D3DDevice.CheckFeatureSupport(d, D3D11Const.FeatureD3D10XHardwareOptions, &options, (uint)sizeof(D3D11_FEATURE_DATA_D3D10_X_HARDWARE_OPTIONS));
        if (hr < 0 || (l < D3D11Const.FeatureLevel11_0 && options.ComputeShadersPlusRawAndStructuredBuffersViaShader4x == 0))
        {
            error = hr < 0 ? $"CheckFeatureSupport failed (HRESULT 0x{hr:X8})" : "Required feature StructuredBuffer is not supported by GPU/driver";
            Com.Release(ref c);
            Com.Release(ref d);
            return false;
        }
        device = d;
        context = c;
        level = l;
        return true;
    }

    public void Dispose()
    {
        if (_context is not null)
        {
            // Lets D3D11 destroy released resources now: the context only frees them at the next flush (Rust's
            // DirectXRendererDevices::drop).
            D3DContext.ClearState(_context);
            D3DContext.Flush(_context);
        }
        Com.Release(ref _dxgiDevice);
        Com.Release(ref _context1);
        Com.Release(ref _context);
        Com.Release(ref _device);
        Com.Release(ref _adapter);
        Com.Release(ref _factory);
    }
}

/// <summary>
/// The devices shared by every window of a process (Rust's <c>D3D11Session</c>). When a renderer finds the device
/// removed, <see cref="Recover"/> replaces the devices once; each renderer notices the new <see cref="Generation"/> at its
/// next frame and rebuilds its resources on them (Rust's device monitor and <c>recover_renderer</c>).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class D3D11Session : IDisposable
{
    private static readonly Lock s_sharedLock = new();
    private static D3D11Session? s_shared;
    private static string? s_sharedError;

    private D3D11Devices? _devices;

    private D3D11Session(D3D11Devices devices, bool disableDirectComposition)
    {
        _devices = devices;
        UsesDirectComposition = !disableDirectComposition && devices.DxgiDevice is not null;
    }

    /// <summary>Creates a session on a new device; false (with a reason) when Direct3D 11 is unavailable.</summary>
    public static bool TryCreate(out D3D11Session? session, out string? error, bool disableDirectComposition = false)
    {
        session = null;
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "Direct3D 11 needs Windows";
            return false;
        }
        try
        {
            session = new D3D11Session(D3D11Devices.Create(), disableDirectComposition);
            return true;
        }
        catch (D3D11Exception e)
        {
            error = e.Message;
        }
        catch (DllNotFoundException e)
        {
            error = e.Message;
        }
        catch (EntryPointNotFoundException e)
        {
            error = e.Message;
        }
        return false;
    }

    /// <summary>
    /// The process-wide session windows share (created on first use; null with a reason when Direct3D 11 is
    /// unavailable). <c>GPUI_DISABLE_DIRECT_COMPOSITION=1</c> (or <c>true</c>) presents through plain HWND swap chains,
    /// as in Rust.
    /// </summary>
    public static D3D11Session? Shared(out string? error)
    {
        lock (s_sharedLock)
        {
            if (s_shared is null && s_sharedError is null)
            {
                string? disable = Environment.GetEnvironmentVariable("GPUI_DISABLE_DIRECT_COMPOSITION");
                if (!TryCreate(out s_shared, out s_sharedError, disable is "1" or "true"))
                {
                    s_shared = null;
                }
            }
            error = s_sharedError;
            return s_shared;
        }
    }

    /// <summary>Windows present through DirectComposition (they need <c>WS_EX_NOREDIRECTIONBITMAP</c>).</summary>
    public bool UsesDirectComposition { get; }

    /// <summary>Bumped each time the devices are replaced after a loss.</summary>
    public int Generation { get; private set; }

    internal D3D11Devices Devices => _devices ?? throw new ObjectDisposedException(nameof(D3D11Session));

    /// <summary>The adapter (Rust's <c>gpu_specs</c>).</summary>
    public GpuSpecs GpuSpecs => Devices.GpuSpecs;

    /// <summary>Whether the device was removed (driver update, TDR, adapter gone).</summary>
    public bool IsDeviceLost => _devices is null || _devices.DeviceRemovedReason < 0;

    /// <summary>
    /// Replaces lost devices (no-op while they're fine, e.g. when another renderer already replaced them). False when no device can be created right now: the caller retries at a later
    /// frame (Rust retries five times 100 ms apart on its vsync thread; the port doesn't sleep on the UI thread).
    /// </summary>
    internal bool Recover(out string? error)
    {
        error = null;
        if (!IsDeviceLost)
        {
            return true;
        }
        D3D11Devices? replacement;
        try
        {
            replacement = D3D11Devices.Create();
        }
        catch (D3D11Exception e)
        {
            error = e.Message;
            return false;
        }
        _devices?.Dispose();
        _devices = replacement;
        Generation++;
        return true;
    }

    public void Dispose()
    {
        _devices?.Dispose();
        _devices = null;
    }
}
