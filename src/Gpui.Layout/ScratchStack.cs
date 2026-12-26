namespace Gpui.Layout;

/// <summary>
/// A per-tree stack of scratch buffers for the layout algorithms, which nest (a container measures its children
/// while its own items are live) and release in reverse order. Replaces <c>ArrayPool.Shared</c>, whose
/// thread-local slot holds one array per size bucket, so nested rentals of the same size went through its locked
/// per-core stacks. Growing allocates a larger array for the frames above; outer frames keep the spans they took.
/// </summary>
internal sealed class ScratchStack<T>(int initialCapacity)
{
    private T[] _buffer = new T[initialCapacity];
    private int _top;

    /// <summary>The current top, to pass back to <see cref="Release"/>.</summary>
    public int Mark => _top;

    /// <summary>Takes <paramref name="length"/> elements (not cleared) off the top of the stack.</summary>
    public Span<T> Rent(int length)
    {
        if (_buffer.Length - _top < length)
        {
            // Frames below the top keep their spans into the old array; only the new frames use the new one.
            var grown = new T[Math.Max(_buffer.Length * 2, _top + length)];
            _buffer = grown;
        }

        var span = _buffer.AsSpan(_top, length);
        _top += length;
        return span;
    }

    /// <summary>Releases everything rented since <paramref name="mark"/>.</summary>
    public void Release(int mark) => _top = mark;
}
