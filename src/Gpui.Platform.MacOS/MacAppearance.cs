using System.Runtime.Versioning;

namespace Gpui.Platform.MacOS;

/// <summary>NSAppearance → <see cref="WindowAppearance"/> (Rust's <c>window_appearance_from_native</c>).</summary>
internal static class MacAppearance
{
    /// <summary>
    /// AppKit's appearance-name constants and what each means. Increase Contrast swaps in the high-contrast names, and
    /// each keeps its light or dark side (Rust's e173ff5: a dark Mac with Increase Contrast was reported as light).
    /// </summary>
    public static readonly (string Symbol, WindowAppearance Appearance)[] Names =
    [
        ("NSAppearanceNameVibrantLight", WindowAppearance.VibrantLight),
        ("NSAppearanceNameAccessibilityHighContrastVibrantLight", WindowAppearance.VibrantLight),
        ("NSAppearanceNameVibrantDark", WindowAppearance.VibrantDark),
        ("NSAppearanceNameAccessibilityHighContrastVibrantDark", WindowAppearance.VibrantDark),
        ("NSAppearanceNameAqua", WindowAppearance.Light),
        ("NSAppearanceNameAccessibilityHighContrastAqua", WindowAppearance.Light),
        ("NSAppearanceNameDarkAqua", WindowAppearance.Dark),
        ("NSAppearanceNameAccessibilityHighContrastDarkAqua", WindowAppearance.Dark),
    ];

    /// <summary>
    /// The appearance an NSAppearance <paramref name="name"/> stands for, given <paramref name="constant"/>, which reads an
    /// AppKit constant's string value by symbol; null for a name not listed (a custom or future appearance).
    /// </summary>
    public static WindowAppearance? FromName(string name, Func<string, string?> constant)
    {
        foreach ((string symbol, WindowAppearance appearance) in Names)
        {
            if (constant(symbol) == name)
            {
                return appearance;
            }
        }
        return null;
    }

    /// <summary>The appearance of an <c>NSAppearance</c> object (an app's or window's <c>effectiveAppearance</c>).</summary>
    [SupportedOSPlatform("macos")]
    public static WindowAppearance FromNative(nint appearance)
    {
        if (appearance == 0 || ObjC.ToManagedString(ObjC.Send(appearance, "name")) is not { } name)
        {
            return WindowAppearance.Light;
        }
        if (FromName(name, Constant) is { } known)
        {
            return known;
        }
        // A name we don't list: AppKit says which of light and dark it resembles.
        nint aqua = AppKit.AppKitString("NSAppearanceNameAqua"), darkAqua = AppKit.AppKitString("NSAppearanceNameDarkAqua");
        if (aqua == 0 || darkAqua == 0)
        {
            return WindowAppearance.Light;
        }
        nint candidates = ObjC.Send(ObjC.Send(ObjC.Class("NSArray"), "arrayWithObject:", aqua), "arrayByAddingObject:", darkAqua);
        string? best = ObjC.ToManagedString(ObjC.Send(appearance, "bestMatchFromAppearancesWithNames:", candidates));
        return best is not null && FromName(best, Constant) is { } match ? match : WindowAppearance.Light;
    }

    [SupportedOSPlatform("macos")]
    private static string? Constant(string symbol) => ObjC.ToManagedString(AppKit.AppKitString(symbol));
}
