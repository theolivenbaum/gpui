using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace Gpui.Platform.Windows.Accessibility;

/// <summary>
/// One window's UI Automation provider (what <c>accesskit_windows::Adapter</c> is to Rust GPUI): a fragment root for
/// the window and a fragment per accessibility node, served from an <see cref="A11yMirror"/> of the window's tree.
/// </summary>
/// <remarks>
/// <para>Lazy like AccessKit: nothing happens until a client sends <c>WM_GETOBJECT</c> for <c>UiaRootObjectId</c>. That
/// first request activates the window's tree (<see cref="A11yCallbacks.Activation"/>, which only queues a redraw) and
/// answers with the root; the next frame's full tree follows through <see cref="Update"/>.</para>
/// <para>Threading: UI Automation calls providers on its own threads. Every provider method reads the mirror under
/// <see cref="Gate"/>, and actions go to <see cref="A11yCallbacks.Action"/>, which queues them for the foreground
/// thread. Tree updates arrive on the foreground thread; their events are raised after the lock is released, since
/// raising can call back into the providers (or send a nested <c>WM_GETOBJECT</c>).</para>
/// </remarks>
[SupportedOSPlatform("windows")]
internal sealed unsafe class UiaAdapter : IDisposable
{
    public const uint WM_GETOBJECT = 0x003D;

    private readonly nint _hwnd;
    private readonly A11yCallbacks _callbacks;
    private readonly bool _drawsOwnTitlebar;
    private readonly A11yMirror _mirror = new();
    private readonly Dictionary<A11yNodeId, UiaNode> _providers = [];
    private readonly List<A11yChange> _changes = [];
    private readonly List<UiaEvent> _planned = [];
    private readonly List<(UiaNode Provider, UiaEvent Event)> _raising = [];
    private bool _active;
    private bool _closed;
    private volatile bool _windowFocused;

    public UiaAdapter(nint hwnd, A11yCallbacks callbacks, bool drawsOwnTitlebar, bool windowFocused)
    {
        _hwnd = hwnd;
        _callbacks = callbacks;
        _drawsOwnTitlebar = drawsOwnTitlebar;
        _windowFocused = windowFocused;
    }

    /// <summary>Guards the mirror and the provider cache.</summary>
    internal object Gate { get; } = new();

    internal A11yMirror Mirror => _mirror;

    internal bool WindowFocused => _windowFocused;

    internal bool IsClosed => _closed;

    /// <summary>
    /// Answers <c>WM_GETOBJECT</c> (from the window procedure). Returns false for object ids that aren't UI Automation's,
    /// which go to <c>DefWindowProc</c>.
    /// </summary>
    public bool HandleGetObject(nuint wParam, nint lParam, out nint result)
    {
        result = 0;
        switch (UiaMapping.ClassifyGetObject(lParam, _drawsOwnTitlebar))
        {
            case GetObjectTarget.HiddenTitlebar:
                result = Uia.E_NOINTERFACE;
                return true;
            case GetObjectTarget.Other:
                return false;
            case GetObjectTarget.UiaRoot:
                break;
        }
        UiaNode root;
        lock (Gate)
        {
            if (_closed)
            {
                return false;
            }
            if (!_active)
            {
                _active = true;
                // The window's callback only flips a flag and queues a redraw: no App state changes here.
                _mirror.Apply(_callbacks.Activation());
            }
            root = ProviderLocked(A11yNodeId.Root);
        }
        // Outside the lock: UiaReturnRawElementProvider may send a nested WM_GETOBJECT.
        void* simple = ComInterfaceMarshaller<IRawElementProviderSimple>.ConvertToUnmanaged(root);
        try
        {
            result = UiaCore.UiaReturnRawElementProvider(_hwnd, wParam, lParam, (nint)simple);
        }
        finally
        {
            ComInterfaceMarshaller<IRawElementProviderSimple>.Free(simple);
        }
        return true;
    }

