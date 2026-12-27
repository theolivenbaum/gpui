using System.Runtime.Intrinsics;
using static Gpui.BoundsTree;

namespace Gpui.Tests;

/// <summary>
/// Port of the unit tests in GPUI's <c>scene/bounds_tree.rs</c>. The random scenarios use
/// <see cref="Random"/> with the same seeds, so they draw different (but equally distributed)
/// values than Rust's <c>StdRng</c>.
/// </summary>
public class BoundsTreeTests
{
    private const PrimitiveKind Shadow = PrimitiveKind.Shadow;
    private const PrimitiveKind Quad = PrimitiveKind.Quad;
    private const PrimitiveKind Path = PrimitiveKind.Path;
    private const PrimitiveKind Underline = PrimitiveKind.Underline;

    // GPUI's `Surface` and `NativeView` kinds, which the port doesn't have as primitives yet.
    // The tree only uses a kind as the low byte of a key, so these keep the kind modes faithful.
    private const PrimitiveKind Surface = (PrimitiveKind)7;
    private const PrimitiveKind NativeView = (PrimitiveKind)8;

    private const int ItemCount = 2_500;
    private const int InvariantCheckInterval = 97;

    private static readonly PrimitiveKind[] AllKinds =
    [
        PrimitiveKind.Shadow,
        PrimitiveKind.Quad,
        PrimitiveKind.Path,
        PrimitiveKind.Underline,
        PrimitiveKind.MonochromeSprite,
        PrimitiveKind.SubpixelSprite,
        PrimitiveKind.PolychromeSprite,
        Surface,
        NativeView,
    ];

    private enum KindMode
    {
        Shared,
        MonochromeSpriteUnderline,
        QuadShadow,
        AllKinds,
    }

    private static readonly KindMode[] KindModes = [KindMode.Shared, KindMode.MonochromeSpriteUnderline, KindMode.QuadShadow, KindMode.AllKinds];

    private static (PrimitiveKind Kind, PrimitiveKind MaxShared) Kinds(KindMode mode, Random rng) => mode switch
    {
        KindMode.Shared => (Quad, Quad),
        KindMode.MonochromeSpriteUnderline => (PrimitiveKind.MonochromeSprite, Underline),
        KindMode.QuadShadow => (Quad, Shadow),
        KindMode.AllKinds => (AllKinds[rng.Next(AllKinds.Length)], AllKinds[rng.Next(AllKinds.Length)]),
    };

    private static float Range(Random rng, float min, float max) => min + ((float)rng.NextDouble() * (max - min));

    private static float LogUniform(Random rng, float min, float max) => MathF.Exp(Range(rng, MathF.Log(min), MathF.Log(max)));

    private static Bounds<ScaledPixels> B(float x, float y, float width, float height) =>
        new(new(new(x), new(y)), new(new(width), new(height)));

    // ---- Oracle -------------------------------------------------------------------------

    /// <summary>
    /// <c>ScaledPixels::cmp</c>: <c>f32::total_cmp</c> after mapping -0.0 to 0.0, written
    /// independently of the tree's encoding.
    /// </summary>
    private static long OrderKey(float value)
    {
        if (value == 0f)
        {
            value = 0f;
        }
        int bits = BitConverter.SingleToInt32Bits(value);
        return bits >= 0 ? bits : -(long)(bits & 0x7fff_ffff) - 1;
    }

    /// <summary><c>Bounds::intersects</c> under <c>ScaledPixels</c>'s total order.</summary>
    private static (float Right, float Bottom) FarEdges(Bounds<ScaledPixels> bounds) =>
        (NodeBounds.FarEdge(bounds.Origin.X.Value, bounds.Size.Width.Value), NodeBounds.FarEdge(bounds.Origin.Y.Value, bounds.Size.Height.Value));

    private static bool Intersects(Bounds<ScaledPixels> a, Bounds<ScaledPixels> b)
    {
        // The far edges come from the tree's FarEdge. A plain `origin + size` with both NaN returns either NaN (so either
        // sign and order) depending on the operand order the JIT picks, which differs between call sites and calling
        // conventions: summing here and in the tree disagreed on Windows x64 (seen under Wine) only.
        (float aRight, float aBottom) = FarEdges(a);
        (float bRight, float bBottom) = FarEdges(b);
        return OrderKey(a.Origin.X.Value) < OrderKey(bRight)
            && OrderKey(aRight) > OrderKey(b.Origin.X.Value)
            && OrderKey(a.Origin.Y.Value) < OrderKey(bBottom)
            && OrderKey(aBottom) > OrderKey(b.Origin.Y.Value);
    }

