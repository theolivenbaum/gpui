using System.Runtime.CompilerServices;

namespace Gpui.Samples;

/// <summary>
/// The visual language the samples are drawn in, independent of light or dark: macOS (Big Sur and later) or
/// Windows 11 (Fluent 2). Chosen with <c>--style macos|windows</c>; the default follows the host OS.
/// </summary>
public enum UiStyle : byte
{
    MacOS,
    Windows11,
}

/// <summary>Metrics that differ between <see cref="UiStyle"/>s: control sizes, radii and the type ramp.</summary>
public sealed record ThemeMetrics
{
    /// <summary>A regular push button, text field or segmented control (macOS 26, Fluent 32).</summary>
    public required float ControlHeight { get; init; }
    /// <summary>A small control (dense toolbars, inline buttons).</summary>
    public required float SmallControlHeight { get; init; }
    /// <summary>A large control (sheet and dialog buttons).</summary>
    public required float LargeControlHeight { get; init; }
    /// <summary>Corner radius of buttons, fields and segmented controls (macOS 7, Fluent 4).</summary>
    public required float ControlRadius { get; init; }
    /// <summary>Corner radius of checkboxes, list rows and small buttons (macOS 5, Fluent 4).</summary>
    public required float SmallRadius { get; init; }
    /// <summary>Corner radius of cards, popovers, menus and dialogs (macOS 10, Fluent 8).</summary>
    public required float CardRadius { get; init; }
    /// <summary>Height of the window's title strip (macOS: the plain titlebar; Windows: the caption row, 32 px).</summary>
    public required float TitlebarHeight { get; init; }
    /// <summary>Height of a toolbar (macOS: the unified titlebar-toolbar; Windows: the command bar below the caption row).</summary>
    public required float ToolbarHeight { get; init; }
    /// <summary>Height of a list or table row.</summary>
    public required float RowHeight { get; init; }
    /// <summary>Height of a sidebar (source list / NavigationView) item.</summary>
    public required float NavItemHeight { get; init; }
    public required float SidebarWidth { get; init; }
    /// <summary>Body text (macOS 13, Fluent Body 14).</summary>
    public required float BodyText { get; init; }
    /// <summary>Captions, secondary labels, status bars (macOS 11, Fluent Caption 12).</summary>
    public required float CaptionText { get; init; }
    /// <summary>Emphasized headings inside a pane (macOS headline 15, Fluent Body Strong 14).</summary>
    public required float HeadlineText { get; init; }
    /// <summary>Dialog and card titles (macOS 15, Fluent Subtitle 20), in <see cref="FontWeight.Semibold"/>.</summary>
    public required float SubtitleText { get; init; }
    /// <summary>Page titles (macOS 22, Fluent Title 28).</summary>
    public required float TitleText { get; init; }
}

/// <summary>
/// The design tokens every sample uses, so the apps look like one family. There are four token sets: macOS light and
/// dark (system colors and metrics of Big Sur and later: neutral grey window backgrounds, white content surfaces,
/// hairline separators, a blue accent, 5–10 px radii, soft low shadows) and Windows 11 light and dark (Fluent 2:
/// Mica-like #F3F3F3 / #202020 backgrounds with layer surfaces, accent #005FB8 / #60CDFF, 4 px control radius and
/// 8 px for cards, subtle elevation strokes). <see cref="For(Window)"/> picks the set for a window.
/// </summary>
public sealed record Theme
{
    public required UiStyle Style { get; init; }
    public required bool IsDark { get; init; }
    public bool IsWindows => Style == UiStyle.Windows11;
    public required ThemeMetrics Metrics { get; init; }

    /// <summary>The window background behind sidebars and toolbars (Windows: Mica).</summary>
    public required Hsla WindowBackground { get; init; }
    /// <summary>The sidebar fill (macOS source list; Windows NavigationView pane, which is Mica too).</summary>
    public required Hsla Sidebar { get; init; }
    /// <summary>Content surfaces: lists, editors (Windows: the content layer, flattened over Mica so it is opaque).</summary>
    public required Hsla Surface { get; init; }
    /// <summary>Cards and grouped settings panels on a surface or the window background.</summary>
    public required Hsla Card { get; init; }
    /// <summary>Menus, popovers, tooltips and dialogs.</summary>
    public required Hsla Popover { get; init; }
    /// <summary>The backdrop behind a document or canvas (Paint's canvas, a video preview).</summary>
    public required Hsla Canvas { get; init; }
    /// <summary>Raised controls on a surface: buttons, segmented controls.</summary>
    public required Hsla Control { get; init; }
    public required Hsla ControlHover { get; init; }
    public required Hsla ControlPressed { get; init; }
    /// <summary>Text field background at rest.</summary>
    public required Hsla Input { get; init; }
    /// <summary>Text field background while focused.</summary>
    public required Hsla InputFocused { get; init; }
    /// <summary>A recessed well: the segmented control's track, inset panels.</summary>
    public required Hsla Recess { get; init; }
    /// <summary>The unfilled part of a slider or progress bar.</summary>
    public required Hsla Track { get; init; }
    /// <summary>A slider's thumb and a switch's knob.</summary>
    public required Hsla Knob { get; init; }

