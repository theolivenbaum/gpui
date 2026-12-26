using System.Runtime.InteropServices;

namespace Gpui.Samples.Paint;

/// <summary>
/// Shows the document's bitmap in the window. The canvas, as displayed at the current zoom, is cut into
/// <see cref="TileSize"/>-pixel square tiles in device pixels; each visible tile is an image GPUI paints at exactly one
/// texel per device pixel, so it's never resampled (no blur, no seams). Tiles are rendered on the CPU with
/// nearest-neighbor scaling over a checkerboard (and the pixel grid at high zoom). Each tile keeps one long-lived
/// <see cref="RenderImage"/>: when the document's dirty region reaches a tile, only that part of the tile is rendered
/// again, in place, and marked changed (<see cref="RenderImage.MarkPixelsChanged(int, Bounds{DevicePixels})"/>), so the
/// window uploads just those pixels into the atlas tile it already holds and nothing is allocated. A zoom, theme or
/// grid change renders the visible tiles whole, still in place. Tiles that scroll out of view give their image back
/// to a pool that new tiles reuse.
/// </summary>
public sealed class CanvasRenderer
{
    public const int TileSize = 256;
    /// <summary>The checkerboard's square size, in logical pixels.</summary>
    private const float CheckerSize = 8;
    /// <summary>The pixel grid's line: a mid grey at a quarter opacity (premultiplied), visible on light and dark pixels.</summary>
    private const uint GridLine = 0x42303030;
    /// <summary>Images kept for reuse beyond the visible tiles; more are dropped from the window's atlas.</summary>
    private const int MaxFreeImages = 32;

    private readonly Dictionary<(int X, int Y), Tile> _tiles = [];
    private readonly Stack<RenderImage> _freeImages = new();
    private readonly List<(int X, int Y)> _stale = [];
    private RenderKey _key;
    private int _frame;
    private Window? _window;
    // The visible tiles of the last refresh, and the canvas origin in device pixels.
    private int _tileLeft, _tileTop, _tileRight, _tileBottom, _originX, _originY;

    /// <summary>Tiles rendered (whole or in part) since the renderer was made (tests check that small edits redraw few).</summary>
    public int TilesRendered { get; private set; }

    /// <summary>Device pixels rendered since the renderer was made (tests check that only dirty rects are redrawn).</summary>
    public long PixelsRendered { get; private set; }

    /// <summary>Tile images created since the renderer was made (they're reused, so this stays at the visible count).</summary>
    public int ImagesCreated { get; private set; }

    public int TileCount => _tiles.Count;

    /// <summary>The image showing tile (<paramref name="x"/>, <paramref name="y"/>), if it's visible.</summary>
    public RenderImage? TileImage(int x, int y) => _tiles.TryGetValue((x, y), out Tile? tile) ? tile.Image : null;

    private sealed class Tile(RenderImage image)
    {
        public readonly RenderImage Image = image;
        /// <summary>Whether the whole tile must be rendered (new, or the zoom, theme or grid changed).</summary>
        public bool Stale = true;
        /// <summary>The part to render again, in tile pixels (empty when Right &lt;= Left).</summary>
        public int DirtyLeft, DirtyTop, DirtyRight, DirtyBottom;
        public int LastFrame;

        public void AddDirty(int left, int top, int right, int bottom)
        {
            if (DirtyRight <= DirtyLeft || DirtyBottom <= DirtyTop)
            {
                (DirtyLeft, DirtyTop, DirtyRight, DirtyBottom) = (left, top, right, bottom);
                return;
            }
            DirtyLeft = Math.Min(DirtyLeft, left);
            DirtyTop = Math.Min(DirtyTop, top);
            DirtyRight = Math.Max(DirtyRight, right);
            DirtyBottom = Math.Max(DirtyBottom, bottom);
        }
    }

    private readonly record struct RenderKey(float DeviceZoom, int Generation, int Width, int Height, bool Grid, bool Dark, float Scale);

    /// <summary>
    /// Paints the canvas with its top-left at <paramref name="origin"/> (logical pixels, snapped to device pixels here),
    /// clipped to <paramref name="clip"/>.
    /// </summary>
    public void Paint(Window window, Document document, float zoom, Point<Pixels> origin, Bounds<Pixels> clip, bool pixelGrid, Theme theme)
    {
        _window = window;
        float scale = window.ScaleFactor;
        Refresh(scale, document, zoom, origin, clip, pixelGrid, theme.IsDark);
        float s = 1 / scale;
        for (int ty = _tileTop; ty < _tileBottom; ty++)
        {
            for (int tx = _tileLeft; tx < _tileRight; tx++)
            {
                Bounds<Pixels> bounds = new(
                    new Point<Pixels>(Px((_originX + (tx * TileSize)) * s), Px((_originY + (ty * TileSize)) * s)),
                    new Size<Pixels>(Px(TileSize * s), Px(TileSize * s)));
                window.PaintImage(bounds, bounds, default, _tiles[(tx, ty)].Image, 0, false);
            }
        }
    }

