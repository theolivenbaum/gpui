using System.Collections.Concurrent;
using System.Collections.Immutable;
using L = Gpui.Layout;

namespace Gpui;

/// <summary>Identifies a node in the window's layout tree for the current frame.</summary>
public readonly record struct LayoutId(int Value);

public enum AvailableSpaceKind : byte
{
    Definite,
    MinContent,
    MaxContent,
}

/// <summary>Space offered to an element during layout.</summary>
public readonly record struct AvailableSpace(AvailableSpaceKind Kind, Pixels Value)
{
    public static AvailableSpace Definite(Pixels value) => new(AvailableSpaceKind.Definite, value);

    public static AvailableSpace MinContent => new(AvailableSpaceKind.MinContent, default);

    public static AvailableSpace MaxContent => new(AvailableSpaceKind.MaxContent, default);

    public static implicit operator AvailableSpace(Pixels value) => Definite(value);

    internal L.AvailableSpace ToLayout() => Kind switch
    {
        AvailableSpaceKind.Definite => L.AvailableSpace.Definite(Value.Value),
        AvailableSpaceKind.MinContent => L.AvailableSpace.MinContent,
        AvailableSpaceKind.MaxContent => L.AvailableSpace.MaxContent,
    };

    internal static AvailableSpace FromLayout(L.AvailableSpace space) => space.Kind switch
    {
        L.AvailableSpaceKind.Definite => Definite(new Pixels(space.Value)),
        L.AvailableSpaceKind.MinContent => MinContent,
        L.AvailableSpaceKind.MaxContent => MaxContent,
    };
}

/// <summary>Measures leaf content (text, images) during layout.</summary>
public interface IMeasurable
{
    Size<Pixels> Measure(SizeOf<Pixels?> knownDimensions, SizeOf<AvailableSpace> availableSpace, Window window, App cx);

    /// <summary>
    /// The distance from the top of the content measured last to its first baseline, such as that of the first line
    /// of text; flex items aligned with <c>ItemsBaseline</c> line up on it (Rust's <c>LeafMeasurement::first_baseline</c>).
    /// Null when the content has none.
    /// </summary>
    Pixels? FirstBaseline => null;

    /// <summary>
    /// How the measured size is fitted to the device-pixel layout tree. GPUI rounds it up to whole device pixels
    /// (<see cref="MeasuredSizeSnapping.DevicePixels"/>); port-only <see cref="MeasuredSizeSnapping.FractionalHeight"/> keeps
    /// the height fractional (CSS-like line boxes), and the element's bounds snap at their corners instead.
    /// </summary>
    MeasuredSizeSnapping MeasuredSizeSnapping => MeasuredSizeSnapping.DevicePixels;
}

/// <summary>How a measured leaf size enters layout (see <see cref="IMeasurable.MeasuredSizeSnapping"/>).</summary>
public enum MeasuredSizeSnapping : byte
{
    /// <summary>GPUI: rounded up to whole device pixels (<c>snap_measured_size_to_device_pixels</c>).</summary>
    DevicePixels,

    /// <summary>
    /// Port-only: the height is kept as measured, so fractional line boxes accumulate like CSS layout. The width
    /// still rounds up, so text laid out in its own snapped bounds never wraps its last word.
    /// </summary>
    FractionalHeight,

    /// <summary>Port-only: the width is kept as measured (the height rounds up).</summary>
    FractionalWidth,

    /// <summary>Port-only: both sides are kept as measured.</summary>
    Fractional,
}

/// <summary>
/// A measurable whose measurement is described by a key (Rust's <c>request_keyed_measure</c>): while the key equals
/// the one the element's layout node was last measured with, the sizes measured then still apply, so the node
/// isn't measured or laid out again.
/// </summary>
public interface IKeyedMeasurable : IMeasurable
{
    /// <summary>
    /// Compares this measurable with what the layout node kept from the one it held last frame, and records this
    /// one in its place. <paramref name="state"/> is null when the node had no keyed measure, and is otherwise
    /// whatever an earlier call stored there (possibly another type's). Return true when this measurable
    /// measures exactly as the recorded one did, after taking over its measurement.
    /// </summary>
    bool ReuseMeasurement(ref object? state, Window window);
}

/// <summary>
/// Converts element styles to layout styles and runs the layout tree. One per window. Like GPUI's
/// <c>TaffyLayoutEngine</c>, it keeps layout nodes from frame to frame: a request reuses the node the same
/// element requested last frame (identified by its element id path and its order among the requests under that
/// path), updating its style and children only when they changed, so the layout tree caches the layouts of
/// unchanged subtrees. Nodes no element requested are evicted at the end of the frame, except those of cached
/// views that replayed their output.
/// </summary>
public sealed class LayoutEngine
{
    private readonly L.LayoutTree _tree = new(256) { UseRounding = false };
    private NodeState[] _nodes = new NodeState[256];
    private readonly Dictionary<ulong, LayoutScope> _scopes = [];
    private readonly Stack<LayoutScope> _scopePool = new();
    private List<ulong> _touchedScopes = [];
    private List<ulong> _previousTouchedScopes = [];
    // Nodes no element requested last frame, detached: a request that misses reuses one before allocating, and
    // those still unused at the end of the frame are removed.
    private readonly List<L.NodeId> _freeNodes = [];
    private ulong _frame = 1;
    private float? _scaleFactor;
    private Window? _window;
    private App? _app;

    public int NodeCount => _tree.Count;

    /// <summary>How many times a leaf was measured, for tests.</summary>
    internal int MeasureCalls { get; private set; }

