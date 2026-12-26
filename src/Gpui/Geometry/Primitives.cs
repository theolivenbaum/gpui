using System.Runtime.CompilerServices;

namespace Gpui;

public enum Axis : byte
{
    Vertical,
    Horizontal,
}

public static class AxisExtensions
{
    public static Axis Invert(this Axis axis) => axis switch
    {
        Axis.Vertical => Axis.Horizontal,
        Axis.Horizontal => Axis.Vertical,
    };
}

public readonly record struct Point<T>(T X, T Y) where T : struct, IUnit<T>
{
    public static Point<T> Zero => default;

    public T Along(Axis axis) => axis switch
    {
        Axis.Horizontal => X,
        Axis.Vertical => Y,
    };

    public Point<T> ApplyAlong(Axis axis, Func<T, T> f) => axis switch
    {
        Axis.Horizontal => new(f(X), Y),
        Axis.Vertical => new(X, f(Y)),
    };

    public static Point<T> operator +(Point<T> a, Point<T> b) => new(a.X + b.X, a.Y + b.Y);
    public static Point<T> operator -(Point<T> a, Point<T> b) => new(a.X - b.X, a.Y - b.Y);
    public static Point<T> operator -(Point<T> a) => new(-a.X, -a.Y);
    public static Point<T> operator *(Point<T> a, float s) => new(a.X * s, a.Y * s);
    public static Point<T> operator /(Point<T> a, float s) => new(a.X / s, a.Y / s);

    public Point<T> Max(Point<T> other) => new(T.Max(X, other.X), T.Max(Y, other.Y));
    public Point<T> Min(Point<T> other) => new(T.Min(X, other.X), T.Min(Y, other.Y));
    public Point<T> Clamp(Point<T> min, Point<T> max) => Max(min).Min(max);

    public Point<T> RelativeTo(Point<T> origin) => this - origin;

    public float Magnitude()
    {
        float x = X.ToFloat();
        float y = Y.ToFloat();
        return MathF.Sqrt((x * x) + (y * y));
    }

    public Point<TOut> Map<TOut>(Func<T, TOut> f) where TOut : struct, IUnit<TOut> => new(f(X), f(Y));

    public override string ToString() => $"({X}, {Y})";
}

public readonly record struct Size<T>(T Width, T Height) where T : struct, IUnit<T>
{
    public static Size<T> Zero => default;

    public T Along(Axis axis) => axis switch
    {
        Axis.Horizontal => Width,
        Axis.Vertical => Height,
    };

    public Point<T> Center => new(T.Half(Width), T.Half(Height));

    public static Size<T> operator +(Size<T> a, Size<T> b) => new(a.Width + b.Width, a.Height + b.Height);
    public static Size<T> operator -(Size<T> a, Size<T> b) => new(a.Width - b.Width, a.Height - b.Height);
    public static Size<T> operator *(Size<T> a, float s) => new(a.Width * s, a.Height * s);
    public static Size<T> operator /(Size<T> a, float s) => new(a.Width / s, a.Height / s);

    public Size<T> Max(Size<T> other) => new(T.Max(Width, other.Width), T.Max(Height, other.Height));
    public Size<T> Min(Size<T> other) => new(T.Min(Width, other.Width), T.Min(Height, other.Height));

    public bool IsEmpty => Width <= T.Zero || Height <= T.Zero;

    public Size<TOut> Map<TOut>(Func<T, TOut> f) where TOut : struct, IUnit<TOut> => new(f(Width), f(Height));

    public override string ToString() => $"{Width} × {Height}";
}

