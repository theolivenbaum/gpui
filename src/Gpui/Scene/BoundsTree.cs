using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Gpui.Util.Pooling;

namespace Gpui;

/// <summary>
/// A spatial tree optimized for finding the maximum key among intersecting bounds
/// (port of GPUI's <c>scene/bounds_tree.rs</c>).
/// </summary>
/// <remarks>
/// <para>
/// This is a paged R-tree specifically designed for assigning z-order to overlapping UI
/// elements. Each bounds has an ordering and a kind; bounds sharing an ordering are drawn in
/// the order of their kinds.
/// </para>
/// <para>
/// Every page stores its entries' bounds in structure-of-arrays lanes along with their keys
/// sorted ascending, so searches can scan from the highest key down and stop as soon as no
/// remaining entry can improve on the best match. Within each size tier, all leaf pages are at
/// the same depth.
/// </para>
/// <para>
/// Bounds that can never affect a future query result are not stored: a new bounds contained in
/// an intersecting bounds with an equal or greater key is dropped, and a stored bounds contained
/// in a new bounds with an equal or greater key is overwritten by it.
/// </para>
/// <para>
/// Tiers, split axes and subtree choice only affect speed, never orderings. Search pruning
/// requires each internal slot's key to equal its child's maximum key exactly, though its bounds
/// may be looser.
/// </para>
/// <para>
/// Page storage is cleared and reused frame to frame, so a steady-state frame allocates nothing.
/// </para>
/// </remarks>
[SkipLocalsInit]
internal sealed class BoundsTree
{
    /// <summary>
    /// Maximum entries per page. Eight lanes of each coordinate fit in one 256-bit (or two
    /// 128-bit) vectors for 32-bit coordinates.
    /// </summary>
    internal const int PageCapacity = 8;

    /// <summary>
    /// When a full page receives a ninth entry, this many entries stay in the original page and
    /// the rest move to a new sibling page.
    /// </summary>
    internal const int SplitLeftLen = 4;

    /// <summary>
    /// Bounds are stored in separate trees by size relative to everything inserted so far, so
    /// that large bounds don't inflate the pages holding small ones.
    /// </summary>
    internal const int TierCount = 3;

    internal const float LargeTierMinFraction = 0.25f;
    internal const float MediumTierMinFraction = 0.0625f;

    /// <summary>From largest to smallest bounds.</summary>
    internal readonly PageTree[] Tiers = [new(), new(), new()];

    /// <summary>The union of every stored bounds; valid when <see cref="HasSceneBounds"/>.</summary>
    internal NodeBounds SceneBounds;

    internal bool HasSceneBounds;

    /// <summary>
    /// The bounds and key of a stored bounds with the greatest key, which answers any query that
    /// intersects it without searching. Valid when <see cref="HasMaxLeaf"/>.
    /// </summary>
    internal NodeBounds MaxLeafBounds;

    internal Key MaxLeafKey;

    internal bool HasMaxLeaf;

    /// <summary>Reusable stack of the internal pages and slots visited while inserting.</summary>
    private readonly PooledList<PathStep> _insertPath = new();

    /// <summary>Internal pages with intersecting children still to visit.</summary>
    private readonly PooledList<(int PageIndex, byte Mask)> _searchStack = new();

    // ---- Float key encoding ---------------------------------------------------------------

    /// <summary>
    /// Maps between <c>float</c> bits and integers ordered exactly like Rust's
    /// <c>f32::total_cmp</c>. The mapping is its own inverse.
    /// </summary>
    /// <remarks>
    /// As <c>int</c>, negative floats already sort below non-negative ones, but in reverse order;
    /// flipping their low 31 bits corrects that.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int TotalOrderBits(int bits) => bits ^ (int)((uint)(bits >> 31) >> 1);

