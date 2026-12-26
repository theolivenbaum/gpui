namespace Gpui.Samples.DiskUsage;

/// <summary>
/// Chart colors drawn from the macOS system palette (the light or dark variants, matching the theme), slightly softened
/// so large filled areas stay calm. Sunburst branches take <see cref="Branches"/>; treemap file types take
/// <see cref="Extensions"/>, with <see cref="Other"/> for the long tail.
/// </summary>
public sealed class ChartPalette
{
    private ChartPalette(bool dark, Hsla background)
    {
        IsDark = dark;
        uint[] branches = dark
            ? [0x0a84ff, 0xbf5af2, 0xff375f, 0xff9f0a, 0x30d158, 0x40c8e0, 0x5e5ce6, 0xffd60a]
            : [0x007aff, 0xaf52de, 0xff2d55, 0xff9500, 0x34c759, 0x30b0c7, 0x5856d6, 0xffcc00];
        uint[] extensions = dark
            ? [0x0a84ff, 0xff9f0a, 0x30d158, 0xbf5af2, 0xff375f, 0x40c8e0, 0xffd60a, 0x5e5ce6, 0xac8e68, 0x66d4cf]
            : [0x007aff, 0xff9500, 0x34c759, 0xaf52de, 0xff2d55, 0x30b0c7, 0xffcc00, 0x5856d6, 0xa2845e, 0x00c7be];
        Branches = [.. branches.Select(Soften)];
        Extensions = [.. extensions.Select(Soften)];
        Other = dark ? Theme.FromHex(0x5a5a5e) : Theme.FromHex(0xc7c7cc);
        Background = background;
    }

    public static ChartPalette Light { get; } = new(false, Theme.Light.Surface);
    public static ChartPalette Dark { get; } = new(true, Theme.Dark.Surface);
    private static readonly ChartPalette s_windowsLight = new(false, Theme.WindowsLight.Surface);
    private static readonly ChartPalette s_windowsDark = new(true, Theme.WindowsDark.Surface);

    /// <summary>The palette for <paramref name="theme"/>: the same hues, faded toward that style's surface.</summary>
    public static ChartPalette For(Theme theme) => (theme.Style, theme.IsDark) switch
    {
        (UiStyle.MacOS, false) => Light,
        (UiStyle.MacOS, true) => Dark,
        (UiStyle.Windows11, false) => s_windowsLight,
        (UiStyle.Windows11, true) => s_windowsDark,
    };

    public bool IsDark { get; }
    public Hsla[] Branches { get; }
    public Hsla[] Extensions { get; }
    public Hsla Other { get; }

    /// <summary>The chart's background (the gaps between segments show it).</summary>
    public Hsla Background { get; }

    /// <summary>A treemap color for palette slot <paramref name="index"/> (-1 is "Other").</summary>
    public Hsla Extension(int index) => index < 0 ? Other : Extensions[index % Extensions.Length];

    /// <summary>A sunburst color: the branch hue, faded toward the background one step per ring.</summary>
    public Hsla Ring(Hsla branch, int ring, bool isFile)
    {
        float t = Math.Min(0.6f, (ring * 0.11f) + (isFile ? 0.12f : 0));
        return Mix(branch, Background, t);
    }

    /// <summary>The overlay that marks the hovered segment.</summary>
    public Hsla Hover => IsDark ? Hsla.White.WithAlpha(0.22f) : Hsla.White.WithAlpha(0.35f);

    private Hsla Soften(uint rgb)
    {
        Hsla color = Theme.FromHex(rgb);
        return color with { S = color.S * 0.86f };
    }

    public static Hsla Mix(Hsla a, Hsla b, float t)
    {
        Rgba x = a.ToRgba(), y = b.ToRgba();
        return Hsla.FromRgba(new Rgba(x.R + ((y.R - x.R) * t), x.G + ((y.G - x.G) * t), x.B + ((y.B - x.B) * t), 1));
    }
}
