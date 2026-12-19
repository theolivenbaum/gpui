using System.Collections.Immutable;
using Gpui.Layout.Tests.Fixtures;

namespace Gpui.Layout.Tests;

/// <summary>
/// A tree kept across layouts and updated in place (GPUI's cross-frame layout cache) must lay out exactly like
/// the same tree built from scratch.
/// </summary>
public sealed class IncrementalLayoutTests
{
    private static readonly ImmutableArray<GridTemplateComponent> s_twoColumns =
        [GridTemplateComponent.Repeat(RepetitionCount.Count(2), TrackSizingFunction.MinMax(MinTrackSizingFunction.Length(0f), MaxTrackSizingFunction.Fr(1f)))];

    [Fact]
    public void SetChildrenMovesChildrenBetweenParentsLikeTaffy()
    {
        var tree = new LayoutTree();
        var a = tree.NewLeaf(new LayoutStyle());
        var b = tree.NewLeaf(new LayoutStyle());
        var p = tree.NewWithChildren(new LayoutStyle(), [a, b]);
        var q = tree.NewLeaf(new LayoutStyle());

        tree.SetChildren(q, [b]);

        Assert.Equal([a], tree.GetChildren(p).ToArray());
        Assert.Equal([b], tree.GetChildren(q).ToArray());
        Assert.Equal(q, tree.GetParent(b));
        tree.SetChildren(p, []);
        Assert.Null(tree.GetParent(a));
    }

    [Fact]
    public void RemovedNodeSlotsAreReusedAndOldIdsRejected()
    {
        var tree = new LayoutTree();
        var a = tree.NewLeaf(new LayoutStyle());
        var root = tree.NewWithChildren(new LayoutStyle(), [a]);
        tree.Remove(a);

        Assert.Empty(tree.GetChildren(root).ToArray());
        Assert.False(tree.Contains(a));
        Assert.Throws<ArgumentOutOfRangeException>(() => tree.GetLayout(a));
        Assert.Equal(1, tree.Count);
        Assert.Equal(a, tree.NewLeaf(new LayoutStyle()));
    }

