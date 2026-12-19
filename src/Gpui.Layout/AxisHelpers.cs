using System.Runtime.CompilerServices;

namespace Gpui.Layout;

/// <summary>Main/cross axis accessors, as Taffy's flexbox-only geometry methods.</summary>
internal static class AxisHelpers
{
    // Row = 0, Column = 1, RowReverse = 2, ColumnReverse = 3: the low bit is the axis, the high bit the direction.
    // Bit tests instead of exhaustive switches, as these run for every axis access in the flexbox algorithm and
    // inline into it.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsRow(this FlexDirection d) => ((int)d & 1) == 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsColumn(this FlexDirection d) => !d.IsRow();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsReverse(this FlexDirection d) => ((int)d & 2) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AbsoluteAxis MainAxis(this FlexDirection d) => d.IsRow() ? AbsoluteAxis.Horizontal : AbsoluteAxis.Vertical;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AbsoluteAxis CrossAxis(this FlexDirection d) => d.IsRow() ? AbsoluteAxis.Vertical : AbsoluteAxis.Horizontal;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Main<T>(this Size<T> s, FlexDirection d) => d.IsRow() ? s.Width : s.Height;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Cross<T>(this Size<T> s, FlexDirection d) => d.IsRow() ? s.Height : s.Width;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<T> WithMain<T>(this Size<T> s, FlexDirection d, T value) =>
        d.IsRow() ? s with { Width = value } : s with { Height = value };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<T> WithCross<T>(this Size<T> s, FlexDirection d, T value) =>
        d.IsRow() ? s with { Height = value } : s with { Width = value };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Main<T>(this Point<T> p, FlexDirection d) => d.IsRow() ? p.X : p.Y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Cross<T>(this Point<T> p, FlexDirection d) => d.IsRow() ? p.Y : p.X;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T MainStart<T>(this Rect<T> r, FlexDirection d) => d.IsRow() ? r.Left : r.Top;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T MainEnd<T>(this Rect<T> r, FlexDirection d) => d.IsRow() ? r.Right : r.Bottom;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T CrossStart<T>(this Rect<T> r, FlexDirection d) => d.IsRow() ? r.Top : r.Left;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T CrossEnd<T>(this Rect<T> r, FlexDirection d) => d.IsRow() ? r.Bottom : r.Right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float MainAxisSum(this Rect<float> r, FlexDirection d) => d.IsRow() ? r.Left + r.Right : r.Top + r.Bottom;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float CrossAxisSum(this Rect<float> r, FlexDirection d) => d.IsRow() ? r.Top + r.Bottom : r.Left + r.Right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> FromCross(FlexDirection d, float? value) =>
        d.IsRow() ? new Size<float?>(null, value) : new Size<float?>(value, null);
}
