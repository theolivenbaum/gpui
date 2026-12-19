using System.Text;

namespace Gpui;

// Accessibility (port of gpui's window/a11y.rs and the a11y parts of window.rs).
//
// While assistive technology is connected, every frame builds an accessibility tree during
// prepaint: each element with an id and a role pushes a node (Element.PrepaintInternal), nested
// under the nearest ancestor that pushed one, below the window's root node. Nodes live in the
// frame (A11yFrameTree), append-only, so a reused cached view copies the nodes it recorded last
// frame like its other prepaint output. At the end of the frame the tree is diffed against what
// the platform adapter already has, and only new or changed nodes, removed ids and a focus
// change are sent (IPlatformWindow.A11yTreeUpdate). Steady-state frames that change nothing send
// nothing and allocate nothing here.
//
// Platform adapters activate and deactivate the tree and request actions through A11yCallbacks,
// from any thread; the window handles them on the foreground executor.
public sealed partial class Window
{
    private int _a11yActiveFlag;
    private int _a11yActivations;
    private int _a11ySeenActivations;
    private bool _a11yActiveThisFrame;
    private bool _a11yNeedsFullTree;
    private bool _a11yPublished;
    private static readonly bool s_a11yOffByEnvironment = Environment.GetEnvironmentVariable("GPUI_A11Y") is "0";

    // GPUI_A11Y=0, or an app built with Application.CreateInaccessible (Rust's `accessibility_force_disabled`).
    private bool A11yDisabled => s_a11yOffByEnvironment || _app.AccessibilityForceDisabled;
    private readonly Dictionary<A11yNodeId, A11yNode> _a11yPublishedNodes = [];
    private readonly Stack<A11yNode> _a11yPublishedPool = new();
    private readonly List<A11yNodeId> _a11yScratch = [];
    private readonly A11yTreeUpdate _a11yUpdate = new();
    private A11yNodeId _a11yPublishedFocus;
    private ulong _a11yStamp;
    private volatile string? _a11yTitle;

    /// <summary>
    /// Whether this window offers an accessibility tree at all (false with <c>GPUI_A11Y=0</c> or in an app made with
    /// <c>Application.CreateInaccessible</c>).
    /// Unlike <see cref="IsA11yActive"/> it doesn't depend on assistive technology being connected.
    /// </summary>
    public bool IsA11yEnabled => !A11yDisabled;

    /// <summary>
    /// Whether the frame being drawn (or the last one) builds an accessibility tree, i.e. whether
    /// assistive technology is connected. Use it to skip work only the tree observes: activation
    /// redraws everything, so gated work is redone before the tree is sent.
    /// </summary>
    public bool IsA11yActive => _a11yActiveThisFrame;

    /// <summary>The tree the platform adapter has, by id (after the last frame's update).</summary>
    public IReadOnlyDictionary<A11yNodeId, A11yNode> A11yNodes => _a11yPublishedNodes;

    /// <summary>The node last reported as focused.</summary>
    public A11yNodeId A11yFocus => _a11yPublishedFocus;

    /// <summary>
    /// Registers <paramref name="listener"/> for <paramref name="action"/> on <paramref name="node"/>
    /// for this frame, and advertises the action. Call while drawing, after the node was pushed
    /// (e.g. from paint). Port of <c>Window::on_a11y_action</c>.
    /// </summary>
    public void OnA11yAction(A11yNodeId node, AccessibleAction action, A11yActionListener listener)
    {
        if (!_a11yActiveThisFrame || !_drawing || _nextFrame.A11y.Find(node) is not { } target)
        {
            return;
        }
        target.AddAction(action);
        (target.Listeners ??= []).Add((action, listener));
    }

    /// <summary>A readable dump of the tree the adapter has: one node per line, indented by depth.</summary>
    public string DebugA11yTree()
    {
        var text = new StringBuilder();
        Append(A11yNodeId.Root, 0);
        return text.ToString();

        void Append(A11yNodeId id, int depth)
        {
            if (!_a11yPublishedNodes.TryGetValue(id, out A11yNode? node))
            {
                return;
            }
            text.Append(' ', depth * 2).Append(node.Role);
            if (node.Label is { } label)
            {
                text.Append(" \"").Append(label).Append('"');
            }
            if (node.Value is { } value)
            {
                text.Append(" value=\"").Append(value).Append('"');
            }
            if (id == _a11yPublishedFocus)
            {
                text.Append(" (focused)");
            }
            text.Append('\n');
            foreach (A11yNodeId child in node.Children)
            {
                Append(child, depth + 1);
            }
        }
    }

