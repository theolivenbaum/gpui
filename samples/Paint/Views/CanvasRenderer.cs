using System.Runtime.InteropServices;

namespace Gpui.Samples.Paint;

/// <summary>
/// Shows the document's bitmap in the window. The canvas, as displayed at the current zoom, is cut into
/// <see cref="TileSize"/>-pixel square tiles in device pixels; each visible tile is an image GPUI paints at exactly one
/// texel per device pixel, so it's never resampled (no blur, no seams). Tiles are rendered on the CPU with
/// nearest-neighbor scaling over a checkerboard (and the pixel grid at high zoom), and only again when the document's
/// dirty region reaches them, or the zoom, theme or grid changes. Tile buffers are reused; tiles that scroll out of
/// view give theirs back.
/// </summary>
public sealed class CanvasRenderer
{
    public const int TileSize = 256;
    /// <summary>The checkerboard's square size, in logical pixels.</summary>
    private const float CheckerSize = 8;
    /// <summary>The pixel grid's line: a mid grey at a quarter opacity (premultiplied), visible on light and dark pixels.</summary>
    private const uint GridLine = 0x42303030;

    private readonly Dictionary<(int X, int Y), Tile> _tiles = [];
    private readonly Stack<byte[]> _freeBuffers = new();
    private readonly List<(int X, int Y)> _stale = [];
    private RenderKey _key;
    private int _frame;
    private Window? _window;

    /// <summary>Tiles rendered since the renderer was made (tests check that small edits redraw few).</summary>
    public int TilesRendered { get; private set; }

    public int TileCount => _tiles.Count;

    private sealed class Tile(byte[] buffer)
    {
        public byte[] Buffer = buffer;
        public RenderImage? Image;
        public bool Stale = true;
        public int LastFrame;
    }

    private readonly record struct RenderKey(float DeviceZoom, int Generation, int Width, int Height, bool Grid, bool Dark, float Scale);

