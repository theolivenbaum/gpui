namespace Gpui.Samples.Paint;

/// <summary>A quarter-turn rotation or a mirror of the canvas (or of the selection).</summary>
public enum ImageTransform : byte
{
    RotateRight,
    RotateLeft,
    Rotate180,
    FlipHorizontal,
    FlipVertical,
}

public static class ImageTransforms
{
    public static ReadOnlySpan<ImageTransform> All =>
        [ImageTransform.RotateRight, ImageTransform.RotateLeft, ImageTransform.Rotate180, ImageTransform.FlipHorizontal, ImageTransform.FlipVertical];

    public static string Label(this ImageTransform transform) => transform switch
    {
        ImageTransform.RotateRight => "Rotate Right 90°",
        ImageTransform.RotateLeft => "Rotate Left 90°",
        ImageTransform.Rotate180 => "Rotate 180°",
        ImageTransform.FlipHorizontal => "Flip Horizontal",
        ImageTransform.FlipVertical => "Flip Vertical",
    };

    /// <summary>The undo step's name.</summary>
    public static string UndoLabel(this ImageTransform transform) => transform switch
    {
        ImageTransform.RotateRight or ImageTransform.RotateLeft or ImageTransform.Rotate180 => "Rotate",
        ImageTransform.FlipHorizontal or ImageTransform.FlipVertical => "Flip",
    };

    /// <summary>Whether the result's width and height are swapped.</summary>
    public static bool SwapsSides(this ImageTransform transform) => transform is ImageTransform.RotateRight or ImageTransform.RotateLeft;

    /// <summary>A new bitmap: <paramref name="source"/> rotated or mirrored.</summary>
    public static Bitmap Apply(this ImageTransform transform, Bitmap source)
    {
        int w = source.Width, h = source.Height;
        Bitmap result = transform.SwapsSides() ? new Bitmap(h, w) : new Bitmap(w, h);
        uint[] src = source.Pixels, dst = result.Pixels;
        switch (transform)
        {
            case ImageTransform.FlipHorizontal:
                for (int y = 0; y < h; y++)
                {
                    Span<uint> row = result.Row(y);
                    source.Row(y).CopyTo(row);
                    row.Reverse();
                }
                break;
            case ImageTransform.FlipVertical:
                for (int y = 0; y < h; y++)
                {
                    source.Row(y).CopyTo(result.Row(h - 1 - y));
                }
                break;
            case ImageTransform.Rotate180:
                src.AsSpan().CopyTo(dst);
                dst.AsSpan().Reverse();
                break;
            case ImageTransform.RotateRight:
                // Source (x, y) lands at (h - 1 - y, x) in the h-wide result.
                for (int y = 0; y < h; y++)
                {
                    int column = h - 1 - y;
                    for (int x = 0; x < w; x++)
                    {
                        dst[(x * h) + column] = src[(y * w) + x];
                    }
                }
                break;
            case ImageTransform.RotateLeft:
                // Source (x, y) lands at (y, w - 1 - x).
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        dst[((w - 1 - x) * h) + y] = src[(y * w) + x];
                    }
                }
                break;
        }
        return result;
    }
}