    /// <summary>
    /// Whether the measure call in progress is the leaf's final layout (Rust's <c>final_layout</c>):
    /// the size it is measured with is the size it gets, so its measurement is the one to paint.
    /// </summary>
    public bool IsFinalMeasure { get; private set; }

    /// <summary>The layout scopes requested or kept this frame, in order; cached views record their range.</summary>
    internal List<ulong> TouchedScopes => _touchedScopes;

    /// <summary>
    /// Drops every layout node kept from earlier frames, so the next frame builds its tree from scratch (Rust's
    /// <c>clear_layout_cache</c>).
    /// </summary>
    public void ClearLayoutCache()
    {
        _tree.Clear();
        Array.Clear(_nodes);
        foreach (LayoutScope scope in _scopes.Values)
        {
            scope.Nodes.Clear();
            _scopePool.Push(scope);
        }
        _scopes.Clear();
        _touchedScopes.Clear();
        _previousTouchedScopes.Clear();
        _freeNodes.Clear();
    }

    /// <summary>
    /// Starts a frame. Layout styles and measured sizes are in device pixels, so none of the kept layouts apply
    /// at another scale factor (Rust's <c>clear_if_scale_factor_changed</c>).
    /// </summary>
    internal void BeginFrame(float scaleFactor)
    {
        if (_scaleFactor is { } previous && previous != scaleFactor)
        {
            ClearLayoutCache();
        }
        _scaleFactor = scaleFactor;
    }

    /// <summary>
    /// Ends a frame (Rust's <c>evict_unrequested</c>): nodes freed last frame and still unused are removed, and
    /// nodes no element requested this frame are freed, unless their scope was kept by a reused cached view.
    /// </summary>
    internal void EndFrame()
    {
        foreach (L.NodeId id in _freeNodes)
        {
            _tree.Remove(id);
            _nodes[id.Index] = default;
        }
        _freeNodes.Clear();

        ulong frame = _frame;
        foreach (ulong hash in _previousTouchedScopes)
        {
            if (_scopes.TryGetValue(hash, out LayoutScope? scope) && scope.Frame != frame)
            {
                // Neither requested nor kept this frame.
                _freeNodes.AddRange(scope.Nodes);
                scope.Nodes.Clear();
                _scopes.Remove(hash);
                _scopePool.Push(scope);
            }
        }
        foreach (ulong hash in _touchedScopes)
        {
            LayoutScope scope = _scopes[hash];
            if (scope.Requested > 0 && scope.Requested < scope.Nodes.Count)
            {
                for (int i = scope.Requested; i < scope.Nodes.Count; i++)
                {
                    _freeNodes.Add(scope.Nodes[i]);
                }
                scope.Nodes.RemoveRange(scope.Requested, scope.Nodes.Count - scope.Requested);
            }
        }

        // Every node requested this frame had its children set to nodes also requested this frame, so a freed
        // node's parent is freed too (or it has none): clearing their children detaches all of them without
        // touching the live tree. Measures can hold on to anything, so they're dropped now.
        foreach (L.NodeId id in _freeNodes)
        {
            ref NodeState node = ref _nodes[id.Index];
            node.MeasureState = null;
            if (node.Adapter is { } adapter)
            {
                adapter.Target = null;
            }
            if (_tree.GetMeasure(id) is not null)
            {
                _tree.ReplaceMeasure(id, null);
            }
            if (!_tree.GetChildren(id).IsEmpty)
            {
                _tree.SetChildren(id, []);
            }
        }

        (_previousTouchedScopes, _touchedScopes) = (_touchedScopes, _previousTouchedScopes);
        _touchedScopes.Clear();
        _frame++;
    }

    /// <summary>
    /// Keeps the nodes of <paramref name="scopes"/> through this frame without requesting them: a cached view
    /// replaying its output keeps the layout nodes it requested when it rendered.
    /// </summary>
    internal void KeepScopes(List<ulong> scopes)
    {
        ulong frame = _frame;
        foreach (ulong hash in scopes)
        {
            if (_scopes.TryGetValue(hash, out LayoutScope? scope) && scope.Frame != frame)
            {
                scope.Frame = frame;
                scope.Requested = 0;
                _touchedScopes.Add(hash);
            }
        }
    }

    public LayoutId RequestLayout(ulong scope, in Style style, Pixels remSize, float scaleFactor, ReadOnlySpan<LayoutId> children)
    {
        L.NodeId id = AcquireNode(scope, style, remSize, scaleFactor, children);
        ref NodeState node = ref _nodes[id.Index];
        node.MeasureState = null;
        if (_tree.GetMeasure(id) is not null)
        {
            if (node.Adapter is { } adapter)
            {
                adapter.Target = null;
            }
            _tree.SetMeasure(id, null);
        }
        return new LayoutId(id.Index);
    }

    public LayoutId RequestMeasuredLayout(ulong scope, in Style style, Pixels remSize, float scaleFactor, IMeasurable measurable, Window window)
    {
        L.NodeId id = AcquireNode(scope, style, remSize, scaleFactor, []);
        ref NodeState node = ref _nodes[id.Index];
        MeasureAdapter adapter = node.Adapter ??= new MeasureAdapter(this);
        bool hadMeasure = ReferenceEquals(_tree.GetMeasure(id), adapter);
        if (!hadMeasure)
        {
            node.MeasureState = null;
        }
        // A measure that measures the same as the node's previous one keeps the sizes the tree cached from it;
        // any other invalidates them.
        bool reused;
        if (measurable is IKeyedMeasurable keyed)
        {
            reused = keyed.ReuseMeasurement(ref node.MeasureState, window) && hadMeasure;
        }
        else
        {
            // Rust's `request_measured_layout`: an unkeyed measure is measured every frame.
            node.MeasureState = null;
            reused = false;
        }
        adapter.Target = measurable;
        adapter.ScaleFactor = scaleFactor;
        if (!hadMeasure)
        {
            _tree.SetMeasure(id, adapter);
        }
        else if (!reused)
        {
            _tree.MarkDirty(id);
        }
        return new LayoutId(id.Index);
    }

