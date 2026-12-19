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
    /// True if this keystroke (as typed) matches a binding's keystroke: same key and modifiers, or
    /// the binding names the typed character (e.g. <c>"?"</c> matches shift-/).
    /// </summary>
    public bool Matches(Keystroke binding)
    {
        if (Modifiers == binding.Modifiers && string.Equals(Key, binding.Key, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return KeyChar is { Length: > 0 } typed
            && typed == binding.Key
            && (Modifiers & ~Modifiers.Shift) == (binding.Modifiers & ~Modifiers.Shift);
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

public enum TouchPhase : byte
{
    Started,
    Moved,
    Ended,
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

public sealed record ModifiersChangedEvent(Modifiers Modifiers) : PlatformInput;

public abstract record MouseEvent(Point<Pixels> Position, Modifiers Modifiers) : PlatformInput;

public sealed record MouseDownEvent(MouseButton Button, Point<Pixels> Position, Modifiers Modifiers, int ClickCount = 1, bool FirstMouse = false) : MouseEvent(Position, Modifiers);

public sealed record MouseUpEvent(MouseButton Button, Point<Pixels> Position, Modifiers Modifiers, int ClickCount = 1) : MouseEvent(Position, Modifiers);

public sealed record MouseMoveEvent(Point<Pixels> Position, MouseButton? PressedButton, Modifiers Modifiers) : MouseEvent(Position, Modifiers)
{
    public bool Dragging => PressedButton == MouseButton.Left;
}

public sealed record MouseExitEvent(Point<Pixels> Position, MouseButton? PressedButton, Modifiers Modifiers) : MouseEvent(Position, Modifiers);

public sealed record ScrollWheelEvent(Point<Pixels> Position, ScrollDelta Delta, Modifiers Modifiers, TouchPhase TouchPhase = TouchPhase.Moved) : MouseEvent(Position, Modifiers);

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

public enum FileDropPhase : byte
{
    Entered,
    Pending,
    Submit,
    Exited,
}

/// <summary>A completed click: the mouse went down and up on the same element.</summary>
public sealed record ClickEvent(MouseDownEvent Down, MouseUpEvent Up)
{
    public Modifiers Modifiers => Up.Modifiers;

    public Point<Pixels> Position => Up.Position;

    public int ClickCount => Up.ClickCount;

    public bool IsKeyboard => false;
}

/// <summary>What the platform should do with an event after GPUI saw it.</summary>
public readonly record struct DispatchEventResult(bool Propagate, bool DefaultPrevented);

/// <summary>Event dispatch phase: capture runs root→leaf, bubble leaf→root.</summary>
public enum DispatchPhase : byte
{
    Bubble,
    Capture,
}
