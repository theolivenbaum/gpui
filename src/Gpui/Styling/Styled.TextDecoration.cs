namespace Gpui;

/// <summary>Underline decoration helpers (Tailwind's <c>text-decoration-*</c>), ported from GPUI's <c>Styled</c>.</summary>
public static partial class StyledExtensions
{
    private static T WithUnderline<T>(this T s, Func<UnderlineStyle, UnderlineStyle> update) where T : IStyled
    {
        TextStyleRefinement text = s.Style.TextMut;
        text.Underline = update(text.Underline ?? default);
        return s;
    }

    /// <summary>How text that doesn't fit is cut off (Rust's <c>text_overflow</c>).</summary>
    public static T TextOverflow<T>(this T s, Gpui.TextOverflow overflow) where T : IStyled { s.Style.TextMut.TextOverflow = overflow; return s; }

    public static T TextDecorationNone<T>(this T s) where T : IStyled { s.Style.TextMut.Underline = null; return s; }
    public static T TextDecorationColor<T>(this T s, Hsla color) where T : IStyled => s.WithUnderline(u => u with { Color = color });
    public static T TextDecorationSolid<T>(this T s) where T : IStyled => s.WithUnderline(u => u with { Wavy = false });
    public static T TextDecorationWavy<T>(this T s) where T : IStyled => s.WithUnderline(u => u with { Wavy = true });
    public static T TextDecoration0<T>(this T s) where T : IStyled => s.WithUnderline(u => u with { Thickness = Units.Px(0) });
    public static T TextDecoration1<T>(this T s) where T : IStyled => s.WithUnderline(u => u with { Thickness = Units.Px(1) });
    public static T TextDecoration2<T>(this T s) where T : IStyled => s.WithUnderline(u => u with { Thickness = Units.Px(2) });
    public static T TextDecoration4<T>(this T s) where T : IStyled => s.WithUnderline(u => u with { Thickness = Units.Px(4) });
    public static T TextDecoration8<T>(this T s) where T : IStyled => s.WithUnderline(u => u with { Thickness = Units.Px(8) });
}