/// <summary>A rectangle defined by its top-left origin and size.</summary>
public readonly record struct Bounds<T>(Point<T> Origin, Size<T> Size) where T : struct, IUnit<T>
{
    public static Bounds<T> Zero => default;

    public static Bounds<T> FromCorners(Point<T> topLeft, Point<T> bottomRight) =>
        new(topLeft, new Size<T>(bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y));

    public static Bounds<T> CenteredAt(Point<T> center, Size<T> size) =>
        new(new Point<T>(center.X - T.Half(size.Width), center.Y - T.Half(size.Height)), size);

    public T Left => Origin.X;
    public T Top => Origin.Y;
    public T Right => Origin.X + Size.Width;
    public T Bottom => Origin.Y + Size.Height;

    public Point<T> TopLeft => Origin;
    public Point<T> TopRight => new(Right, Top);
    public Point<T> BottomLeft => new(Left, Bottom);
    public Point<T> BottomRight => new(Right, Bottom);
    public Point<T> Center => new(Origin.X + T.Half(Size.Width), Origin.Y + T.Half(Size.Height));

    public bool IsEmpty => Size.IsEmpty;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(Point<T> point) =>
        point.X >= Origin.X && point.X < Right && point.Y >= Origin.Y && point.Y < Bottom;

    public bool Intersects(Bounds<T> other) =>
        Origin.X < other.Right && other.Origin.X < Right && Origin.Y < other.Bottom && other.Origin.Y < Bottom;

    /// <summary>The overlap of two rectangles; empty (zero size) if they don't overlap.</summary>
    public Bounds<T> Intersect(Bounds<T> other)
    {
        Point<T> upperLeft = Origin.Max(other.Origin);
        Point<T> lowerRight = BottomRight.Min(other.BottomRight);
        return FromCorners(upperLeft, lowerRight.Max(upperLeft));
    }

    /// <summary>The smallest rectangle containing both.</summary>
    public Bounds<T> Union(Bounds<T> other) => FromCorners(Origin.Min(other.Origin), BottomRight.Max(other.BottomRight));

    public bool IsContainedWithin(Bounds<T> other) =>
        Origin.X >= other.Origin.X && Origin.Y >= other.Origin.Y && Right <= other.Right && Bottom <= other.Bottom;

    public Bounds<T> Dilate(T amount) =>
        new(new Point<T>(Origin.X - amount, Origin.Y - amount), new Size<T>(Size.Width + amount + amount, Size.Height + amount + amount));

    public Bounds<T> Inset(T amount) => Dilate(-amount);

    public Bounds<T> Extend(Edges<T> amount) =>
        new(new Point<T>(Origin.X - amount.Left, Origin.Y - amount.Top),
            new Size<T>(Size.Width + amount.Left + amount.Right, Size.Height + amount.Top + amount.Bottom));

    public Bounds<T> Offset(Point<T> delta) => this with { Origin = Origin + delta };

    /// <summary>Returns the point relative to this rectangle's origin if it is inside.</summary>
    public Point<T>? Localize(Point<T> point) => Contains(point) ? point - Origin : null;

    public Bounds<TOut> Map<TOut>(Func<T, TOut> f) where TOut : struct, IUnit<TOut> =>
        new(Origin.Map(f), Size.Map(f));

    public override string ToString() => $"[{Origin} {Size}]";
}

/// <summary>Values for the four edges of a box.</summary>
public readonly record struct Edges<T>(T Top, T Right, T Bottom, T Left)
{
    public static Edges<T> All(T value) => new(value, value, value, value);

    public Edges<TOut> Map<TOut>(Func<T, TOut> f) => new(f(Top), f(Right), f(Bottom), f(Left));

    public bool Any(Func<T, bool> predicate) => predicate(Top) || predicate(Right) || predicate(Bottom) || predicate(Left);
}

/// <summary>Values for the four corners of a box.</summary>
public readonly record struct Corners<T>(T TopLeft, T TopRight, T BottomRight, T BottomLeft)
{
    public static Corners<T> All(T value) => new(value, value, value, value);

    public Corners<TOut> Map<TOut>(Func<T, TOut> f) => new(f(TopLeft), f(TopRight), f(BottomRight), f(BottomLeft));

    public T Corner(Anchor corner) => corner switch
    {
        Anchor.TopLeft => TopLeft,
        Anchor.TopRight => TopRight,
        Anchor.BottomRight => BottomRight,
        Anchor.BottomLeft => BottomLeft,
        Anchor.TopCenter or Anchor.BottomCenter or Anchor.LeftCenter or Anchor.RightCenter or Anchor.Center =>
            throw new ArgumentException("Corners have no center anchors.", nameof(corner)),
    };
}