    private static uint ExpectedOrdering(List<(Bounds<ScaledPixels> Bounds, uint Ordering, PrimitiveKind Kind)> inserted, Bounds<ScaledPixels> newBounds, PrimitiveKind maxSharedKind)
    {
        bool any = false;
        (uint Ordering, PrimitiveKind Kind) max = default;
        foreach ((Bounds<ScaledPixels> bounds, uint ordering, PrimitiveKind kind) in inserted)
        {
            if (Intersects(bounds, newBounds) && (!any || ordering > max.Ordering || (ordering == max.Ordering && kind > max.Kind)))
            {
                any = true;
                max = (ordering, kind);
            }
        }
        if (!any)
        {
            return 1;
        }
        return max.Kind <= maxSharedKind ? max.Ordering : max.Ordering + 1;
    }

    /// <summary>
    /// Inserts every item into <paramref name="tree"/> and a brute-force oracle, asserting that
    /// they agree on every ordering and that the tree stays well-formed.
    /// </summary>
    private static void AssertMatchesOracle(BoundsTree tree, IReadOnlyList<(Bounds<ScaledPixels> Bounds, PrimitiveKind Kind, PrimitiveKind MaxShared)> items, string label)
    {
        var inserted = new List<(Bounds<ScaledPixels>, uint, PrimitiveKind)>(items.Count);
        for (int itemIndex = 0; itemIndex < items.Count; itemIndex++)
        {
            (Bounds<ScaledPixels> newBounds, PrimitiveKind kind, PrimitiveKind maxSharedKind) = items[itemIndex];
            uint expected = ExpectedOrdering(inserted, newBounds, maxSharedKind);
            uint actual = tree.Insert(newBounds, kind, maxSharedKind);
            if (actual != expected)
            {
                Assert.Fail($"{label}: item {itemIndex} {newBounds} kind {kind} max shared {maxSharedKind}: expected {expected}, got {actual}");
            }
            inserted.Add((newBounds, expected, kind));
            if (itemIndex % InvariantCheckInterval == 0)
            {
                AssertInvariants(tree, inserted.Count, label);
            }
        }
        AssertInvariants(tree, inserted.Count, label);
    }

    private static bool Covers(in NodeBounds outer, in NodeBounds inner) =>
        outer.MinX <= inner.MinX && inner.MaxX <= outer.MaxX && outer.MinY <= inner.MinY && inner.MaxY <= outer.MaxY;

    private static void AssertInvariants(BoundsTree tree, int insertedCount, string label)
    {
        int storedCount = 0;
        Key? maxKey = null;
        for (int tierIndex = 0; tierIndex < tree.Tiers.Length; tierIndex++)
        {
            PageTree tier = tree.Tiers[tierIndex];
            string tierLabel = $"{label} tier {tierIndex}";
            storedCount += AssertTierInvariants(tier, tierLabel);
            if (tier.HasRoot)
            {
                maxKey = maxKey is { } k ? Key.Max(k, tier.RootMaxKey) : tier.RootMaxKey;
                Assert.True(tree.HasSceneBounds, $"{tierLabel}: missing scene bounds");
                Assert.True(Covers(tree.SceneBounds, tier.RootBounds), tierLabel);
            }
        }
        Assert.True(storedCount <= insertedCount, label);
        Assert.Equal(maxKey, tree.HasMaxLeaf ? tree.MaxLeafKey : null);
        if (maxKey is null)
        {
            Assert.False(tree.HasSceneBounds, label);
        }
    }