    [Fact]
    public void UnchangedTreeIsNotMeasuredAgain()
    {
        var tree = new LayoutTree();
        var text = new AhemTextMeasure("HHH\u200bHHH", WritingMode.Horizontal);
        var leaf = tree.NewLeafWithMeasure(new LayoutStyle(), text);
        var root = tree.NewWithChildren(new LayoutStyle { Size = new Size<Dimension>(Dimension.Length(40), Dimension.Auto) }, [leaf]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        int measured = text.Count;

        tree.ReplaceMeasure(leaf, new AhemTextMeasure("HHH\u200bHHH", WritingMode.Horizontal));
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        Assert.Equal(measured, text.Count);
        Assert.Equal(new Size<float>(40, 20), tree.GetLayout(leaf).Size);
    }

    [Fact]
    public void ShowingAHiddenNodeLaysOutItsParentAgain()
    {
        // Hidden layout empties the caches of a display: none subtree while the parent keeps its own, so
        // invalidating a hidden node must still reach the parent (Taffy's mark_dirty stops at the first empty cache).
        var tree = new LayoutTree();
        var inner = tree.NewLeaf(new LayoutStyle { Size = new Size<Dimension>(Dimension.Length(10), Dimension.Length(10)) });
        var hidden = tree.NewWithChildren(new LayoutStyle { Display = Display.None }, [inner]);
        var root = tree.NewWithChildren(new LayoutStyle(), [hidden]);
        tree.ComputeLayout(root, LayoutSize.MaxContent);
        Assert.Equal(new Size<float>(0, 0), tree.GetLayout(root).Size);

        tree.SetStyle(inner, new LayoutStyle { Size = new Size<Dimension>(Dimension.Length(30), Dimension.Length(10)) });
        tree.SetStyle(hidden, new LayoutStyle());
        tree.ComputeLayout(root, LayoutSize.MaxContent);

        Assert.Equal(new Size<float>(30, 10), tree.GetLayout(root).Size);
        Assert.Equal(new Size<float>(30, 10), tree.GetLayout(inner).Size);
    }

    [Fact]
    public void SizingABlockDoesNotLeaveItsChildrenLaidOutForTheProbe()
    {
        // The block is measured at the new width (its children laid out for the probe), then its final layout
        // comes from the cache: the probe's child layouts must not survive.
        static (LayoutTree Tree, NodeId Leaf, NodeId Root) Build()
        {
            var tree = new LayoutTree { UseRounding = false };
            var leaf = tree.NewLeaf(new LayoutStyle());
            var block = tree.NewWithChildren(new LayoutStyle { Display = Display.Block }, [leaf]);
            var column = tree.NewWithChildren(new LayoutStyle { FlexDirection = FlexDirection.ColumnReverse }, [block]);
            var root = tree.NewWithChildren(new LayoutStyle { FlexDirection = FlexDirection.ColumnReverse }, [column]);
            return (tree, leaf, root);
        }

        var (tree, leaf, root) = Build();
        tree.ComputeLayout(root, LayoutSize.Definite(345, 385));
        tree.ComputeLayout(root, LayoutSize.Definite(392, 302));
        var (fresh, freshLeaf, freshRoot) = Build();
        fresh.ComputeLayout(freshRoot, LayoutSize.Definite(392, 302));

        Assert.Equal(fresh.GetLayout(freshLeaf), tree.GetLayout(leaf));
    }

    [Fact]
    public void MeasurementsOfPercentHeightsDoNotDependOnTheParentHeight()
    {
        // Taffy 0.16 keys measurements by the parent's width only, which holds because its algorithms don't resolve
        // percentage heights against the parent's height while measuring (Taffy 0.9.2's did).
        static (LayoutTree Tree, NodeId Item, NodeId Root) Build()
        {
            var tree = new LayoutTree { UseRounding = false };
            var item = tree.NewLeaf(new LayoutStyle { Size = new Size<Dimension>(Dimension.Length(56), Dimension.Percent(0.5f)) });
            var root = tree.NewWithChildren(
                new LayoutStyle { Display = Display.Grid, GridTemplateColumns = s_twoColumns, Size = new Size<Dimension>(Dimension.Auto, Dimension.Percent(0.3f)) },
                [item, tree.NewLeaf(new LayoutStyle()), tree.NewLeaf(new LayoutStyle())]);
            return (tree, item, root);
        }

        var (tree, item, root) = Build();
        tree.ComputeLayout(root, LayoutSize.Definite(393, 295));
        tree.ComputeLayout(root, LayoutSize.Definite(135, 283));
        var (fresh, freshItem, freshRoot) = Build();
        fresh.ComputeLayout(freshRoot, LayoutSize.Definite(135, 283));

        Assert.Equal(fresh.GetLayout(freshRoot), tree.GetLayout(root));
        Assert.Equal(fresh.GetLayout(freshItem), tree.GetLayout(item));
    }

    public static TheoryData<int> Seeds() => [.. Enumerable.Range(0, 300)];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void UpdatedTreeLaysOutLikeAFreshOne(int seed)
    {
        var random = new Random(seed);
        var model = new Model(random);
        var tree = new LayoutTree(8) { UseRounding = seed % 2 == 0 };
        model.Build(tree);
        Size<AvailableSpace> available = RandomAvailable(random);
        for (int step = 0; step < 40; step++)
        {
            tree.ComputeLayout(model.Root.Id, available);
            model.AssertMatchesFresh(tree, available, $"seed {seed}, step {step}");
            int mutations = random.Next(0, 4);
            for (int i = 0; i < mutations; i++)
            {
                model.Mutate(tree);
            }
            if (random.Next(4) == 0)
            {
                available = RandomAvailable(random);
            }
        }
    }

    private static Size<AvailableSpace> RandomAvailable(Random random) => random.Next(5) switch
    {
        0 => LayoutSize.MaxContent,
        1 => new Size<AvailableSpace>(AvailableSpace.MinContent, AvailableSpace.MaxContent),
        _ => LayoutSize.Definite(random.Next(50, 400), random.Next(50, 400)),
    };

    private sealed class ModelNode
    {
        public LayoutStyle Style;
        public int Words = -1;
        public List<ModelNode> Children = [];
        public ModelNode? Parent;
        public NodeId Id;
        public NodeId FreshId;
    }

    private sealed class Model(Random random)
    {
        public ModelNode Root = null!;
        private readonly List<ModelNode> _nodes = [];

        public void Build(LayoutTree tree)
        {
            Root = new ModelNode { Style = RandomStyle(isRoot: true) };
            _nodes.Add(Root);
            int count = random.Next(3, 30);
            for (int i = 0; i < count; i++)
            {
                ModelNode parent = _nodes[random.Next(_nodes.Count)];
                if (parent.Words >= 0)
                {
                    parent = Root;
                }
                ModelNode child = NewNode();
                child.Parent = parent;
                parent.Children.Add(child);
                _nodes.Add(child);
            }
            Root.Id = Create(tree, Root, n => n.Id, (n, id) => n.Id = id);
        }

        private ModelNode NewNode()
        {
            var node = new ModelNode { Style = RandomStyle(isRoot: false) };
            if (random.Next(3) == 0)
            {
                node.Words = random.Next(0, 8);
            }
            return node;
        }

        private static AhemTextMeasure Measure(int words) =>
            new(string.Join('\u200b', Enumerable.Range(0, words).Select(i => new string('H', 1 + (i % 3)))), WritingMode.Horizontal);

        private static NodeId Create(LayoutTree tree, ModelNode node, Func<ModelNode, NodeId> get, Action<ModelNode, NodeId> set)
        {
            NodeId id;
            if (node.Words >= 0)
            {
                id = tree.NewLeafWithMeasure(node.Style, Measure(node.Words));
            }
            else
            {
                foreach (ModelNode child in node.Children)
                {
                    set(child, Create(tree, child, get, set));
                }
                id = tree.NewWithChildren(node.Style, [.. node.Children.Select(get)]);
            }
            set(node, id);
            return id;
        }

        private IEnumerable<ModelNode> Subtree(ModelNode node) => node.Children.SelectMany(Subtree).Prepend(node);

        public void AssertMatchesFresh(LayoutTree tree, Size<AvailableSpace> available, string context)
        {
            var fresh = new LayoutTree { UseRounding = tree.UseRounding };
            Root.FreshId = Create(fresh, Root, n => n.FreshId, (n, id) => n.FreshId = id);
            fresh.ComputeLayout(Root.FreshId, available);
            foreach (ModelNode node in Subtree(Root))
            {
                Assert.Equal(node.Children.Select(c => c.Id), tree.GetChildren(node.Id).ToArray());
                NodeLayout expected = fresh.GetLayout(node.FreshId);
                NodeLayout actual = tree.GetLayout(node.Id);
                if (node.Style.Display == Display.None)
                {
                    // As in Taffy, a display: none child's order is its index when its hidden layout comes from
                    // the cache and 0 when computed (hidden layout resets it); GPUI never reads it.
                    actual = actual with { Order = expected.Order };
                }
                if (expected != actual)
                {
                    Assert.Fail($"{context}: {node.Id} laid out as {actual}, a fresh tree gives {expected}");
                }
            }
        }

        public void Mutate(LayoutTree tree)
        {
            List<ModelNode> live = [.. Subtree(Root)];
            ModelNode node = live[random.Next(live.Count)];
            switch (random.Next(7))
            {
                case 0:
                    node.Style = RandomStyle(node == Root);
                    tree.SetStyle(node.Id, node.Style);
                    break;
                case 1 when node.Words >= 0:
                    if (random.Next(2) == 0)
                    {
                        node.Words = random.Next(0, 8);
                        tree.SetMeasure(node.Id, Measure(node.Words));
                    }
                    else
                    {
                        // An equivalent measure keeps the cached sizes.
                        tree.ReplaceMeasure(node.Id, Measure(node.Words));
                    }
                    break;
                case 2 when node.Children.Count > 1:
                    node.Children = [.. node.Children.OrderBy(_ => random.Next())];
                    tree.SetChildren(node.Id, [.. node.Children.Select(c => c.Id)]);
                    break;
                case 3 when node != Root:
                {
                    // Remove a subtree, as GPUI evicts nodes no element requested.
                    node.Parent!.Children.Remove(node);
                    tree.SetChildren(node.Parent.Id, [.. node.Parent.Children.Select(c => c.Id)]);
                    foreach (ModelNode removed in Subtree(node).Reverse())
                    {
                        tree.Remove(removed.Id);
                    }
                    break;
                }
                case 4 when node.Words < 0:
                {
                    ModelNode child = NewNode();
                    child.Parent = node;
                    child.Id = Create(tree, child, n => n.Id, (n, id) => n.Id = id);
                    node.Children.Insert(random.Next(node.Children.Count + 1), child);
                    tree.SetChildren(node.Id, [.. node.Children.Select(c => c.Id)]);
                    break;
                }
                case 5 when node != Root:
                {
                    // Move a subtree under another parent; SetChildren detaches it from the old one.
                    var inSubtree = Subtree(node).ToHashSet();
                    List<ModelNode> targets = [.. live.Where(n => n.Words < 0 && !inSubtree.Contains(n))];
                    ModelNode target = targets[random.Next(targets.Count)];
                    node.Parent!.Children.Remove(node);
                    node.Parent = target;
                    target.Children.Insert(random.Next(target.Children.Count + 1), node);
                    tree.SetChildren(target.Id, [.. target.Children.Select(c => c.Id)]);
                    break;
                }
                case 6:
                    // Setting the same children again must leave the layout unchanged.
                    tree.SetChildren(node.Id, [.. node.Children.Select(c => c.Id)]);
                    break;
            }
        }

        private LayoutStyle RandomStyle(bool isRoot)
        {
            var style = new LayoutStyle
            {
                Display = random.Next(10) switch
                {
                    < 6 => Display.Flex,
                    < 8 => Display.Block,
                    8 => Display.Grid,
                    _ => isRoot ? Display.Flex : Display.None,
                },
                FlexDirection = (FlexDirection)random.Next(4),
                FlexWrap = (FlexWrap)random.Next(3),
                FlexGrow = random.Next(3) == 0 ? random.Next(1, 3) : 0,
                FlexShrink = random.Next(4) == 0 ? 0 : 1,
                Size = new Size<Dimension>(RandomDimension(), RandomDimension()),
                Padding = new Rect<LengthPercentage>(RandomLp(), RandomLp(), RandomLp(), RandomLp()),
                Margin = new Rect<LengthPercentageAuto>(RandomLpa(), RandomLpa(), RandomLpa(), RandomLpa()),
                Gap = new Size<LengthPercentage>(RandomLp(), RandomLp()),
                AlignItems = random.Next(3) == 0 ? (AlignItems)random.Next(7) : null,
                JustifyContent = random.Next(3) == 0 ? (JustifyContent)random.Next(9) : null,
                Overflow = random.Next(5) == 0 ? new Point<Overflow>(Overflow.Hidden, Overflow.Visible) : default,
            };
            if (random.Next(6) == 0)
            {
                style.MinSize = new Size<Dimension>(RandomDimension(), RandomDimension());
            }
            if (random.Next(6) == 0)
            {
                style.MaxSize = new Size<Dimension>(RandomDimension(), RandomDimension());
            }
            if (!isRoot && random.Next(8) == 0)
            {
                style.Position = Position.Absolute;
                style.Inset = new Rect<LengthPercentageAuto>(RandomLpa(), LengthPercentageAuto.Auto, RandomLpa(), LengthPercentageAuto.Auto);
            }
            if (style.Display == Display.Grid)
            {
                style.GridTemplateColumns = s_twoColumns;
            }
            return style;
        }

        private Dimension RandomDimension() => random.Next(6) switch
        {
            < 3 => Dimension.Auto,
            < 5 => Dimension.Length(random.Next(5, 120)),
            _ => Dimension.Percent(random.Next(1, 10) / 10f),
        };

        private LengthPercentage RandomLp() => random.Next(4) == 0 ? LengthPercentage.Length(random.Next(1, 8)) : LengthPercentage.Zero;

        private LengthPercentageAuto RandomLpa() => random.Next(8) switch
        {
            0 => LengthPercentageAuto.Auto,
            1 => LengthPercentageAuto.Length(random.Next(1, 8)),
            _ => LengthPercentageAuto.Zero,
        };
    }
}
