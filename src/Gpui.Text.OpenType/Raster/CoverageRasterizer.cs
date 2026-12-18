using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Gpui.Text.OpenType.Raster;

/// <summary>
/// An exact-area anti-aliasing scanline rasterizer (the signed-area accumulation technique of
/// font-rs / stb_truetype v2). Lines are added in device pixels (y down) inside a
/// <c>width × height</c> canvas; <see cref="Resolve"/> integrates the accumulated areas into an
/// 8-bit coverage mask with SIMD and clears the canvas for reuse. Coverage follows the non-zero
/// rule (clamped absolute winding). The accumulation buffer is pooled and reused, so steady-state
/// use does not allocate. Not thread-safe; use one instance per thread.
/// </summary>
public sealed class CoverageRasterizer : ILineSink, IDisposable
{
    private float[] _cells = [];
    private int _width, _height, _stride;

    public int Width => _width;

    public int Height => _height;

    /// <summary>Prepares an empty canvas of the given size.</summary>
    public void Reset(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        _width = width;
        _height = height;
        // Two spare cells per row receive the area that lies right of the last column.
        _stride = width + 2;
        int needed = checked(_stride * height);
        if (_cells.Length < needed)
        {
            if (_cells.Length > 0)
            {
                ArrayPool<float>.Shared.Return(_cells);
            }
            _cells = ArrayPool<float>.Shared.Rent(needed);
        }
        _cells.AsSpan(0, needed).Clear();
    }

    /// <summary>Adds the signed area of the directed segment (x0,y0)→(x1,y1).</summary>
    public void AddLine(float x0, float y0, float x1, float y1)
    {
        if (y0 == y1 || float.IsNaN(x0 + y0 + x1 + y1))
        {
            return;
        }
        float dir = 1;
        if (y0 > y1)
        {
            (x0, x1) = (x1, x0);
            (y0, y1) = (y1, y0);
            dir = -1;
        }
        if (y1 <= 0 || y0 >= _height)
        {
            return;
        }
        float dxdy = (x1 - x0) / (y1 - y0);
        float x = x0;
        if (y0 < 0)
        {
            x -= y0 * dxdy;
            y0 = 0;
        }
        int yStart = (int)y0;
        int yEnd = Math.Min(_height, (int)MathF.Ceiling(y1));
        float w = _width;
        var cells = _cells;
        for (int y = yStart; y < yEnd; y++)
        {
            int row = y * _stride;
            float dy = MathF.Min(y + 1, y1) - MathF.Max(y, y0);
            float xNext = x + dxdy * dy;
            float d = dy * dir;
            float xa = Math.Clamp(MathF.Min(x, xNext), 0, w);
            float xb = Math.Clamp(MathF.Max(x, xNext), 0, w);
            float xaFloor = MathF.Floor(xa);
            int xai = (int)xaFloor;
            float xbCeil = MathF.Ceiling(xb);
            int xbi = (int)xbCeil;
            if (xbi <= xai + 1)
            {
                // The segment stays within one pixel column on this row.
                float xmf = 0.5f * (xa + xb) - xaFloor;
                cells[row + xai] += d - d * xmf;
                cells[row + xai + 1] += d * xmf;
            }
            else
            {
                float s = 1f / (xb - xa);
                float xaf = xa - xaFloor;
                float a0 = 0.5f * s * (1 - xaf) * (1 - xaf);
                float xbf = xb - xbCeil + 1;
                float am = 0.5f * s * xbf * xbf;
                cells[row + xai] += d * a0;
                if (xbi == xai + 2)
                {
                    cells[row + xai + 1] += d * (1 - a0 - am);
                }
                else
                {
                    float a1 = s * (1.5f - xaf);
                    cells[row + xai + 1] += d * (a1 - a0);
                    float ds = d * s;
                    for (int xi = xai + 2; xi < xbi - 1; xi++)
                    {
                        cells[row + xi] += ds;
                    }
                    float a2 = a1 + (xbi - xai - 3) * s;
                    cells[row + xbi - 1] += d * (1 - a2 - am);
                }
                cells[row + xbi] += d * am;
            }
            x = xNext;
        }
    }

    /// <summary>
    /// Integrates the canvas into <paramref name="destination"/> (one byte per pixel, rows
    /// <paramref name="stride"/> bytes apart) and clears the canvas.
    /// </summary>
    public void Resolve(Span<byte> destination, int stride)
    {
        if (_width == 0 || _height == 0)
        {
            return;
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, _width);
        if (destination.Length < (long)stride * (_height - 1) + _width)
        {
            throw new ArgumentException("Destination is too small for the canvas.", nameof(destination));
        }
        for (int y = 0; y < _height; y++)
        {
            var row = _cells.AsSpan(y * _stride, _stride);
            AccumulateRow(row[.._width], destination.Slice(y * stride, _width));
            row.Clear();
        }
    }

    /// <summary>Prefix-sums <paramref name="cells"/> and writes clamped |sum| × 255 to <paramref name="alpha"/>.</summary>
    internal static void AccumulateRow(ReadOnlySpan<float> cells, Span<byte> alpha)
    {
        int n = cells.Length;
        int x = 0;
        float acc = 0;
        if (Vector128.IsHardwareAccelerated && n >= 4)
        {
            ref float src = ref MemoryMarshal.GetReference(cells);
            ref byte dst = ref MemoryMarshal.GetReference(alpha);
            var carry = Vector128<float>.Zero;
            var one = Vector128.Create(1f);
            var scale = Vector128.Create(255f);
            var half = Vector128.Create(0.5f);
            // Shuffle indices out of range (4) produce zero lanes, giving lane shifts.
            var shift1 = Vector128.Create(4, 0, 1, 2);
            var shift2 = Vector128.Create(4, 4, 0, 1);
            var broadcast3 = Vector128.Create(3, 3, 3, 3);
            for (; x <= n - 4; x += 4)
            {
                var v = Vector128.LoadUnsafe(ref src, (nuint)x);
                v += Vector128.Shuffle(v, shift1);
                v += Vector128.Shuffle(v, shift2);
                v += carry;
                carry = Vector128.Shuffle(v, broadcast3);
                var coverage = Vector128.Min(Vector128.Abs(v), one) * scale + half;
                var ints = Vector128.ConvertToInt32(coverage);
                var shorts = Vector128.Narrow(ints, ints);
                var bytes = Vector128.Narrow(shorts.AsUInt16(), shorts.AsUInt16());
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, x), bytes.AsUInt32().ToScalar());
            }
            acc = carry.ToScalar();
        }
        for (; x < n; x++)
        {
            acc += cells[x];
            alpha[x] = (byte)(MathF.Min(MathF.Abs(acc), 1) * 255 + 0.5f);
        }
    }

    public void Dispose()
    {
        if (_cells.Length > 0)
        {
            ArrayPool<float>.Shared.Return(_cells);
            _cells = [];
        }
    }
}
