namespace Gpui;

public readonly record struct HitboxId(ulong Value);

/// <summary>Whether entering or leaving a hitbox renders the view that inserted it again.</summary>
internal enum HitboxHoverRedraw : byte
{
    /// <summary>The view's output depends on the hitbox's hover (hover styles, listeners): render it again.</summary>
    Owner,
    /// <summary>Nothing it paints depends on this hitbox's hover (a group hover style follows the group's hitbox).</summary>
    None,
}

public enum HitboxBehavior : byte
{
    /// <summary>Doesn't affect hitboxes below it.</summary>
    Normal,
    /// <summary>Hitboxes below are not hovered and receive no mouse events.</summary>
    BlockMouse,
    /// <summary>Like <see cref="BlockMouse"/>, but scroll events still reach hitboxes below.</summary>
    BlockMouseExceptScroll,
}

/// <summary>A rectangle registered during prepaint that can be hovered and receive mouse events.</summary>
public readonly record struct Hitbox(HitboxId Id, Bounds<Pixels> Bounds, ContentMask<Pixels> ContentMask, HitboxBehavior Behavior)
{
    /// <summary>True if the mouse is over this hitbox and nothing above blocks it.</summary>
    public bool IsHovered(Window window) => window.IsHitboxHovered(Id);

    /// <summary>Whether the mouse is over this hitbox even if the last input was the keyboard (GPUI's <c>is_hovered_ignoring_last_input</c>).</summary>
    internal bool IsHoveredIgnoringLastInput(Window window) => window.IsHitboxHoveredIgnoringLastInput(Id);

    /// <summary>True if scroll events at the mouse position should reach this hitbox.</summary>
    public bool ShouldHandleScroll(Window window) => window.IsHitboxHoveredForScroll(Id);
}

/// <summary>Arguments for <see cref="Window.PaintQuad"/>.</summary>
public readonly record struct PaintQuad(
    Bounds<Pixels> Bounds,
    Corners<Pixels> CornerRadii,
    Background Background,
    Edges<Pixels> BorderWidths,
    Hsla BorderColor,
    BorderStyle BorderStyle)
{
    public static PaintQuad Fill(Bounds<Pixels> bounds, Background background) =>
        new(bounds, default, background, default, default, BorderStyle.Solid);

    public static PaintQuad Outline(Bounds<Pixels> bounds, Hsla color, BorderStyle style = BorderStyle.Solid) =>
        new(bounds, default, Hsla.TransparentBlack, Edges<Pixels>.All(1), color, style);

    public PaintQuad WithCornerRadii(Corners<Pixels> radii) => this with { CornerRadii = radii };

    /// <summary>
    /// Port-only: per-side border colors (top, right, bottom, left), overriding <see cref="BorderColor"/>. Adjacent
    /// sides meet on the line from the outer corner to the inner one, as in Chromium.
    /// </summary>
    public Edges<Hsla>? BorderColors { get; init; }

    /// <summary>Port-only: this quad with per-side border colors (<see cref="BorderColors"/>).</summary>
    public PaintQuad WithBorderColors(Edges<Hsla> colors) => this with { BorderColors = colors };
}

/// <summary>A focusable target. Create with <see cref="AppContextBase.FocusHandle"/> and keep it in your view.</summary>
public sealed class FocusHandle
{
    private static long s_nextId;

    public FocusHandle() => Id = new FocusId((ulong)Interlocked.Increment(ref s_nextId));

    public FocusId Id { get; }

    /// <summary>Position in the tab order relative to its tab group's other stops (GPUI's <c>tab_index</c>).</summary>
    public int TabIndex { get; set; }

    /// <summary>Whether tab navigation stops here (GPUI's <c>tab_stop</c>).</summary>
    public bool TabStop { get; set; }

    /// <summary>Sets <see cref="TabIndex"/>, fluently.</summary>
    public FocusHandle WithTabIndex(int index)
    {
        TabIndex = index;
        return this;
    }

    /// <summary>Sets <see cref="TabStop"/>, fluently.</summary>
    public FocusHandle WithTabStop(bool tabStop)
    {
        TabStop = tabStop;
        return this;
    }

    public void Focus(Window window) => window.Focus(this);

    public bool IsFocused(Window window) => window.FocusedId == Id;

    /// <summary>
    /// Dispatches <paramref name="action"/> on the element that rendered this handle in the last frame, even if
    /// it isn't focused (GPUI's <c>FocusHandle::dispatch_action</c>). Does nothing if the handle wasn't rendered.
    /// </summary>
    public void DispatchAction(IAction action, Window window, App cx) =>
        cx.Updating(() => window.DispatchActionOn(Id, action));

    /// <summary>True if this handle or a descendant in the dispatch tree is focused.</summary>
    /// <remarks>
    /// As in GPUI, the dispatch tree is the most recently rendered frame's (during paint, the frame being painted),
    /// through deferred, virtualized and prepaint-built children alike. A descendant that is shown and focused in
    /// the same update isn't in that frame yet, so the next render still sees false; re-render from
    /// <see cref="Window.OnFocusIn"/>, which fires once the frame that contains it is drawn.
    /// </remarks>
    public bool ContainsFocused(Window window) => window.FocusPathContains(Id);
}

public readonly record struct FocusId(ulong Value);

public static class FocusExtensions
{
    public static FocusHandle FocusHandle(this AppContextBase cx) => new();
}
