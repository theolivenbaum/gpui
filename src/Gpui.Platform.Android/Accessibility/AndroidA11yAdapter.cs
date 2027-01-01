namespace Gpui.Platform.Android.Accessibility;

/// <summary>
/// One window's accessibility tree as Android's <c>AccessibilityNodeProvider</c> sees it (what
/// <c>MacA11yAdapter</c> is to NSAccessibility): the GPUI view is the root node, and every other exposed node is a
/// virtual view with an <c>int</c> id the adapter assigns. The host's provider (<c>GpuiAccessibilityNodeProvider</c>)
/// only copies <see cref="AndroidA11yNodeInfo"/> into <c>AccessibilityNodeInfo</c> and hands actions and hover
/// events here.
/// </summary>
/// <remarks>
/// <para>Lazy like the other adapters: the tree is requested (<see cref="A11yCallbacks.Activation"/>, which only queues
/// a redraw) the first time an accessibility service or UiAutomation asks the provider for a node, the focus or an
/// action. The first answer has only the root; the full tree follows a frame later with a subtree change on the
/// view.</para>
/// <para>Android asks on the UI thread, which is GPUI's foreground thread, so no lock is needed. Actions are deferred
/// to a looper message of their own (<c>AndroidPlatform.Defer</c>) before they reach
/// <see cref="A11yCallbacks.Action"/>; nothing touches the app from inside the Java callback.</para>
/// <para>Accessibility focus (TalkBack's cursor) belongs to the provider, as Android expects: the adapter keeps it,
/// reports it in node infos and sends its events.</para>
/// </remarks>
public sealed class AndroidA11yAdapter
{
    /// <summary><c>AccessibilityNodeProvider.HOST_VIEW_ID</c>: the GPUI view itself, GPUI's root node.</summary>
    public const int HostViewId = -1;

    private readonly AndroidPlatform _platform;
    private readonly AndroidWindow _window;
    private readonly A11yCallbacks _callbacks;
    private readonly A11yMirror _mirror = new();
    private readonly Dictionary<A11yNodeId, int> _virtualIds = [];
    private readonly Dictionary<int, A11yNodeId> _nodeIds = [];
    private readonly List<A11yChange> _changes = [];
    private readonly List<AndroidA11yEvent> _events = [];
    private readonly List<A11yNode> _scratch = [];
    private readonly Func<A11yNodeId, int?> _virtualIdOf;
    private int _nextId = 1;
    private int _accessibilityFocus = int.MinValue;
    private int _hovered = int.MinValue;
    private bool _closed;

    internal AndroidA11yAdapter(AndroidPlatform platform, AndroidWindow window, A11yCallbacks callbacks)
    {
        _platform = platform;
        _window = window;
        _callbacks = callbacks;
        _virtualIdOf = id => VirtualId(id);
    }

    /// <summary>Whether an accessibility service asked for the tree (the window builds it while true).</summary>
    public bool IsActive { get; private set; }

    /// <summary>The mirrored tree (tests, debugging).</summary>
    public A11yMirror Mirror => _mirror;

    /// <summary>The virtual view with accessibility focus, if any.</summary>
    public int? AccessibilityFocus => _accessibilityFocus == int.MinValue ? null : _accessibilityFocus;

    private bool IsOnScreen => ReferenceEquals(_platform.Top, _window);

    // ---- Tree updates (foreground, while the window draws) ----------------------------------------------------

    internal void Update(A11yTreeUpdate update)
    {
        if (!IsActive || _closed)
        {
            return;
        }
        _changes.Clear();
        _mirror.Apply(update, _changes);
        _events.Clear();
        AndroidA11yMapping.PlanEvents(_mirror, _changes, _window.IsActive, _virtualIdOf, _events);
        foreach (A11yChange change in _changes)
        {
            if (change.Kind == A11yChangeKind.Removed && _virtualIds.Remove(change.Node, out int gone))
            {
                _nodeIds.Remove(gone);
                if (gone == _accessibilityFocus)
                {
                    _accessibilityFocus = int.MinValue;
                }
                if (gone == _hovered)
                {
                    _hovered = int.MinValue;
                }
            }
        }
        if (IsOnScreen)
        {
            foreach (AndroidA11yEvent e in _events)
            {
                _platform.Host.SendAccessibilityEvent(e);
            }
        }
    }

    /// <summary>The window closed: stop answering.</summary>
    internal void Close()
    {
        _closed = true;
        _mirror.Clear();
        _virtualIds.Clear();
        _nodeIds.Clear();
    }

    private void EnsureActive()
    {
        if (!IsActive && !_closed)
        {
            IsActive = true;
            _mirror.Apply(_callbacks.Activation());
        }
    }

    // ---- Ids ----------------------------------------------------------------------------------------------------

