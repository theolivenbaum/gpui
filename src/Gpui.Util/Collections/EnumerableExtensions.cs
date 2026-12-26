namespace Gpui.Util.Collections;

public static class SpanExtensions
{
    /// <summary>Binary search by a key projection over a sorted span.</summary>
    public static int BinarySearchBy<T, TKey>(this ReadOnlySpan<T> span, TKey key, Func<T, TKey> selector)
        where TKey : IComparable<TKey>
    {
        int lo = 0;
        int hi = span.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int c = selector(span[mid]).CompareTo(key);
            if (c == 0)
            {
                return mid;
            }
            if (c < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return ~lo;
    }
}
