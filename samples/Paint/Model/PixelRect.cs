namespace Gpui.Samples.Paint;

/// <summary>A rectangle of canvas pixels: <see cref="X"/>..<see cref="Right"/> (exclusive) by <see cref="Y"/>..<see cref="Bottom"/>.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public static PixelRect Empty => default;

    public int Right => X + Width;

    public int Bottom => Y + Height;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public int Area => IsEmpty ? 0 : Width * Height;

    /// <summary>The rectangle spanning two corners given in either order (both inclusive pixels).</summary>
    public static PixelRect FromPoints(int x0, int y0, int x1, int y1) =>
        FromEdges(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1) + 1, Math.Max(y0, y1) + 1);

    public static PixelRect FromEdges(int left, int top, int right, int bottom) =>
        right <= left || bottom <= top ? Empty : new(left, top, right - left, bottom - top);

    /// <summary>The pixels touched by a box of real coordinates, grown by <paramref name="margin"/>.</summary>
    public static PixelRect Covering(float left, float top, float right, float bottom, float margin = 0) =>
        FromEdges((int)MathF.Floor(left - margin), (int)MathF.Floor(top - margin), (int)MathF.Ceiling(right + margin), (int)MathF.Ceiling(bottom + margin));

    public bool Contains(int x, int y) => x >= X && y >= Y && x < Right && y < Bottom;

    public bool Contains(PixelRect other) => !other.IsEmpty && other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;

    public PixelRect Intersect(PixelRect other) =>
        FromEdges(Math.Max(X, other.X), Math.Max(Y, other.Y), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));

    public PixelRect Union(PixelRect other) =>
        IsEmpty ? other : other.IsEmpty ? this
        : FromEdges(Math.Min(X, other.X), Math.Min(Y, other.Y), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    public PixelRect Offset(int dx, int dy) => this with { X = X + dx, Y = Y + dy };

    public override string ToString() => $"{X},{Y} {Width}×{Height}";
}
