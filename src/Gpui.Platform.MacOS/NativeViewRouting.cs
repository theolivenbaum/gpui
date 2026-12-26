namespace Gpui.Platform.MacOS;

/// <summary>Where a native view is shown, as frames in points (Rust's <c>Placement</c>).</summary>
/// <param name="Container">The visible part of the view, in the window's content view (AppKit's bottom-left origin).</param>
/// <param name="View">The whole view, in its container.</param>
internal readonly record struct NativeViewPlacement(CGRectValue Container, CGRectValue View)
{
    /// <summary>
    /// Places a view with the given bounds and clip, both in device pixels from the top left of the GPUI view, whose frame
    /// is <paramref name="gpuiFrame"/>. Returns null if the clip leaves none of the view visible.
    /// </summary>
    public static NativeViewPlacement? Create(Bounds<ScaledPixels> bounds, Bounds<ScaledPixels> contentMask, double scaleFactor, CGRectValue gpuiFrame)
    {
        Bounds<ScaledPixels> visible = bounds.Intersect(contentMask);
        if (visible.IsEmpty)
        {
            return null;
        }
        CGRectValue ToFrame(Bounds<ScaledPixels> b)
        {
            double height = b.Size.Height.Value / scaleFactor;
            return new CGRectValue(
                gpuiFrame.X + (b.Origin.X.Value / scaleFactor),
                gpuiFrame.Y + gpuiFrame.Height - (b.Origin.Y.Value / scaleFactor) - height,
                b.Size.Width.Value / scaleFactor,
                height);
        }
        CGRectValue container = ToFrame(visible);
        CGRectValue whole = ToFrame(bounds);
        return new NativeViewPlacement(container, whole with { X = whole.X - container.X, Y = whole.Y - container.Y });
    }
}

/// <summary>What has, or is asking for, a window's keyboard input (Rust's <c>InputHolder</c>).</summary>
internal enum InputHolderKind : byte
{
    /// <summary>The window itself, which has it when no view does.</summary>
    Window,
    /// <summary>The view GPUI draws its own content in.</summary>
    GpuiView,
    /// <summary>An attached native view, or a view inside it.</summary>
    NativeView,
    /// <summary>A view GPUI didn't attach, such as a control the app or AppKit put in the titlebar.</summary>
    Other,
}

internal readonly record struct InputHolder(InputHolderKind Kind, NativeViewId Id = default)
{
    public static InputHolder Window => new(InputHolderKind.Window);
    public static InputHolder GpuiView => new(InputHolderKind.GpuiView);
    public static InputHolder Other => new(InputHolderKind.Other);
    public static InputHolder NativeView(NativeViewId id) => new(InputHolderKind.NativeView, id);
}

/// <summary>The native view GPUI has focused (Rust's <c>FocusedNativeView</c>).</summary>
/// <param name="Shown">Whether it is on screen: a view can be focused before it is shown, and stays focused when hidden.</param>
/// <param name="Declined">Whether it was asked to take keyboard input and didn't.</param>
internal readonly record struct FocusedNativeView(NativeViewId Id, bool Shown, bool Declined);

/// <summary>A view keyboard input is moved to so that it matches GPUI's focus: the GPUI view for null <see cref="NativeView"/>.</summary>
internal readonly record struct InputTarget(NativeViewId? NativeView);

/// <summary>The decisions of Rust's <c>native_views.rs</c> that need no AppKit, so they are tested on every OS.</summary>
internal static class NativeViewRouting
{
    /// <summary>Where keyboard input should move so that it matches GPUI's focus, or null to leave it with <paramref name="current"/>.</summary>
    public static InputTarget? InputTargetForFocus(FocusedNativeView? focused, InputHolder current)
    {
        (InputTarget target, InputHolder holder) = focused is { Shown: true, Declined: false } shown
            ? (new InputTarget(shown.Id), InputHolder.NativeView(shown.Id))
            // A hidden view can't take keyboard input until it is shown, and one that declined would only decline again.
            : (new InputTarget(null), InputHolder.GpuiView);
        return current.Kind != InputHolderKind.Other && current != holder ? target : null;
    }