    private L.NodeId AcquireNode(ulong scopeHash, in Style style, Pixels remSize, float scaleFactor, ReadOnlySpan<LayoutId> children)
    {
        // LayoutId and NodeId both wrap a node index.
        ReadOnlySpan<L.NodeId> childNodes = System.Runtime.InteropServices.MemoryMarshal.Cast<LayoutId, L.NodeId>(children);
        ulong frame = _frame;
        if (!_scopes.TryGetValue(scopeHash, out LayoutScope? scope))
        {
            scope = _scopePool.Count > 0 ? _scopePool.Pop() : new LayoutScope();
            scope.Frame = 0;
            _scopes.Add(scopeHash, scope);
        }
        if (scope.Frame != frame)
        {
            scope.Frame = frame;
            scope.Requested = 0;
            _touchedScopes.Add(scopeHash);
        }
        int ordinal = scope.Requested++;
        L.NodeId id;
        if (ordinal < scope.Nodes.Count)
        {
            id = scope.Nodes[ordinal];
            ref NodeState node = ref _nodes[id.Index];
            System.Diagnostics.Debug.Assert(node.Frame != frame, "layout node requested twice in one frame");
            if (!node.Key.Matches(style, remSize, scaleFactor))
            {
                node.Key = new LayoutStyleKey(style, remSize, scaleFactor);
                L.LayoutStyle layoutStyle = ToLayoutStyle(style, new Units(remSize, scaleFactor));
                if (!_tree.GetStyle(id).Equals(layoutStyle))
                {
                    _tree.SetStyle(id, layoutStyle);
                }
            }
            if (!_tree.GetChildren(id).SequenceEqual(childNodes))
            {
                _tree.SetChildren(id, childNodes);
            }
        }
        else
        {
            L.LayoutStyle layoutStyle = ToLayoutStyle(style, new Units(remSize, scaleFactor));
            if (_freeNodes.Count > 0)
            {
                id = _freeNodes[^1];
                _freeNodes.RemoveAt(_freeNodes.Count - 1);
                _tree.SetStyle(id, layoutStyle);
            }
            else
            {
                id = _tree.NewLeaf(layoutStyle);
                if (id.Index >= _nodes.Length)
                {
                    Array.Resize(ref _nodes, Math.Max(_nodes.Length * 2, id.Index + 1));
                }
            }
            _nodes[id.Index].Key = new LayoutStyleKey(style, remSize, scaleFactor);
            if (!childNodes.IsEmpty)
            {
                // Detaches the children from the parents they had last frame.
                _tree.SetChildren(id, childNodes);
            }
            scope.Nodes.Add(id);
        }
        _nodes[id.Index].Frame = frame;
        return id;
    }

    public void ComputeLayout(LayoutId root, SizeOf<AvailableSpace> availableSpace, Window window, App app)
    {
        var rootNode = new L.NodeId(root.Value);
        // A node laid out as a root may still be attached to a parent from an earlier frame that no element
        // requested in this one; its layout must not be relative to that parent.
        if (_tree.GetParent(rootNode) is { } parent && _nodes[parent.Index].Frame != _frame)
        {
            _tree.RemoveChild(parent, rootNode);
        }
        _window = window;
        _app = app;
        try
        {
            // Like Rust's taffy integration, layout runs in device pixels.
            float scale = window.ScaleFactor;
            _tree.ComputeLayout(rootNode, new L.Size<L.AvailableSpace>(ToDevice(availableSpace.Width, scale), ToDevice(availableSpace.Height, scale)));
        }
        finally
        {
            _window = null;
            _app = null;
        }
    }
    private static L.AvailableSpace ToDevice(AvailableSpace space, float scale) => space.Kind switch
    {
        AvailableSpaceKind.Definite => L.AvailableSpace.Definite(space.Value.Value * scale),
        AvailableSpaceKind.MinContent => L.AvailableSpace.MinContent,
        AvailableSpaceKind.MaxContent => L.AvailableSpace.MaxContent,
    };

    /// <summary>
    /// Bounds relative to the layout root (the window, or the root passed to compute), with their
    /// corners snapped to device pixels like Rust's <c>LayoutEngine::layout_bounds</c>: the unsnapped
    /// absolute origin and far corner are each rounded half toward zero.
    /// </summary>
    public Bounds<Pixels> LayoutBounds(LayoutId id, float scaleFactor)
    {
        (float x, float y, float width, float height) = OuterLayout(id);
        float left = RoundHalfTowardZero(x), top = RoundHalfTowardZero(y);
        float right = RoundHalfTowardZero(x + width), bottom = RoundHalfTowardZero(y + height);
        return new Bounds<Pixels>(new Point<Pixels>(left / scaleFactor, top / scaleFactor), new Size<Pixels>((right - left) / scaleFactor, (bottom - top) / scaleFactor));
    }

    /// <summary>Port-only: the node's border-box origin without device-pixel snapping, in logical pixels.</summary>
    public Point<Pixels> UnsnappedOrigin(LayoutId id, float scaleFactor)
    {
        (float x, float y, _, _) = OuterLayout(id);
        return new Point<Pixels>(x / scaleFactor, y / scaleFactor);
    }

