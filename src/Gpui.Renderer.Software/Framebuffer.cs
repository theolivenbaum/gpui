using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Gpui.Renderer.Software;

/// <summary>
/// A CPU render target of premultiplied BGRA pixels, one <see cref="uint"/> each
/// (<c>0xAARRGGBB</c>, i.e. bytes B, G, R, A in memory on little-endian machines), which is
/// the layout X11 ZPixmaps, Win32 DIB sections and CoreGraphics' BGRA bitmaps all accept.
/// </summary>
public sealed class Framebuffer
{
    private uint[] _pixels = [];

    public int Width { get; private set; }

    public int Height { get; private set; }

    public Span<uint> Pixels => _pixels.AsSpan(0, Width * Height);

    public Span<byte> Bytes => MemoryMarshal.AsBytes(Pixels);

    /// <summary>Resizes, reallocating only when the buffer must grow.</summary>
    public void Resize(int width, int height)
    {
        width = Math.Max(width, 1);
        height = Math.Max(height, 1);
        if (_pixels.Length < width * height)
        {
            _pixels = GC.AllocateUninitializedArray<uint>(width * height, pinned: true);
        }
        Width = width;
        Height = height;
    }

    public Span<uint> Row(int y) => _pixels.AsSpan(y * Width, Width);

    public void Clear(uint color) => Pixels.Fill(color);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint GetPixel(int x, int y) => _pixels[(y * Width) + x];

    /// <summary>Writes the framebuffer as a PNG file (<see cref="PngWriter"/>).</summary>
    public void SavePng(string path) => PngWriter.Write(path, this);

    /// <summary>Converts to straight-alpha RGBA bytes, for encoding images.</summary>
    public byte[] ToRgbaBytes()
    {
        var bytes = new byte[Width * Height * 4];
        ReadOnlySpan<uint> pixels = Pixels;
        for (int i = 0; i < pixels.Length; i++)
        {
            uint p = pixels[i];
            uint a = p >> 24;
            uint r = (p >> 16) & 0xFF, g = (p >> 8) & 0xFF, b = p & 0xFF;
            if (a is > 0 and < 255)
            {
                r = Math.Min(255, (r * 255) / a);
                g = Math.Min(255, (g * 255) / a);
                b = Math.Min(255, (b * 255) / a);
            }
            bytes[(i * 4) + 0] = (byte)r;
            bytes[(i * 4) + 1] = (byte)g;
            bytes[(i * 4) + 2] = (byte)b;
            bytes[(i * 4) + 3] = (byte)a;
        }
        return bytes;
    }
}