    /// <summary>Returns the number of stored bounds.</summary>
    private static int AssertTierInvariants(PageTree tier, string label)
    {
        if (!tier.HasRoot)
        {
            Assert.True(tier.LeafPages.Count == 0, label);
            Assert.True(tier.InternalPages.Count == 0, label);
            return 0;
        }

        var visitedLeafPages = new bool[tier.LeafPages.Count];
        var visitedInternalPages = new bool[tier.InternalPages.Count];
        int? leafDepth = null;
        int storedCount = 0;
        var stack = new Stack<(NodeId Node, int Depth)>();
        stack.Push((tier.Root, 0));
        while (stack.TryPop(out (NodeId Node, int Depth) item))
        {
            (NodeId node, int depth) = item;
            if (node.IsLeafPage)
            {
                Assert.False(visitedLeafPages[node.Index], $"{label}: leaf page reused");
                visitedLeafPages[node.Index] = true;
                leafDepth ??= depth;
                Assert.True(leafDepth == depth, $"{label}: leaf pages at different depths");
                ref Page<NoChild> page = ref tier.LeafPages[node.Index];
                Assert.InRange(page.Len, 1, PageCapacity);
                AssertSorted(ref page.Keys, page.Len, label);
                Assert.True(page.Keys[0] > Key.Min, label);
                storedCount += page.Len;
            }
            else
            {
                Assert.False(visitedInternalPages[node.Index], $"{label}: internal page reused");
                visitedInternalPages[node.Index] = true;
                ref Page<NodeId> page = ref tier.InternalPages[node.Index];
                int minLen = node == tier.Root ? 2 : 1;
                Assert.InRange(page.Len, minLen, PageCapacity);
                AssertSorted(ref page.Keys, page.Len, label);
                bool childrenAreLeaves = page.Children[0].IsLeafPage;
                for (int slot = 0; slot < page.Len; slot++)
                {
                    NodeId child = page.Children[slot];
                    Assert.Equal(childrenAreLeaves, child.IsLeafPage);
                    (NodeBounds childBounds, Key childMaxKey) = PageSummary(tier, child);
                    Assert.True(page.Keys[slot] == childMaxKey, $"{label}: stale max key");
                    NodeBounds slotBounds = page.Lanes.Get(slot);
                    Assert.True(Covers(slotBounds, childBounds), $"{label}: {slotBounds} does not cover child {childBounds}");
                    stack.Push((child, depth + 1));
                }
            }
        }

        Assert.True(visitedLeafPages.All(v => v), label);
        Assert.True(visitedInternalPages.All(v => v), label);
        (NodeBounds rootPageBounds, Key rootPageMaxKey) = PageSummary(tier, tier.Root);
        Assert.Equal(rootPageMaxKey, tier.RootMaxKey);
        Assert.True(Covers(tier.RootBounds, rootPageBounds), label);
        return storedCount;
    }

    private static void AssertSorted(ref Lane<Key> keys, int len, string label)
    {
        for (int i = 1; i < len; i++)
        {
            Assert.True(keys[i - 1] <= keys[i], $"{label}: keys out of order");
        }
    }

    private static (NodeBounds Bounds, Key MaxKey) PageSummary(PageTree tier, NodeId node)
    {
        if (node.IsLeafPage)
        {
            ref Page<NoChild> leaf = ref tier.LeafPages[node.Index];
            return (leaf.Bounds(), leaf.MaxKey);
        }
        ref Page<NodeId> page = ref tier.InternalPages[node.Index];
        return (page.Bounds(), page.MaxKey);
    }

    private static int StoredCount(BoundsTree tree)
    {
        int count = 0;
        foreach (PageTree tier in tree.Tiers)
        {
            foreach (ref Page<NoChild> page in tier.LeafPages.AsSpan())
            {
                count += page.Len;
            }
        }
        return count;
    }

    private static int TreeHeight(BoundsTree tree)
    {
        int max = 0;
        foreach (PageTree tier in tree.Tiers)
        {
            int height = 0;
            if (tier.HasRoot)
            {
                NodeId node = tier.Root;
                height = 1;
                while (!node.IsLeafPage)
                {
                    node = tier.InternalPages[node.Index].Children[0];
                    height++;
                }
            }
            max = Math.Max(max, height);
        }
        return max;
    }

    // ---- Scenarios ----------------------------------------------------------------------

    private static List<Bounds<ScaledPixels>> OverlapScenario(Random rng) =>
        [.. Enumerable.Range(0, ItemCount).Select(_ => B(Range(rng, 0, 200), Range(rng, 0, 200), Range(rng, 10, 100), Range(rng, 10, 100)))];