    /// <summary>The node's padding, each edge snapped like its bounds (Rust's <c>LayoutEngine::snapped_padding</c>).</summary>
    public Edges<Pixels> Padding(LayoutId id, float scaleFactor)
    {
        (float x, float y, float width, float height) = OuterLayout(id);
        L.Rect<float> padding = _tree.GetLayout(new L.NodeId(id.Value)).Padding;
        float farX = x + width, farY = y + height;
        float Span(float start, float end) => (RoundHalfTowardZero(end) - RoundHalfTowardZero(start)) / scaleFactor;
        return new Edges<Pixels>(Span(y, y + padding.Top), Span(farX - padding.Right, farX), Span(farY - padding.Bottom, farY), Span(x, x + padding.Left));
    }

    /// <summary>Rounds a logical coordinate to a device pixel, half toward zero (Rust's <c>round_to_device_pixel</c>), in logical pixels.</summary>
    internal static float Snap(float value, float scaleFactor) => RoundHalfTowardZero(value * scaleFactor) / scaleFactor;

    internal static float RoundHalfTowardZero(float value) => MathF.CopySign(MathF.Ceiling(MathF.Abs(value) - 0.5f), value);

    /// <summary>The node's unsnapped border box in device pixels, relative to its layout root.</summary>
    private (float X, float Y, float Width, float Height) OuterLayout(LayoutId id)
    {
        var node = new L.NodeId(id.Value);
        ref readonly L.NodeLayout layout = ref _tree.GetLayout(node);
        float x = layout.Location.X;
        float y = layout.Location.Y;
        L.NodeId? parent = _tree.GetParent(node);
        while (parent is { } p)
        {
            ref readonly L.NodeLayout parentLayout = ref _tree.GetLayout(p);
            x += parentLayout.Location.X;
            y += parentLayout.Location.Y;
            parent = _tree.GetParent(p);
        }
        return (x, y, layout.Size.Width, layout.Size.Height);
    }

    /// <summary>What the engine keeps for a layout node from frame to frame (Rust's <c>CachedNode</c> and the node's context).</summary>
    private struct NodeState
    {
        /// <summary>What the node's layout style was converted from, compared before converting again.</summary>
        public LayoutStyleKey Key;

        /// <summary>The last frame the node was requested in.</summary>
        public ulong Frame;

        /// <summary>The node's measure adapter, kept so a measured node allocates once.</summary>
        public MeasureAdapter? Adapter;

        /// <summary>What a keyed measurable recorded (<see cref="IKeyedMeasurable.ReuseMeasurement"/>).</summary>
        public object? MeasureState;
    }

    /// <summary>
    /// The fields of a <see cref="Style"/> that affect layout, and what their lengths are resolved against (Rust's
    /// <c>LayoutStyle</c>). <see cref="ToLayoutStyle"/> reads only these, so a field can't affect layout without
    /// being compared.
    /// </summary>
    private readonly struct LayoutStyleKey(in Style style, Pixels remSize, float scaleFactor)
    {
        private readonly Pixels _remSize = remSize;
        private readonly float _scaleFactor = scaleFactor;
        private readonly Display _display = style.Display;
        private readonly PointOf<Overflow> _overflow = style.Overflow;
        private readonly AbsoluteLength _scrollbarWidth = style.ScrollbarWidth;
        private readonly Position _position = style.Position;
        private readonly Edges<Length> _inset = style.Inset;
        private readonly SizeOf<Length> _size = style.Size;
        private readonly SizeOf<Length> _minSize = style.MinSize;
        private readonly SizeOf<Length> _maxSize = style.MaxSize;
        private readonly float? _aspectRatio = style.AspectRatio;
        private readonly AspectRatioTransfer _aspectRatioTransfer = style.AspectRatioTransfer;
        private readonly Edges<Length> _margin = style.Margin;
        private readonly Edges<DefiniteLength> _padding = style.Padding;
        private readonly Edges<AbsoluteLength> _borderWidths = style.BorderWidths;
        private readonly AlignItems? _alignItems = style.AlignItems;
        private readonly AlignItems? _alignSelf = style.AlignSelf;
        private readonly AlignContent? _alignContent = style.AlignContent;
        private readonly AlignContent? _justifyContent = style.JustifyContent;
        private readonly SizeOf<DefiniteLength> _gap = style.Gap;
        private readonly FlexDirection _flexDirection = style.FlexDirection;
        private readonly FlexWrap _flexWrap = style.FlexWrap;
        private readonly Length _flexBasis = style.FlexBasis;
        private readonly float _flexGrow = style.FlexGrow;
        private readonly float _flexShrink = style.FlexShrink;
        private readonly GridTemplate? _gridRows = style.GridRows;
        private readonly GridTemplate? _gridCols = style.GridCols;
        private readonly GridLocation? _gridLocation = style.GridLocation;
        private readonly GridTrackList? _gridTemplateColumns = style.GridTemplateColumns;
        private readonly GridTrackList? _gridTemplateRows = style.GridTemplateRows;
        private readonly GridTrackList? _gridAutoColumns = style.GridAutoColumns;
        private readonly GridTrackList? _gridAutoRows = style.GridAutoRows;
        private readonly GridAutoFlow? _gridAutoFlow = style.GridAutoFlow;
        private readonly AlignItems? _justifyItems = style.JustifyItems;
        private readonly AlignItems? _justifySelf = style.JustifySelf;
        private readonly bool _valid = true;

        public bool Matches(in Style style, Pixels remSize, float scaleFactor) =>
            _valid
            && _remSize == remSize
            && _scaleFactor.Equals(scaleFactor)
            && _display == style.Display
            && _overflow == style.Overflow
            && _scrollbarWidth == style.ScrollbarWidth
            && _position == style.Position
            && _inset == style.Inset
            && _size == style.Size
            && _minSize == style.MinSize
            && _maxSize == style.MaxSize
            && Nullable.Equals(_aspectRatio, style.AspectRatio)
            && _aspectRatioTransfer == style.AspectRatioTransfer
            && _margin == style.Margin
            && _padding == style.Padding
            && _borderWidths == style.BorderWidths
            && _alignItems == style.AlignItems
            && _alignSelf == style.AlignSelf
            && _alignContent == style.AlignContent
            && _justifyContent == style.JustifyContent
            && _gap == style.Gap
            && _flexDirection == style.FlexDirection
            && _flexWrap == style.FlexWrap
            && _flexBasis == style.FlexBasis
            && _flexGrow.Equals(style.FlexGrow)
            && _flexShrink.Equals(style.FlexShrink)
            && _gridRows == style.GridRows
            && _gridCols == style.GridCols
            && _gridLocation == style.GridLocation
            && Equals(_gridTemplateColumns, style.GridTemplateColumns)
            && Equals(_gridTemplateRows, style.GridTemplateRows)
            && Equals(_gridAutoColumns, style.GridAutoColumns)
            && Equals(_gridAutoRows, style.GridAutoRows)
            && _gridAutoFlow == style.GridAutoFlow
            && _justifyItems == style.JustifyItems
            && _justifySelf == style.JustifySelf;
    }

