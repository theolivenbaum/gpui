namespace Gpui;

/// <summary>The default colors GPUI's built-in widgets use (GPUI's <c>colors.rs</c>).</summary>
public sealed record Colors(
    Rgba Text,
    Rgba SelectedText,
    Rgba Background,
    Rgba Disabled,
    Rgba Selected,
    Rgba Border,
    Rgba Separator,
    Rgba Container)
{
    public static Colors Dark { get; } = new(
        Text: Rgba.FromRgb(0xffffff),
        SelectedText: Rgba.FromRgb(0xffffff),
        Background: Rgba.FromRgb(0x222222),
        Disabled: Rgba.FromRgb(0x565656),
        Selected: Rgba.FromRgb(0x2457ca),
        Border: Rgba.FromRgb(0x000000),
        Separator: Rgba.FromRgb(0xd9d9d9),
        Container: Rgba.FromRgb(0x262626));

    public static Colors Light { get; } = new(
        Text: Rgba.FromRgb(0x252525),
        SelectedText: Rgba.FromRgb(0xffffff),
        Background: Rgba.FromRgb(0xffffff),
        Disabled: Rgba.FromRgb(0xb0b0b0),
        Selected: Rgba.FromRgb(0x2a63d9),
        Border: Rgba.FromRgb(0xd9d9d9),
        Separator: Rgba.FromRgb(0xe6e6e6),
        Container: Rgba.FromRgb(0xf4f5f5));

    public static Colors For(WindowAppearance appearance) => DefaultAppearanceOf(appearance) switch
    {
        DefaultAppearance.Light => Light,
        DefaultAppearance.Dark => Dark,
    };

    /// <summary>The palette for <paramref name="window"/>'s light or dark appearance.</summary>
    public static Colors ForAppearance(Window window) => For(window.Appearance);

    public static DefaultAppearance DefaultAppearanceOf(WindowAppearance appearance) => appearance switch
    {
        WindowAppearance.Light or WindowAppearance.VibrantLight => DefaultAppearance.Light,
        WindowAppearance.Dark or WindowAppearance.VibrantDark => DefaultAppearance.Dark,
    };
}

public enum DefaultAppearance : byte
{
    Light,
    Dark,
}

/// <summary>The app's default colors as a global (GPUI's <c>GlobalColors</c>); defaults to <see cref="Colors.Light"/>.</summary>
public sealed class GlobalColors : IGlobal
{
    public Colors Colors { get; set; } = Colors.Light;
}

public static class DefaultColorsExtensions
{
    /// <summary>The app's default colors (GPUI's <c>cx.default_colors()</c>).</summary>
    public static Colors DefaultColors(this AppContextBase cx) => cx.DefaultGlobal<GlobalColors>().Colors;
}