    private static List<Bounds<ScaledPixels>> NestedShrinkingScenario() =>
        [.. Enumerable.Range(0, ItemCount).Select(i =>
        {
            float inset = i * 0.2f;
            return B(inset, inset, 1_200f - (inset * 2f), 1_000f - (inset * 2f));
        })];

    private static List<Bounds<ScaledPixels>> NestedGrowingScenario()
    {
        List<Bounds<ScaledPixels>> items = NestedShrinkingScenario();
        items.Reverse();
        return items;
    }

    private static List<Bounds<ScaledPixels>> ClustersScenario(Random rng)
    {
        (float X, float Y)[] centers = [.. Enumerable.Range(0, 24).Select(_ => (Range(rng, 0, 4_000), Range(rng, 0, 3_000)))];
        return [.. Enumerable.Range(0, ItemCount).Select(_ =>
        {
            (float cx, float cy) = centers[rng.Next(centers.Length)];
            return B(cx + Range(rng, -60, 60), cy + Range(rng, -60, 60), Range(rng, 1, 40), Range(rng, 1, 40));
        })];
    }

    private static List<Bounds<ScaledPixels>> GridScenario(Random rng)
    {
        const int columns = 50;
        return [.. Enumerable.Range(0, ItemCount).Select(i =>
        {
            float column = i % columns;
            float row = i / columns;
            return rng.Next(10) == 0
                ? B((column * 20f) - 5f, (row * 20f) - 5f, Range(rng, 20, 90), Range(rng, 20, 90))
                : B(column * 20f, row * 20f, 20f, 20f);
        })];
    }

    private static List<Bounds<ScaledPixels>> StripesScenario(Random rng) =>
        [.. Enumerable.Range(0, ItemCount).Select(i =>
        {
            float offset = i % 200 * 18f;
            return i % 2 == 0 ? B(0, offset, 3_600, Range(rng, 4, 24)) : B(offset, 0, Range(rng, 4, 24), 3_600);
        })];

    private static List<Bounds<ScaledPixels>> OverlayScenario(Random rng) =>
        [.. Enumerable.Range(0, ItemCount).Select(i => i % 250 == 249
            ? B(Range(rng, -50, 50), Range(rng, -50, 50), Range(rng, 800, 1_200), Range(rng, 600, 900))
            : B(Range(rng, 0, 1_000), Range(rng, 0, 800), Range(rng, 2, 60), Range(rng, 2, 20)))];

    private static List<Bounds<ScaledPixels>> RandomScenario(Random rng) =>
        [.. Enumerable.Range(0, ItemCount).Select(_ =>
            B(Range(rng, -500, 3_000), Range(rng, -500, 2_000), LogUniform(rng, 0.5f, 2_000), LogUniform(rng, 0.5f, 2_000)))];

    private static List<(Bounds<ScaledPixels>, PrimitiveKind, PrimitiveKind)> WithKinds(List<Bounds<ScaledPixels>> items, KindMode mode, Random rng) =>
        [.. items.Select(item =>
        {
            (PrimitiveKind kind, PrimitiveKind maxShared) = Kinds(mode, rng);
            return (item, kind, maxShared);
        })];

    private static void AssertScenarioMatchesOracle(string name, List<Bounds<ScaledPixels>> items, int seed)
    {
        foreach (KindMode mode in KindModes)
        {
            var rng = new Random(seed);
            AssertMatchesOracle(new BoundsTree(), WithKinds(items, mode, rng), $"{name} {mode} seed {seed}");
        }
    }

    // ---- Tests ported from bounds_tree.rs -----------------------------------------------

