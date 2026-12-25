using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Gpui.Util.Pooling;

/// <summary>
/// A growable list backed by <see cref="ArrayPool{T}"/>. <see cref="Clear"/> keeps the
/// rented buffer so frame-to-frame reuse never allocates in steady state.
/// </summary>
/// <remarks>
/// This is a class rather than a struct so it can be stored in fields and passed around
/// without accidental copies that would double-return the buffer.
/// </remarks>
[DebuggerDisplay("Count = {Count}")]
public sealed class PooledList<T> : IDisposable
{
    private T[] _items;
    private int _count;

    public PooledList() => _items = [];

    public PooledList(int capacity) =>
        _items = capacity > 0 ? ArrayPool<T>.Shared.Rent(capacity) : [];

    public int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _count;
    }

    public int Capacity => _items.Length;

    public Span<T> AsSpan() => _items.AsSpan(0, _count);

    public ReadOnlySpan<T> AsReadOnlySpan() => _items.AsSpan(0, _count);

    public Span<T> AsSpan(int start, int length)
    {
        if ((uint)start > (uint)_count || (uint)length > (uint)(_count - start))
        {
            ThrowIndexOutOfRange();
        }
        return _items.AsSpan(start, length);
    }

    public ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)_count)
            {
                ThrowIndexOutOfRange();
            }
            return ref _items[index];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T item)
    {
        int count = _count;
        T[] items = _items;
        if ((uint)count < (uint)items.Length)
        {
            items[count] = item;
            _count = count + 1;
        }
        else
        {
            AddWithResize(item);
        }
    }

    /// <summary>Appends a default element and returns a reference to it.</summary>
    public ref T AddRef()
    {
        if (_count == _items.Length)
        {
            Grow(_count + 1);
        }
        ref T slot = ref _items[_count++];
        slot = default!;
        return ref slot;
    }

    public void AddRange(ReadOnlySpan<T> items)
    {
        if (_count + items.Length > _items.Length)
        {
            Grow(_count + items.Length);
        }
        items.CopyTo(_items.AsSpan(_count));
        _count += items.Length;
    }

    public void RemoveLast()
    {
        if (_count == 0)
        {
            ThrowIndexOutOfRange();
        }
        _count--;
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _items[_count] = default!;
        }
    }

    public T Pop()
    {
        if (_count == 0)
        {
            ThrowIndexOutOfRange();
        }
        T item = _items[--_count];
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _items[_count] = default!;
        }
        return item;
    }

    public void Truncate(int count)
    {
        if ((uint)count > (uint)_count)
        {
            ThrowIndexOutOfRange();
        }
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            _items.AsSpan(count, _count - count).Clear();
        }
        _count = count;
    }

    /// <summary>Removes all elements, keeping the rented buffer.</summary>
    public void Clear() => Truncate(0);

    /// <summary>
    /// Removes all elements without clearing the buffer: references in removed elements stay reachable until they are
    /// overwritten or the buffer is returned. For per-frame lists of large structs that hold only small immutable
    /// objects, where clearing the whole buffer every frame costs more than it frees.
    /// </summary>
    public void ClearRetainingReferences() => _count = 0;

    public void EnsureCapacity(int capacity)
    {
        if (capacity > _items.Length)
        {
            Grow(capacity);
        }
    }

    public Span<T>.Enumerator GetEnumerator() => AsSpan().GetEnumerator();

    public void Dispose()
    {
        T[] items = _items;
        _items = [];
        if (items.Length > 0)
        {
            ArrayPool<T>.Shared.Return(items, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
        _count = 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddWithResize(T item)
    {
        Grow(_count + 1);
        _items[_count++] = item;
    }

    private void Grow(int minimum)
    {
        int newCapacity = Math.Max(minimum, Math.Max(16, _items.Length * 2));
        T[] next = ArrayPool<T>.Shared.Rent(newCapacity);
        _items.AsSpan(0, _count).CopyTo(next);
        T[] old = _items;
        _items = next;
        if (old.Length > 0)
        {
            ArrayPool<T>.Shared.Return(old, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
    }

    private static void ThrowIndexOutOfRange() => throw new ArgumentOutOfRangeException("index");
}