    /// <summary>Layout nodes requested under one element id path, in request order (Rust's <c>LayoutScope</c>).</summary>
    private sealed class LayoutScope
    {
        /// <summary>How many of <see cref="Nodes"/> were requested in <see cref="Frame"/>.</summary>
        public int Requested;
        public ulong Frame;
        public readonly List<L.NodeId> Nodes = [];
    }

    private sealed class MeasureAdapter(LayoutEngine engine) : L.ILayoutMeasure
    {
        public IMeasurable? Target;
        public float ScaleFactor = 1;

        public L.LeafMeasurement MeasureLeaf(L.Size<float?> knownDimensions, L.Size<L.AvailableSpace> availableSpace, L.LeafMeasureMode mode)
        {
            engine.IsFinalMeasure = mode == L.LeafMeasureMode.PerformLayout;
            engine.MeasureCalls++;
            try
            {
                L.Size<float> size = Measure(knownDimensions, availableSpace);
                // Rust: round_to_device_pixel(baseline); the tree adds the node's top padding and border.
                float? baseline = Target?.FirstBaseline is { } first ? RoundHalfTowardZero(first.Value * ScaleFactor) : null;
                return new L.LeafMeasurement(size, baseline);
            }
            finally
            {
                engine.IsFinalMeasure = false;
            }
        }

        public L.Size<float> Measure(L.Size<float?> knownDimensions, L.Size<L.AvailableSpace> availableSpace)
        {
            if (Target is null || engine._window is null || engine._app is null)
            {
                return new L.Size<float>(knownDimensions.Width ?? 0, knownDimensions.Height ?? 0);
            }
            // The tree is in device pixels and the element measures in logical pixels (Rust's
            // `logical_measurement_limit` and `snap_measured_size_to_device_pixels`).
            float scale = ScaleFactor;
            Size<Pixels> size = Target.Measure(
                new SizeOf<Pixels?>(knownDimensions.Width is { } w ? LogicalLimit(w, scale) : null, knownDimensions.Height is { } h ? LogicalLimit(h, scale) : null),
                new SizeOf<AvailableSpace>(ToLogical(availableSpace.Width, scale), ToLogical(availableSpace.Height, scale)),
                engine._window,
                engine._app);
            return Target.MeasuredSizeSnapping switch
            {
                MeasuredSizeSnapping.DevicePixels => new L.Size<float>(knownDimensions.Width ?? SnapMeasured(size.Width.Value, scale), knownDimensions.Height ?? SnapMeasured(size.Height.Value, scale)),
                MeasuredSizeSnapping.FractionalHeight => new L.Size<float>(knownDimensions.Width ?? SnapMeasured(size.Width.Value, scale), knownDimensions.Height ?? (MathF.Max(size.Height.Value, 0) * scale)),
                MeasuredSizeSnapping.FractionalWidth => new L.Size<float>(knownDimensions.Width ?? (MathF.Max(size.Width.Value, 0) * scale), knownDimensions.Height ?? SnapMeasured(size.Height.Value, scale)),
                MeasuredSizeSnapping.Fractional => new L.Size<float>(knownDimensions.Width ?? (MathF.Max(size.Width.Value, 0) * scale), knownDimensions.Height ?? (MathF.Max(size.Height.Value, 0) * scale)),
            };
        }

        private static AvailableSpace ToLogical(L.AvailableSpace space, float scale) => space.Kind switch
        {
            L.AvailableSpaceKind.Definite => AvailableSpace.Definite(LogicalLimit(space.Value, scale)),
            L.AvailableSpaceKind.MinContent => AvailableSpace.MinContent,
            L.AvailableSpaceKind.MaxContent => AvailableSpace.MaxContent,
        };

        // A leaf given the device pixels it requested must still fit, although division can round
        // down (36 / 1.2 = 29.999998) even though 30 * 1.2 rounds to 36.
        private static Pixels LogicalLimit(float device, float scale)
        {
            float logical = device / scale;
            float next = MathF.BitIncrement(logical);
            return new Pixels(next * scale == device ? next : logical);
        }