    [Fact]
    public void Insert()
    {
        var tree = new BoundsTree();
        Bounds<ScaledPixels> bounds1 = B(0, 0, 10, 10);
        Bounds<ScaledPixels> bounds2 = B(5, 5, 10, 10);
        Bounds<ScaledPixels> bounds3 = B(10, 10, 10, 10);

        // Insert the bounds into the tree and verify the order is correct.
        Assert.Equal(1u, tree.Insert(bounds1, Quad, Shadow));
        Assert.Equal(2u, tree.Insert(bounds2, Quad, Shadow));
        Assert.Equal(3u, tree.Insert(bounds3, Quad, Shadow));

        // Insert non-overlapping bounds and verify they can reuse orders.
        Bounds<ScaledPixels> bounds4 = B(20, 20, 10, 10);
        Bounds<ScaledPixels> bounds5 = B(40, 40, 10, 10);
        Bounds<ScaledPixels> bounds6 = B(25, 25, 10, 10);
        Assert.Equal(1u, tree.Insert(bounds4, Quad, Shadow)); // overlaps none of bounds1..3
        Assert.Equal(1u, tree.Insert(bounds5, Quad, Shadow)); // overlaps nothing
        Assert.Equal(2u, tree.Insert(bounds6, Quad, Shadow)); // overlaps bounds4
    }

    [Fact]
    public void RandomIterations()
    {
        const int maxBounds = 100;
        PrimitiveKind[] kinds = [Shadow, Quad, Path, Underline];
        for (int seed = 1; seed <= 1000; seed++)
        {
            var tree = new BoundsTree();
            var rng = new Random(seed);
            var expectedQuads = new List<(Bounds<ScaledPixels>, uint, PrimitiveKind)>();

            // Insert a random number of random AABBs into the tree.
            int numBounds = rng.Next(1, maxBounds + 1);
            for (int i = 0; i < numBounds; i++)
            {
                Bounds<ScaledPixels> bounds = B(Range(rng, -100, 100), Range(rng, -100, 100), Range(rng, 0, 50), Range(rng, 0, 50));
                PrimitiveKind kind = kinds[rng.Next(kinds.Length)];
                PrimitiveKind maxSharedKind = kinds[rng.Next(kinds.Length)];
                uint expectedOrdering = ExpectedOrdering(expectedQuads, bounds, maxSharedKind);
                expectedQuads.Add((bounds, expectedOrdering, kind));
                Assert.Equal(expectedOrdering, tree.Insert(bounds, kind, maxSharedKind));
            }
        }
    }

    [Fact]
    public void OracleOverlap() => AssertScenarioMatchesOracle("overlap", OverlapScenario(new Random(1)), 1);

    [Fact]
    public void OracleNestedShrinking() => AssertScenarioMatchesOracle("nested shrinking", NestedShrinkingScenario(), 2);

    [Fact]
    public void OracleNestedGrowing() => AssertScenarioMatchesOracle("nested growing", NestedGrowingScenario(), 3);

    [Fact]
    public void OracleClusters() => AssertScenarioMatchesOracle("clusters", ClustersScenario(new Random(4)), 4);

    [Fact]
    public void OracleGrid() => AssertScenarioMatchesOracle("grid", GridScenario(new Random(5)), 5);

    [Fact]
    public void OracleStripes() => AssertScenarioMatchesOracle("stripes", StripesScenario(new Random(6)), 6);

    [Fact]
    public void OracleOverlay() => AssertScenarioMatchesOracle("overlay", OverlayScenario(new Random(7)), 7);

    [Fact]
    public void OracleRandom()
    {
        foreach (int seed in new[] { 8, 9, 10 })
        {
            AssertScenarioMatchesOracle("random", RandomScenario(new Random(seed)), seed);
        }
    }

    [Fact]
    public void UnionKeepsExactCorners()
    {
        var tree = new BoundsTree();
        Assert.Equal(1u, tree.Insert(B(0, 0, 0.1f, 10), Quad, Shadow));
        // Stored as an origin and size, the union of these would put its right edge at
        // `-1000.0 + 1000.1`, which rounds to just below `0.1`.
        Assert.Equal(1u, tree.Insert(B(-1000, 0, 1, 10), Path, Shadow));
        Assert.Equal(2u, tree.Insert(B(0.09999f, 0, 1, 10), Quad, Shadow));
    }

