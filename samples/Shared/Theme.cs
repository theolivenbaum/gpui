namespace Gpui.Samples;

/// <summary>
/// The macOS-like design tokens every sample uses, so the five apps look like one family. Values follow
/// macOS's system colors and metrics (Big Sur and later): neutral grey window backgrounds, white content
/// surfaces, hairline separators, a blue accent, 6–10 px radii and soft, low shadows.
/// </summary>
public sealed record Theme
{
    public required bool IsDark { get; init; }

    /// <summary>The window background behind sidebars and toolbars.</summary>
    public required Hsla WindowBackground { get; init; }
    /// <summary>The translucent-looking sidebar fill (source lists).</summary>
    public required Hsla Sidebar { get; init; }
    /// <summary>Content surfaces: lists, editors, cards.</summary>
    public required Hsla Surface { get; init; }
    /// <summary>Raised controls on a surface: buttons, text fields, segmented controls.</summary>
    public required Hsla Control { get; init; }
    public required Hsla ControlHover { get; init; }
    public required Hsla ControlPressed { get; init; }

    public required Hsla Text { get; init; }
    public required Hsla SecondaryText { get; init; }
    public required Hsla TertiaryText { get; init; }
    /// <summary>Hairline separators and control borders.</summary>
    public required Hsla Separator { get; init; }
    public required Hsla Border { get; init; }

    public required Hsla Accent { get; init; }
    public required Hsla AccentHover { get; init; }
    public required Hsla OnAccent { get; init; }
    /// <summary>Selected row in a source list or table when the window is key.</summary>
    public required Hsla Selection { get; init; }
    public required Hsla SelectionText { get; init; }
    /// <summary>Hovered row background.</summary>
    public required Hsla RowHover { get; init; }
    /// <summary>Focus ring around the focused control.</summary>
    public required Hsla FocusRing { get; init; }

    public required Hsla Red { get; init; }
    public required Hsla Orange { get; init; }
    public required Hsla Yellow { get; init; }
    public required Hsla Green { get; init; }
    public required Hsla Teal { get; init; }
    public required Hsla Blue { get; init; }
    public required Hsla Purple { get; init; }
    public required Hsla Pink { get; init; }

    /// <summary>The UI font (Inter, embedded by every sample; the closest open font to SF Pro).</summary>
    public const string FontFamily = "Inter";

    public const float RadiusSmall = 5;   // checkboxes, small buttons
    public const float RadiusMedium = 7;  // buttons, text fields, segmented controls, rows
    public const float RadiusLarge = 10;  // cards, popovers, panels
    public const float TitlebarHeight = 38;
    public const float SidebarWidth = 220;

    /// <summary>Body text size (macOS 13 pt; Inter runs slightly larger, so 13 px matches it visually).</summary>
    public const float TextBody = 13;
    public const float TextSmall = 11;
    public const float TextHeadline = 15;
    public const float TextTitle = 22;

    public static Hsla FromHex(uint rgb, float alpha = 1) => ((Hsla)Rgb(rgb)) with { A = alpha };

    public static Theme Light { get; } = new()
    {
        IsDark = false,
        WindowBackground = FromHex(0xececec),
        Sidebar = FromHex(0xe8e8ea),
        Surface = FromHex(0xffffff),
        Control = FromHex(0xffffff),
        ControlHover = FromHex(0xf5f5f7),
        ControlPressed = FromHex(0xe5e5ea),
        Text = FromHex(0x1d1d1f),
        SecondaryText = FromHex(0x6e6e73),
        TertiaryText = FromHex(0xa1a1a6),
        Separator = FromHex(0x000000, 0.09f),
        Border = FromHex(0x000000, 0.14f),
        Accent = FromHex(0x007aff),
        AccentHover = FromHex(0x0a84ff),
        OnAccent = FromHex(0xffffff),
        Selection = FromHex(0x007aff),
        SelectionText = FromHex(0xffffff),
        RowHover = FromHex(0x000000, 0.04f),
        FocusRing = FromHex(0x007aff, 0.45f),
        Red = FromHex(0xff3b30),
        Orange = FromHex(0xff9500),
        Yellow = FromHex(0xffcc00),
        Green = FromHex(0x34c759),
        Teal = FromHex(0x30b0c7),
        Blue = FromHex(0x007aff),
        Purple = FromHex(0xaf52de),
        Pink = FromHex(0xff2d55),
    };

    public static Theme Dark { get; } = new()
    {
        IsDark = true,
        WindowBackground = FromHex(0x242426),
        Sidebar = FromHex(0x2a2a2d),
        Surface = FromHex(0x1e1e1e),
        Control = FromHex(0x3a3a3c),
        ControlHover = FromHex(0x444446),
        ControlPressed = FromHex(0x505052),
        Text = FromHex(0xf5f5f7),
        SecondaryText = FromHex(0x98989d),
        TertiaryText = FromHex(0x636366),
        Separator = FromHex(0xffffff, 0.09f),
        Border = FromHex(0xffffff, 0.14f),
        Accent = FromHex(0x0a84ff),
        AccentHover = FromHex(0x409cff),
        OnAccent = FromHex(0xffffff),
        Selection = FromHex(0x0a84ff),
        SelectionText = FromHex(0xffffff),
        RowHover = FromHex(0xffffff, 0.05f),
        FocusRing = FromHex(0x0a84ff, 0.5f),
        Red = FromHex(0xff453a),
        Orange = FromHex(0xff9f0a),
        Yellow = FromHex(0xffd60a),
        Green = FromHex(0x30d158),
        Teal = FromHex(0x40c8e0),
        Blue = FromHex(0x0a84ff),
        Purple = FromHex(0xbf5af2),
        Pink = FromHex(0xff375f),
    };

    /// <summary>Forced by <c>--light</c>/<c>--dark</c> on the command line; otherwise follows the window's appearance.</summary>
    public static bool? ForcedDark { get; set; }

    /// <summary>The theme for <paramref name="window"/>: forced by the command line, else its system appearance.</summary>
    public static Theme For(Window window) =>
        (ForcedDark ?? window.Appearance is WindowAppearance.Dark or WindowAppearance.VibrantDark) ? Dark : Light;

    /// <summary>A soft macOS window/popover shadow.</summary>
    public BoxShadow[] PopoverShadow =>
    [
        new(FromHex(0x000000, IsDark ? 0.5f : 0.12f), new Point<Pixels>(Px(0), Px(8)), Px(24), Px(0), false),
        new(FromHex(0x000000, IsDark ? 0.4f : 0.08f), new Point<Pixels>(Px(0), Px(0)), Px(1), Px(0), false),
    ];

    /// <summary>The subtle shadow under raised controls (buttons, segmented controls, text fields).</summary>
    public BoxShadow[] ControlShadow =>
    [
        new(FromHex(0x000000, IsDark ? 0.3f : 0.06f), new Point<Pixels>(Px(0), Px(1)), Px(2), Px(0), false),
    ];
}