    public required Hsla Text { get; init; }
    public required Hsla SecondaryText { get; init; }
    public required Hsla TertiaryText { get; init; }
    /// <summary>Labels of disabled controls.</summary>
    public required Hsla DisabledText { get; init; }
    /// <summary>Hairline separators.</summary>
    public required Hsla Separator { get; init; }
    /// <summary>Control borders.</summary>
    public required Hsla Border { get; init; }
    /// <summary>The strong outline of unchecked checkboxes, radio buttons and the off switch (Fluent ControlStrongStroke).</summary>
    public required Hsla StrongBorder { get; init; }

    public required Hsla Accent { get; init; }
    public required Hsla AccentHover { get; init; }
    public required Hsla AccentPressed { get; init; }
    /// <summary>Text and glyphs on <see cref="Accent"/> (white; black in Windows dark).</summary>
    public required Hsla OnAccent { get; init; }
    /// <summary>
    /// Selected row in a source list or table while it has focus (macOS: solid accent; Windows: a subtle fill, which
    /// <c>Controls.ListRow</c> marks with an accent pill).
    /// </summary>
    public required Hsla Selection { get; init; }
    public required Hsla SelectionText { get; init; }
    /// <summary>Selected row when the list isn't focused or the window isn't key.</summary>
    public required Hsla SelectionInactive { get; init; }
    public required Hsla SelectionInactiveText { get; init; }
    /// <summary>Hovered row background.</summary>
    public required Hsla RowHover { get; init; }
    /// <summary>The tint of every other row in a table.</summary>
    public required Hsla AlternateRow { get; init; }
    /// <summary>Focus ring around the focused control.</summary>
    public required Hsla FocusRing { get; init; }
    /// <summary>The dimming layer behind sheets and dialogs.</summary>
    public required Hsla Scrim { get; init; }

    public required Hsla Red { get; init; }
    public required Hsla Orange { get; init; }
    public required Hsla Yellow { get; init; }
    public required Hsla Green { get; init; }
    public required Hsla Teal { get; init; }
    public required Hsla Blue { get; init; }
    public required Hsla Purple { get; init; }
    public required Hsla Pink { get; init; }

    /// <summary>
    /// The folder icon color: Finder's blue on macOS, File Explorer's manila on Windows (a file-type color, kept warm
    /// in dark mode where <see cref="Yellow"/> turns lemon).
    /// </summary>
    public required Hsla Folder { get; init; }

    /// <summary>The embedded UI font (Inter, the closest open font to SF Pro). Prefer <see cref="Font"/>, which follows the style.</summary>
    public const string FontFamily = "Inter";

    /// <summary>
    /// The UI font for this style: Inter for macOS; for Windows 11, Segoe UI Variable when the system has it (Windows),
    /// else Inter. Segoe is not redistributable, so it is never bundled.
    /// </summary>
    public string Font => IsWindows ? s_windowsFont : FontFamily;

    // The constants below are the macOS metrics, kept for code that hasn't moved to Metrics yet.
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

    private static readonly ThemeMetrics s_macMetrics = new()
    {
        ControlHeight = 26,
        SmallControlHeight = 22,
        LargeControlHeight = 30,
        ControlRadius = RadiusMedium,
        SmallRadius = RadiusSmall,
        CardRadius = RadiusLarge,
        TitlebarHeight = TitlebarHeight,
        ToolbarHeight = 46,
        RowHeight = 26,
        NavItemHeight = 28,
        SidebarWidth = SidebarWidth,
        BodyText = TextBody,
        CaptionText = TextSmall,
        HeadlineText = TextHeadline,
        SubtitleText = TextHeadline,
        TitleText = TextTitle,
    };