    /// <summary>The virtual id of a node (the host view's for the root), assigned on first use; null for unknown nodes.</summary>
    public int? VirtualId(A11yNodeId id)
    {
        if (id == A11yNodeId.Root)
        {
            return HostViewId;
        }
        if (_virtualIds.TryGetValue(id, out int existing))
        {
            return existing;
        }
        if (!_mirror.TryGetNode(id, out _))
        {
            return null;
        }
        int assigned = _nextId++;
        _virtualIds[id] = assigned;
        _nodeIds[assigned] = id;
        return assigned;
    }

    private A11yNode? NodeFor(int virtualId) =>
        virtualId == HostViewId ? _mirror.Root
        : _nodeIds.TryGetValue(virtualId, out A11yNodeId id) && _mirror.TryGetNode(id, out A11yNode? node) ? node
        : null;

    /// <summary>The GPUI node behind a virtual view (tests, debugging).</summary>
    public A11yNodeId? NodeId(int virtualId) => NodeFor(virtualId)?.Id;

    // ---- Provider queries (UI thread) ---------------------------------------------------------------------------

    /// <summary>
    /// <c>createAccessibilityNodeInfo</c>: fills <paramref name="info"/> for <paramref name="virtualId"/>, or returns false
    /// for a virtual view that no longer exists. The first query activates the tree.
    /// </summary>
    public bool CreateNodeInfo(int virtualId, AndroidA11yNodeInfo info)
    {
        EnsureActive();
        if (_closed || NodeFor(virtualId) is not { } node)
        {
            return false;
        }
        info.Reset(virtualId);
        AppendChildren(node, info.Children);
        (int viewX, int viewY) = _platform.Host.ViewLocationOnScreen;
        (int width, int height) = _window.DeviceSize;
        if (virtualId == HostViewId)
        {
            // The host fills in the view's own info; the root adds its children and bounds.
            info.BoundsInScreen = new AndroidRect(viewX, viewY, viewX + width, viewY + height);
            info.VisibleToUser = _window.Visibility == WindowVisibility.Visible;
            return true;
        }
        A11yNode? parent = ExposedParent(node.Id);
        info.ParentId = parent is null || parent.Id == A11yNodeId.Root ? HostViewId : VirtualId(parent.Id) ?? HostViewId;
        info.ClassName = AndroidA11yMapping.ClassName(node.Role);
        (info.Text, info.ContentDescription, info.HintText) = AndroidA11yMapping.Texts(node);
        info.TooltipText = node.Description;
        info.StateDescription = AndroidA11yMapping.StateDescription(node);
        info.ViewIdResourceName = node.AuthorId;
        // What scrolling containers above it leave visible, as a View's bounds on screen are clipped by its parents.
        A11yRect visible = AndroidA11yMapping.Clip(_mirror, node);
        bool shown = _window.Visibility == WindowVisibility.Visible && AndroidA11yMapping.IsVisible(visible, width, height);
        info.BoundsInScreen = AndroidA11yMapping.ToScreen(shown ? visible : node.Bounds, viewX, viewY);
        A11yRect parentBounds = parent?.Bounds ?? default;
        info.BoundsInParent = AndroidA11yMapping.ToScreen(node.Bounds, -(int)Math.Floor(parentBounds.X0), -(int)Math.Floor(parentBounds.Y0));
        info.VisibleToUser = shown;
        info.Enabled = !node.Disabled;
        bool focused = _window.IsActive && _mirror.Focus == node.Id;
        info.Focusable = node.SupportsAction(AccessibleAction.Focus) || focused;
        info.Focused = focused;
        info.AccessibilityFocused = _accessibilityFocus == virtualId;
        info.Checkable = node.Toggled is not null;
        info.Checked = node.Toggled == Toggled.True;
        info.Selected = node.Selected == true;
        info.Clickable = !node.Disabled && node.SupportsAction(AccessibleAction.Click);
        info.LongClickable = !node.Disabled && node.SupportsAction(AccessibleAction.ShowContextMenu);
        bool textInput = A11yMirror.IsTextInput(node.Role);
        info.Editable = textInput && node.SupportsAction(AccessibleAction.SetValue) && !node.Disabled;
        info.Password = node.Role == Role.PasswordInput;
        info.MultiLine = node.Role is Role.MultilineTextInput or Role.Terminal;
        info.Scrollable = AndroidA11yMapping.IsScrollable(node);
        info.Heading = node.Role == Role.Heading;
        info.CollectionInfo = AndroidA11yMapping.Collection(_mirror, node, _scratch);
        info.CollectionItemInfo = AndroidA11yMapping.CollectionItem(_mirror, node);
        info.RangeInfo = AndroidA11yMapping.Range(node);
        AndroidA11yMapping.Actions(node, focused, info.AccessibilityFocused, info.Actions);
        return true;
    }

    /// <summary>The exposed children of a node, lifting those of plain containers.</summary>
    private void AppendChildren(A11yNode node, List<int> children)
    {
        foreach (A11yNodeId child in node.Children)
        {
            if (!_mirror.TryGetNode(child, out A11yNode? childNode))
            {
                continue;
            }
            if (AndroidA11yMapping.IsExposed(childNode))
            {
                if (VirtualId(child) is { } id)
                {
                    children.Add(id);
                }
            }
            else
            {
                AppendChildren(childNode, children);
            }
        }
    }