    /// <summary>Mirrors a tree update and raises its events (foreground thread, from <see cref="IPlatformWindow.A11yTreeUpdate"/>).</summary>
    public void Update(A11yTreeUpdate update)
    {
        lock (Gate)
        {
            if (!_active || _closed)
            {
                return;
            }
            _changes.Clear();
            _mirror.Apply(update, _changes);
            foreach (A11yChange change in _changes)
            {
                if (change.Kind == A11yChangeKind.Removed)
                {
                    // Its provider now reports UIA_E_ELEMENTNOTAVAILABLE; a node with the same id later gets a new one.
                    _providers.Remove(change.Node);
                }
            }
            _planned.Clear();
            UiaMapping.PlanEvents(_mirror, _changes, _windowFocused, _planned);
            QueueLocked();
        }
        Raise();
    }

    /// <summary>The window gained or lost keyboard focus (<c>WM_SETFOCUS</c>/<c>WM_KILLFOCUS</c>): gaining it reports the focused node.</summary>
    public void SetWindowFocused(bool focused)
    {
        _windowFocused = focused;
        if (!focused)
        {
            return;
        }
        lock (Gate)
        {
            if (!_active || _closed || !_mirror.HasTree)
            {
                return;
            }
            _planned.Clear();
            _planned.Add(new UiaEvent(UiaEventKind.Automation, _mirror.Focus, Uia.AutomationFocusChangedEventId));
            QueueLocked();
        }
        Raise();
    }

    private void QueueLocked()
    {
        foreach (UiaEvent planned in _planned)
        {
            if (_mirror.TryGetNode(planned.Node, out _))
            {
                _raising.Add((ProviderLocked(planned.Node), planned));
            }
        }
    }

    private void Raise()
    {
        if (_raising.Count == 0)
        {
            return;
        }
        try
        {
            if (!UiaCore.UiaClientsAreListening())
            {
                return;
            }
            Span<int> runtimeId = stackalloc int[UiaMapping.RuntimeIdLength];
            foreach ((UiaNode provider, UiaEvent planned) in _raising)
            {
                void* simple = ComInterfaceMarshaller<IRawElementProviderSimple>.ConvertToUnmanaged(provider);
                try
                {
                    switch (planned.Kind)
                    {
                        case UiaEventKind.Automation:
                            UiaCore.UiaRaiseAutomationEvent((nint)simple, planned.Id);
                            break;
                        case UiaEventKind.Property:
                        {
                            Variant value = UiaNode.ToVariant(planned.Value);
                            // The event copies the values; the BSTR stays ours.
                            UiaCore.UiaRaiseAutomationPropertyChangedEvent((nint)simple, planned.Id, default, value);
                            value.Clear();
                            break;
                        }
                        case UiaEventKind.Structure:
                            UiaMapping.RuntimeId(planned.RuntimeIdOf, runtimeId);
                            fixed (int* id = runtimeId)
                            {
                                // SAFETY: the runtime id lives on the stack for the duration of the call, which copies it.
                                UiaCore.UiaRaiseStructureChangedEvent((nint)simple, planned.Id, id, runtimeId.Length);
                            }
                            break;
                    }
                }
                finally
                {
                    ComInterfaceMarshaller<IRawElementProviderSimple>.Free(simple);
                }
            }
        }
        finally
        {
            _raising.Clear();
        }
    }

    /// <summary>The provider for a node, made on first use and kept while the node exists. Call under <see cref="Gate"/>.</summary>
    internal UiaNode ProviderLocked(A11yNodeId id)
    {
        if (!_providers.TryGetValue(id, out UiaNode? provider))
        {
            provider = new UiaNode(this, id);
            _providers[id] = provider;
        }
        return provider;
    }

    internal void RequestAction(A11yNodeId id, AccessibleAction action, A11yActionData? data = null) =>
        _callbacks.Action(new A11yActionRequest(id, action, data));

    /// <summary>The client area's top-left corner on screen, in physical pixels.</summary>
    internal (int X, int Y) ClientOrigin()
    {
        var point = default(UiaUser32.POINT);
        // SAFETY: point is a stack POINT the call converts in place; the HWND outlives the adapter.
        UiaUser32.ClientToScreen(_hwnd, &point);
        return (point.X, point.Y);
    }