    private static readonly ThemeMetrics s_windowsMetrics = new()
    {
        ControlHeight = 32,
        SmallControlHeight = 24,
        LargeControlHeight = 32,
        ControlRadius = 4,
        SmallRadius = 4,
        CardRadius = 8,
        TitlebarHeight = 32,
        ToolbarHeight = 48,
        RowHeight = 32,
        NavItemHeight = 36,
        SidebarWidth = 260,
        BodyText = 14,
        CaptionText = 12,
        HeadlineText = 14,
        SubtitleText = 20,
        TitleText = 28,
    };

    /// <summary>macOS, light.</summary>
    public static Theme Light { get; } = new()
    {
        Style = UiStyle.MacOS,
        IsDark = false,
        Metrics = s_macMetrics,
        WindowBackground = FromHex(0xececec),
        Sidebar = FromHex(0xe8e8ea),
        Surface = FromHex(0xffffff),
        Card = FromHex(0xffffff),
        Popover = FromHex(0xffffff),
        Canvas = FromHex(0xdfdfe2),
        Control = FromHex(0xffffff),
        ControlHover = FromHex(0xf5f5f7),
        ControlPressed = FromHex(0xe5e5ea),
        Input = FromHex(0xffffff),
        InputFocused = FromHex(0xffffff),
        Recess = FromHex(0x000000, 0.06f),
        Track = FromHex(0x000000, 0.10f),
        Knob = FromHex(0xffffff),
        Text = FromHex(0x1d1d1f),
        SecondaryText = FromHex(0x6e6e73),
        TertiaryText = FromHex(0xa1a1a6),
        DisabledText = FromHex(0x1d1d1f, 0.3f),
        Separator = FromHex(0x000000, 0.09f),
        Border = FromHex(0x000000, 0.14f),
        StrongBorder = FromHex(0x000000, 0.22f),
        Accent = FromHex(0x007aff),
        AccentHover = FromHex(0x0a84ff),
        AccentPressed = FromHex(0x006ee6),
        OnAccent = FromHex(0xffffff),
        Selection = FromHex(0x007aff),
        SelectionText = FromHex(0xffffff),
        SelectionInactive = FromHex(0xdcdcdc),
        SelectionInactiveText = FromHex(0x1d1d1f),
        RowHover = FromHex(0x000000, 0.04f),
        AlternateRow = FromHex(0x000000, 0.025f),
        FocusRing = FromHex(0x007aff, 0.45f),
        Scrim = FromHex(0x000000, 0.12f),
        Red = FromHex(0xff3b30),
        Orange = FromHex(0xff9500),
        Yellow = FromHex(0xffcc00),
        Green = FromHex(0x34c759),
        Teal = FromHex(0x30b0c7),
        Blue = FromHex(0x007aff),
        Purple = FromHex(0xaf52de),
        Pink = FromHex(0xff2d55),
        Folder = FromHex(0x007aff),
    };

    /// <summary>macOS, dark.</summary>
    public static Theme Dark { get; } = new()
    {
        Style = UiStyle.MacOS,
        IsDark = true,
        Metrics = s_macMetrics,
        WindowBackground = FromHex(0x242426),
        Sidebar = FromHex(0x2a2a2d),
        Surface = FromHex(0x1e1e1e),
        Card = FromHex(0x2a2a2c),
        Popover = FromHex(0x2c2c2e),
        Canvas = FromHex(0x141415),
        Control = FromHex(0x3a3a3c),
        ControlHover = FromHex(0x444446),
        ControlPressed = FromHex(0x505052),
        Input = FromHex(0x3a3a3c, 0.7f),
        InputFocused = FromHex(0x3a3a3c, 0.7f),
        Recess = FromHex(0x000000, 0.25f),
        Track = FromHex(0xffffff, 0.14f),
        Knob = FromHex(0xe8e8ed),
        Text = FromHex(0xf5f5f7),
        SecondaryText = FromHex(0x98989d),
        TertiaryText = FromHex(0x636366),
        DisabledText = FromHex(0xf5f5f7, 0.3f),
        Separator = FromHex(0xffffff, 0.09f),
        Border = FromHex(0xffffff, 0.14f),
        StrongBorder = FromHex(0xffffff, 0.24f),
        Accent = FromHex(0x0a84ff),
        AccentHover = FromHex(0x409cff),
        AccentPressed = FromHex(0x0071e3),
        OnAccent = FromHex(0xffffff),
        Selection = FromHex(0x0a84ff),
        SelectionText = FromHex(0xffffff),
        SelectionInactive = FromHex(0x464648),
        SelectionInactiveText = FromHex(0xf5f5f7),
        RowHover = FromHex(0xffffff, 0.05f),
        AlternateRow = FromHex(0xffffff, 0.03f),
        FocusRing = FromHex(0x0a84ff, 0.5f),
        Scrim = FromHex(0x000000, 0.35f),
        Red = FromHex(0xff453a),
        Orange = FromHex(0xff9f0a),
        Yellow = FromHex(0xffd60a),
        Green = FromHex(0x30d158),
        Teal = FromHex(0x40c8e0),
        Blue = FromHex(0x0a84ff),
        Purple = FromHex(0xbf5af2),
        Pink = FromHex(0xff375f),
        Folder = FromHex(0x0a84ff),
    };