    /// <summary>
    /// Whether <paramref name="requested"/> may take keyboard input from <paramref name="current"/> when AppKit or the view
    /// itself asks. <paramref name="clicked"/> is the native view a press is being delivered to;
    /// <paramref name="voiceOverReachesIt"/> is whether VoiceOver is on and the requested view is shown.
    /// </summary>
    public static bool MayTakeInput(InputHolder requested, InputHolder current, FocusedNativeView? focused, NativeViewId? clicked, bool voiceOverReachesIt) =>
        requested.Kind switch
        {
            // AppKit offers the GPUI view keyboard input on every press inside it. While GPUI's focus stays on a shown
            // native view that has it, taking it and handing it straight back would make the view lose and regain it.
            InputHolderKind.GpuiView => !(focused is { Shown: true } f && current == InputHolder.NativeView(f.Id)),
            // Web views ask on their own, such as when a page script focuses its window. Only GPUI's focus, a click, or
            // VoiceOver's cursor may move it.
            InputHolderKind.NativeView => (focused is { } g && g.Id == requested.Id) || clicked == requested.Id || voiceOverReachesIt,
            InputHolderKind.Window or InputHolderKind.Other => true,
        };

    /// <summary>The views a scene shows, from back to front, each once (the scene's native views are in paint order).</summary>
    public static void SceneStacking(IReadOnlyList<PaintNativeView> painted, List<NativeViewId> stacking)
    {
        stacking.Clear();
        foreach (PaintNativeView view in painted)
        {
            if (!stacking.Contains(view.Id))
            {
                stacking.Add(view.Id);
            }
        }
    }

    /// <summary>
    /// How far forward a content-view subview belongs (Rust's <c>Stacking::rank</c>), greater in front: the shown native
    /// views just behind the GPUI view in the scene's order, hidden ones behind them, and other subviews where they were
    /// on their side of the GPUI view.
    /// </summary>
    /// <param name="frontToBack">The containers of the views the scene shows, starting with the one painted last.</param>
    /// <param name="attached">Every attached view's container.</param>
    /// <param name="current">The subviews in their current order, from the back.</param>
    public static (int Group, int Order) StackingRank(nint view, nint gpuiView, IReadOnlyList<nint> frontToBack, IReadOnlyList<nint> attached, IReadOnlyList<nint> current)
    {
        if (view == gpuiView)
        {
            return (3, 0);
        }
        int shown = IndexOf(frontToBack, view);
        if (shown >= 0)
        {
            return (2, frontToBack.Count - shown);
        }
        if (IndexOf(attached, view) >= 0)
        {
            return (1, 0);
        }
        int place = IndexOf(current, view);
        // A view the app put in front of GPUI's content stays there; others (such as a window's blur) stay at the back.
        return place > IndexOf(current, gpuiView) ? (4, Math.Max(place, 0)) : (0, Math.Max(place, 0));
    }

    /// <summary><see cref="StackingRank"/> as an <c>NSComparisonResult</c> for <c>sortSubviewsUsingFunction:context:</c>.</summary>
    public static long CompareStacking(nint first, nint second, nint gpuiView, IReadOnlyList<nint> frontToBack, IReadOnlyList<nint> attached, IReadOnlyList<nint> current) =>
        StackingRank(first, gpuiView, frontToBack, attached, current).CompareTo(StackingRank(second, gpuiView, frontToBack, attached, current)) switch
        {
            < 0 => -1, // NSOrderedAscending
            0 => 0,
            > 0 => 1,
        };

    private static int IndexOf(IReadOnlyList<nint> list, nint value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == value)
            {
                return i;
            }
        }
        return -1;
    }
}

/// <summary>Mouse buttons, by number, whose presses went to a native view: GPUI was told of each and is owed its release.</summary>
internal sealed class ButtonsPressedInView
{
    private readonly List<long> _buttons = [];

    public void NotePressed(long button)
    {
        if (!_buttons.Contains(button))
        {
            _buttons.Add(button);
        }
    }

    /// <summary>Returns whether GPUI is owed the release of <paramref name="button"/>, which settles it.</summary>
    public bool TakePressed(long button) => _buttons.Remove(button);
}
