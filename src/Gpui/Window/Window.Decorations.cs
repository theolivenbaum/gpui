namespace Gpui;

/// <summary>An edge or corner of a window, for interactive resizing.</summary>
public enum ResizeEdge : byte
{
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left,
    TopLeft,
}

/// <summary>Which edges of a window are tiled against the screen or other windows.</summary>
public readonly record struct Tiling(bool Top, bool Left, bool Right, bool Bottom)
{
    public static Tiling Tiled => new(true, true, true, true);

    public bool IsTiled => Top || Left || Right || Bottom;
}

/// <summary>Who draws a window's decorations: the window system, or the app (with the edges' tiling).</summary>
public readonly record struct Decorations(WindowDecorations Kind, Tiling Tiling)
{
    public static Decorations Server => new(WindowDecorations.Server, default);

    public static Decorations Client(Tiling tiling) => new(WindowDecorations.Client, tiling);
}

/// <summary>The window controls the platform supports.</summary>
public readonly record struct WindowControls(bool Fullscreen, bool Maximize, bool Minimize, bool WindowMenu)
{
    public static WindowControls All => new(true, true, true, true);
}

/// <summary>An area of an app-drawn titlebar that acts as a native window control.</summary>
public enum WindowControlArea : byte
{
    Drag,
    Close,
    Max,
    Min,
}

public sealed partial class Window
{
    private Pixels? _clientInset;

    /// <summary>Hands the current pointer press to the window system to move the window.</summary>
    public void StartWindowMove() => PlatformWindow.StartWindowMove();

    /// <summary>Starts an interactive resize from <paramref name="edge"/> if the window is resizable.</summary>
    public void StartWindowResize(ResizeEdge edge)
    {
        if (IsResizable)
        {
            PlatformWindow.StartWindowResize(edge);
        }
    }

    public void ShowWindowMenu(Point<Pixels> position) => PlatformWindow.ShowWindowMenu(position);

    /// <summary>Sets the width of invisible client-side decorations.</summary>
    public void SetClientInset(Pixels inset)
    {
        _clientInset = inset;
        PlatformWindow.SetClientInset(inset);
    }

    public Pixels? ClientInset => _clientInset;

    public void RequestDecorations(WindowDecorations decorations) => PlatformWindow.RequestDecorations(decorations);

    public Decorations WindowDecorations => PlatformWindow.Decorations;

    public WindowControls WindowControls => PlatformWindow.WindowControls;

    public bool IsMaximized => PlatformWindow.IsMaximized;

    public bool IsResizable => Options.IsResizable;

    public void TitlebarDoubleClick() => PlatformWindow.TitlebarDoubleClick();

    /// <summary>Asks the window system to draw the user's attention to this window if it isn't active.</summary>
    public void RequestAttention() => PlatformWindow.RequestAttention();

    /// <summary>
    /// Limits where the window receives pointer input (Rust's <c>set_input_region</c>): null restores the
    /// whole window, an empty list lets every click through to what is below.
    /// </summary>
    public void SetInputRegion(IReadOnlyList<Bounds<Pixels>>? region) => PlatformWindow.SetInputRegion(region);

    /// <summary>Plays the desktop's alert sound (Rust's <c>play_system_bell</c>).</summary>
    public void PlaySystemBell() => PlatformWindow.PlaySystemBell();

    /// <summary>
    /// Asks the compositor to keep other surfaces out of <paramref name="zone"/> pixels along the anchored edge (Rust's
    /// <c>set_exclusive_zone</c>). Wayland layer-shell windows only.
    /// </summary>
    public void SetExclusiveZone(Pixels zone) => PlatformWindow.SetExclusiveZone(zone);

    /// <summary>
    /// Sets which anchored edge the exclusive zone applies to, to disambiguate a corner-anchored surface (Rust's
    /// <c>set_exclusive_edge</c>). An edge that isn't a single anchored edge is ignored. Wayland layer-shell windows only.
    /// </summary>
    public void SetExclusiveEdge(Gpui.LayerShell.Anchor edge) => PlatformWindow.SetExclusiveEdge(edge);

    /// <summary>Marks <paramref name="hitbox"/> as a window control. Called during paint.</summary>
    public void InsertWindowControlHitbox(WindowControlArea area, Hitbox hitbox) => _nextFrame.WindowControlHitboxes.Add((area, hitbox.Id));

    private readonly HitTest _controlHitTest = new();

    /// <summary>The topmost window control at <paramref name="position"/> in the last frame, for the platform's hit testing.</summary>
    public WindowControlArea? WindowControlAreaAt(Point<Pixels> position)
    {
        Frame frame = _renderedFrame;
        if (frame.WindowControlHitboxes.Count == 0)
        {
            return null;
        }
        _controlHitTest.Compute(frame.Hitboxes, position);
        foreach (HitboxId id in _controlHitTest.Ids)
        {
            foreach ((WindowControlArea area, HitboxId hitbox) in frame.WindowControlHitboxes)
            {
                if (hitbox == id)
                {
                    return area;
                }
            }
        }
        return null;
    }
}
