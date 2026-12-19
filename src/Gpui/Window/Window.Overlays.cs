namespace Gpui;

/// <summary>A drag in progress: the payload, how to render the preview, and where the cursor grabbed it.</summary>
public sealed class ActiveDrag(object value, Func<Window, App, IIntoElement> render, Point<Pixels> cursorOffset, CursorStyle? cursorStyle)
{
    public object Value { get; } = value;

    internal Func<Window, App, IIntoElement> Render { get; } = render;

    /// <summary>The cursor's position relative to the dragged element's origin when the drag started.</summary>
    public Point<Pixels> CursorOffset { get; } = cursorOffset;

    /// <summary>The cursor shown while dragging (Rust's <c>AnyDrag::cursor_style</c>); <see cref="App.SetActiveDragCursorStyle"/> changes it.</summary>
    public CursorStyle? CursorStyle { get; internal set; } = cursorStyle;

    /// <summary>Resolves the payload offered to the platform if the drag leaves the window; taken when asked (Rust's <c>external_payload_source</c>).</summary>
    internal Func<Window, App, ExternalDragPayload?>? ExternalPayloadSource { get; set; }
}

/// <summary>A tooltip requested by a hovered element: its contents and the mouse position when it was shown.</summary>
internal sealed record ActiveTooltip(Func<Window, App, IIntoElement> Build, Point<Pixels> MousePosition, object Owner, bool Hoverable)
{
    /// <summary>Where the tooltip was last drawn, for hoverable tooltips.</summary>
    public Bounds<Pixels> Bounds;
}

public sealed partial class Window
{
    private ActiveTooltip? _activeTooltip;
    private Element? _overlayElement;

    // ---- Tab navigation ----------------------------------------------------------------------

    /// <summary>Moves focus to the next tab stop, wrapping around (GPUI's <c>window.focus_next()</c>).</summary>
    public void FocusNext()
    {
        if (_renderedFrame.TabStops.Next(_focusedId) is { } handle)
        {
            Focus(handle);
        }
    }

    /// <summary>Moves focus to the previous tab stop, wrapping around (GPUI's <c>window.focus_prev()</c>).</summary>
    public void FocusPrev()
    {
        if (_renderedFrame.TabStops.Prev(_focusedId) is { } handle)
        {
            Focus(handle);
        }
    }

    /// <summary>Registers a focusable element in the tab order. Called during paint.</summary>
    internal void InsertTabStop(FocusHandle handle) => _nextFrame.TabStops.Insert(handle);

    /// <summary>Starts a tab group: stops painted until <see cref="EndTabGroup"/> are ordered within it.</summary>
    internal void BeginTabGroup(int tabIndex) => _nextFrame.TabStops.BeginGroup(tabIndex);

    internal void EndTabGroup() => _nextFrame.TabStops.EndGroup();

    // ---- Groups ------------------------------------------------------------------------------

    // Groups pushed while painting, innermost last (GPUI's `GroupHitboxes` global), and while
    // prepainting (GPUI's `prepaint_group_hover`), where only geometry is known.
    private readonly List<(string Name, Hitbox Hitbox)> _groupHitboxes = [];
    private readonly List<(string Name, HitboxId Hitbox, bool ContainsMouse)> _prepaintGroups = [];

    /// <summary>Makes <paramref name="hitbox"/> the innermost group named <paramref name="group"/> while painting descendants.</summary>
    internal void PushGroupHitbox(string group, Hitbox hitbox) => _groupHitboxes.Add((group, hitbox));

    internal void PopGroupHitbox(string group) => _groupHitboxes.RemoveAt(_groupHitboxes.Count - 1);

    /// <summary>Makes <paramref name="hitbox"/> the innermost group named <paramref name="group"/> while prepainting descendants.</summary>
    internal void PushPrepaintGroup(string group, Hitbox hitbox) =>
        _prepaintGroups.Add((group, hitbox.Id, ContainsMouse(hitbox)));

