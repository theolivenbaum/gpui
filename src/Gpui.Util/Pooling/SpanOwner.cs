using System.Buffers;
using System.Runtime.CompilerServices;

namespace Gpui.Util.Pooling;

/// <summary>
/// A temporary buffer rented from <see cref="ArrayPool{T}"/>. Use with <c>using</c>.
/// Prefer <c>stackalloc</c> for small, bounded sizes and this for anything larger.
/// </summary>
public readonly ref struct SpanOwner<T>
{
    private readonly T[] _array;

    public SpanOwner(int length)
    {
        _array = length == 0 ? [] : ArrayPool<T>.Shared.Rent(length);
        Length = length;
    }

    public int Length { get; }

    public Span<T> Span => _array.AsSpan(0, Length);

    public void Dispose()
    {
        if (_array.Length > 0)
        {
            ArrayPool<T>.Shared.Return(_array, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
    }
}