    /// <summary>
    /// Brings the visible tiles up to date with the document: renders what changed into their images, in place, and
    /// releases tiles no longer visible. <see cref="Paint"/> calls it; tests call it directly (no window needed).
    /// </summary>
    internal void Refresh(float scale, Document document, float zoom, Point<Pixels> origin, Bounds<Pixels> clip, bool pixelGrid, bool dark)
    {
        _frame++;
        float deviceZoom = zoom * scale;
        bool grid = pixelGrid && zoom >= Viewport.PixelGridZoom;
        RenderKey key = new(deviceZoom, document.Generation, document.Width, document.Height, grid, dark, scale);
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
                    tile.AddDirty(Math.Max(0, left - tx), Math.Max(0, top - ty), Math.Min(TileSize, right - tx), Math.Min(TileSize, bottom - ty));
                }
            }
        }

        _originX = (int)MathF.Round(origin.X.Value * scale);
        _originY = (int)MathF.Round(origin.Y.Value * scale);
        int shownWidth = (int)MathF.Round(document.Width * deviceZoom), shownHeight = (int)MathF.Round(document.Height * deviceZoom);
        // The visible part of the shown canvas, relative to its origin, in device pixels.
        int visibleLeft = Math.Max(0, (int)MathF.Floor(clip.Left.Value * scale) - _originX);
        int visibleTop = Math.Max(0, (int)MathF.Floor(clip.Top.Value * scale) - _originY);
        int visibleRight = Math.Min(shownWidth, (int)MathF.Ceiling(clip.Right.Value * scale) - _originX);
        int visibleBottom = Math.Min(shownHeight, (int)MathF.Ceiling(clip.Bottom.Value * scale) - _originY);
        (_tileLeft, _tileTop, _tileRight, _tileBottom) = (0, 0, 0, 0);
        if (visibleRight > visibleLeft && visibleBottom > visibleTop)
        {
            _tileLeft = visibleLeft / TileSize;
            _tileTop = visibleTop / TileSize;
            _tileRight = ((visibleRight - 1) / TileSize) + 1;
            _tileBottom = ((visibleBottom - 1) / TileSize) + 1;
            uint light = dark ? 0xFF4A4A4E : 0xFFFFFFFF;
            uint darkSquare = dark ? 0xFF3C3C40 : 0xFFE6E6E9;
            int checker = Math.Max(1, (int)MathF.Round(CheckerSize * scale));
            for (int ty = _tileTop; ty < _tileBottom; ty++)
            {
                for (int tx = _tileLeft; tx < _tileRight; tx++)
                {
                    if (!_tiles.TryGetValue((tx, ty), out Tile? tile))
                    {
                        tile = new Tile(TakeImage());
                        _tiles[(tx, ty)] = tile;
                    }
                    tile.LastFrame = _frame;
                    if (tile.Stale)
                    {
                        RenderTile(tile, tx, ty, 0, 0, TileSize, TileSize, document.Pixels, deviceZoom, shownWidth, shownHeight, grid, checker, light, darkSquare);
                    }
                    else if (tile.DirtyRight > tile.DirtyLeft && tile.DirtyBottom > tile.DirtyTop)
                    {
                        RenderTile(tile, tx, ty, tile.DirtyLeft, tile.DirtyTop, tile.DirtyRight - tile.DirtyLeft, tile.DirtyBottom - tile.DirtyTop,
                            document.Pixels, deviceZoom, shownWidth, shownHeight, grid, checker, light, darkSquare);
                    }
                }
            }
        }

        // Give back the images of tiles that weren't shown this frame.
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

    private RenderImage TakeImage()
    {
        if (_freeImages.Count > 0)
        {
            return _freeImages.Pop();
        }
        ImagesCreated++;
        return RenderImage.FromBgra(TileSize, TileSize, new byte[TileSize * TileSize * 4]);
    }

    private void Release(Tile tile)
    {
        if (_freeImages.Count < MaxFreeImages)
        {
            // Kept with its atlas tile; whoever reuses it renders it whole, which re-uploads it.
            _freeImages.Push(tile.Image);
        }
        else
        {
            _window?.DropImage(tile.Image);
        }
    }

    /// <summary>Renders the part (<paramref name="rx"/>, <paramref name="ry"/>, <paramref name="rw"/> × <paramref name="rh"/>) of a tile into its image.</summary>
    private void RenderTile(Tile tile, int tx, int ty, int rx, int ry, int rw, int rh, Bitmap bitmap, float deviceZoom, int shownWidth, int shownHeight,
        bool grid, int checker, uint light, uint dark)
    {
        TilesRendered++;
        PixelsRendered += (long)rw * rh;
        Span<uint> output = MemoryMarshal.Cast<byte, uint>(tile.Image.Bytes(0).AsSpan());
        int x0 = tx * TileSize, y0 = ty * TileSize;
        // The part of the tile the canvas covers; past it the tile is transparent.
        int validWidth = Math.Clamp(shownWidth - x0, 0, TileSize), validHeight = Math.Clamp(shownHeight - y0, 0, TileSize);
        for (int j = ry; j < ry + rh; j++)
        {
            int clearFrom = j >= validHeight ? rx : Math.Max(rx, validWidth);
            if (clearFrom < rx + rw)
            {
                output.Slice((j * TileSize) + clearFrom, rx + rw - clearFrom).Clear();
            }
        }
        int width = Math.Min(rx + rw, validWidth) - rx, height = Math.Min(ry + rh, validHeight) - ry;
        if (width > 0 && height > 0)
        {
            Span<uint> region = output[((ry * TileSize) + rx)..];
            if (deviceZoom < 1)
            {
                RenderReduced(region, x0 + rx, y0 + ry, width, height, bitmap, deviceZoom, checker, light, dark);
            }
            else
            {
                RenderEnlarged(region, x0 + rx, y0 + ry, width, height, bitmap, deviceZoom, grid, checker, light, dark);
            }
        }
        tile.Image.MarkPixelsChanged(0, new Bounds<DevicePixels>(new Point<DevicePixels>(rx, ry), new Size<DevicePixels>(rw, rh)));
        tile.Stale = false;
        tile.DirtyLeft = tile.DirtyTop = tile.DirtyRight = tile.DirtyBottom = 0;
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
            _window?.DropImage(tile.Image);
        }
        foreach (RenderImage image in _freeImages)
        {
            _window?.DropImage(image);
        }
        _tiles.Clear();
        _freeImages.Clear();
    }
}