    internal void PopPrepaintGroup() => _prepaintGroups.RemoveAt(_prepaintGroups.Count - 1);

    internal int PrepaintGroupDepth => _prepaintGroups.Count;

    private bool ContainsMouse(Hitbox hitbox) => hitbox.Bounds.Intersect(hitbox.ContentMask.Bounds).Contains(MousePosition);

    /// <summary>The hitbox of the innermost ancestor group named <paramref name="group"/>, during paint.</summary>
    public Hitbox? GroupHitbox(string group) => FindGroup(group) is int index and >= 0 ? _groupHitboxes[index].Hitbox : null;

    private int FindGroup(string group)
    {
        for (int i = _groupHitboxes.Count - 1; i >= 0; i--)
        {
            if (_groupHitboxes[i].Name == group)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// The innermost group named <paramref name="group"/> for an element styling itself from it, recorded
    /// so cached views around the element know which groups outside them their output depends on.
    /// </summary>
    internal Hitbox? StyleFromGroup(string group)
    {
        int index = FindGroup(group);
        if (index < 0)
        {
            _nextFrame.GroupBindings.Add(new GroupBinding(group, -1, default, false, false));
            return null;
        }
        Hitbox hitbox = _groupHitboxes[index].Hitbox;
        _nextFrame.GroupBindings.Add(new GroupBinding(group, index, hitbox.Id, ContainsMouse(hitbox), hitbox.IsHovered(this)));
        return hitbox;
    }

    /// <summary>
    /// Whether the groups outside a cached view that its last output styled itself from are as they
    /// were (GPUI's <c>outer_groups_match</c>): still present (or still absent), with the same mouse
    /// containment, and the same hover in the latest hit test. <paramref name="groupDepth"/> is how
    /// many groups were open around the view when the bindings were recorded. Called during prepaint.
    /// </summary>
    internal bool OuterGroupsMatch(int bindingsStart, int bindingsEnd, int groupDepth)
    {
        List<GroupBinding> bindings = _renderedFrame.GroupBindings;
        for (int i = bindingsStart; i < bindingsEnd; i++)
        {
            GroupBinding binding = bindings[i];
            if (binding.ProviderDepth >= groupDepth)
            {
                continue; // provided inside the view
            }
            int current = -1;
            for (int g = _prepaintGroups.Count - 1; g >= 0; g--)
            {
                if (_prepaintGroups[g].Name == binding.Name)
                {
                    current = g;
                    break;
                }
            }
            if (binding.ProviderDepth < 0)
            {
                if (current >= 0)
                {
                    return false;
                }
                continue;
            }
            if (current < 0
                || _prepaintGroups[current].ContainsMouse != binding.WasContaining
                || _renderedFrame.HitTest.Hovered(binding.Hitbox) != binding.WasHovered)
            {
                return false;
            }
        }
        return true;
    }

    internal int PaintGroupDepth => _groupHitboxes.Count;

    /// <summary>
    /// Copies the previous frame's group bindings in a reused paint range recorded with
    /// <paramref name="recordedDepth"/> groups open, pointing those provided outside the range at
    /// the groups that are innermost now (GPUI's <c>rebind_reused_outer_groups</c>) and moving the
    /// depths of those provided inside along with the range. Returns whether a rebound group's
    /// hover differs from what the reused output was painted with.
    /// </summary>
    private bool ReuseGroupBindings(int start, int end, int recordedDepth)
    {
        List<GroupBinding> previous = _renderedFrame.GroupBindings;
        List<GroupBinding> next = _nextFrame.GroupBindings;
        int delta = _groupHitboxes.Count - recordedDepth;
        bool hoverChanged = false;
        for (int i = start; i < end; i++)
        {
            GroupBinding binding = previous[i];
            if (binding.ProviderDepth >= recordedDepth)
            {
                binding = binding with { ProviderDepth = binding.ProviderDepth + delta };
            }
            else if (binding.ProviderDepth >= 0)
            {
                int index = FindGroup(binding.Name);
                if (index >= 0)
                {
                    Hitbox hitbox = _groupHitboxes[index].Hitbox;
                    binding = binding with { ProviderDepth = index, Hitbox = hitbox.Id };
                    hoverChanged |= hitbox.IsHovered(this) != binding.WasHovered;
                }
                else
                {
                    binding = binding with { ProviderDepth = -1 };
                    hoverChanged |= binding.WasHovered;
                }
            }
            next.Add(binding);
        }
        return hoverChanged;
    }

    // ---- Tooltips ----------------------------------------------------------------------------

    /// <summary>The element that owns the visible tooltip, if any.</summary>
    internal object? TooltipOwner => _activeTooltip?.Owner;

    /// <summary>Whether the mouse is over the visible tooltip, as last drawn.</summary>
    internal bool TooltipContainsMouse => _activeTooltip is { } tooltip && tooltip.Bounds.Contains(MousePosition);

    internal void ShowTooltip(Func<Window, App, IIntoElement> build, object owner, bool hoverable = false)
    {
        _activeTooltip = new ActiveTooltip(build, MousePosition, owner, hoverable);
        Refresh();
    }

    internal void HideTooltip(object owner)
    {
        if (_activeTooltip is { } tooltip && ReferenceEquals(tooltip.Owner, owner))
        {
            _activeTooltip = null;
            Refresh();
        }
    }

    // ---- Overlay: drag preview or tooltip ------------------------------------------------------

    /// <summary>
    /// Lays out and prepaints the drag preview, or else the tooltip, above everything else. Port of
    /// the overlay part of GPUI's <c>draw_roots</c> and <c>prepaint_tooltip</c>.
    /// </summary>
    private void PrepaintOverlay()
    {
        _overlayElement = null;
        // A prompt takes the place of the drag preview and tooltip, as in GPUI.
        if (PrepaintPrompt())
        {
            return;
        }
        if (_app.ActiveDrag is { } drag)
        {
            Element element = drag.Render(this, _app).IntoElement();
            element.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.MinContent, AvailableSpace.MinContent), this, _app);
            element.PrepaintAt(MousePosition - drag.CursorOffset, this, _app);
            _overlayElement = element;
            return;
        }
        if (_activeTooltip is not { } tooltip)
        {
            return;
        }
        Element tip = tooltip.Build(this, _app).IntoElement();
        Size<Pixels> size = tip.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.MinContent, AvailableSpace.MinContent), this, _app);
        Point<Pixels> mouse = tooltip.MousePosition;
        var origin = new Point<Pixels>(mouse.X + 1, mouse.Y + 1);
        if (origin.X + size.Width > ViewportSize.Width)
        {
            Pixels x = mouse.X - size.Width - 1;
            origin = origin with { X = x >= Pixels.Zero ? x : Pixels.Max(Pixels.Zero, ViewportSize.Width - size.Width) };
        }
        if (origin.Y + size.Height > ViewportSize.Height)
        {
            Pixels y = mouse.Y - size.Height - 1;
            origin = origin with { Y = y >= Pixels.Zero ? y : Pixels.Max(Pixels.Zero, ViewportSize.Height - size.Height) };
        }
        tip.PrepaintAt(origin, this, _app);
        tooltip.Bounds = new Bounds<Pixels>(origin, size);
        _overlayElement = tip;
    }

    private void PaintOverlay()
    {
        PaintPrompt();
        if (_overlayElement is { } overlay)
        {
            Scene.PushLayer();
            overlay.PaintInternal(this, _app);
            Scene.PopLayer();
            _overlayElement = null;
        }
    }

    /// <summary>Ends a drag after the mouse-up has reached every drop listener (GPUI's <c>finish_mouse_drag</c>).</summary>
    private void FinishMouseDrag()
    {
        if (_app.ActiveDrag is not null)
        {
            _app.ActiveDrag = null;
            Refresh();
        }
    }
}