    private A11yNode? ExposedParent(A11yNodeId id)
    {
        A11yNode? parent = _mirror.Parent(id);
        while (parent is not null && parent.Id != A11yNodeId.Root && !AndroidA11yMapping.IsExposed(parent))
        {
            parent = _mirror.Parent(parent.Id);
        }
        return parent;
    }

    /// <summary><c>findFocus</c>: the virtual view with input focus (<c>FOCUS_INPUT</c>) or accessibility focus; null for none.</summary>
    public int? FindFocus(bool accessibility)
    {
        EnsureActive();
        if (accessibility)
        {
            return AccessibilityFocus;
        }
        if (!_window.IsActive || _mirror.Focus == A11yNodeId.Root || !_mirror.TryGetNode(_mirror.Focus, out A11yNode? focused))
        {
            return null;
        }
        return AndroidA11yMapping.Exposed(_mirror, focused) is { } exposed ? VirtualId(exposed.Id) : null;
    }

    /// <summary>The exposed virtual view under a point in the view's physical pixels (the host view when none).</summary>
    public int HitTest(float x, float y)
    {
        EnsureActive();
        A11yNode? hit = _mirror.HitTest(x, y);
        if (hit is null)
        {
            return HostViewId;
        }
        return AndroidA11yMapping.Exposed(_mirror, hit) is { } exposed ? VirtualId(exposed.Id) ?? HostViewId : HostViewId;
    }

    /// <summary>
    /// <c>performAction</c>: accessibility focus is handled here; GPUI actions are deferred to a looper message and
    /// true is returned if the node offers them.
    /// </summary>
    public bool PerformAction(int virtualId, AndroidA11yAction action, string? text = null, float? progress = null)
    {
        EnsureActive();
        if (_closed || NodeFor(virtualId) is not { } node)
        {
            return false;
        }
        switch (action)
        {
            case AndroidA11yAction.AccessibilityFocus:
                if (_accessibilityFocus == virtualId)
                {
                    return false;
                }
                if (AccessibilityFocus is { } previous)
                {
                    Send(AndroidA11yEventType.ViewAccessibilityFocusCleared, previous);
                }
                _accessibilityFocus = virtualId;
                Send(AndroidA11yEventType.ViewAccessibilityFocused, virtualId);
                return true;
            case AndroidA11yAction.ClearAccessibilityFocus:
                if (_accessibilityFocus != virtualId)
                {
                    return false;
                }
                _accessibilityFocus = int.MinValue;
                Send(AndroidA11yEventType.ViewAccessibilityFocusCleared, virtualId);
                return true;
            default:
                break;
        }
        if (virtualId == HostViewId || AndroidA11yMapping.Request(node, action, text, progress) is not { } request)
        {
            return false;
        }
        _platform.Defer(() =>
        {
            if (!_closed)
            {
                _callbacks.Action(request);
            }
        });
        if (action == AndroidA11yAction.Click)
        {
            Send(AndroidA11yEventType.ViewClicked, virtualId);
        }
        return true;
    }

    /// <summary>
    /// A hover event while touch exploration is on (TalkBack's explore by touch, in the view's physical pixels): the
    /// virtual view under it gets <c>TYPE_VIEW_HOVER_ENTER</c> and the one it left <c>TYPE_VIEW_HOVER_EXIT</c>, which
    /// move TalkBack's cursor (as <c>ExploreByTouchHelper</c> does). Returns whether a virtual view took it.
    /// </summary>
    public bool OnHover(bool exit, float x, float y)
    {
        int target = exit ? int.MinValue : HitTest(x, y);
        if (target == HostViewId)
        {
            target = int.MinValue;
        }
        if (target == _hovered)
        {
            return target != int.MinValue;
        }
        int previous = _hovered;
        _hovered = target;
        if (target != int.MinValue)
        {
            Send(AndroidA11yEventType.ViewHoverEnter, target);
        }
        if (previous != int.MinValue)
        {
            Send(AndroidA11yEventType.ViewHoverExit, previous);
        }
        return target != int.MinValue || previous != int.MinValue;
    }

    private void Send(AndroidA11yEventType type, int virtualId)
    {
        if (!IsOnScreen)
        {
            return;
        }
        if (NodeFor(virtualId) is { } node && virtualId != HostViewId)
        {
            (string? text, string? description, _) = AndroidA11yMapping.Texts(node);
            _platform.Host.SendAccessibilityEvent(new AndroidA11yEvent(type, virtualId, ClassName: AndroidA11yMapping.ClassName(node.Role),
                Text: text, ContentDescription: description));
        }
        else
        {
            _platform.Host.SendAccessibilityEvent(new AndroidA11yEvent(type, virtualId));
        }
    }
}
