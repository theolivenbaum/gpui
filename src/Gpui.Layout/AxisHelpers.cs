using System.Runtime.CompilerServices;

namespace Gpui.Layout;

/// <summary>Main/cross axis accessors, as Taffy's flexbox-only geometry methods.</summary>
internal static class AxisHelpers
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsRow(this FlexDirection d) => d switch
    {
        FlexDirection.Row or FlexDirection.RowReverse => true,
        FlexDirection.Column or FlexDirection.ColumnReverse => false,
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    public static bool IsColumn(this FlexDirection d) => !d.IsRow();

    public static bool IsReverse(this FlexDirection d) => d switch
    {
        FlexDirection.RowReverse or FlexDirection.ColumnReverse => true,
        FlexDirection.Row or FlexDirection.Column => false,
        _ => throw new ArgumentOutOfRangeException(nameof(d)),
    };

    public static AbsoluteAxis MainAxis(this FlexDirection d) => d.IsRow() ? AbsoluteAxis.Horizontal : AbsoluteAxis.Vertical;

    public static AbsoluteAxis CrossAxis(this FlexDirection d) => d.IsRow() ? AbsoluteAxis.Vertical : AbsoluteAxis.Horizontal;

    public static T Main<T>(this Size<T> s, FlexDirection d) => d.IsRow() ? s.Width : s.Height;

    public static T Cross<T>(this Size<T> s, FlexDirection d) => d.IsRow() ? s.Height : s.Width;

    public static Size<T> WithMain<T>(this Size<T> s, FlexDirection d, T value) =>
        d.IsRow() ? s with { Width = value } : s with { Height = value };

    public static Size<T> WithCross<T>(this Size<T> s, FlexDirection d, T value) =>
        d.IsRow() ? s with { Height = value } : s with { Width = value };

    public static T Main<T>(this Point<T> p, FlexDirection d) => d.IsRow() ? p.X : p.Y;

    public static T Cross<T>(this Point<T> p, FlexDirection d) => d.IsRow() ? p.Y : p.X;

    public static T MainStart<T>(this Rect<T> r, FlexDirection d) => d.IsRow() ? r.Left : r.Top;

    public static T MainEnd<T>(this Rect<T> r, FlexDirection d) => d.IsRow() ? r.Right : r.Bottom;

    public static T CrossStart<T>(this Rect<T> r, FlexDirection d) => d.IsRow() ? r.Top : r.Left;

    public static T CrossEnd<T>(this Rect<T> r, FlexDirection d) => d.IsRow() ? r.Bottom : r.Right;

    public static float MainAxisSum(this Rect<float> r, FlexDirection d) => d.IsRow() ? r.Left + r.Right : r.Top + r.Bottom;

    public static float CrossAxisSum(this Rect<float> r, FlexDirection d) => d.IsRow() ? r.Top + r.Bottom : r.Left + r.Right;

    public static Size<float?> FromCross(FlexDirection d, float? value) =>
        d.IsRow() ? new Size<float?>(null, value) : new Size<float?>(value, null);
}