    [Fact]
    public void NestedBoundsAreSubsumed()
    {
        var shrinking = new BoundsTree();
        foreach (Bounds<ScaledPixels> item in NestedShrinkingScenario())
        {
            Assert.Equal(1u, shrinking.Insert(item, Quad, Quad));
        }
        Assert.Equal(1, StoredCount(shrinking));
        AssertInvariants(shrinking, ItemCount, "shrinking");

        var growing = new BoundsTree();
        foreach (Bounds<ScaledPixels> item in NestedGrowingScenario())
        {
            Assert.Equal(1u, growing.Insert(item, Quad, Quad));
        }
        Assert.Equal(1, StoredCount(growing));
        AssertInvariants(growing, ItemCount, "growing");

        // Each bounds needs a new ordering, so it can never be dropped in favor of the bounds
        // containing it, but it does replace the one it contains.
        var incrementing = new BoundsTree();
        List<Bounds<ScaledPixels>> nested = NestedGrowingScenario();
        for (int i = 0; i < nested.Count; i++)
        {
            Assert.Equal((uint)i + 1, incrementing.Insert(nested[i], Quad, Shadow));
        }
        Assert.Equal(1, StoredCount(incrementing));

        var disjoint = new BoundsTree();
        for (int i = 0; i < ItemCount; i++)
        {
            Assert.Equal(1u, disjoint.Insert(B(i * 10f, 0, 5, 5), Quad, Shadow));
        }
        Assert.Equal(ItemCount, StoredCount(disjoint));
        AssertInvariants(disjoint, ItemCount, "disjoint");
        Assert.True(TreeHeight(disjoint) <= 6, $"height {TreeHeight(disjoint)}");
    }

    [Fact]
    public void SignedZeroEdgesTouchWithoutOverlapping()
    {
        var tree = new BoundsTree();
        Assert.Equal(1u, tree.Insert(B(-1, 0, 1, 1), Quad, Shadow));
        Assert.Equal(1u, tree.Insert(B(-0f, 0, 1, 1), Quad, Shadow));
    }

    [Fact]
    public void TouchingEdges()
    {
        var tree = new BoundsTree();
        Assert.Equal(1u, tree.Insert(B(0, 0, 10, 10), Quad, Shadow));
        Assert.Equal(1u, tree.Insert(B(10, 0, 10, 10), Quad, Shadow));
        Assert.Equal(1u, tree.Insert(B(0, 10, 10, 10), Quad, Shadow));
        Assert.Equal(1u, tree.Insert(B(10, 10, 10, 10), Quad, Shadow));
        Assert.Equal(1u, tree.Insert(B(-10, -10, 10, 10), Quad, Shadow));
        Assert.Equal(2u, tree.Insert(B(9, 9, 2, 2), Quad, Shadow));

        var rng = new Random(11);
        var items = new List<(Bounds<ScaledPixels>, PrimitiveKind, PrimitiveKind)>();
        for (int i = 0; i < ItemCount; i++)
        {
            (PrimitiveKind kind, PrimitiveKind maxShared) = Kinds(KindMode.AllKinds, rng);
            items.Add((B(rng.Next(40) * 5f, rng.Next(40) * 5f, rng.Next(6) * 5f, rng.Next(6) * 5f), kind, maxShared));
        }
        AssertMatchesOracle(new BoundsTree(), items, "touching");
    }

    [Fact]
    public void ZeroAndNegativeSizes()
    {
        var tree = new BoundsTree();
        Assert.Equal(1u, tree.Insert(B(0, 0, 100, 100), Quad, Shadow));
        Assert.Equal(2u, tree.Insert(B(10, 10, 0, 0), Quad, Shadow));
        Assert.Equal(2u, tree.Insert(B(10, 10, 0, 10), Quad, Shadow));
        Assert.Equal(2u, tree.Insert(B(50, 50, -10, -10), Quad, Shadow));
        Assert.Equal(2u, tree.Insert(B(50, 50, 10, 10), Quad, Shadow));
        Assert.Equal(1u, tree.Insert(B(200, 200, 0, 0), Quad, Shadow));
        Assert.Equal(1u, tree.Insert(B(200, 200, 0, 0), Quad, Shadow));
        Assert.Equal(1u, tree.Insert(B(300, 300, -10, -10), Quad, Shadow));
        Assert.Equal(1u, tree.Insert(B(300, 300, -10, -10), Quad, Shadow));

        var rng = new Random(12);
        foreach (KindMode mode in KindModes)
        {
            var items = new List<(Bounds<ScaledPixels>, PrimitiveKind, PrimitiveKind)>();
            for (int i = 0; i < ItemCount; i++)
            {
                (PrimitiveKind kind, PrimitiveKind maxShared) = Kinds(mode, rng);
                items.Add((B(Range(rng, -300, 300), Range(rng, -300, 300), Range(rng, -80, 80), Range(rng, -80, 80)), kind, maxShared));
            }
            AssertMatchesOracle(new BoundsTree(), items, $"negative sizes {mode}");
        }
    }