    /// <summary>
    /// Paints the canvas with its top-left at <paramref name="origin"/> (logical pixels, snapped to device pixels here),
    /// clipped to <paramref name="clip"/>.
    /// </summary>
    public void Paint(Window window, Document document, float zoom, Point<Pixels> origin, Bounds<Pixels> clip, bool pixelGrid, Theme theme)
    {
        _window = window;
        _frame++;
        float scale = window.ScaleFactor;
        float deviceZoom = zoom * scale;
        bool grid = pixelGrid && zoom >= Viewport.PixelGridZoom;
        RenderKey key = new(deviceZoom, document.Generation, document.Width, document.Height, grid, theme.IsDark, scale);
        PixelRect dirty = document.TakeDirty();
        if (key != _key)
        {
            _key = key;
            foreach (Tile tile in _tiles.Values)
            {
                tile.Stale = true;
            }
        }
        else if (!dirty.IsEmpty)
        {
            // Device pixels showing the dirty canvas pixels (and the grid line just past them).
            int left = (int)MathF.Floor(dirty.X * deviceZoom) - 1, top = (int)MathF.Floor(dirty.Y * deviceZoom) - 1;
            int right = (int)MathF.Ceiling(dirty.Right * deviceZoom) + 1, bottom = (int)MathF.Ceiling(dirty.Bottom * deviceZoom) + 1;
            foreach ((var at, Tile tile) in _tiles)
            {
                int tx = at.X * TileSize, ty = at.Y * TileSize;
                if (tx < right && tx + TileSize > left && ty < bottom && ty + TileSize > top)
                {
                    tile.Stale = true;
                }
            }
        }

        int originX = (int)MathF.Round(origin.X.Value * scale), originY = (int)MathF.Round(origin.Y.Value * scale);
        int shownWidth = (int)MathF.Round(document.Width * deviceZoom), shownHeight = (int)MathF.Round(document.Height * deviceZoom);
        // The visible part of the shown canvas, relative to its origin, in device pixels.
        int visibleLeft = Math.Max(0, (int)MathF.Floor(clip.Left.Value * scale) - originX);
        int visibleTop = Math.Max(0, (int)MathF.Floor(clip.Top.Value * scale) - originY);
        int visibleRight = Math.Min(shownWidth, (int)MathF.Ceiling(clip.Right.Value * scale) - originX);
        int visibleBottom = Math.Min(shownHeight, (int)MathF.Ceiling(clip.Bottom.Value * scale) - originY);
        if (visibleRight > visibleLeft && visibleBottom > visibleTop)
        {
            uint light = theme.IsDark ? 0xFF4A4A4E : 0xFFFFFFFF;
            uint dark = theme.IsDark ? 0xFF3C3C40 : 0xFFE6E6E9;
            int checker = Math.Max(1, (int)MathF.Round(CheckerSize * scale));
            for (int ty = visibleTop / TileSize; ty * TileSize < visibleBottom; ty++)
            {
                for (int tx = visibleLeft / TileSize; tx * TileSize < visibleRight; tx++)
                {
                    if (!_tiles.TryGetValue((tx, ty), out Tile? tile))
                    {
                        tile = new Tile(_freeBuffers.Count > 0 ? _freeBuffers.Pop() : new byte[TileSize * TileSize * 4]);
                        _tiles[(tx, ty)] = tile;
                    }
                    tile.LastFrame = _frame;
                    if (tile.Stale || tile.Image is null)
                    {
                        RenderTile(tile, tx, ty, document.Pixels, deviceZoom, shownWidth, shownHeight, grid, checker, light, dark);
                    }
                    float s = 1 / scale;
                    Bounds<Pixels> bounds = new(
                        new Point<Pixels>(Px((originX + (tx * TileSize)) * s), Px((originY + (ty * TileSize)) * s)),
                        new Size<Pixels>(Px(TileSize * s), Px(TileSize * s)));
                    window.PaintImage(bounds, bounds, default, tile.Image!, 0, false);
                }
            }
        }

        // Give back the buffers of tiles that weren't shown this frame.
        _stale.Clear();
        foreach ((var at, Tile tile) in _tiles)
        {
            if (tile.LastFrame != _frame)
            {
                _stale.Add(at);
            }
        }
        foreach (var at in _stale)
        {
            Release(_tiles[at]);
            _tiles.Remove(at);
        }
    }

    private void Release(Tile tile)
    {
        if (tile.Image is { } image)
        {
            _window?.DropImage(image);
        }
        _freeBuffers.Push(tile.Buffer);
    }

    private void RenderTile(Tile tile, int tx, int ty, Bitmap bitmap, float deviceZoom, int shownWidth, int shownHeight, bool grid, int checker, uint light, uint dark)
    {
        TilesRendered++;
        if (tile.Image is { } old)
        {
            _window?.DropImage(old);
        }
        Span<uint> output = MemoryMarshal.Cast<byte, uint>(tile.Buffer.AsSpan());
        int x0 = tx * TileSize, y0 = ty * TileSize;
        int width = Math.Min(TileSize, shownWidth - x0), height = Math.Min(TileSize, shownHeight - y0);
        if (width < TileSize || height < TileSize)
        {
            output.Clear(); // past the canvas: transparent
        }
        if (deviceZoom < 1)
        {
            RenderReduced(output, x0, y0, width, height, bitmap, deviceZoom, checker, light, dark);
        }
        else
        {
            RenderEnlarged(output, x0, y0, width, height, bitmap, deviceZoom, grid, checker, light, dark);
        }
        tile.Image = RenderImage.FromBgra(TileSize, TileSize, tile.Buffer);
        tile.Stale = false;
    }