    /// <summary>Windows 11, light (Fluent 2 light theme tokens).</summary>
    public static Theme WindowsLight { get; } = new()
    {
        Style = UiStyle.Windows11,
        IsDark = false,
        Metrics = s_windowsMetrics,
        WindowBackground = FromHex(0xf3f3f3),
        Sidebar = FromHex(0xf3f3f3),
        Surface = FromHex(0xfbfbfb),           // LayerFillColorDefault (white ~70%) over Mica, flattened
        Card = FromHex(0xffffff, 0.7f),        // CardBackgroundFillColorDefault
        Popover = FromHex(0xfcfcfc),           // AcrylicInAppFillColorDefault, flattened
        Canvas = FromHex(0xe6e6e6),
        Control = FromHex(0xffffff, 0.7f),     // ControlFillColorDefault
        ControlHover = FromHex(0xf9f9f9, 0.5f),
        ControlPressed = FromHex(0xf9f9f9, 0.3f),
        Input = FromHex(0xffffff, 0.7f),
        InputFocused = FromHex(0xffffff),
        Recess = FromHex(0x000000, 0.024f),    // ControlAltFillColorSecondary
        Track = FromHex(0x000000, 0.45f),      // ControlStrongFillColorDefault (slider rail)
        Knob = FromHex(0xffffff),              // ControlSolidFillColorDefault
        Text = FromHex(0x000000, 0.894f),
        SecondaryText = FromHex(0x000000, 0.62f),
        TertiaryText = FromHex(0x000000, 0.446f),
        DisabledText = FromHex(0x000000, 0.361f),
        Separator = FromHex(0x000000, 0.08f),
        Border = FromHex(0x000000, 0.075f),    // ControlStrokeColorDefault, a touch stronger
        StrongBorder = FromHex(0x000000, 0.45f),
        Accent = FromHex(0x005fb8),
        AccentHover = FromHex(0x1a6fbf),       // AccentFillColorSecondary (90%) over white
        AccentPressed = FromHex(0x3380c6),     // AccentFillColorTertiary (80%)
        OnAccent = FromHex(0xffffff),
        Selection = FromHex(0x000000, 0.06f),
        SelectionText = FromHex(0x000000, 0.894f),
        SelectionInactive = FromHex(0x000000, 0.045f),
        SelectionInactiveText = FromHex(0x000000, 0.894f),
        RowHover = FromHex(0x000000, 0.037f),  // SubtleFillColorSecondary
        AlternateRow = FromHex(0x000000, 0.018f),
        FocusRing = FromHex(0x000000, 0.894f), // FocusStrokeColorOuter
        Scrim = FromHex(0x000000, 0.3f),       // SmokeFillColorDefault
        Red = FromHex(0xc42b1c),
        Orange = FromHex(0xf7630c),
        Yellow = FromHex(0xffb900),
        Green = FromHex(0x0f7b0f),
        Teal = FromHex(0x00b7c3),
        Blue = FromHex(0x0078d4),
        Purple = FromHex(0x8764b8),
        Pink = FromHex(0xe3008c),
        Folder = FromHex(0xf0b429),
    };