    [Fact]
    public void NegativeCoordinates()
    {
        var rng = new Random(13);
        var items = new List<(Bounds<ScaledPixels>, PrimitiveKind, PrimitiveKind)>();
        for (int i = 0; i < ItemCount; i++)
        {
            (PrimitiveKind kind, PrimitiveKind maxShared) = Kinds(KindMode.AllKinds, rng);
            items.Add((B(Range(rng, -5_000, -1_000), Range(rng, -5_000, -1_000), LogUniform(rng, 1, 1_500), LogUniform(rng, 1, 1_500)), kind, maxShared));
        }
        AssertMatchesOracle(new BoundsTree(), items, "negative coordinates");
    }

    [Fact]
    public void ClearReuse()
    {
        var tree = new BoundsTree();
        for (int seed = 15; seed < 18; seed++)
        {
            var rng = new Random(seed);
            List<(Bounds<ScaledPixels>, PrimitiveKind, PrimitiveKind)> items = WithKinds(RandomScenario(rng), KindMode.AllKinds, rng);
            tree.Clear();
            AssertInvariants(tree, 0, "cleared");
            AssertMatchesOracle(tree, items, $"clear reuse seed {seed}");
        }
    }

    [Fact]
    public void ScaledPixelsEdgeValues()
    {
        float[] edgeValues =
        [
            -0f,
            0f,
            float.PositiveInfinity,
            float.NegativeInfinity,
            float.MaxValue,
            float.MinValue,
            float.NaN,
            -float.NaN,
            BitConverter.UInt32BitsToSingle(0x7fc0_0001),
            BitConverter.UInt32BitsToSingle(0xffc0_0001),
        ];
        var rng = new Random(20);
        float Value(float min, float max) => rng.Next(6) == 0 ? edgeValues[rng.Next(edgeValues.Length)] : Range(rng, min, max);
        foreach (KindMode mode in KindModes)
        {
            var items = new List<(Bounds<ScaledPixels>, PrimitiveKind, PrimitiveKind)>();
            for (int i = 0; i < ItemCount; i++)
            {
                (PrimitiveKind kind, PrimitiveKind maxShared) = Kinds(mode, rng);
                items.Add((B(Value(-200, 200), Value(-200, 200), Value(-20, 100), Value(-20, 100)), kind, maxShared));
            }
            AssertMatchesOracle(new BoundsTree(), items, $"scaled pixels edge values {mode}");
        }
    }

    // ---- Port-specific: encoding and the vector lane scans --------------------------------

    [Fact]
    public void EncodingOrdersLikeTotalOrderAndRoundTrips()
    {
        float[] values = [float.NegativeInfinity, float.MinValue, -1e10f, -1f, -float.Epsilon, -0f, 0f, float.Epsilon, 1f, 1e10f, float.MaxValue, float.PositiveInfinity, float.NaN];
        for (int i = 0; i < values.Length; i++)
        {
            for (int j = 0; j < values.Length; j++)
            {
                Assert.Equal(Math.Sign(OrderKey(values[i]).CompareTo(OrderKey(values[j]))), Math.Sign(EncodeScaledPixels(values[i]).CompareTo(EncodeScaledPixels(values[j]))));
            }
            if (values[i] != 0f)
            {
                Assert.Equal(BitConverter.SingleToInt32Bits(values[i]), BitConverter.SingleToInt32Bits(DecodeScaledPixels(EncodeScaledPixels(values[i]))));
            }
        }
        Assert.Equal(EncodeScaledPixels(0f), EncodeScaledPixels(-0f));
    }