    private void InitA11y()
    {
        if (A11yDisabled)
        {
            return;
        }
        PlatformWindow.A11yInit(new A11yCallbacks
        {
            Activation = () =>
            {
                Interlocked.Increment(ref _a11yActivations);
                Volatile.Write(ref _a11yActiveFlag, 1);
                _app.ForegroundExecutorCore.Post(static state => ((Window)state!).OnA11yActivationChanged(), this);
                return InitialA11yTree();
            },
            Deactivation = () =>
            {
                Volatile.Write(ref _a11yActiveFlag, 0);
                _app.ForegroundExecutorCore.Post(static state => ((Window)state!).OnA11yActivationChanged(), this);
            },
            Action = request => _app.ForegroundExecutorCore.Post(state =>
            {
                if (!_disposed)
                {
                    _app.Updating(() => HandleA11yAction(request));
                }
            }, null),
        });
    }

    /// <summary>The tree adapters show until the first frame after activation: just the root.</summary>
    private A11yTreeUpdate InitialA11yTree()
    {
        var update = new A11yTreeUpdate { IsFullTree = true, Focus = A11yNodeId.Root, FocusChanged = true };
        var root = new A11yNode();
        root.Reset();
        root.Id = A11yNodeId.Root;
        root.Role = Role.Window;
        root.Label = _a11yTitle;
        update.NodesList.Add(root);
        return update;
    }

    private void OnA11yActivationChanged()
    {
        if (!_disposed)
        {
            // A tree can't be produced on demand: draw everything again, cached views included.
            Refresh();
        }
    }

    private void SetA11yTitle(string title)
    {
        _a11yTitle = title;
        if (_a11yActiveThisFrame)
        {
            Invalidate();
        }
    }

    /// <summary>Starts the frame's tree if assistive technology is connected (gpui's <c>begin_frame</c>).</summary>
    private void BeginA11yFrame()
    {
        bool active = Volatile.Read(ref _a11yActiveFlag) != 0;
        int activations = Volatile.Read(ref _a11yActivations);
        if (activations != _a11ySeenActivations)
        {
            _a11ySeenActivations = activations;
            _a11yNeedsFullTree = true;
            // Cached views recorded no nodes while inactive: don't let this frame reuse them.
            _refreshing = true;
        }
        _a11yActiveThisFrame = active;
        if (active)
        {
            float scale = ScaleFactor;
            _nextFrame.A11y.BeginFrame(_a11yTitle, new A11yRect(0, 0, ViewportSize.Width.Value * scale, ViewportSize.Height.Value * scale));
        }
        else if (_a11yPublished)
        {
            ReleasePublishedA11yTree();
        }
    }

    /// <summary>Diffs the frame's tree against what the adapter has and sends the difference.</summary>
    private void EndA11yFrame()
    {
        if (!_a11yActiveThisFrame || _disposed)
        {
            return;
        }
        A11yFrameTree tree = _nextFrame.A11y;
        if (tree.Depth != 1)
        {
            throw new InvalidOperationException($"Accessibility node stack imbalance at the end of the frame: {tree.Depth} open nodes.");
        }
        // Deactivated during the frame: the next frame releases the tree.
        if (Volatile.Read(ref _a11yActiveFlag) == 0)
        {
            return;
        }
        tree.RemoveDanglingChildren();
        A11yTreeUpdate update = _a11yUpdate;
        update.Clear();
        if (_a11yNeedsFullTree)
        {
            ReleasePublishedA11yTree();
            update.IsFullTree = true;
            _a11yNeedsFullTree = false;
        }
        ulong stamp = ++_a11yStamp;
        IReadOnlyList<A11yNode> nodes = tree.Nodes;
        for (int i = 0; i < nodes.Count; i++)
        {
            A11yNode node = nodes[i];
            if (_a11yPublishedNodes.TryGetValue(node.Id, out A11yNode? published))
            {
                if (!published.ContentEquals(node))
                {
                    published.CopyContentFrom(node);
                    update.NodesList.Add(published);
                }
            }
            else
            {
                if (!_a11yPublishedPool.TryPop(out published))
                {
                    published = new A11yNode();
                }
                published.Reset();
                published.CopyContentFrom(node);
                _a11yPublishedNodes[node.Id] = published;
                update.NodesList.Add(published);
            }
            published.Stamp = stamp;
        }
        _a11yScratch.Clear();
        foreach (KeyValuePair<A11yNodeId, A11yNode> entry in _a11yPublishedNodes)
        {
            if (entry.Value.Stamp != stamp)
            {
                _a11yScratch.Add(entry.Key);
            }
        }
        foreach (A11yNodeId removed in _a11yScratch)
        {
            _a11yPublishedNodes.Remove(removed, out A11yNode? node);
            node!.Reset();
            _a11yPublishedPool.Push(node);
            update.RemovedList.Add(removed);
        }
        _a11yScratch.Clear();

        A11yNodeId focus = tree.ResolveFocus(_focusedId);
        update.Focus = focus;
        update.FocusChanged = focus != _a11yPublishedFocus || update.IsFullTree;
        _a11yPublishedFocus = focus;
        _a11yPublished = true;
        if (!update.IsEmpty)
        {
            A11yUpdatesSent++;
            PlatformWindow.A11yTreeUpdate(update);
        }
        update.Clear();
    }

