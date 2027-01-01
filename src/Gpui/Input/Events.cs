namespace Gpui;

/// <summary>Modifier keys held during an input event.</summary>
[Flags]
public enum Modifiers : byte
{
    None = 0,
    Control = 1 << 0,
    Alt = 1 << 1,
    Shift = 1 << 2,
    /// <summary>Command on macOS, the Windows key on Windows, Super on Linux.</summary>
    Platform = 1 << 3,
    Function = 1 << 4,
}

public static class ModifiersExtensions
{
    /// <summary>The platform's primary shortcut modifier: Command on macOS, Control elsewhere.</summary>
    public static Modifiers Secondary => OperatingSystem.IsMacOS() ? Modifiers.Platform : Modifiers.Control;

    public static bool Has(this Modifiers modifiers, Modifiers flag) => (modifiers & flag) == flag;
}

/// <summary>A key press: modifiers, the key's name, and the character it would type.</summary>
public sealed record Keystroke(Modifiers Modifiers, string Key, string? KeyChar = null)
{
    /// <summary>Parses <c>"ctrl-shift-a"</c>, <c>"cmd-s"</c>, <c>"secondary-c"</c>, <c>"alt-s>ß"</c>.</summary>
    public static Keystroke Parse(string source)
    {
        if (!TryParse(source, out Keystroke? keystroke))
        {
            throw new FormatException($"Invalid keystroke '{source}'.");
        }
        return keystroke;
    }

    public static bool TryParse(string source, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Keystroke? keystroke)
    {
        keystroke = null;
        Modifiers modifiers = Modifiers.None;
        string? key = null;
        string? keyChar = null;
        string[] components = source.Split('-');
        for (int i = 0; i < components.Length; i++)
        {
            string component = components[i];
            bool isLast = i == components.Length - 1;
            switch (component.ToLowerInvariant())
            {
                case "ctrl" when !isLast:
                    modifiers |= Modifiers.Control;
                    continue;
                case "alt" when !isLast:
                    modifiers |= Modifiers.Alt;
                    continue;
                case "shift" when !isLast:
                    modifiers |= Modifiers.Shift;
                    continue;
                case "fn" when !isLast:
                    modifiers |= Modifiers.Function;
                    continue;
                case "cmd" or "super" or "win" when !isLast:
                    modifiers |= Modifiers.Platform;
                    continue;
                case "secondary" when !isLast:
                    modifiers |= ModifiersExtensions.Secondary;
                    continue;
                default:
                    break;
            }
            if (component.Length == 0 && source.EndsWith('-'))
            {
                key = "-";
                break;
            }
            if (!isLast)
            {
                return false;
            }
            int arrow = component.IndexOf('>', StringComparison.Ordinal);
            if (arrow > 0)
            {
                key = component[..arrow];
                keyChar = component[(arrow + 1)..];
            }
            else
            {
                key = component;
            }
        }
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }
        keystroke = new Keystroke(modifiers, key.Length == 1 ? key.ToLowerInvariant() : key, keyChar);
        return true;
    }

    /// <summary>
    /// True if this keystroke (as typed) matches a binding's keystroke (Rust's <c>should_match</c>): same key and
    /// modifiers, or the binding names the typed character (e.g. <c>"?"</c> matches shift-/) with the modifiers that
    /// didn't go into typing it. Alt and Shift produce characters, and so does Control while Alt is held, because
    /// AltGr is reported as ctrl-alt; Control alone and Platform stay part of the shortcut (<c>ctrl-ö</c>).
    /// </summary>
    public bool Matches(Keystroke binding)
    {
        if (Modifiers == binding.Modifiers && string.Equals(Key, binding.Key, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (KeyChar is not { Length: > 0 } typed || typed == Key)
        {
            return false;
        }
        Modifiers remaining = Modifiers & Modifiers.Platform;
        if (Modifiers.Has(Modifiers.Control) && !Modifiers.Has(Modifiers.Alt))
        {
            remaining |= Modifiers.Control;
        }
        return typed == binding.Key && binding.Modifiers == remaining;
    }

    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Modifiers.Has(Modifiers.Control)) parts.Add("ctrl");
        if (Modifiers.Has(Modifiers.Alt)) parts.Add("alt");
        if (Modifiers.Has(Modifiers.Shift)) parts.Add("shift");
        if (Modifiers.Has(Modifiers.Platform)) parts.Add(OperatingSystem.IsMacOS() ? "cmd" : "super");
        if (Modifiers.Has(Modifiers.Function)) parts.Add("fn");
        parts.Add(Key);
        return string.Join('-', parts);
    }
}

public enum MouseButton : byte
{
    Left,
    Right,
    Middle,
    Back,
    Forward,
}

/// <summary>The phase of a touch, or of a gesture or scroll that reports one (Rust's <c>TouchPhase</c>).</summary>
public enum TouchPhase : byte
{
    /// <summary>The touch started.</summary>
    Started,
    /// <summary>The touch is moving.</summary>
    Moved,
    /// <summary>The touch ended.</summary>
    Ended,
    /// <summary>
    /// The system took the touch and it will not end normally. Consumers must fully unwind any in-progress interaction,
    /// treating the touch as if it never committed.
    /// </summary>
    Cancelled,
}