    [Fact]
    public void VectorSubtreeChoiceMatchesScalarOnTiesAndInfinities()
    {
        // Few distinct coordinates make equal enlargements and half perimeters common, so the
        // tie-breaking order matters; infinities produce NaN enlargements.
        float[] coordinates = [-2f, -1f, -0f, 0f, 1f, 2f, 3f, float.PositiveInfinity, float.NegativeInfinity, float.NaN];
        var rng = new Random(31);
        int Coordinate() => EncodeScaledPixels(coordinates[rng.Next(rng.Next(4) == 0 ? coordinates.Length : 7)]);
        for (int iteration = 0; iteration < 20_000; iteration++)
        {
            BoundsLanes lanes = default;
            for (int slot = 0; slot < PageCapacity; slot++)
            {
                lanes.Set(slot, new NodeBounds(Coordinate(), Coordinate(), Coordinate(), Coordinate()));
            }
            var query = new NodeBounds(Coordinate(), Coordinate(), Coordinate(), Coordinate());
            int len = rng.Next(1, PageCapacity + 1);
            Assert.Equal(ChooseSubtreeScalar(ref lanes, len, query), ChooseSubtreeVector256(ref lanes, len, query));
        }
    }

    [Fact]
    public void VectorLaneScansMatchScalar()
    {
        var rng = new Random(30);
        int Coordinate() => EncodeScaledPixels(rng.Next(8) == 0 ? float.NaN : Range(rng, -100, 100));
        for (int iteration = 0; iteration < 10_000; iteration++)
        {
            BoundsLanes lanes = default;
            for (int slot = 0; slot < PageCapacity; slot++)
            {
                lanes.Set(slot, new NodeBounds(Coordinate(), Coordinate(), Coordinate(), Coordinate()));
            }
            var query = new NodeBounds(Coordinate(), Coordinate(), Coordinate(), Coordinate());
            byte scalar = IntersectionMaskScalar(ref lanes, query);
            Assert.Equal(scalar, IntersectionMaskVector128(ref lanes, query));
            Assert.Equal(scalar, IntersectionMaskVector256(ref lanes, query));
            Assert.Equal(scalar, IntersectionMask(ref lanes, query));

            int len = rng.Next(1, PageCapacity + 1);
            Assert.Equal(ChooseSubtreeScalar(ref lanes, len, query), ChooseSubtreeVector256(ref lanes, len, query));

            // Small coordinates make containment likely.
            Page<NoChild> page = default;
            for (int slot = 0; slot < len; slot++)
            {
                int a = rng.Next(-3, 3), b = rng.Next(-3, 3);
                page.Push(new Entry<NoChild>(new NodeBounds(a, b, a + rng.Next(-1, 4), b + rng.Next(-1, 4)), Key.New((uint)rng.Next(1, 4), AllKinds[rng.Next(AllKinds.Length)]), default));
            }
            var inner = new NodeBounds(rng.Next(-4, 2), rng.Next(-4, 2), rng.Next(0, 5), rng.Next(0, 5));
            var key = Key.New((uint)rng.Next(1, 4), AllKinds[rng.Next(AllKinds.Length)]);
            Assert.Equal(PageTree.SubsumedSlotScalar(ref page, inner, key), PageTree.SubsumedSlotVector256(ref page, inner, key));
        }
        // Report which path the dispatching helpers take on this machine.
        TestContext.Current.SendDiagnosticMessage($"Vector256 accelerated: {Vector256.IsHardwareAccelerated}, Vector128: {Vector128.IsHardwareAccelerated}");
    }

    [Fact]
    public void FarEdgesOfNaNsDoNotDependOnOperandOrder()
    {
        float positive = BitConverter.Int32BitsToSingle(0x7fc0_0001), negative = BitConverter.Int32BitsToSingle(unchecked((int)0xffc0_0002));
        Assert.Equal(0x7fc0_0001, BitConverter.SingleToInt32Bits(NodeBounds.FarEdge(positive, negative)));
        Assert.Equal(unchecked((int)0xffc0_0002), BitConverter.SingleToInt32Bits(NodeBounds.FarEdge(negative, positive)));
        Assert.Equal(unchecked((int)0xffc0_0002), BitConverter.SingleToInt32Bits(NodeBounds.FarEdge(1f, negative)));
        // A signaling NaN comes back quiet, as from the hardware.
        Assert.Equal(0x7fc0_0005, BitConverter.SingleToInt32Bits(NodeBounds.FarEdge(BitConverter.Int32BitsToSingle(0x7f80_0005), 1f)));
        Assert.Equal(3f, NodeBounds.FarEdge(1f, 2f));
    }
}