        // A measured size takes whole device pixels, without requesting another one when the
        // multiplication rounds up (27 / 1.2 * 1.2 = 27.000002).
        private static float SnapMeasured(float logical, float scale)
        {
            logical = MathF.Max(logical, 0);
            float device = logical * scale;
            float floor = MathF.Floor(device);
            return floor / scale == logical ? floor : MathF.Ceiling(device);
        }
    }

    internal static L.LayoutStyle ToLayoutStyle(in Style style, Units units)
    {
        var s = L.LayoutStyle.Default;
        s.Display = style.Display switch
        {
            Display.Block => L.Display.Block,
            Display.Flex => L.Display.Flex,
            Display.Grid => L.Display.Grid,
            Display.None => L.Display.None,
        };
        s.Overflow = new L.Point<L.Overflow>(ToOverflow(style.Overflow.X), ToOverflow(style.Overflow.Y));
        s.ScrollbarWidth = units.Device(style.ScrollbarWidth);
        s.Position = style.Position switch
        {
            Position.Relative or Position.Sticky => L.Position.Relative,
            Position.Absolute => L.Position.Absolute,
        };
        // A sticky box's insets apply at paint time (Div.StickyOffset), not as relative offsets.
        if (style.Position != Position.Sticky)
        {
            s.Inset = new L.Rect<L.LengthPercentageAuto>(ToLpa(style.Inset.Left, units), ToLpa(style.Inset.Right, units), ToLpa(style.Inset.Top, units), ToLpa(style.Inset.Bottom, units));
        }
        s.Size = new L.Size<L.Dimension>(ToDimension(style.Size.Width, units), ToDimension(style.Size.Height, units));
        s.MinSize = new L.Size<L.Dimension>(ToDimension(style.MinSize.Width, units), ToDimension(style.MinSize.Height, units));
        s.MaxSize = new L.Size<L.Dimension>(ToDimension(style.MaxSize.Width, units), ToDimension(style.MaxSize.Height, units));
        s.AspectRatio = style.AspectRatio;
        s.AspectRatioTransfer = style.AspectRatioTransfer switch
        {
            AspectRatioTransfer.DefiniteSizes => L.AspectRatioTransfer.DefiniteSizes,
            AspectRatioTransfer.AnySize => L.AspectRatioTransfer.AnySize,
        };
        s.Margin = new L.Rect<L.LengthPercentageAuto>(ToLpa(style.Margin.Left, units), ToLpa(style.Margin.Right, units), ToLpa(style.Margin.Top, units), ToLpa(style.Margin.Bottom, units));
        s.Padding = new L.Rect<L.LengthPercentage>(ToLp(style.Padding.Left, units), ToLp(style.Padding.Right, units), ToLp(style.Padding.Top, units), ToLp(style.Padding.Bottom, units));
        s.Border = new L.Rect<L.LengthPercentage>(
            L.LengthPercentage.Length(units.DeviceStroke(style.BorderWidths.Left)),
            L.LengthPercentage.Length(units.DeviceStroke(style.BorderWidths.Right)),
            L.LengthPercentage.Length(units.DeviceStroke(style.BorderWidths.Top)),
            L.LengthPercentage.Length(units.DeviceStroke(style.BorderWidths.Bottom)));
        s.AlignItems = style.AlignItems is { } ai ? ToAlignItems(ai) : null;
        s.AlignSelf = style.AlignSelf is { } aself ? (L.AlignSelf)(byte)ToAlignItems(aself) : null;
        s.AlignContent = style.AlignContent is { } ac ? ToAlignContent(ac) : null;
        s.JustifyContent = style.JustifyContent is { } jc ? (L.JustifyContent)(byte)ToAlignContent(jc) : null;
        s.Gap = new L.Size<L.LengthPercentage>(ToLp(style.Gap.Width, units), ToLp(style.Gap.Height, units));
        s.FlexDirection = style.FlexDirection switch
        {
            FlexDirection.Row => L.FlexDirection.Row,
            FlexDirection.Column => L.FlexDirection.Column,
            FlexDirection.RowReverse => L.FlexDirection.RowReverse,
            FlexDirection.ColumnReverse => L.FlexDirection.ColumnReverse,
        };
        s.FlexWrap = style.FlexWrap switch
        {
            FlexWrap.NoWrap => L.FlexWrap.NoWrap,
            FlexWrap.Wrap => L.FlexWrap.Wrap,
            FlexWrap.WrapReverse => L.FlexWrap.WrapReverse,
        };
        s.FlexBasis = ToDimension(style.FlexBasis, units);
        s.FlexGrow = style.FlexGrow;
        s.FlexShrink = style.FlexShrink;
        s.GridTemplateRows = style.GridTemplateRows is { } rows ? ToTrackTemplate(rows, units) : ToGridTemplate(style.GridRows);
        s.GridTemplateColumns = style.GridTemplateColumns is { } columns ? ToTrackTemplate(columns, units) : ToGridTemplate(style.GridCols);
        if (style.GridAutoRows is { } autoRows)
        {
            s.GridAutoRows = ToAutoTracks(autoRows, units);
        }
        if (style.GridAutoColumns is { } autoColumns)
        {
            s.GridAutoColumns = ToAutoTracks(autoColumns, units);
        }
        if (style.GridAutoFlow is { } flow)
        {
            s.GridAutoFlow = flow switch
            {
                GridAutoFlow.Row => L.GridAutoFlow.Row,
                GridAutoFlow.Column => L.GridAutoFlow.Column,
                GridAutoFlow.RowDense => L.GridAutoFlow.RowDense,
                GridAutoFlow.ColumnDense => L.GridAutoFlow.ColumnDense,
            };
        }
        s.JustifyItems = style.JustifyItems is { } ji ? ToAlignItems(ji) : null;
        s.JustifySelf = style.JustifySelf is { } js ? (L.AlignSelf)(byte)ToAlignItems(js) : null;
        if (style.GridLocation is { } location)
        {
            s.GridRow = new L.Line<L.GridPlacement>(ToGridPlacement(location.Row.Start), ToGridPlacement(location.Row.End));
            s.GridColumn = new L.Line<L.GridPlacement>(ToGridPlacement(location.Column.Start), ToGridPlacement(location.Column.End));
        }

        return s;
    }

