using System.Runtime.CompilerServices;

namespace Gpui.Layout;

/// <summary>
/// Float helpers with Rust's semantics (<c>f32::min</c>/<c>max</c> ignore NaN, <c>round</c> rounds half away
/// from zero) and Taffy's <c>MaybeMath</c>/<c>MaybeResolve</c> traits.
/// </summary>
internal static class LayoutMath
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Max(float a, float b) => float.IsNaN(a) ? b : float.IsNaN(b) ? a : a > b ? a : b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Min(float a, float b) => float.IsNaN(a) ? b : float.IsNaN(b) ? a : a < b ? a : b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Round(float value) => MathF.Round(value, MidpointRounding.AwayFromZero);

    // ---- Option<f32> op Option<f32> ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float? MaybeMin(this float? self, float? rhs) => (self, rhs) switch
    {
        ({ } l, { } r) => Min(l, r),
        ({ }, null) => self,
        _ => null,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float? MaybeMax(this float? self, float? rhs) => (self, rhs) switch
    {
        ({ } l, { } r) => Max(l, r),
        ({ }, null) => self,
        _ => null,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float? MaybeClamp(this float? self, float? min, float? max) => self is { } b ? b.MaybeClamp(min, max) : null;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float? MaybeAdd(this float? self, float? rhs) => (self, rhs) switch
    {
        ({ } l, { } r) => l + r,
        ({ }, null) => self,
        _ => null,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float? MaybeSub(this float? self, float? rhs) => (self, rhs) switch
    {
        ({ } l, { } r) => l - r,
        ({ }, null) => self,
        _ => null,
    };

    // ---- f32 op Option<f32> ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float MaybeMin(this float self, float? rhs) => rhs is { } r ? Min(self, r) : self;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float MaybeMax(this float self, float? rhs) => rhs is { } r ? Max(self, r) : self;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float MaybeClamp(this float self, float? min, float? max)
    {
        var v = self;
        if (max is { } mx)
        {
            v = Min(v, mx);
        }

        if (min is { } mn)
        {
            v = Max(v, mn);
        }

        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float MaybeAdd(this float self, float? rhs) => rhs is { } r ? self + r : self;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float MaybeSub(this float self, float? rhs) => rhs is { } r ? self - r : self;

    // ---- AvailableSpace op Option<f32> ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AvailableSpace MaybeMin(this AvailableSpace self, float? rhs) => (self.Kind, rhs) switch
    {
        (AvailableSpaceKind.Definite, { } r) => AvailableSpace.Definite(Min(self.Value, r)),
        (_, { } r) => AvailableSpace.Definite(r),
        _ => self,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AvailableSpace MaybeMax(this AvailableSpace self, float? rhs) =>
        self.Kind == AvailableSpaceKind.Definite && rhs is { } r ? AvailableSpace.Definite(Max(self.Value, r)) : self;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AvailableSpace MaybeClamp(this AvailableSpace self, float? min, float? max) =>
        self.Kind == AvailableSpaceKind.Definite ? AvailableSpace.Definite(self.Value.MaybeClamp(min, max)) : self;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AvailableSpace MaybeAdd(this AvailableSpace self, float? rhs) =>
        self.Kind == AvailableSpaceKind.Definite && rhs is { } r ? AvailableSpace.Definite(self.Value + r) : self;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AvailableSpace MaybeSub(this AvailableSpace self, float? rhs) =>
        self.Kind == AvailableSpaceKind.Definite && rhs is { } r ? AvailableSpace.Definite(self.Value - r) : self;

    // ---- Size helpers ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> MaybeMin(this Size<float?> s, Size<float?> rhs) =>
        new(s.Width.MaybeMin(rhs.Width), s.Height.MaybeMin(rhs.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> MaybeMax(this Size<float?> s, Size<float?> rhs) =>
        new(s.Width.MaybeMax(rhs.Width), s.Height.MaybeMax(rhs.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> MaybeMax(this Size<float?> s, Size<float> rhs) =>
        new(s.Width.MaybeMax(rhs.Width), s.Height.MaybeMax(rhs.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> MaybeClamp(this Size<float?> s, Size<float?> min, Size<float?> max) =>
        new(s.Width.MaybeClamp(min.Width, max.Width), s.Height.MaybeClamp(min.Height, max.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> MaybeAdd(this Size<float?> s, Size<float> rhs) =>
        new(s.Width.MaybeAdd(rhs.Width), s.Height.MaybeAdd(rhs.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> MaybeSub(this Size<float?> s, Size<float> rhs) =>
        new(s.Width.MaybeSub(rhs.Width), s.Height.MaybeSub(rhs.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float> MaybeClamp(this Size<float> s, Size<float?> min, Size<float?> max) =>
        new(s.Width.MaybeClamp(min.Width, max.Width), s.Height.MaybeClamp(min.Height, max.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float> MaybeMax(this Size<float> s, Size<float?> rhs) =>
        new(s.Width.MaybeMax(rhs.Width), s.Height.MaybeMax(rhs.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<AvailableSpace> MaybeSub(this Size<AvailableSpace> s, Size<float> rhs) =>
        new(s.Width.MaybeSub(rhs.Width), s.Height.MaybeSub(rhs.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<AvailableSpace> MaybeMax(this Size<AvailableSpace> s, Size<float> rhs) =>
        new(s.Width.MaybeMax(rhs.Width), s.Height.MaybeMax(rhs.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float> F32Max(this Size<float> s, Size<float> rhs) =>
        new(Max(s.Width, rhs.Width), Max(s.Height, rhs.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float> Add(this Size<float> a, Size<float> b) => new(a.Width + b.Width, a.Height + b.Height);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float> Sub(this Size<float> a, Size<float> b) => new(a.Width - b.Width, a.Height - b.Height);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> Or(this Size<float?> a, Size<float?> b) => new(a.Width ?? b.Width, a.Height ?? b.Height);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float> UnwrapOr(this Size<float?> a, Size<float> b) => new(a.Width ?? b.Width, a.Height ?? b.Height);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> ToOptions(this Size<float> a) => new(a.Width, a.Height);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> ToOptions(this Size<AvailableSpace> a) => new(a.Width.AsOption(), a.Height.AsOption());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<AvailableSpace> ToAvailable(this Size<float> a) =>
        new(AvailableSpace.Definite(a.Width), AvailableSpace.Definite(a.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<AvailableSpace> MaybeSet(this Size<AvailableSpace> a, Size<float?> v) =>
        new(a.Width.MaybeSet(v.Width), a.Height.MaybeSet(v.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> MaybeApplyAspectRatio(this Size<float?> s, float? aspectRatio)
    {
        if (aspectRatio is not { } ratio)
        {
            return s;
        }

        return (s.Width, s.Height) switch
        {
            ({ } w, null) => new(w, w / ratio),
            (null, { } h) => new(h * ratio, h),
            _ => s,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Get(this Size<float> s, AbsoluteAxis axis) => axis switch
    {
        AbsoluteAxis.Horizontal => s.Width,
        AbsoluteAxis.Vertical => s.Height,
        _ => throw new ArgumentOutOfRangeException(nameof(axis)),
    };

    // ---- Rect helpers ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rect<float> Add(this Rect<float> a, Rect<float> b) =>
        new(a.Left + b.Left, a.Right + b.Right, a.Top + b.Top, a.Bottom + b.Bottom);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float HorizontalSum(this Rect<float> r) => r.Left + r.Right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float VerticalSum(this Rect<float> r) => r.Top + r.Bottom;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float> SumAxes(this Rect<float> r) => new(r.Left + r.Right, r.Top + r.Bottom);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rect<float> ResolveOrZero(this Rect<LengthPercentage> r, float? basis) =>
        new(r.Left.ResolveOrZero(basis), r.Right.ResolveOrZero(basis), r.Top.ResolveOrZero(basis), r.Bottom.ResolveOrZero(basis));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rect<float> ResolveOrZero(this Rect<LengthPercentageAuto> r, float? basis) =>
        new(r.Left.ResolveOrZero(basis), r.Right.ResolveOrZero(basis), r.Top.ResolveOrZero(basis), r.Bottom.ResolveOrZero(basis));

    /// <summary>Resolves horizontal edges against the width and vertical edges against the height.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rect<float> ResolveOrZero(this Rect<LengthPercentage> r, Size<float?> basis) =>
        new(r.Left.ResolveOrZero(basis.Width), r.Right.ResolveOrZero(basis.Width), r.Top.ResolveOrZero(basis.Height), r.Bottom.ResolveOrZero(basis.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rect<float?> MaybeResolve(this Rect<LengthPercentageAuto> r, Size<float?> basis) =>
        new(r.Left.MaybeResolve(basis.Width), r.Right.MaybeResolve(basis.Width), r.Top.MaybeResolve(basis.Height), r.Bottom.MaybeResolve(basis.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Rect<float?> ResolveToOption(this Rect<LengthPercentageAuto> r, float basis) =>
        new(r.Left.ResolveToOption(basis), r.Right.ResolveToOption(basis), r.Top.ResolveToOption(basis), r.Bottom.ResolveToOption(basis));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float?> MaybeResolve(this Size<Dimension> s, Size<float?> basis) =>
        new(s.Width.MaybeResolve(basis.Width), s.Height.MaybeResolve(basis.Height));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float> ResolveOrZero(this Size<LengthPercentage> s, Size<float?> basis) =>
        new(s.Width.ResolveOrZero(basis.Width), s.Height.ResolveOrZero(basis.Height));

    // ---- Overflow ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsScrollContainer(this Overflow overflow) => overflow switch
    {
        Overflow.Visible or Overflow.Clip => false,
        Overflow.Hidden or Overflow.Scroll => true,
        _ => throw new ArgumentOutOfRangeException(nameof(overflow)),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float? MaybeIntoAutomaticMinSize(this Overflow overflow) => overflow.IsScrollContainer() ? 0f : null;

    /// <summary>The scrollbar gutter: x is the width reserved by a vertical scrollbar, y the height of a horizontal one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Point<float> ScrollbarGutter(in LayoutStyle style) => new(
        style.Overflow.Y == Overflow.Scroll ? style.ScrollbarWidth : 0f,
        style.Overflow.X == Overflow.Scroll ? style.ScrollbarWidth : 0f);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Size<float> ScrollbarSize(Point<Overflow> overflow, float scrollbarWidth) => new(
        overflow.Y == Overflow.Scroll ? scrollbarWidth : 0f,
        overflow.X == Overflow.Scroll ? scrollbarWidth : 0f);
}

/// <summary>A physical axis.</summary>
internal enum AbsoluteAxis : byte
{
    Horizontal,
    Vertical,
}