    /// <summary>How many tree updates were sent to the platform (for tests).</summary>
    internal int A11yUpdatesSent { get; private set; }

    private void ReleasePublishedA11yTree()
    {
        foreach (A11yNode node in _a11yPublishedNodes.Values)
        {
            node.Reset();
            _a11yPublishedPool.Push(node);
        }
        _a11yPublishedNodes.Clear();
        _a11yPublishedFocus = A11yNodeId.Root;
        _a11yPublished = false;
    }

    // ---- Called by elements while prepainting ---------------------------------------------

    /// <summary>Whether elements build accessibility nodes in this frame.</summary>
    internal bool A11yActiveThisFrame => _a11yActiveThisFrame;

    /// <summary>Opens a node for the element with <paramref name="id"/>, or returns null for a duplicate id.</summary>
    internal A11yNode? A11yPushNode(GlobalElementId id, Role role, Bounds<Pixels> bounds)
    {
        A11yNode? node = _nextFrame.A11y.Push(A11yNodeId.From(id), role);
        if (node is not null)
        {
            node.Bounds = A11yRect.FromBounds(bounds, ScaleFactor);
            node.LogicalBounds = bounds;
        }
        else
        {
            System.Diagnostics.Debug.WriteLine($"a11y: duplicate node id {A11yNodeId.From(id)}; the node is left out of the tree.");
        }
        return node;
    }

    internal A11ySubtreeBuilder A11ySubtree(GlobalElementId id) => new(_nextFrame.A11y, A11yNodeId.From(id));

    internal void A11yPopNode() => _nextFrame.A11y.Pop();

    // ---- Actions -----------------------------------------------------------------------------

    /// <summary>
    /// Runs an action request against the last frame's tree: the node's listeners for that action,
    /// else the built-in handling of Click, Focus and Blur (gpui's <c>handle_a11y_action</c>).
    /// </summary>
    internal void HandleA11yAction(A11yActionRequest request)
    {
        if (_renderedFrame.A11y.Find(request.Target) is not { } node)
        {
            return;
        }
        bool matched = false;
        List<(AccessibleAction Action, A11yActionListener Listener)>? listeners = node.Listeners;
        for (int i = 0; listeners is not null && i < listeners.Count; i++)
        {
            (AccessibleAction action, A11yActionListener listener) = listeners[i];
            if (action == request.Action)
            {
                listener(request.Data, this, _app);
                matched = true;
            }
        }
        if (matched)
        {
            return;
        }
        switch (request.Action)
        {
            case AccessibleAction.Click:
            {
                Point<Pixels> center = node.LogicalBounds.Center;
                DispatchEvent(new MouseDownEvent(MouseButton.Left, center, Modifiers.None));
                DispatchEvent(new MouseUpEvent(MouseButton.Left, center, Modifiers.None));
                break;
            }
            case AccessibleAction.Focus:
                if (node.FocusHandle is { } handle)
                {
                    Focus(handle);
                }
                break;
            case AccessibleAction.Blur:
                Blur();
                break;
            case AccessibleAction.Collapse or AccessibleAction.Expand or AccessibleAction.Increment or AccessibleAction.Decrement
                or AccessibleAction.ShowContextMenu or AccessibleAction.HideTooltip or AccessibleAction.ShowTooltip
                or AccessibleAction.ScrollIntoView or AccessibleAction.ScrollUp or AccessibleAction.ScrollDown
                or AccessibleAction.ScrollLeft or AccessibleAction.ScrollRight or AccessibleAction.SetValue
                or AccessibleAction.ReplaceSelectedText or AccessibleAction.SetTextSelection:
                break;
        }
    }
}