/// <summary>A point on a rectangle used to anchor popovers and sized boxes.</summary>
public enum Anchor : byte
{
    TopLeft,
    TopCenter,
    TopRight,
    LeftCenter,
    Center,
    RightCenter,
    BottomLeft,
    BottomCenter,
    BottomRight,
}

public static class GeometryExtensions
{
    public static Point<ScaledPixels> Scale(this Point<Pixels> p, float factor) => new(p.X.Scale(factor), p.Y.Scale(factor));

    public static Size<ScaledPixels> Scale(this Size<Pixels> s, float factor) => new(s.Width.Scale(factor), s.Height.Scale(factor));

    public static Bounds<ScaledPixels> Scale(this Bounds<Pixels> b, float factor) => new(b.Origin.Scale(factor), b.Size.Scale(factor));

    public static Edges<ScaledPixels> Scale(this Edges<Pixels> e, float factor) =>
        new(e.Top.Scale(factor), e.Right.Scale(factor), e.Bottom.Scale(factor), e.Left.Scale(factor));

    public static Corners<ScaledPixels> Scale(this Corners<Pixels> c, float factor) =>
        new(c.TopLeft.Scale(factor), c.TopRight.Scale(factor), c.BottomRight.Scale(factor), c.BottomLeft.Scale(factor));

    public static Size<DevicePixels> ToDevicePixels(this Size<Pixels> s, float factor) =>
        new(new DevicePixels((int)MathF.Round(s.Width.Value * factor)), new DevicePixels((int)MathF.Round(s.Height.Value * factor)));

    public static Bounds<DevicePixels> ToDevicePixels(this Bounds<ScaledPixels> b) =>
        Bounds<DevicePixels>.FromCorners(
            new(new DevicePixels((int)MathF.Floor(b.Left.Value)), new DevicePixels((int)MathF.Floor(b.Top.Value))),
            new(new DevicePixels((int)MathF.Ceiling(b.Right.Value)), new DevicePixels((int)MathF.Ceiling(b.Bottom.Value))));

    public static Size<Pixels> ToPixels(this Size<DevicePixels> s, float factor) =>
        new(new Pixels(s.Width.Value / factor), new Pixels(s.Height.Value / factor));

    public static Pixels Max(this Edges<Pixels> e) => Pixels.Max(Pixels.Max(e.Top, e.Right), Pixels.Max(e.Bottom, e.Left));

    public static Pixels Max(this Corners<Pixels> c) => Pixels.Max(Pixels.Max(c.TopLeft, c.TopRight), Pixels.Max(c.BottomRight, c.BottomLeft));

    public static bool IsZero(this Edges<Pixels> e) => e.Top.Value == 0 && e.Right.Value == 0 && e.Bottom.Value == 0 && e.Left.Value == 0;

    /// <summary>Shrinks corner radii so they never exceed half the quad's shorter side.</summary>
    public static Corners<Pixels> ClampRadiiForQuadSize(this Corners<Pixels> c, Size<Pixels> size)
    {
        Pixels max = Pixels.Min(size.Width, size.Height) / 2f;
        return new(Pixels.Min(c.TopLeft, max), Pixels.Min(c.TopRight, max), Pixels.Min(c.BottomRight, max), Pixels.Min(c.BottomLeft, max));
    }

    public static Corners<ScaledPixels> ClampRadiiForQuadSize(this Corners<ScaledPixels> c, Size<ScaledPixels> size)
    {
        ScaledPixels max = ScaledPixels.Min(size.Width, size.Height) / 2f;
        return new(ScaledPixels.Min(c.TopLeft, max), ScaledPixels.Min(c.TopRight, max), ScaledPixels.Min(c.BottomRight, max), ScaledPixels.Min(c.BottomLeft, max));
    }
}