    /// <summary>Windows 11, dark (Fluent 2 dark theme tokens).</summary>
    public static Theme WindowsDark { get; } = new()
    {
        Style = UiStyle.Windows11,
        IsDark = true,
        Metrics = s_windowsMetrics,
        WindowBackground = FromHex(0x202020),
        Sidebar = FromHex(0x202020),
        Surface = FromHex(0x272727),           // LayerFillColorDefault over Mica, flattened
        Card = FromHex(0xffffff, 0.05f),
        Popover = FromHex(0x2c2c2c),
        Canvas = FromHex(0x141414),
        Control = FromHex(0xffffff, 0.061f),
        ControlHover = FromHex(0xffffff, 0.084f),
        ControlPressed = FromHex(0xffffff, 0.033f),
        Input = FromHex(0xffffff, 0.061f),
        InputFocused = FromHex(0x1e1e1e),
        Recess = FromHex(0x000000, 0.1f),
        Track = FromHex(0xffffff, 0.545f),
        Knob = FromHex(0x454545),
        Text = FromHex(0xffffff),
        SecondaryText = FromHex(0xffffff, 0.786f),
        TertiaryText = FromHex(0xffffff, 0.544f),
        DisabledText = FromHex(0xffffff, 0.363f),
        Separator = FromHex(0xffffff, 0.084f),
        Border = FromHex(0xffffff, 0.07f),
        StrongBorder = FromHex(0xffffff, 0.545f),
        Accent = FromHex(0x60cdff),
        AccentHover = FromHex(0x5ab9e6),
        AccentPressed = FromHex(0x53a5cc),
        OnAccent = FromHex(0x000000),
        Selection = FromHex(0xffffff, 0.084f),
        SelectionText = FromHex(0xffffff),
        SelectionInactive = FromHex(0xffffff, 0.06f),
        SelectionInactiveText = FromHex(0xffffff),
        RowHover = FromHex(0xffffff, 0.061f),
        AlternateRow = FromHex(0xffffff, 0.025f),
        FocusRing = FromHex(0xffffff),
        Scrim = FromHex(0x000000, 0.3f),
        Red = FromHex(0xff99a4),
        Orange = FromHex(0xfc9b5f),
        Yellow = FromHex(0xfce100),
        Green = FromHex(0x6ccb5f),
        Teal = FromHex(0x5fd1d9),
        Blue = FromHex(0x60cdff),
        Purple = FromHex(0xb4a0ff),
        Pink = FromHex(0xff8ad8),
        Folder = FromHex(0xf3c64a),
    };

    /// <summary>The token set for <paramref name="style"/> in light or dark.</summary>
    public static Theme Get(UiStyle style, bool dark) => style switch
    {
        UiStyle.MacOS => dark ? Dark : Light,
        UiStyle.Windows11 => dark ? WindowsDark : WindowsLight,
    };

    /// <summary>The style of the OS the app runs on: Windows 11 on Windows, macOS everywhere else.</summary>
    public static UiStyle HostStyle => OperatingSystem.IsWindows() ? UiStyle.Windows11 : UiStyle.MacOS;

    /// <summary>The app-wide style: <c>--style</c> on the command line, else <see cref="HostStyle"/>.</summary>
    public static UiStyle CurrentStyle { get; set; } = HostStyle;

    /// <summary>Forced by <c>--light</c>/<c>--dark</c> on the command line; otherwise follows the window's appearance.</summary>
    public static bool? ForcedDark { get; set; }

    private sealed class WindowOverride
    {
        public UiStyle? Style;
        public bool? Dark;
    }

    private static readonly ConditionalWeakTable<Window, WindowOverride> s_overrides = new();

    /// <summary>
    /// Overrides the style and/or appearance of one window (the Controls gallery's switchers; tests that render each
    /// combination without touching the app-wide statics). Null keeps the app-wide choice. Refresh the window after.
    /// </summary>
    public static void Override(Window window, UiStyle? style, bool? dark)
    {
        WindowOverride entry = s_overrides.GetOrCreateValue(window);
        entry.Style = style;
        entry.Dark = dark;
    }

    /// <summary>The theme for <paramref name="window"/>: its override, else the command line, else its system appearance.</summary>
    public static Theme For(Window window)
    {
        UiStyle style = CurrentStyle;
        bool? dark = ForcedDark;
        if (s_overrides.TryGetValue(window, out WindowOverride? entry))
        {
            style = entry.Style ?? style;
            dark = entry.Dark ?? dark;
        }
        return Get(style, dark ?? window.Appearance is WindowAppearance.Dark or WindowAppearance.VibrantDark);
    }

    private static string s_windowsFont = FontFamily;

