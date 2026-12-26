using System.Runtime.InteropServices;

namespace Gpui.Samples.Paint;

/// <summary>A premultiplied BGRA raster, one <see cref="uint"/> per pixel (see <see cref="PixelOps"/>), rows top to bottom.</summary>
public sealed class Bitmap
{
    public Bitmap(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        Pixels = new uint[checked(width * height)];
    }

    public Bitmap(int width, int height, uint[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (pixels.Length != width * height)
        {
            throw new ArgumentException("The pixel array doesn't match the size.", nameof(pixels));
        }
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public uint[] Pixels { get; }

    public PixelRect Bounds => new(0, 0, Width, Height);

    public uint this[int x, int y]
    {
        get => Pixels[(y * Width) + x];
        set => Pixels[(y * Width) + x] = value;
    }

    public Span<uint> Row(int y) => Pixels.AsSpan(y * Width, Width);

    /// <summary>The pixels of row <paramref name="y"/> from <paramref name="x"/>, <paramref name="length"/> long.</summary>
    public Span<uint> Row(int y, int x, int length) => Pixels.AsSpan((y * Width) + x, length);

    /// <summary>The raw bytes, B G R A per pixel.</summary>
    public Span<byte> Bytes => MemoryMarshal.AsBytes(Pixels.AsSpan());

    public Bitmap Clone() => new(Width, Height, (uint[])Pixels.Clone());

    public void Fill(uint pixel) => Pixels.AsSpan().Fill(pixel);

    public void Fill(PixelRect rect, uint pixel)
    {
        rect = rect.Intersect(Bounds);
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            Row(y, rect.X, rect.Width).Fill(pixel);
        }
    }

    /// <summary>A copy of the pixels in <paramref name="rect"/> (which must lie inside), row by row.</summary>
    public uint[] Copy(PixelRect rect)
    {
        if (!Bounds.Contains(rect))
        {
            throw new ArgumentOutOfRangeException(nameof(rect));
        }
        uint[] copy = new uint[rect.Area];
        for (int y = 0; y < rect.Height; y++)
        {
            Row(rect.Y + y, rect.X, rect.Width).CopyTo(copy.AsSpan(y * rect.Width, rect.Width));
        }
        return copy;
    }

    /// <summary>A new bitmap of the pixels in <paramref name="rect"/> (which must lie inside).</summary>
    public Bitmap Crop(PixelRect rect) => new(rect.Width, rect.Height, Copy(rect));

    /// <summary>Writes <paramref name="source"/> (row by row, <paramref name="rect"/>-sized) into <paramref name="rect"/>.</summary>
    public void Write(PixelRect rect, ReadOnlySpan<uint> source)
    {
        if (!Bounds.Contains(rect) || source.Length < rect.Area)
        {
            throw new ArgumentOutOfRangeException(nameof(rect));
        }
        for (int y = 0; y < rect.Height; y++)
        {
            source.Slice(y * rect.Width, rect.Width).CopyTo(Row(rect.Y + y, rect.X, rect.Width));
        }
    }

    /// <summary>Copies <paramref name="rect"/> from <paramref name="source"/>, a bitmap of the same size.</summary>
    public void CopyFrom(Bitmap source, PixelRect rect)
    {
        rect = rect.Intersect(Bounds).Intersect(source.Bounds);
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            source.Row(y, rect.X, rect.Width).CopyTo(Row(y, rect.X, rect.Width));
        }
    }

    /// <summary>Composites <paramref name="source"/> over this bitmap with its top-left at (<paramref name="x"/>, <paramref name="y"/>), clipped.</summary>
    /// <returns>The pixels changed.</returns>
    public PixelRect Stamp(Bitmap source, int x, int y)
    {
        PixelRect target = new PixelRect(x, y, source.Width, source.Height).Intersect(Bounds);
        for (int row = target.Y; row < target.Bottom; row++)
        {
            PixelOps.OverRow(source.Row(row - y, target.X - x, target.Width), Row(row, target.X, target.Width));
        }
        return target;
    }

    /// <summary>Whether two bitmaps hold the same pixels.</summary>
    public bool SameAs(Bitmap other) =>
        Width == other.Width && Height == other.Height && Pixels.AsSpan().SequenceEqual(other.Pixels);
}