/// <summary>The kind of input that produced a <see cref="ScrollWheelEvent"/> (Rust's <c>ScrollSource</c>).</summary>
public enum ScrollSource : byte
{
    /// <summary>A pointing device: a mouse wheel or a trackpad.</summary>
    Pointer,
    /// <summary>A finger panning on a touchscreen, recognized by GPUI, including the momentum it synthesizes after the finger lifts.</summary>
    Touch,
}

public enum ScrollDeltaKind : byte
{
    Pixels,
    Lines,
}

/// <summary>Scroll amount in pixels (trackpads) or lines (wheels).</summary>
public readonly record struct ScrollDelta(ScrollDeltaKind Kind, float X, float Y)
{
    public static ScrollDelta FromPixels(Point<Pixels> delta) => new(ScrollDeltaKind.Pixels, delta.X.Value, delta.Y.Value);

    public static ScrollDelta FromLines(float x, float y) => new(ScrollDeltaKind.Lines, x, y);

    public Point<Pixels> PixelDelta(Pixels lineHeight) => Kind switch
    {
        ScrollDeltaKind.Pixels => new(X, Y),
        ScrollDeltaKind.Lines => new(lineHeight * X, lineHeight * Y),
    };
}

/// <summary>Every input event a platform window delivers.</summary>
public abstract record PlatformInput;

public sealed record KeyDownEvent(Keystroke Keystroke, bool IsHeld = false) : PlatformInput;

public sealed record KeyUpEvent(Keystroke Keystroke) : PlatformInput;

/// <summary>The state of the capslock key (Rust's <c>Capslock</c>).</summary>
public readonly record struct Capslock(bool On);

/// <summary>The modifier keys or capslock changed (Rust's <c>ModifiersChangedEvent</c>).</summary>
public sealed record ModifiersChangedEvent(Modifiers Modifiers, Capslock Capslock = default) : PlatformInput;

public abstract record MouseEvent(Point<Pixels> Position, Modifiers Modifiers) : PlatformInput;

public sealed record MouseDownEvent(MouseButton Button, Point<Pixels> Position, Modifiers Modifiers, int ClickCount = 1, bool FirstMouse = false) : MouseEvent(Position, Modifiers);

public sealed record MouseUpEvent(MouseButton Button, Point<Pixels> Position, Modifiers Modifiers, int ClickCount = 1) : MouseEvent(Position, Modifiers);

public sealed record MouseMoveEvent(Point<Pixels> Position, MouseButton? PressedButton, Modifiers Modifiers) : MouseEvent(Position, Modifiers)
{
    public bool Dragging => PressedButton == MouseButton.Left;
}

public sealed record MouseExitEvent(Point<Pixels> Position, MouseButton? PressedButton, Modifiers Modifiers) : MouseEvent(Position, Modifiers);

public sealed record ScrollWheelEvent(Point<Pixels> Position, ScrollDelta Delta, Modifiers Modifiers, TouchPhase TouchPhase = TouchPhase.Moved, ScrollSource Source = ScrollSource.Pointer) : MouseEvent(Position, Modifiers);

/// <summary>
/// A pinch-to-zoom gesture (Rust's <c>PinchEvent</c>): <see cref="Delta"/> is the zoom change of this step,
/// positive to zoom in (0.1 is 10% larger).
/// </summary>
public sealed record PinchEvent(Point<Pixels> Position, float Delta, Modifiers Modifiers, TouchPhase Phase) : MouseEvent(Position, Modifiers);

/// <summary>The stage of a pressure click (Rust's <c>PressureStage</c>).</summary>
public enum PressureStage : byte
{
    /// <summary>No pressure.</summary>
    Zero,
    /// <summary>Normal click pressure.</summary>
    Normal,
    /// <summary>High pressure, enough to trigger a force click.</summary>
    Force,
}

/// <summary>
/// A change in how hard a force-sensitive trackpad is pressed (Rust's <c>MousePressureEvent</c>). Only macOS reports
/// these; on Linux and Windows, as in Rust, no backend produces them.
/// </summary>
/// <param name="Pressure">The pressure of the current stage, between 0 and 1.</param>
public sealed record MousePressureEvent(float Pressure, PressureStage Stage, Point<Pixels> Position, Modifiers Modifiers) : MouseEvent(Position, Modifiers);

public sealed record FileDropEvent(Point<Pixels> Position, IReadOnlyList<string> Paths, FileDropPhase Phase) : PlatformInput;

/// <summary>
/// Files dragged into a window from outside the app, e.g. from the OS file manager (Rust's <c>ExternalPaths</c>). While
/// such a drag is over a window it is the app's active drag with this value, so <c>Div.OnDrop&lt;ExternalPaths&gt;</c>,
/// <c>DragOver&lt;ExternalPaths&gt;</c> and <c>OnDragMove&lt;ExternalPaths&gt;</c> see it like an in-app drag.
/// </summary>
public sealed class ExternalPaths(IReadOnlyList<string> paths)
{
    /// <summary>The dropped paths, in the order the platform offered them.</summary>
    public IReadOnlyList<string> Paths { get; } = paths;