    /// <summary>
    /// Picks the Windows 11 UI font from the fonts <paramref name="cx"/> knows: Segoe UI Variable (Text), else Segoe UI,
    /// else the embedded Inter. <see cref="SampleApp"/> calls this once at startup.
    /// </summary>
    public static void ResolveFonts(App cx)
    {
        IReadOnlyList<string> names = cx.TextSystem.Platform.AllFontNames();
        ReadOnlySpan<string> candidates = ["Segoe UI Variable Text", "Segoe UI Variable", "Segoe UI"];
        foreach (string candidate in candidates)
        {
            foreach (string name in names)
            {
                if (string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    s_windowsFont = name;
                    return;
                }
            }
        }
        s_windowsFont = FontFamily;
    }

    private BoxShadow[]? _popoverShadow, _controlShadow, _accentControlShadow, _cardShadow, _dialogShadow, _tooltipShadow, _knobShadow;

    private static BoxShadow Shadow(float alpha, float y, float blur, uint rgb = 0x000000) =>
        new(FromHex(rgb, alpha), new Point<Pixels>(Px(0), Px(y)), Px(blur), Px(0), false);

    /// <summary>Menus and popovers: a soft macOS window shadow, or Fluent's flyout elevation (8 px).</summary>
    public BoxShadow[] PopoverShadow => _popoverShadow ??= (Style, IsDark) switch
    {
        (UiStyle.MacOS, false) => [Shadow(0.12f, 8, 24), Shadow(0.08f, 0, 1)],
        (UiStyle.MacOS, true) => [Shadow(0.5f, 8, 24), Shadow(0.4f, 0, 1)],
        (UiStyle.Windows11, false) => [Shadow(0.14f, 8, 16)],
        (UiStyle.Windows11, true) => [Shadow(0.26f, 8, 16)],
    };

    /// <summary>
    /// Under raised controls (buttons, segmented controls, text fields): macOS's 1 px soft shadow, or Fluent's
    /// elevation stroke (a darker bottom edge in light, a lighter top edge in dark).
    /// </summary>
    public BoxShadow[] ControlShadow => _controlShadow ??= (Style, IsDark) switch
    {
        (UiStyle.MacOS, false) => [Shadow(0.06f, 1, 2)],
        (UiStyle.MacOS, true) => [Shadow(0.3f, 1, 2)],
        (UiStyle.Windows11, false) => [Shadow(0.1f, 1, 0)],
        (UiStyle.Windows11, true) => [Shadow(0.045f, -1, 0, 0xffffff)],
    };

    /// <summary>Under accent-filled controls.</summary>
    public BoxShadow[] AccentControlShadow => _accentControlShadow ??= Style switch
    {
        UiStyle.MacOS => ControlShadow,
        UiStyle.Windows11 => [Shadow(IsDark ? 0.3f : 0.32f, 1, 0)],
    };

    /// <summary>Cards: a faint macOS shadow, or Fluent's 2 px card elevation.</summary>
    public BoxShadow[] CardShadow => _cardShadow ??= Style switch
    {
        UiStyle.MacOS => [Shadow(IsDark ? 0.2f : 0.04f, 1, 3)],
        UiStyle.Windows11 => [Shadow(IsDark ? 0.26f : 0.04f, 2, 4)],
    };

    /// <summary>Sheets and dialogs: macOS's large window shadow, or Fluent's 32 px dialog elevation.</summary>
    public BoxShadow[] DialogShadow => _dialogShadow ??= (Style, IsDark) switch
    {
        (UiStyle.MacOS, false) => [Shadow(0.2f, 12, 36), Shadow(0.1f, 0, 1)],
        (UiStyle.MacOS, true) => [Shadow(0.6f, 12, 36), Shadow(0.5f, 0, 1)],
        (UiStyle.Windows11, false) => [Shadow(0.19f, 32, 64), Shadow(0.15f, 2, 21)],
        (UiStyle.Windows11, true) => [Shadow(0.37f, 32, 64), Shadow(0.37f, 2, 21)],
    };

    /// <summary>Tooltips.</summary>
    public BoxShadow[] TooltipShadow => _tooltipShadow ??= Style switch
    {
        UiStyle.MacOS => PopoverShadow,
        UiStyle.Windows11 => [Shadow(IsDark ? 0.26f : 0.14f, 4, 8)],
    };

    /// <summary>Under a slider thumb or switch knob.</summary>
    public BoxShadow[] KnobShadow => _knobShadow ??= Style switch
    {
        UiStyle.MacOS => [Shadow(IsDark ? 0.5f : 0.22f, 1, 3)],
        UiStyle.Windows11 => [Shadow(IsDark ? 0.3f : 0.12f, 1, 2)],
    };
}