    // Track lists are immutable, so each distinct template is built once and shared by every node and frame.
    private static readonly ConcurrentDictionary<GridTemplate, ImmutableArray<L.GridTemplateComponent>> s_gridTemplates = new();

    private static ImmutableArray<L.GridTemplateComponent> ToGridTemplate(GridTemplate? template) =>
        template is { } t ? s_gridTemplates.GetOrAdd(t, static t => [BuildGridTemplate(t)]) : default;

    private static L.GridTemplateComponent BuildGridTemplate(GridTemplate template)
    {
        var track = template.MinSize switch
        {
            // grid-template-*: repeat(<number>, minmax(0, 1fr));
            GridTemplateMinSize.Zero => L.TrackSizingFunction.MinMax(L.MinTrackSizingFunction.Length(0f), L.MaxTrackSizingFunction.Fr(1f)),
            // grid-template-*: repeat(<number>, minmax(min-content, 1fr));
            GridTemplateMinSize.MinContent => L.TrackSizingFunction.MinMax(L.MinTrackSizingFunction.MinContent, L.MaxTrackSizingFunction.Fr(1f)),
            // grid-template-*: repeat(<number>, minmax(0, max-content))
            GridTemplateMinSize.MaxContent => L.TrackSizingFunction.MinMax(L.MinTrackSizingFunction.Length(0f), L.MaxTrackSizingFunction.MaxContent),
        };
        return L.GridTemplateComponent.Repeat(L.RepetitionCount.Count(template.Repeat), track);
    }

    // Port-only track lists: converted once per list, rem size and scale factor (cached on the list).
    private static ImmutableArray<L.GridTemplateComponent> ToTrackTemplate(GridTrackList list, Units units) =>
        list.GetConverted(new GridTrackList.ConversionKey(units.RemSize.Value, units.ScaleFactor, AutoTracks: false), s_convertTemplate);

    private static ImmutableArray<L.TrackSizingFunction> ToAutoTracks(GridTrackList list, Units units) =>
        list.GetConverted(new GridTrackList.ConversionKey(units.RemSize.Value, units.ScaleFactor, AutoTracks: true), s_convertAutoTracks);

    private static readonly Func<GridTrackList, GridTrackList.ConversionKey, ImmutableArray<L.GridTemplateComponent>> s_convertTemplate =
        static (list, key) =>
        {
            var units = new Units(new Pixels(key.RemSize), key.ScaleFactor);
            var builder = ImmutableArray.CreateBuilder<L.GridTemplateComponent>(list.Entries.Length);
            foreach (GridTrackEntry entry in list.Entries.AsSpan())
            {
                if (entry.Repetition is { } repetition)
                {
                    var tracks = ImmutableArray.CreateBuilder<L.TrackSizingFunction>(entry.RepeatedTracks.Length);
                    foreach (GridTrack track in entry.RepeatedTracks.AsSpan())
                    {
                        tracks.Add(ToTrack(track, units));
                    }
                    L.RepetitionCount count = repetition.Kind switch
                    {
                        GridRepetitionKind.Count => L.RepetitionCount.Count(repetition.Count),
                        GridRepetitionKind.AutoFill => L.RepetitionCount.AutoFill,
                        GridRepetitionKind.AutoFit => L.RepetitionCount.AutoFit,
                    };
                    builder.Add(L.GridTemplateComponent.Repeat(count, tracks.MoveToImmutable()));
                }
                else
                {
                    builder.Add(L.GridTemplateComponent.Track(ToTrack(entry.Track, units)));
                }
            }
            return builder.MoveToImmutable();
        };

    private static readonly Func<GridTrackList, GridTrackList.ConversionKey, ImmutableArray<L.TrackSizingFunction>> s_convertAutoTracks =
        static (list, key) =>
        {
            var units = new Units(new Pixels(key.RemSize), key.ScaleFactor);
            var builder = ImmutableArray.CreateBuilder<L.TrackSizingFunction>();
            foreach (GridTrackEntry entry in list.Entries.AsSpan())
            {
                if (entry.Repetition is { } repetition)
                {
                    if (repetition.Kind != GridRepetitionKind.Count)
                    {
                        throw new InvalidOperationException("grid-auto-rows/columns can't use auto-fill or auto-fit");
                    }
                    for (int i = 0; i < repetition.Count; i++)
                    {
                        foreach (GridTrack track in entry.RepeatedTracks.AsSpan())
                        {
                            builder.Add(ToTrack(track, units));
                        }
                    }
                }
                else
                {
                    builder.Add(ToTrack(entry.Track, units));
                }
            }
            return builder.ToImmutable();
        };

    private static L.TrackSizingFunction ToTrack(GridTrack track, Units units) =>
        L.TrackSizingFunction.MinMax(ToMinBreadth(track.Min, units), ToMaxBreadth(track.Max, units));

