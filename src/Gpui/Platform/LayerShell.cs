namespace Gpui.LayerShell;

/// <summary>The layer a layer-shell surface is rendered on (Rust's <c>layer_shell::Layer</c>). Order within a layer is undefined.</summary>
public enum Layer : byte
{
    /// <summary>The background layer, typically used for wallpapers.</summary>
    Background,

    /// <summary>The bottom layer.</summary>
    Bottom,

    /// <summary>The top layer, typically used for fullscreen windows.</summary>
    Top,

    /// <summary>The overlay layer, for surfaces that should always be on top (the default).</summary>
    Overlay,
}

/// <summary>
/// The screen edges a layer-shell surface is anchored to (Rust's <c>layer_shell::Anchor</c>), in any combination:
/// <c>Left | Right</c> stretches the surface across the screen's width.
/// </summary>
[Flags]
public enum Anchor : uint
{
    None = 0,
    Top = 1,
    Bottom = 2,
    Left = 4,
    Right = 8,
}

/// <summary>How keyboard input reaches a layer-shell surface (Rust's <c>layer_shell::KeyboardInteractivity</c>).</summary>
public enum KeyboardInteractivity : byte
{
    /// <summary>No keyboard input; the surface can't take keyboard focus.</summary>
    None,

    /// <summary>Exclusive keyboard focus while above the shell surface layer and no other layer surface is above it.</summary>
    Exclusive,

    /// <summary>Focusable like a normal window (the default).</summary>
    OnDemand,
}

/// <summary>Options for a <see cref="WindowKind.LayerShell"/> window (Rust's <c>LayerShellOptions</c>).</summary>
public sealed record LayerShellOptions
{
    /// <summary>The surface's namespace, which compositors use to apply rules. Fixed once the surface exists.</summary>
    public string Namespace { get; init; } = "";

    public Layer Layer { get; init; } = Layer.Overlay;

    public Anchor Anchor { get; init; }

    /// <summary>Asks the compositor to keep other surfaces out of this area.</summary>
    public Pixels? ExclusiveZone { get; init; }

    /// <summary>The edge the exclusive zone applies to; deduced from the anchor when null. Must be one anchored edge.</summary>
    public Anchor? ExclusiveEdge { get; init; }

    /// <summary>Margins between the surface and its anchor edges, in CSS order: top, right, bottom, left.</summary>
    public (Pixels Top, Pixels Right, Pixels Bottom, Pixels Left)? Margin { get; init; }

    public KeyboardInteractivity KeyboardInteractivity { get; init; } = KeyboardInteractivity.OnDemand;
}

/// <summary>The compositor doesn't support <c>zwlr_layer_shell_v1</c> (Rust's <c>LayerShellNotSupportedError</c>).</summary>
public sealed class LayerShellNotSupportedException() : InvalidOperationException("Compositor doesn't support zwlr_layer_shell_v1");