    public override string ToString() => $"ExternalPaths({string.Join(", ", Paths)})";
}

public enum FileDropPhase : byte
{
    Entered,
    Pending,
    Submit,
    Exited,

    /// <summary>A native drag this window started (an <see cref="ExternalDragPayload"/>) ended, dropped or cancelled.</summary>
    Ended,
}

/// <summary>What a drag that leaves the window hands the platform (Rust's <c>ExternalDragPayload</c>).</summary>
public abstract record ExternalDragPayload
{
    private ExternalDragPayload()
    {
    }

    /// <summary>Real on-disk paths, offered as an outbound file drag (<c>text/uri-list</c> on Linux).</summary>
    public sealed record Files(FileDragPaths Paths) : ExternalDragPayload;
}

/// <summary>
/// Paths for a native file drag, each with whether it is a directory (Rust's <c>FileDragPaths</c>). Relative paths are
/// resolved against the current directory, because the receiving app would resolve them against its own; paths that
/// can't be resolved, such as empty ones, are left out.
/// </summary>
public sealed class FileDragPaths
{
    private readonly List<(string Path, bool IsDirectory)> _paths = [];

    public FileDragPaths(IEnumerable<(string Path, bool IsDirectory)> paths)
    {
        foreach ((string path, bool isDirectory) in paths)
        {
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }
            try
            {
                _paths.Add((System.IO.Path.GetFullPath(path), isDirectory));
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or System.IO.PathTooLongException)
            {
            }
        }
    }

    public IReadOnlyList<(string Path, bool IsDirectory)> Paths => _paths;

    public bool IsEmpty => _paths.Count == 0;
}

/// <summary>The key that activated a focused element (Rust's <c>KeyboardButton</c>).</summary>
public enum KeyboardButton : byte
{
    Enter,
    Space,
}

/// <summary>A click from pressing and releasing Enter or Space on a focused element (Rust's <c>KeyboardClickEvent</c>).</summary>
public sealed record KeyboardClickEvent(KeyboardButton Button, Bounds<Pixels> Bounds);

/// <summary>
/// A completed click (Rust's <c>ClickEvent</c>): the mouse went down and up on the same element (<see cref="Down"/> and
/// <see cref="Up"/>), or Enter/Space was pressed and released on the focused element (<see cref="Keyboard"/>).
/// </summary>
public sealed record ClickEvent
{
    public ClickEvent(MouseDownEvent down, MouseUpEvent up)
    {
        Down = down;
        Up = up;
    }

    public ClickEvent(KeyboardClickEvent keyboard) => Keyboard = keyboard;

    /// <summary>The press of a mouse click; null for keyboard clicks.</summary>
    public MouseDownEvent? Down { get; }

    /// <summary>The release of a mouse click; null for keyboard clicks.</summary>
    public MouseUpEvent? Up { get; }

    /// <summary>The key of a keyboard click; null for mouse clicks.</summary>
    public KeyboardClickEvent? Keyboard { get; }

    /// <summary>The modifiers at the mouse up; keyboard clicks never have modifiers.</summary>
    public Modifiers Modifiers => Up?.Modifiers ?? Modifiers.None;

    /// <summary>Where the mouse was released, or the bottom left of the clicked element for keyboard clicks.</summary>
    public Point<Pixels> Position => Keyboard is { } keyboard ? keyboard.Bounds.BottomLeft : Up!.Position;

    /// <summary>Where the mouse was released; null for keyboard clicks.</summary>
    public Point<Pixels>? MousePosition => Up?.Position;

    /// <summary>The click count of the mouse up; always 1 for keyboard clicks.</summary>
    public int ClickCount => Up?.ClickCount ?? 1;

    public bool IsKeyboard => Keyboard is not null;

    public bool IsRightClick => Down is { Button: MouseButton.Right } && Up is { Button: MouseButton.Right };

    public bool IsMiddleClick => Down is { Button: MouseButton.Middle } && Up is { Button: MouseButton.Middle };

    /// <summary>Keyboard clicks, and left-button mouse clicks (Rust's <c>standard_click</c>).</summary>
    public bool StandardClick => Keyboard is not null || (Down is { Button: MouseButton.Left } && Up is { Button: MouseButton.Left });

    /// <summary>Whether this was the click that focused the window (Rust's <c>first_focus</c>); false for keyboard clicks.</summary>
    public bool FirstFocus => Down?.FirstMouse ?? false;
}

/// <summary>What the platform should do with an event after GPUI saw it.</summary>
public readonly record struct DispatchEventResult(bool Propagate, bool DefaultPrevented);

/// <summary>Event dispatch phase: capture runs root→leaf, bubble leaf→root.</summary>
public enum DispatchPhase : byte
{
    Bubble,
    Capture,
}