    private static L.MinTrackSizingFunction ToMinBreadth(GridTrackBreadth breadth, Units units) => breadth.Kind switch
    {
        GridTrackBreadthKind.Auto => L.MinTrackSizingFunction.Auto,
        GridTrackBreadthKind.Definite => ToLp(breadth.Length, units),
        GridTrackBreadthKind.MinContent => L.MinTrackSizingFunction.MinContent,
        GridTrackBreadthKind.MaxContent => L.MinTrackSizingFunction.MaxContent,
        GridTrackBreadthKind.Fr or GridTrackBreadthKind.FitContent => throw new InvalidOperationException("invalid track minimum"),
    };

    private static L.MaxTrackSizingFunction ToMaxBreadth(GridTrackBreadth breadth, Units units) => breadth.Kind switch
    {
        GridTrackBreadthKind.Auto => L.MaxTrackSizingFunction.Auto,
        GridTrackBreadthKind.Definite => ToLp(breadth.Length, units),
        GridTrackBreadthKind.MinContent => L.MaxTrackSizingFunction.MinContent,
        GridTrackBreadthKind.MaxContent => L.MaxTrackSizingFunction.MaxContent,
        GridTrackBreadthKind.Fr => L.MaxTrackSizingFunction.Fr(breadth.Flex),
        GridTrackBreadthKind.FitContent => L.MaxTrackSizingFunction.FitContent(ToLp(breadth.Length, units)),
    };

    private static L.GridPlacement ToGridPlacement(GridPlacement placement) => placement.Kind switch
    {
        GridPlacementKind.Line => L.GridPlacement.Line(placement.Value),
        GridPlacementKind.Span => L.GridPlacement.Span((ushort)placement.Value),
        GridPlacementKind.Auto => L.GridPlacement.Auto,
    };

    private static L.Overflow ToOverflow(Overflow overflow) => overflow switch
    {
        Overflow.Visible => L.Overflow.Visible,
        Overflow.Clip => L.Overflow.Clip,
        Overflow.Hidden => L.Overflow.Hidden,
        Overflow.Scroll => L.Overflow.Scroll,
    };

    private static L.AlignItems ToAlignItems(AlignItems value) => value switch
    {
        AlignItems.Start => L.AlignItems.Start,
        AlignItems.End => L.AlignItems.End,
        AlignItems.FlexStart => L.AlignItems.FlexStart,
        AlignItems.FlexEnd => L.AlignItems.FlexEnd,
        AlignItems.Center => L.AlignItems.Center,
        AlignItems.Baseline => L.AlignItems.Baseline,
        AlignItems.Stretch => L.AlignItems.Stretch,
    };

    private static L.AlignContent ToAlignContent(AlignContent value) => value switch
    {
        AlignContent.Start => L.AlignContent.Start,
        AlignContent.End => L.AlignContent.End,
        AlignContent.FlexStart => L.AlignContent.FlexStart,
        AlignContent.FlexEnd => L.AlignContent.FlexEnd,
        AlignContent.Center => L.AlignContent.Center,
        AlignContent.Stretch => L.AlignContent.Stretch,
        AlignContent.SpaceBetween => L.AlignContent.SpaceBetween,
        AlignContent.SpaceEvenly => L.AlignContent.SpaceEvenly,
        AlignContent.SpaceAround => L.AlignContent.SpaceAround,
    };

    private static L.Dimension ToDimension(Length length, Units units) => length.Kind switch
    {
        LengthKind.Auto => L.Dimension.Auto,
        LengthKind.Definite => length.Definite.Kind switch
        {
            DefiniteLengthKind.Absolute => L.Dimension.Length(units.Device(length.Definite.Absolute)),
            DefiniteLengthKind.Fraction => L.Dimension.Percent(length.Definite.FractionValue),
            DefiniteLengthKind.Calc => L.Dimension.Calc(length.Definite.FractionValue, units.Device(length.Definite.Absolute)),
        },
    };

    private static L.LengthPercentageAuto ToLpa(Length length, Units units) => length.Kind switch
    {
        LengthKind.Auto => L.LengthPercentageAuto.Auto,
        LengthKind.Definite => length.Definite.Kind switch
        {
            DefiniteLengthKind.Absolute => L.LengthPercentageAuto.Length(units.Device(length.Definite.Absolute)),
            DefiniteLengthKind.Fraction => L.LengthPercentageAuto.Percent(length.Definite.FractionValue),
            DefiniteLengthKind.Calc => L.LengthPercentageAuto.Calc(length.Definite.FractionValue, units.Device(length.Definite.Absolute)),
        },
    };

    private static L.LengthPercentage ToLp(DefiniteLength length, Units units) => length.Kind switch
    {
        DefiniteLengthKind.Absolute => L.LengthPercentage.Length(units.Device(length.Absolute)),
        DefiniteLengthKind.Fraction => L.LengthPercentage.Percent(length.FractionValue),
        DefiniteLengthKind.Calc => L.LengthPercentage.Calc(length.FractionValue, units.Device(length.Absolute)),
    };

    /// <summary>
    /// Converts authored lengths to device pixels before layout, rounding each to a whole device
    /// pixel (Rust's pre-layout metric snapping in <c>to_taffy</c>).
    /// </summary>
    internal readonly record struct Units(Pixels RemSize, float ScaleFactor)
    {
        public float Device(AbsoluteLength length) => RoundHalfTowardZero(length.ToPixels(RemSize).Value * ScaleFactor);

        /// <summary>Like <see cref="Device"/>, but a non-zero width keeps at least one device pixel (<c>round_stroke_to_device_pixel</c>).</summary>
        public float DeviceStroke(AbsoluteLength length)
        {
            float logical = length.ToPixels(RemSize).Value;
            return logical == 0 ? 0 : MathF.Max(RoundHalfTowardZero(MathF.Max(logical, 0) * ScaleFactor), 1);
        }
    }
}
