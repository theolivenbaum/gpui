using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.Wayland;

/// <summary>A wl_output. Properties arrive in batches terminated by <c>done</c> (v2+).</summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class WaylandOutput : IPlatformDisplay, IDisposable
{
    private readonly GCHandle _self;
    private (int X, int Y) _pendingOrigin;
    private (int Width, int Height) _pendingMode;
    private int _pendingScale = 1;
    private int _pendingSubpixel;

    /// <summary><c>wl_output.subpixel</c>'s horizontal BGR value.</summary>
    public const int SubpixelHorizontalBgr = 3;

    private readonly Action? _changed;
    private int _pendingRefresh;

    /// <param name="changed">Called after each complete set of properties (<c>done</c>), to report display changes.</param>
    public WaylandOutput(nint proxy, uint globalName, Action? changed = null)
    {
        _changed = changed;
        ProxyHandle = proxy;
        GlobalName = globalName;
        _self = GCHandle.Alloc(this);
        Proxy.AddListener(proxy, Listeners.Output, _self);
        // wl_output v1 has no done event: treat every update as complete.
        if (Wl.wl_proxy_get_version(proxy) < 2)
        {
            Ready = true;
        }
    }

    public nint ProxyHandle { get; private set; }

    public uint GlobalName { get; }

    public string? Name { get; set; }

    /// <summary>True once the compositor has sent at least one complete set of properties.</summary>
    public bool Ready { get; private set; }

    /// <summary>Integer scale factor (wl_output.scale).</summary>
    public int Scale { get; private set; } = 1;

    public (int X, int Y) Origin { get; private set; }

    /// <summary>Current mode in device pixels.</summary>
    public (int Width, int Height) Mode { get; private set; }

    public DisplayId Id => new(GlobalName);

    public Bounds<Pixels> Bounds => new(
        new Point<Pixels>(Origin.X, Origin.Y),
        new Size<Pixels>(Mode.Width / (float)Scale, Mode.Height / (float)Scale));

    public Bounds<Pixels> VisibleBounds => Bounds;

    public float ScaleFactor => Scale;

    /// <summary>The panel's subpixel layout (<c>wl_output.subpixel</c>: 0 unknown, 1 none, 2 RGB, 3 BGR, 4/5 vertical).</summary>
    public int Subpixel { get; private set; }

    internal void OnGeometry(int x, int y, int subpixel, int transform)
    {
        _pendingOrigin = (x, y);
        _pendingSubpixel = subpixel;
        if (!Ready || Wl.wl_proxy_get_version(ProxyHandle) < 2)
        {
            Origin = _pendingOrigin;
            Subpixel = subpixel;
        }
    }

    internal void OnMode(uint flags, int width, int height, int refresh)
    {
        // Only the current mode (WL_OUTPUT_MODE_CURRENT) matters.
        if ((flags & 1) != 0)
        {
            _pendingMode = (width, height);
            _pendingRefresh = refresh;
            if (Wl.wl_proxy_get_version(ProxyHandle) < 2)
            {
                Mode = _pendingMode;
                RefreshInterval = RefreshIntervalFromMillihertz(refresh);
            }
        }
    }

    /// <summary>The current mode's refresh interval; null when the compositor sends 0 (virtual outputs), as Rust.</summary>
    public TimeSpan? RefreshInterval { get; private set; }

    /// <summary>A <c>wl_output.mode</c> refresh rate in millihertz as an interval (Rust's <c>refresh_interval_from_millihertz</c>).</summary>
    public static TimeSpan? RefreshIntervalFromMillihertz(int millihertz) =>
        millihertz > 0 ? TimeSpan.FromSeconds(1000.0 / millihertz) : null;

    internal void OnScale(int factor) => _pendingScale = Math.Max(1, factor);

    internal void OnDone()
    {
        Origin = _pendingOrigin;
        Mode = _pendingMode;
        Scale = _pendingScale;
        Subpixel = _pendingSubpixel;
        RefreshInterval = RefreshIntervalFromMillihertz(_pendingRefresh);
        Ready = true;
        _changed?.Invoke();
    }

    public void Dispose()
    {
        if (ProxyHandle != 0)
        {
            if (Wl.wl_proxy_get_version(ProxyHandle) >= 3)
            {
                Proxy.Destroy(ProxyHandle, Op.OutputRelease);
            }
            else
            {
                Wl.wl_proxy_destroy(ProxyHandle);
            }
            ProxyHandle = 0;
        }
        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }
}
