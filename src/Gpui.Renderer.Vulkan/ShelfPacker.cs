namespace Gpui.Renderer.Vulkan;

/// <summary>
/// A shelf bin packer: rows of increasing y, each as tall as its tallest tile. Freed tiles go on a free list and are
/// handed to later tiles that fit in them (Rust's etagere allocator also reuses freed space).
/// </summary>
internal sealed class ShelfPacker(int size)
{
    private readonly List<(int Y, int Height, int X)> _shelves = [];
    private readonly List<(int X, int Y, int Width, int Height)> _free = [];
    private int _nextY;

    public int Size { get; } = size;

    /// <summary>Allocates a slot; <paramref name="reused"/> when it was freed before (and may hold old pixels).</summary>
    public bool TryAllocate(int width, int height, out int x, out int y, out bool reused)
    {
        reused = false;
        int best = -1;
        for (int i = 0; i < _free.Count; i++)
        {
            (_, _, int w, int h) = _free[i];
            if (width <= w && height <= h && height >= h / 2 && (best < 0 || (w * h) < (_free[best].Width * _free[best].Height)))
            {
                best = i;
            }
        }
        if (best >= 0)
        {
            (x, y, _, _) = _free[best];
            _free.RemoveAt(best);
            reused = true;
            return true;
        }
        for (int i = 0; i < _shelves.Count; i++)
        {
            (int shelfY, int shelfHeight, int shelfX) = _shelves[i];
            if (height <= shelfHeight && height >= shelfHeight / 2 && shelfX + width <= Size)
            {
                x = shelfX;
                y = shelfY;
                _shelves[i] = (shelfY, shelfHeight, shelfX + width);
                return true;
            }
        }
        if (_nextY + height <= Size && width <= Size)
        {
            _shelves.Add((_nextY, height, width));
            x = 0;
            y = _nextY;
            _nextY += height;
            return true;
        }
        x = y = 0;
        return false;
    }

    /// <summary>Returns a slot from <see cref="TryAllocate"/> for reuse.</summary>
    public void Free(int x, int y, int width, int height) => _free.Add((x, y, width, height));
}
