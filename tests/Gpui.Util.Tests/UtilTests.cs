using Gpui.Util.Collections;
using Gpui.Util.Pooling;

namespace Gpui.Util.Tests;

public class UtilTests
{
    [Fact]
    public void PooledListGrowsClearsAndKeepsCapacity()
    {
        using var list = new PooledList<int>();
        for (int i = 0; i < 100; i++)
        {
            list.Add(i);
        }
        Assert.Equal(100, list.Count);
        Assert.Equal(99, list[99]);
        int capacity = list.Capacity;
        list.Clear();
        Assert.Equal(0, list.Count);
        Assert.Equal(capacity, list.Capacity);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[0]);
    }

    [Fact]
    public void PooledListReuseDoesNotAllocate()
    {
        using var list = new PooledList<long>(64);
        for (int i = 0; i < 64; i++)
        {
            list.Add(i);
        }
        list.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 64; i++)
        {
            list.Add(i);
        }
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    [Fact]
    public void FxHashIsDeterministicAndDiscriminating()
    {
        Assert.Equal(FxHasher.Hash("hello"), FxHasher.Hash("hello"));
        Assert.NotEqual(FxHasher.Hash("hello"), FxHasher.Hash("hellp"));
        Assert.NotEqual(FxHasher.Hash("ab"), FxHasher.Hash("ba"));
    }

    [Fact]
    public void ObjectPoolReturnsResetObjects()
    {
        var pool = new ObjectPool<Resettable>(() => new Resettable());
        Resettable item = pool.Rent();
        item.Value = 5;
        pool.Return(item);
        Resettable again = pool.Rent();
        Assert.Same(item, again);
        Assert.Equal(0, again.Value);
    }

    private sealed class Resettable : IResettable
    {
        public int Value;

        public void Reset() => Value = 0;
    }
}