    /// <summary>At 100% and above: each device pixel shows the canvas pixel under its center (nearest neighbor).</summary>
    internal static void RenderEnlarged(Span<uint> output, int x0, int y0, int width, int height, Bitmap bitmap, float deviceZoom, bool grid, int checker, uint light, uint dark)
    {
        Span<int> columns = stackalloc int[TileSize];
        Span<bool> columnLines = stackalloc bool[TileSize];
        int lastColumn = bitmap.Width - 1;
        for (int i = 0; i < width; i++)
        {
            columns[i] = Math.Min(lastColumn, (int)((x0 + i + 0.5f) / deviceZoom));
            columnLines[i] = grid && x0 + i > 0 && columns[i] != Math.Min(lastColumn, (int)((x0 + i - 0.5f) / deviceZoom));
        }
        uint[] pixels = bitmap.Pixels;
        int lastRow = bitmap.Height - 1;
        for (int j = 0; j < height; j++)
        {
            int y = y0 + j;
            int row = Math.Min(lastRow, (int)((y + 0.5f) / deviceZoom));
            bool rowLine = grid && y > 0 && row != Math.Min(lastRow, (int)((y - 0.5f) / deviceZoom));
            int rowStart = row * bitmap.Width;
            Span<uint> line = output.Slice(j * TileSize, width);
            int checkerRow = (y / checker) & 1;
            for (int i = 0; i < width; i++)
            {
                uint pixel = pixels[rowStart + columns[i]];
                if (pixel >> 24 != 255)
                {
                    uint square = (((x0 + i) / checker) & 1) == checkerRow ? light : dark;
                    pixel = PixelOps.OverOpaque(pixel, square);
                }
                if (rowLine || columnLines[i])
                {
                    pixel = PixelOps.OverOpaque(GridLine, pixel);
                }
                line[i] = pixel;
            }
        }
    }

    /// <summary>
    /// Below 100%: each device pixel shows the average of the canvas pixels it covers (a box filter), so shrunk
    /// drawings stay smooth instead of aliasing.
    /// </summary>
    internal static void RenderReduced(Span<uint> output, int x0, int y0, int width, int height, Bitmap bitmap, float deviceZoom, int checker, uint light, uint dark)
    {
        Span<int> starts = stackalloc int[TileSize];
        Span<int> ends = stackalloc int[TileSize];
        for (int i = 0; i < width; i++)
        {
            (starts[i], ends[i]) = Span(x0 + i, deviceZoom, bitmap.Width);
        }
        uint[] pixels = bitmap.Pixels;
        for (int j = 0; j < height; j++)
        {
            int y = y0 + j;
            (int top, int bottom) = Span(y, deviceZoom, bitmap.Height);
            Span<uint> line = output.Slice(j * TileSize, width);
            int checkerRow = (y / checker) & 1;
            for (int i = 0; i < width; i++)
            {
                uint b = 0, g = 0, r = 0, a = 0;
                for (int row = top; row < bottom; row++)
                {
                    int rowStart = row * bitmap.Width;
                    for (int column = starts[i]; column < ends[i]; column++)
                    {
                        uint p = pixels[rowStart + column];
                        b += p & 0xFF;
                        g += (p >> 8) & 0xFF;
                        r += (p >> 16) & 0xFF;
                        a += p >> 24;
                    }
                }
                uint count = (uint)((bottom - top) * (ends[i] - starts[i]));
                uint half = count / 2;
                uint pixel = PixelOps.Pack((b + half) / count, (g + half) / count, (r + half) / count, (a + half) / count);
                if (pixel >> 24 != 255)
                {
                    uint square = (((x0 + i) / checker) & 1) == checkerRow ? light : dark;
                    pixel = PixelOps.OverOpaque(pixel, square);
                }
                line[i] = pixel;
            }
        }
    }

    /// <summary>The canvas pixels device pixel <paramref name="device"/> covers when shrunk by <paramref name="deviceZoom"/>.</summary>
    private static (int Start, int End) Span(int device, float deviceZoom, int length)
    {
        int start = Math.Min(length - 1, (int)(device / deviceZoom));
        int end = Math.Clamp((int)((device + 1) / deviceZoom), start + 1, length);
        return (start, end);
    }

    /// <summary>Drops every tile (the window is closing or the renderer is replaced).</summary>
    public void Clear()
    {
        foreach (Tile tile in _tiles.Values)
        {
            Release(tile);
        }
        _tiles.Clear();
    }
}
