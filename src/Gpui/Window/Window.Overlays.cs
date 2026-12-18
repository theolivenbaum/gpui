namespace Gpui;

/// <summary>A drag in progress: the payload, how to render the preview, and where the cursor grabbed it.</summary>
public sealed class ActiveDrag(object value, Func<Window, App, IIntoElement> render, Point<Pixels> cursorOffset, CursorStyle? cursorStyle)
{
    public object Value { get; } = value;

    internal Func<Window, App, IIntoElement> Render { get; } = render;

    /// <summary>The cursor's position relative to the dragged element's origin when the drag started.</summary>
    public Point<Pixels> CursorOffset { get; } = cursorOffset;

    public CursorStyle? CursorStyle { get; } = cursorStyle;
}

/// <summary>A tooltip requested by a hovered element: its contents and the mouse position when it was shown.</summary>
internal sealed record ActiveTooltip(Func<Window, App, IIntoElement> Build, Point<Pixels> MousePosition, object Owner);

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

    private readonly Dictionary<string, List<Hitbox>> _groupHitboxes = [];

    /// <summary>Makes <paramref name="hitbox"/> the innermost group named <paramref name="group"/> while painting descendants.</summary>
    internal void PushGroupHitbox(string group, Hitbox hitbox)
    {
        if (!_groupHitboxes.TryGetValue(group, out List<Hitbox>? stack))
        {
            _groupHitboxes[group] = stack = [];
        }
        stack.Add(hitbox);
    }

    internal void PopGroupHitbox(string group) => _groupHitboxes[group].RemoveAt(_groupHitboxes[group].Count - 1);

    /// <summary>The hitbox of the innermost ancestor group named <paramref name="group"/>, during paint.</summary>
    public Hitbox? GroupHitbox(string group) =>
        _groupHitboxes.TryGetValue(group, out List<Hitbox>? stack) && stack.Count > 0 ? stack[^1] : null;

    // ---- Tooltips ----------------------------------------------------------------------------

    /// <summary>The element that owns the visible tooltip, if any.</summary>
    internal object? TooltipOwner => _activeTooltip?.Owner;

    internal void ShowTooltip(Func<Window, App, IIntoElement> build, object owner)
    {
        _activeTooltip = new ActiveTooltip(build, MousePosition, owner);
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