    internal nint HostProvider()
    {
        nint host;
        // SAFETY: host receives an AddRef'd pointer that the caller (UI Automation) takes ownership of.
        return UiaCore.UiaHostProviderFromHwnd(_hwnd, &host) >= 0 ? host : 0;
    }

    /// <summary>
    /// Disconnects every provider and releases UI Automation's references to the window's root (the window is closing;
    /// call before <c>DestroyWindow</c>).
    /// </summary>
    public void Dispose()
    {
        UiaNode[] providers;
        lock (Gate)
        {
            if (_closed)
            {
                return;
            }
            _closed = true;
            providers = [.. _providers.Values];
            _providers.Clear();
            _mirror.Clear();
        }
        if (_active)
        {
            foreach (UiaNode provider in providers)
            {
                void* simple = ComInterfaceMarshaller<IRawElementProviderSimple>.ConvertToUnmanaged(provider);
                UiaCore.UiaDisconnectProvider((nint)simple);
                ComInterfaceMarshaller<IRawElementProviderSimple>.Free(simple);
            }
            UiaCore.UiaReturnRawElementProvider(_hwnd, 0, 0, 0);
        }
    }
}

/// <summary>
/// The provider of one accessibility node: its fragment, the window's fragment root when it is the root node, and
/// every control pattern GPUI's nodes can have (<see cref="IRawElementProviderSimple.GetPatternProvider"/> hands out
/// only the ones the node supports), like AccessKit's <c>PlatformNode</c>.
/// </summary>
[SupportedOSPlatform("windows")]
[GeneratedComClass]
internal sealed unsafe partial class UiaNode(UiaAdapter adapter, A11yNodeId id) : IRawElementProviderSimple, IRawElementProviderFragment,
    IRawElementProviderFragmentRoot, IInvokeProvider, IToggleProvider, IValueProvider, IRangeValueProvider, IExpandCollapseProvider,
    ISelectionItemProvider, ISelectionProvider
{
    public A11yNodeId Id => id;

    private static COMException NotAvailable() => new("The element is no longer available.", Uia.UIA_E_ELEMENTNOTAVAILABLE);

    private static COMException NotEnabled() => new("The element is disabled.", Uia.UIA_E_ELEMENTNOTENABLED);

    private static COMException InvalidOperation() => new("The element doesn't support this.", Uia.UIA_E_INVALIDOPERATION);

    /// <summary>The node, read under the adapter's lock. Throws UIA_E_ELEMENTNOTAVAILABLE once it is gone.</summary>
    private T Read<T>(Func<A11yMirror, A11yNode, T> read)
    {
        lock (adapter.Gate)
        {
            if (adapter.IsClosed || !adapter.Mirror.TryGetNode(id, out A11yNode? node))
            {
                throw NotAvailable();
            }
            return read(adapter.Mirror, node);
        }
    }

    /// <summary>Requests an action after checking the node still exists and is enabled.</summary>
    private void Do(AccessibleAction action, A11yActionData? data = null, bool requireSupport = true)
    {
        bool ok = Read((_, node) =>
        {
            if (node.Disabled)
            {
                throw NotEnabled();
            }
            return !requireSupport || node.SupportsAction(action);
        });
        if (!ok)
        {
            throw InvalidOperation();
        }
        adapter.RequestAction(id, action, data);
    }

    internal static Variant ToVariant(UiaValue value) => value.Kind switch
    {
        UiaValueKind.Empty => default,
        UiaValueKind.String => Variant.FromString(value.Text ?? ""),
        UiaValueKind.Int => Variant.FromInt(value.Int),
        UiaValueKind.Bool => Variant.FromBool(value.Bool),
        UiaValueKind.Double => Variant.FromDouble(value.Double),
    };

    private UiaNode? Provider(A11yNode? node) => node is null ? null : adapter.ProviderLocked(node.Id);

    // ---- IRawElementProviderSimple ----------------------------------------------------------------

    /// <summary>
    /// Server side, without <c>ProviderOptions_UseComThreading</c>: the provider is free-threaded (it locks), so UI
    /// Automation may call it from its own threads instead of marshalling into an apartment that may not pump.
    /// </summary>
    public int GetProviderOptions() => Uia.ProviderOptionsServerSideProvider;

    public nint GetPatternProvider(int patternId)
    {
        UiaPatterns pattern = UiaMapping.PatternFromId(patternId);
        if (pattern == UiaPatterns.None || (Read((_, node) => UiaMapping.Patterns(node)) & pattern) == 0)
        {
            return 0;
        }
        // Any of the object's interface pointers is an IUnknown; UI Automation queries it for the pattern interface.
        return (nint)ComInterfaceMarshaller<IRawElementProviderSimple>.ConvertToUnmanaged(this);
    }

    public Variant GetPropertyValue(int propertyId) =>
        ToVariant(Read((mirror, node) => UiaMapping.PropertyValue(mirror, node, propertyId, adapter.WindowFocused)));

    public nint GetHostRawElementProvider() => id == A11yNodeId.Root && !adapter.IsClosed ? adapter.HostProvider() : 0;

    // ---- IRawElementProviderFragment --------------------------------------------------------------

    public IRawElementProviderFragment? Navigate(int direction) =>
        Read((mirror, _) => Provider(UiaMapping.Navigate(mirror, id, direction)));

    public nint GetRuntimeId()
    {
        Read((_, _) => true);
        if (id == A11yNodeId.Root)
        {
            return 0; // the HWND host provider supplies the root's id
        }
        Span<int> runtimeId = stackalloc int[UiaMapping.RuntimeIdLength];
        UiaMapping.RuntimeId(id, runtimeId);
        nint array = OleAut32.SafeArrayCreateVector(OleAut32.VT_I4, 0, (uint)runtimeId.Length);
        if (array == 0)
        {
            throw new OutOfMemoryException();
        }
        for (int i = 0; i < runtimeId.Length; i++)
        {
            int value = runtimeId[i];
            // SAFETY: the array has runtimeId.Length VT_I4 elements; PutElement copies the int.
            OleAut32.SafeArrayPutElement(array, &i, &value);
        }
        return array;
    }

    public UiaRect GetBoundingRectangle()
    {
        A11yRect rect = Read((_, node) => node.Bounds);
        (int x, int y) = adapter.ClientOrigin();
        (double left, double top, double width, double height) = UiaMapping.ScreenRect(rect, x, y);
        return new UiaRect { Left = left, Top = top, Width = width, Height = height };
    }

    public nint GetEmbeddedFragmentRoots() => 0;

    public void SetFocus() => Do(AccessibleAction.Focus);

    public IRawElementProviderFragmentRoot GetFragmentRoot() => Read((_, _) => adapter.ProviderLocked(A11yNodeId.Root));

    // ---- IRawElementProviderFragmentRoot (the root node's) --------------------------------------

    public IRawElementProviderFragment? ElementProviderFromPoint(double x, double y)
    {
        (int ox, int oy) = adapter.ClientOrigin();
        return Read((mirror, _) => mirror.HitTest(x - ox, y - oy) is { } hit && hit.Id != A11yNodeId.Root ? Provider(hit) : null);
    }

    public IRawElementProviderFragment? GetFocus() =>
        Read((mirror, _) => mirror.Focus != A11yNodeId.Root && mirror.TryGetNode(mirror.Focus, out A11yNode? focused) ? Provider(focused) : null);

    // ---- Patterns ------------------------------------------------------------------------------

    public void Invoke() => Do(AccessibleAction.Click);

    public void Toggle() => Do(AccessibleAction.Click);

    public int GetToggleState() => Read((_, node) => UiaMapping.ToggleState(node.Toggled));

    public void SetValue(string value)
    {
        if (Read((_, node) => UiaMapping.IsValueReadOnly(node)))
        {
            throw InvalidOperation();
        }
        Do(AccessibleAction.SetValue, new A11yActionData(Value: value));
    }

    public string GetValue() => Read((_, node) => UiaMapping.ValueText(node));

    public int GetIsReadOnly() => Read((_, node) => UiaMapping.IsValueReadOnly(node)) ? 1 : 0;

    public void SetRangeValue(double value)
    {
        (bool settable, double current, bool increment, bool decrement) = Read((_, node) => (node.SupportsAction(AccessibleAction.SetValue),
            node.NumericValue ?? 0, node.SupportsAction(AccessibleAction.Increment), node.SupportsAction(AccessibleAction.Decrement)));
        if (settable)
        {
            Do(AccessibleAction.SetValue, new A11yActionData(NumericValue: value));
        }
        else if (value > current && increment)
        {
            Do(AccessibleAction.Increment);
        }
        else if (value < current && decrement)
        {
            Do(AccessibleAction.Decrement);
        }
        else if (value != current)
        {
            throw InvalidOperation();
        }
    }

    public double GetRangeValue() => Read((_, node) => node.NumericValue ?? 0);

    public int GetRangeIsReadOnly() => Read((_, node) =>
        node.Disabled || !(node.SupportsAction(AccessibleAction.SetValue) || node.SupportsAction(AccessibleAction.Increment)
            || node.SupportsAction(AccessibleAction.Decrement))) ? 1 : 0;

    public double GetMaximum() => Read((_, node) => node.MaxNumericValue ?? node.NumericValue ?? 0);

    public double GetMinimum() => Read((_, node) => node.MinNumericValue ?? node.NumericValue ?? 0);

    public double GetLargeChange() => Read((_, node) => node.NumericValueStep ?? 0);

    public double GetSmallChange() => Read((_, node) => node.NumericValueStep ?? 0);

    public void Expand() => ExpandOrCollapse(expand: true);

    public void Collapse() => ExpandOrCollapse(expand: false);

    private void ExpandOrCollapse(bool expand)
    {
        AccessibleAction action = expand ? AccessibleAction.Expand : AccessibleAction.Collapse;
        (bool? expanded, bool direct, bool click) = Read((_, node) => (node.Expanded, node.SupportsAction(action), node.SupportsAction(AccessibleAction.Click)));
        if (expanded == expand)
        {
            return;
        }
        // Disclosure buttons often only click; AccessKit asks for Expand/Collapse, which the element may not handle.
        Do(direct || !click ? action : AccessibleAction.Click);
    }

    public int GetExpandCollapseState() => Read((_, node) => UiaMapping.ExpandCollapseState(node.Expanded));

    public void Select() => SelectIf(selected: false);

    public void AddToSelection() => SelectIf(selected: false);

    public void RemoveFromSelection() => SelectIf(selected: true);

    /// <summary>Clicks the item when its selected state is <paramref name="selected"/> (as accesskit_windows does).</summary>
    private void SelectIf(bool selected)
    {
        if (Read((_, node) => node.Selected == true) == selected)
        {
            Do(AccessibleAction.Click);
        }
    }

    public int GetIsSelected() => Read((_, node) => node.Selected == true) ? 1 : 0;

    public IRawElementProviderSimple? GetSelectionContainer() =>
        Read((mirror, _) => mirror.SelectionContainerOf(id) is { } container ? adapter.ProviderLocked(container) : null);

    public nint GetSelection()
    {
        UiaNode[] selected = Read((mirror, node) =>
        {
            var items = new List<A11yNode>();
            mirror.Items(node, items);
            return items.Where(item => item.Selected == true).Select(item => adapter.ProviderLocked(item.Id)).ToArray();
        });
        nint array = OleAut32.SafeArrayCreateVector(OleAut32.VT_UNKNOWN, 0, (uint)selected.Length);
        if (array == 0)
        {
            throw new OutOfMemoryException();
        }
        for (int i = 0; i < selected.Length; i++)
        {
            void* item = ComInterfaceMarshaller<IRawElementProviderSimple>.ConvertToUnmanaged(selected[i]);
            // SAFETY: PutElement AddRefs the VT_UNKNOWN it stores; we release our own reference right after.
            OleAut32.SafeArrayPutElement(array, &i, item);
            ComInterfaceMarshaller<IRawElementProviderSimple>.Free(item);
        }
        return array;
    }

    public int GetCanSelectMultiple() => 0;

    public int GetIsSelectionRequired() => 0;
}

[SupportedOSPlatform("windows")]
internal static unsafe partial class UiaUser32
{
    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool ClientToScreen(nint hwnd, POINT* point);
}