    /// <summary>Encodes a coordinate so integer comparisons match <c>ScaledPixels::cmp</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int EncodeScaledPixels(float value) =>
        // Canonicalize -0.0 to 0.0 so edges at -0.0 and 0.0 touch rather than overlap.
        TotalOrderBits(value == 0f ? 0 : BitConverter.SingleToInt32Bits(value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float DecodeScaledPixels(int key) => BitConverter.Int32BitsToSingle(TotalOrderBits(key));

    /// <summary>Rust's <c>f32::total_cmp</c>.</summary>
    internal static int TotalCompare(float a, float b) =>
        TotalOrderBits(BitConverter.SingleToInt32Bits(a)).CompareTo(TotalOrderBits(BitConverter.SingleToInt32Bits(b)));

    private static float ClampedExtent(float min, float max)
    {
        float extent = max - min;
        return extent > 0f ? extent : 0f;
    }

    /// <summary>
    /// The approximate length from <paramref name="min"/> to <paramref name="max"/>, or zero if
    /// <paramref name="max"/> isn't greater. Only used to decide where bounds are stored.
    /// </summary>
    internal static float HeuristicExtent(int min, int max) => ClampedExtent(DecodeScaledPixels(min), DecodeScaledPixels(max));

    /// <summary>The approximate midpoint. Only used to decide where bounds are stored.</summary>
    internal static float HeuristicCenter(int min, int max) => (DecodeScaledPixels(min) * 0.5f) + (DecodeScaledPixels(max) * 0.5f);

    // ---- Public surface -------------------------------------------------------------------

    /// <summary>Clears all bounds from the tree, keeping the page storage for reuse.</summary>
    public void Clear()
    {
        foreach (PageTree tier in Tiers)
        {
            tier.Clear();
        }
        HasSceneBounds = false;
        HasMaxLeaf = false;
        _insertPath.Clear();
        _searchStack.Clear();
    }

    /// <summary>
    /// Inserts bounds of the given kind into the tree and returns its assigned ordering.
    /// </summary>
    /// <remarks>
    /// The ordering is one greater than the maximum ordering of any existing bounds that
    /// intersect with the new bounds. The new bounds share that maximum ordering instead if every
    /// intersecting bounds there has a kind of at most <paramref name="maxSharedKind"/>, since
    /// those are drawn first.
    /// </remarks>
    public uint Insert(in Bounds<ScaledPixels> bounds, PrimitiveKind kind, PrimitiveKind maxSharedKind)
    {
        NodeBounds newBounds = NodeBounds.FromBounds(bounds);
        bool found = FindMaxKey(newBounds, out Key maxKey, out WinnerLocation winner);
        uint ordering;
        if (!found)
        {
            ordering = 1;
        }
        else if (maxKey <= Key.New(maxKey.Ordering, maxSharedKind))
        {
            ordering = maxKey.Ordering;
        }
        else
        {
            ordering = maxKey.Ordering + 1;
        }
        Key key = Key.New(ordering, kind);

        // Any query intersecting the new bounds would also intersect the winner, whose key is at
        // least as great, so storing the new bounds changes nothing. This holds later too: the
        // winner is only overwritten by bounds that contain it with a key at least as great.
        if (found && key <= maxKey && WinnerContains(winner, newBounds))
        {
            return ordering;
        }

        if (!HasMaxLeaf || key >= MaxLeafKey)
        {
            MaxLeafBounds = newBounds;
            MaxLeafKey = key;
            HasMaxLeaf = true;
        }
        SceneBounds = HasSceneBounds ? SceneBounds.Union(newBounds) : newBounds;
        HasSceneBounds = true;
        int tier = TierFor(newBounds, SceneBounds);
        Tiers[tier].Insert(newBounds, key, _insertPath);
        return ordering;
    }

    private static int TierFor(in NodeBounds bounds, in NodeBounds sceneBounds)
    {
        float halfPerimeter = bounds.HeuristicHalfPerimeter();
        float sceneHalfPerimeter = sceneBounds.HeuristicHalfPerimeter();
        if (halfPerimeter > sceneHalfPerimeter * LargeTierMinFraction)
        {
            return 0;
        }
        if (halfPerimeter > sceneHalfPerimeter * MediumTierMinFraction)
        {
            return 1;
        }
        return 2;
    }

    private bool WinnerContains(WinnerLocation winner, in NodeBounds inner) => winner.Kind switch
    {
        WinnerKind.MaxLeaf => HasMaxLeaf && MaxLeafBounds.Contains(inner),
        WinnerKind.Leaf => Tiers[winner.Tier].LeafPages[winner.PageIndex].SlotContains(winner.Slot, inner),
    };

    /// <summary>
    /// Finds the maximum key among all bounds that intersect with the query, along with where the
    /// bounds that has it is stored.
    /// </summary>
    private bool FindMaxKey(in NodeBounds query, out Key key, out WinnerLocation location)
    {
        key = Key.Min;
        location = default;
        if (!HasMaxLeaf)
        {
            return false;
        }
        if (MaxLeafBounds.Intersects(query))
        {
            key = MaxLeafKey;
            location = new WinnerLocation(WinnerKind.MaxLeaf, 0, 0, 0);
            return true;
        }
        Key globalMaxKey = MaxLeafKey;

        var best = new SearchResult { Key = Key.Min };
        for (int tierIndex = 0; tierIndex < Tiers.Length; tierIndex++)
        {
            Tiers[tierIndex].Search(tierIndex, query, ref best, _searchStack);
            if (best.Key.Value == globalMaxKey.Value)
            {
                break;
            }
        }
        if (!best.HasLocation)
        {
            return false;
        }
        key = best.Key;
        location = best.Location;
        return true;
    }

    // ---- Lane scans -----------------------------------------------------------------------

    /// <summary>
    /// Returns a bit per slot, including unused slots, set when the slot intersects
    /// <paramref name="query"/>. Picks the widest vector path the hardware supports.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte IntersectionMask(ref BoundsLanes lanes, in NodeBounds query)
    {
        if (Vector256.IsHardwareAccelerated)
        {
            return IntersectionMaskVector256(ref lanes, query);
        }
        if (Vector128.IsHardwareAccelerated)
        {
            return IntersectionMaskVector128(ref lanes, query);
        }
        return IntersectionMaskScalar(ref lanes, query);
    }

    internal static byte IntersectionMaskScalar(ref BoundsLanes lanes, in NodeBounds query)
    {
        uint mask = 0;
        // Non-short-circuiting `&` keeps this loop branch-free.
        for (int slot = 0; slot < PageCapacity; slot++)
        {
            bool hit = (lanes.MinX[slot] < query.MaxX)
                & (lanes.MaxX[slot] > query.MinX)
                & (lanes.MinY[slot] < query.MaxY)
                & (lanes.MaxY[slot] > query.MinY);
            mask |= (hit ? 1u : 0u) << slot;
        }
        return (byte)mask;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte IntersectionMaskVector256(ref BoundsLanes lanes, in NodeBounds query)
    {
        Vector256<int> hit = Vector256.LessThan(Vector256.LoadUnsafe(ref lanes.MinX[0]), Vector256.Create(query.MaxX))
            & Vector256.GreaterThan(Vector256.LoadUnsafe(ref lanes.MaxX[0]), Vector256.Create(query.MinX))
            & Vector256.LessThan(Vector256.LoadUnsafe(ref lanes.MinY[0]), Vector256.Create(query.MaxY))
            & Vector256.GreaterThan(Vector256.LoadUnsafe(ref lanes.MaxY[0]), Vector256.Create(query.MinY));
        return (byte)hit.ExtractMostSignificantBits();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static byte IntersectionMaskVector128(ref BoundsLanes lanes, in NodeBounds query)
    {
        Vector128<int> qMinX = Vector128.Create(query.MinX), qMaxX = Vector128.Create(query.MaxX);
        Vector128<int> qMinY = Vector128.Create(query.MinY), qMaxY = Vector128.Create(query.MaxY);
        uint mask = 0;
        for (int half = 0; half < PageCapacity; half += 4)
        {
            Vector128<int> hit = Vector128.LessThan(Vector128.LoadUnsafe(ref lanes.MinX[0], (nuint)half), qMaxX)
                & Vector128.GreaterThan(Vector128.LoadUnsafe(ref lanes.MaxX[0], (nuint)half), qMinX)
                & Vector128.LessThan(Vector128.LoadUnsafe(ref lanes.MinY[0], (nuint)half), qMaxY)
                & Vector128.GreaterThan(Vector128.LoadUnsafe(ref lanes.MaxY[0], (nuint)half), qMinY);
            mask |= hit.ExtractMostSignificantBits() << half;
        }
        return (byte)mask;
    }

    /// <summary>The slot whose child bounds grow least (then the smallest) to cover <paramref name="bounds"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int ChooseSubtree(ref BoundsLanes lanes, int len, in NodeBounds bounds) =>
        Vector256.IsHardwareAccelerated
            ? ChooseSubtreeVector256(ref lanes, len, bounds)
            : ChooseSubtreeScalar(ref lanes, len, bounds);

    internal static int ChooseSubtreeScalar(ref BoundsLanes lanes, int len, in NodeBounds bounds)
    {
        Span<float> halfPerimeters = stackalloc float[PageCapacity];
        Span<float> enlargements = stackalloc float[PageCapacity];
        for (int slot = 0; slot < len; slot++)
        {
            halfPerimeters[slot] = HeuristicExtent(lanes.MinX[slot], lanes.MaxX[slot])
                + HeuristicExtent(lanes.MinY[slot], lanes.MaxY[slot]);
            float unionWidth = HeuristicExtent(Math.Min(lanes.MinX[slot], bounds.MinX), Math.Max(lanes.MaxX[slot], bounds.MaxX));
            float unionHeight = HeuristicExtent(Math.Min(lanes.MinY[slot], bounds.MinY), Math.Max(lanes.MaxY[slot], bounds.MaxY));
            enlargements[slot] = unionWidth + unionHeight - halfPerimeters[slot];
        }
        return PickSubtree(halfPerimeters, enlargements, len);
    }

    internal static int ChooseSubtreeVector256(ref BoundsLanes lanes, int len, in NodeBounds bounds)
    {
        Vector256<int> minX = Vector256.LoadUnsafe(ref lanes.MinX[0]);
        Vector256<int> maxX = Vector256.LoadUnsafe(ref lanes.MaxX[0]);
        Vector256<int> minY = Vector256.LoadUnsafe(ref lanes.MinY[0]);
        Vector256<int> maxY = Vector256.LoadUnsafe(ref lanes.MaxY[0]);
        Vector256<float> halfPerimeters = Extent(minX, maxX) + Extent(minY, maxY);
        Vector256<float> unionWidth = Extent(Vector256.Min(minX, Vector256.Create(bounds.MinX)), Vector256.Max(maxX, Vector256.Create(bounds.MaxX)));
        Vector256<float> unionHeight = Extent(Vector256.Min(minY, Vector256.Create(bounds.MinY)), Vector256.Max(maxY, Vector256.Create(bounds.MaxY)));
        Vector256<float> enlargements = unionWidth + unionHeight - halfPerimeters;

        Span<float> hp = stackalloc float[PageCapacity];
        Span<float> en = stackalloc float[PageCapacity];
        halfPerimeters.CopyTo(hp);
        enlargements.CopyTo(en);
        return PickSubtree(hp, en, len);

        static Vector256<float> Extent(Vector256<int> min, Vector256<int> max)
        {
            Vector256<float> extent = Decode(max) - Decode(min);
            // `extent > 0 ? extent : 0`, which also maps NaN to zero.
            return Vector256.ConditionalSelect(Vector256.GreaterThan(extent, Vector256<float>.Zero), extent, Vector256<float>.Zero);
        }

        static Vector256<float> Decode(Vector256<int> key) =>
            (key ^ Vector256.ShiftRightLogical(Vector256.ShiftRightArithmetic(key, 31), 1)).AsSingle();
    }


    private static int PickSubtree(ReadOnlySpan<float> halfPerimeters, ReadOnlySpan<float> enlargements, int len)
    {
        int bestSlot = 0;
        for (int slot = 1; slot < len; slot++)
        {
            // Rust: `partial_cmp` Less wins, Equal breaks ties by half perimeter, NaN never wins.
            bool isBetter = enlargements[slot] < enlargements[bestSlot]
                || (enlargements[slot] == enlargements[bestSlot] && halfPerimeters[slot] < halfPerimeters[bestSlot]);
            if (isBetter)
            {
                bestSlot = slot;
            }
        }
        return bestSlot;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int HighestSlot(byte mask) => BitOperations.Log2(mask);

    // ---- Types ----------------------------------------------------------------------------

    /// <summary>
    /// The ordering of a bounds in the high bits, then its kind, which orders the bounds that
    /// share an ordering.
    /// </summary>
    internal readonly record struct Key(ulong Value) : IComparable<Key>
    {
        /// <summary>Orderings start at 1, so this compares below every stored key.</summary>
        public static Key Min => default;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Key New(uint ordering, PrimitiveKind kind) => new(((ulong)ordering << 8) | (byte)kind);

        public uint Ordering => (uint)(Value >> 8);

        public int CompareTo(Key other) => Value.CompareTo(other.Value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator <(Key a, Key b) => a.Value < b.Value;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator >(Key a, Key b) => a.Value > b.Value;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator <=(Key a, Key b) => a.Value <= b.Value;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool operator >=(Key a, Key b) => a.Value >= b.Value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Key Max(Key a, Key b) => a.Value >= b.Value ? a : b;
    }

    /// <summary>Identifies a leaf page or an internal page.</summary>
    internal readonly record struct NodeId(uint Value)
    {
        private const uint LeafPageBit = 1u << 31;

        public static NodeId LeafPage(int index) => new((uint)index | LeafPageBit);

        public static NodeId InternalPage(int index) => new((uint)index);

        public bool IsLeafPage => (Value & LeafPageBit) != 0;

        public int Index => (int)(Value & ~LeafPageBit);
    }

    internal readonly record struct PathStep(int PageIndex, int Slot);

    /// <summary>
    /// Bounds stored as encoded corners. The corners are not reordered for negative sizes, so
    /// <see cref="Intersects"/> agrees with <c>Bounds::intersects</c> for every input.
    /// </summary>
    internal record struct NodeBounds(int MinX, int MinY, int MaxX, int MaxY)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static NodeBounds FromBounds(in Bounds<ScaledPixels> bounds)
        {
            float maxX = FarEdge(bounds.Origin.X.Value, bounds.Size.Width.Value);
            float maxY = FarEdge(bounds.Origin.Y.Value, bounds.Size.Height.Value);
            return new(
                EncodeScaledPixels(bounds.Origin.X.Value),
                EncodeScaledPixels(bounds.Origin.Y.Value),
                EncodeScaledPixels(maxX),
                EncodeScaledPixels(maxY));
        }

        /// <summary>
        /// <c>origin + size</c>, with a NaN result made deterministic: the edge orders by its bits (total order), and
        /// when both operands are NaN, which one x64 returns follows the operand order the JIT picked, which differs
        /// between call sites and calling conventions. Like <c>addss origin, size</c>: origin's NaN, else size's, quieted.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float FarEdge(float origin, float size)
        {
            float sum = origin + size;
            if (!float.IsNaN(sum))
            {
                return sum;
            }
            float nan = float.IsNaN(origin) ? origin : float.IsNaN(size) ? size : sum;
            return BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(nan) | 0x0040_0000);
        }

        public readonly float HeuristicHalfPerimeter() => HeuristicExtent(MinX, MaxX) + HeuristicExtent(MinY, MaxY);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool Intersects(in NodeBounds other) =>
            MinX < other.MaxX && MaxX > other.MinX && MinY < other.MaxY && MaxY > other.MinY;

        /// <summary>
        /// Whenever this holds, every bounds that intersects <paramref name="inner"/> also
        /// intersects this, regardless of the sign of either size.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool Contains(in NodeBounds inner) =>
            MinX <= inner.MinX && inner.MaxX <= MaxX && MinY <= inner.MinY && inner.MaxY <= MaxY;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly NodeBounds Union(in NodeBounds other) =>
            new(Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY), Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY));
    }

    [InlineArray(PageCapacity)]
    internal struct Lane
    {
        private int _element;
    }

    [InlineArray(PageCapacity)]
    internal struct Lane<T>
    {
        private T _element;
    }

    [InlineArray(PageCapacity + 1)]
    private struct SplitBuffer<T>
    {
        private T _element;
    }

    /// <summary>Structure-of-arrays page bounds: each coordinate's eight lanes are contiguous.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct BoundsLanes
    {
        public Lane MinX;
        public Lane MinY;
        public Lane MaxX;
        public Lane MaxY;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly NodeBounds Get(int slot) => new(MinX[slot], MinY[slot], MaxX[slot], MaxY[slot]);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(int slot, in NodeBounds bounds)
        {
            MinX[slot] = bounds.MinX;
            MinY[slot] = bounds.MinY;
            MaxX[slot] = bounds.MaxX;
            MaxY[slot] = bounds.MaxY;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool SlotContains(int slot, in NodeBounds inner) =>
            MinX[slot] <= inner.MinX && inner.MaxX <= MaxX[slot] && MinY[slot] <= inner.MinY && inner.MaxY <= MaxY[slot];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool IsContainedBy(int slot, in NodeBounds outer) =>
            outer.MinX <= MinX[slot] && MaxX[slot] <= outer.MaxX && outer.MinY <= MinY[slot] && MaxY[slot] <= outer.MaxY;
    }

    /// <summary>A leaf page's entries carry nothing besides bounds and key.</summary>
    internal readonly record struct NoChild;

    /// <summary>An entry being moved into a page.</summary>
    internal readonly record struct Entry<TChild>(NodeBounds Bounds, Key Key, TChild Child) where TChild : struct;

    /// <summary>
    /// Up to <see cref="PageCapacity"/> entries, sorted ascending by key. Never empty, since
    /// splits leave entries on both sides and nothing is removed.
    /// </summary>
    /// <remarks>
    /// In a leaf page, each entry is a stored bounds and its key. In an internal page, each entry
    /// is a child page with the union of its bounds and its maximum key.
    /// </remarks>
    internal struct Page<TChild> where TChild : struct
    {
        public BoundsLanes Lanes;
        public Lane<Key> Keys;
        public Lane<TChild> Children;
        public byte Length;

        public readonly int Len => Length;

        public readonly bool IsFull => Length == PageCapacity;

        public readonly Key MaxKey
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Keys[Length - 1];
        }

        /// <summary>Bits of the slots that <paramref name="query"/> intersects, excluding unused slots.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte IntersectionMask(in NodeBounds query)
        {
            byte usedSlots = (byte)((1u << Length) - 1);
            return (byte)(BoundsTree.IntersectionMask(ref Lanes, query) & usedSlots);
        }

        public readonly Entry<TChild> GetEntry(int slot) => new(Lanes.Get(slot), Keys[slot], Children[slot]);

        public readonly NodeBounds Bounds()
        {
            NodeBounds bounds = Lanes.Get(0);
            for (int slot = 1; slot < Length; slot++)
            {
                bounds = bounds.Union(Lanes.Get(slot));
            }
            return bounds;
        }

        public readonly bool SlotContains(int slot, in NodeBounds inner) => Lanes.SlotContains(slot, inner);

        /// <summary>
        /// Stores an entry at <paramref name="slot"/> and moves it to keep keys ascending: left past
        /// greater keys, else right past smaller ones (Rust's swap-based <c>restore_key_order</c>,
        /// done by shifting the entries in between instead of swapping each pair).
        /// </summary>
        private void Place(int slot, in NodeBounds bounds, Key key, TChild child)
        {
            int target = slot;
            while (target > 0 && Keys[target - 1] > key)
            {
                target--;
            }
            if (target == slot)
            {
                while (target + 1 < Length && Keys[target + 1] < key)
                {
                    target++;
                }
                for (int i = slot; i < target; i++)
                {
                    Move(i + 1, i);
                }
            }
            else
            {
                for (int i = slot; i > target; i--)
                {
                    Move(i - 1, i);
                }
            }
            Lanes.Set(target, bounds);
            Keys[target] = key;
            Children[target] = child;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Move(int from, int to)
        {
            Lanes.MinX[to] = Lanes.MinX[from];
            Lanes.MinY[to] = Lanes.MinY[from];
            Lanes.MaxX[to] = Lanes.MaxX[from];
            Lanes.MaxY[to] = Lanes.MaxY[from];
            Keys[to] = Keys[from];
            Children[to] = Children[from];
        }

        public void UpdateSlot(int slot, in NodeBounds bounds, Key key) => Place(slot, bounds, key, Children[slot]);

        public void Push(in Entry<TChild> entry)
        {
            Length++;
            Place(Length - 1, entry.Bounds, entry.Key, entry.Child);
        }

        /// <summary>
        /// Splits this full page and <paramref name="extra"/> along the longer axis of their
        /// union, keeping <see cref="SplitLeftLen"/> entries here and returning the rest as a new page.
        /// </summary>
        public Page<TChild> Split(in Entry<TChild> extra)
        {
            SplitBuffer<Entry<TChild>> entries = default;
            for (int slot = 0; slot < PageCapacity; slot++)
            {
                entries[slot] = GetEntry(slot);
            }
            entries[PageCapacity] = extra;

            NodeBounds union = entries[0].Bounds;
            for (int slot = 1; slot <= PageCapacity; slot++)
            {
                union = union.Union(entries[slot].Bounds);
            }
            float width = HeuristicExtent(union.MinX, union.MaxX);
            float height = HeuristicExtent(union.MinY, union.MaxY);
            // Rust: `height.partial_cmp(&width) != Some(Greater)`, true for NaN.
            bool splitAlongX = !(height > width);
            Span<float> centers = stackalloc float[PageCapacity + 1];
            for (int slot = 0; slot <= PageCapacity; slot++)
            {
                NodeBounds b = entries[slot].Bounds;
                centers[slot] = splitAlongX ? HeuristicCenter(b.MinX, b.MaxX) : HeuristicCenter(b.MinY, b.MaxY);
            }

            // Insertion sort with a total order handles NaN centers.
            for (int start = 1; start <= PageCapacity; start++)
            {
                int slot = start;
                while (slot > 0 && TotalCompare(centers[slot - 1], centers[slot]) > 0)
                {
                    (centers[slot - 1], centers[slot]) = (centers[slot], centers[slot - 1]);
                    (entries[slot - 1], entries[slot]) = (entries[slot], entries[slot - 1]);
                    slot--;
                }
            }

            Length = 0;
            for (int slot = 0; slot < SplitLeftLen; slot++)
            {
                Push(entries[slot]);
            }
            Page<TChild> sibling = default;
            for (int slot = SplitLeftLen; slot <= PageCapacity; slot++)
            {
                sibling.Push(entries[slot]);
            }
            return sibling;
        }
    }

    internal enum WinnerKind : byte
    {
        MaxLeaf,
        Leaf,
    }

    /// <summary>Where the bounds with the greatest intersecting key is stored.</summary>
    internal readonly record struct WinnerLocation(WinnerKind Kind, int Tier, int PageIndex, int Slot);

    internal struct SearchResult
    {
        public Key Key;
        public WinnerLocation Location;
        public bool HasLocation;
    }

    internal sealed class PageTree
    {
        internal readonly PooledList<Page<NoChild>> LeafPages = new();
        internal readonly PooledList<Page<NodeId>> InternalPages = new();
        internal NodeId Root;
        internal bool HasRoot;

        /// <summary>The union of every bounds in this tree, valid when <see cref="HasRoot"/>.</summary>
        internal NodeBounds RootBounds;

        /// <summary>The greatest key in this tree, valid when <see cref="HasRoot"/>.</summary>
        internal Key RootMaxKey;

        public void Clear()
        {
            LeafPages.Clear();
            InternalPages.Clear();
            HasRoot = false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ScanLeaf(int tier, int pageIndex, in NodeBounds query, ref SearchResult best)
        {
            ref Page<NoChild> page = ref LeafPages[pageIndex];
            byte mask = page.IntersectionMask(query);
            if (mask == 0)
            {
                return;
            }
            // Keys ascend with slots, so the highest set bit has the greatest key.
            int slot = HighestSlot(mask);
            if (page.Keys[slot] > best.Key)
            {
                best.Key = page.Keys[slot];
                best.Location = new WinnerLocation(WinnerKind.Leaf, tier, pageIndex, slot);
                best.HasLocation = true;
            }
        }

        public void Search(int tier, in NodeBounds query, ref SearchResult best, PooledList<(int PageIndex, byte Mask)> searchStack)
        {
            if (!HasRoot)
            {
                return;
            }
            if (RootMaxKey <= best.Key || !RootBounds.Intersects(query))
            {
                return;
            }
            if (Root.IsLeafPage)
            {
                ScanLeaf(tier, Root.Index, query, ref best);
                return;
            }
            int pageIndex = Root.Index;
            byte mask = InternalPages[pageIndex].IntersectionMask(query);
            while (true)
            {
                ref Page<NodeId> page = ref InternalPages[pageIndex];
                bool descended = false;
                while (mask != 0)
                {
                    int slot = HighestSlot(mask);
                    // A child's result may rule out all remaining siblings.
                    if (page.Keys[slot] <= best.Key)
                    {
                        break;
                    }
                    mask &= (byte)~(1u << slot);
                    NodeId child = page.Children[slot];
                    if (child.IsLeafPage)
                    {
                        ScanLeaf(tier, child.Index, query, ref best);
                    }
                    else
                    {
                        // Save one mask per branch, not one entry per child. A single matching
                        // child needs no stack traffic.
                        if (mask != 0)
                        {
                            searchStack.Add((pageIndex, mask));
                        }
                        pageIndex = child.Index;
                        mask = InternalPages[pageIndex].IntersectionMask(query);
                        descended = true;
                        break;
                    }
                }
                if (descended)
                {
                    continue;
                }
                if (best.Key.Value == RootMaxKey.Value)
                {
                    searchStack.Clear();
                    return;
                }
                if (searchStack.Count == 0)
                {
                    return;
                }
                (pageIndex, mask) = searchStack.Pop();
            }
        }

        public void Insert(NodeBounds bounds, Key key, PooledList<PathStep> insertPath)
        {
            if (!HasRoot)
            {
                ref Page<NoChild> first = ref LeafPages.AddRef();
                first.Push(new Entry<NoChild>(bounds, key, default));
                Root = NodeId.LeafPage(LeafPages.Count - 1);
                HasRoot = true;
                RootBounds = bounds;
                RootMaxKey = key;
                return;
            }
            RootBounds = RootBounds.Union(bounds);
            RootMaxKey = Key.Max(RootMaxKey, key);

            insertPath.Clear();
            NodeId node = Root;
            while (!node.IsLeafPage)
            {
                ref Page<NodeId> page = ref InternalPages[node.Index];
                int slot = ChooseSubtree(ref page.Lanes, page.Len, bounds);
                insertPath.Add(new PathStep(node.Index, slot));
                node = page.Children[slot];
            }
            int leafIndex = node.Index;

            bool hasSplit = false;
            Entry<NodeId> splitLeft = default, splitRight = default;
            ref Page<NoChild> leafPage = ref LeafPages[leafIndex];
            // The overwritten bounds is contained in the new one, whose key is at least as great,
            // so it can never decide a future query.
            int subsumed = SubsumedSlot(ref leafPage, bounds, key);
            if (subsumed >= 0)
            {
                leafPage.UpdateSlot(subsumed, bounds, key);
            }
            else if (!leafPage.IsFull)
            {
                leafPage.Push(new Entry<NoChild>(bounds, key, default));
            }
            else
            {
                Page<NoChild> sibling = leafPage.Split(new Entry<NoChild>(bounds, key, default));
                splitLeft = new Entry<NodeId>(leafPage.Bounds(), leafPage.MaxKey, NodeId.LeafPage(leafIndex));
                splitRight = new Entry<NodeId>(sibling.Bounds(), sibling.MaxKey, NodeId.LeafPage(LeafPages.Count));
                // Adding may grow the list, so `leafPage` is not used after this.
                LeafPages.Add(sibling);
                hasSplit = true;
            }

            for (int i = insertPath.Count - 1; i >= 0; i--)
            {
                PathStep step = insertPath[i];
                ref Page<NodeId> page = ref InternalPages[step.PageIndex];
                if (!hasSplit)
                {
                    // Neither this child's bounds nor its max key change, so no ancestor's does either.
                    if (key <= page.Keys[step.Slot] && page.Lanes.SlotContains(step.Slot, bounds))
                    {
                        break;
                    }
                    // Pages below only redistributed their contents, so this page gains exactly
                    // the new bounds.
                    NodeBounds mergedBounds = page.Lanes.Get(step.Slot).Union(bounds);
                    Key mergedKey = Key.Max(page.Keys[step.Slot], key);
                    page.UpdateSlot(step.Slot, mergedBounds, mergedKey);
                    continue;
                }

                hasSplit = false;
                page.UpdateSlot(step.Slot, splitLeft.Bounds, splitLeft.Key);
                if (!page.IsFull)
                {
                    page.Push(splitRight);
                    continue;
                }
                Page<NodeId> internalSibling = page.Split(splitRight);
                splitLeft = new Entry<NodeId>(page.Bounds(), page.MaxKey, NodeId.InternalPage(step.PageIndex));
                splitRight = new Entry<NodeId>(internalSibling.Bounds(), internalSibling.MaxKey, NodeId.InternalPage(InternalPages.Count));
                InternalPages.Add(internalSibling);
                hasSplit = true;
            }

            if (hasSplit)
            {
                Page<NodeId> newRoot = default;
                newRoot.Push(splitLeft);
                newRoot.Push(splitRight);
                Root = NodeId.InternalPage(InternalPages.Count);
                InternalPages.Add(newRoot);
            }
        }

        /// <summary>
        /// Finds a stored bounds that <paramref name="bounds"/> with <paramref name="key"/> makes
        /// redundant, or -1.
        /// </summary>
        /// <remarks>
        /// Best effort: other pages aren't checked and only the first match is replaced, so
        /// redundant bounds can remain.
        /// </remarks>
        private static int SubsumedSlot(ref Page<NoChild> page, in NodeBounds bounds, Key key) =>
            Vector256.IsHardwareAccelerated ? SubsumedSlotVector256(ref page, bounds, key) : SubsumedSlotScalar(ref page, bounds, key);

        internal static int SubsumedSlotVector256(ref Page<NoChild> page, in NodeBounds bounds, Key key)
        {
            ref BoundsLanes lanes = ref page.Lanes;
            Vector256<int> contained = Vector256.GreaterThanOrEqual(Vector256.LoadUnsafe(ref lanes.MinX[0]), Vector256.Create(bounds.MinX))
                & Vector256.LessThanOrEqual(Vector256.LoadUnsafe(ref lanes.MaxX[0]), Vector256.Create(bounds.MaxX))
                & Vector256.GreaterThanOrEqual(Vector256.LoadUnsafe(ref lanes.MinY[0]), Vector256.Create(bounds.MinY))
                & Vector256.LessThanOrEqual(Vector256.LoadUnsafe(ref lanes.MaxY[0]), Vector256.Create(bounds.MaxY));
            ref ulong keys = ref Unsafe.As<Key, ulong>(ref page.Keys[0]);
            Vector256<ulong> keyVector = Vector256.Create(key.Value);
            uint keyMask = Vector256.LessThanOrEqual(Vector256.LoadUnsafe(ref keys), keyVector).ExtractMostSignificantBits()
                | (Vector256.LessThanOrEqual(Vector256.LoadUnsafe(ref keys, 4), keyVector).ExtractMostSignificantBits() << 4);
            uint mask = contained.ExtractMostSignificantBits() & keyMask & ((1u << page.Len) - 1);
            return mask == 0 ? -1 : BitOperations.TrailingZeroCount(mask);
        }

        internal static int SubsumedSlotScalar(ref Page<NoChild> page, in NodeBounds bounds, Key key)
        {
            for (int slot = 0; slot < page.Len; slot++)
            {
                if (page.Keys[slot] <= key && page.Lanes.IsContainedBy(slot, bounds))
                {
                    return slot;
                }
            }
            return -1;
        }
    }
}
