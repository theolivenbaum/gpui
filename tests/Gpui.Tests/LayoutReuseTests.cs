using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>
/// Layout nodes kept from frame to frame (GPUI's <c>taffy.rs</c> <c>LayoutCache</c>): a window that reuses them must
/// lay out exactly like one that builds its layout tree from scratch every frame.
/// </summary>
public class LayoutReuseTests
{
    private static OpenTypeTextSystem Plex()
    {
        var fonts = new FontCollection();
        fonts.AddFile(Path.Combine(System.AppContext.BaseDirectory, "Fonts", "IBMPlexSans-Regular.ttf"));
        return new OpenTypeTextSystem(fonts);
    }

    private static readonly string[] s_words = ["fox", "jumps", "over", "the", "lazy", "dog", "quick", "brown", "a", "layout"];

    /// <summary>A random element tree; leaves are text or fixed boxes, and some subtrees are cached child views.</summary>
    private sealed class Node
    {
        public int Kind; // 0: div, 1: text, 2: box
        public int Style;
        public bool HasId;
        public string Text = "";
        public int Box;
        public List<Node> Children = [];
        public int View = -1; // >= 0: rendered by child view View
    }

    private sealed class Model(Random random)
    {
        public Node Root = new() { Kind = 0, Style = 0 };
        public List<Node> ViewRoots = [];
        public readonly Random Random = random;

        public Node NewNode(int depth)
        {
            int kind = depth > 3 ? 1 + Random.Next(2) : Random.Next(5) switch { < 2 => 0, < 4 => 1, _ => 2 };
            var node = new Node { Kind = kind, Style = Random.Next(12), HasId = Random.Next(4) == 0, Box = Random.Next(5, 60), Text = RandomText() };
            if (kind == 0)
            {
                int count = Random.Next(0, 4);
                for (int i = 0; i < count; i++)
                {
                    node.Children.Add(NewNode(depth + 1));
                }
            }
            return node;
        }

        public string RandomText() => string.Join(' ', Enumerable.Range(0, Random.Next(1, 8)).Select(_ => s_words[Random.Next(s_words.Length)]));

        public IEnumerable<Node> All(Node node) => node.Children.SelectMany(All).Prepend(node);
    }

    private sealed class ChildView(Model model, int index) : IRender<ChildView>
    {
        public IIntoElement Render(Window window, Context<ChildView> cx) => Build(model.ViewRoots[index], model, null, 0);
    }

    private sealed class RootView(Model model, bool cacheViews) : IRender<RootView>
    {
        public List<Entity<ChildView>> Views = [];
        public readonly List<Bounds<Pixels>> Painted = [];

        public IIntoElement Render(Window window, Context<RootView> cx)
        {
            Painted.Clear();
            return Build(model.Root, model, this, 0);
        }

        public IIntoElement ViewElement(int index) => cacheViews
            ? Views[index].Cached(new StyleRefinement().W(Px(120)).H(Px(60)))
            : Views[index].AsView();

        public bool CacheViews => cacheViews;
    }

    private static IIntoElement Build(Node node, Model model, RootView? root, int depth)
    {
        if (node.View >= 0 && root is not null)
        {
            return root.ViewElement(node.View);
        }
        switch (node.Kind)
        {
            case 1:
                return Elements.Text(node.Text);
            case 2:
                return Div().W(Px(node.Box)).H(Px(node.Box / 2 + 3)).Bg(Rgb(0x336699));
        }
        Div div = Div();
        if (node.HasId)
        {
            div = div.WithId(node.GetHashCode());
        }
        div = (node.Style % 6) switch
        {
            0 => div.Flex().FlexCol().Gap1(),
            1 => div.Flex().FlexRow().FlexWrap().Gap2().P1(),
            2 => div.Flex().FlexRow().W(Px(140)),
            3 => div.Flex().FlexCol().WFull().P2(),
            4 => div.Flex().FlexRow().FlexGrow().ItemsCenter(),
            _ => div.Block().W(Px(90 + depth * 10)),
        };
        if (node.Style >= 9)
        {
            div = div.Hidden();
        }
        foreach (Node child in node.Children)
        {
            div = div.Child(Build(child, model, root, depth + 1));
        }
        if (root is not null)
        {
            // Records where this box ended up, in paint order.
            div = div.Child(Canvas((bounds, _, _) => root.Painted.Add(bounds)).Absolute().Top(Px(0)).Left(Px(0)).SizeFull());
        }
        return div;
    }

    private static void Mutate(Model model)
    {
        Random random = model.Random;
        List<Node> all = [.. model.All(model.Root), .. model.ViewRoots.SelectMany(model.All)];
        Node node = all[random.Next(all.Count)];
        switch (random.Next(5))
        {
            case 0:
                node.Style = random.Next(12);
                break;
            case 1:
                node.Text = model.RandomText();
                break;
            case 2 when node.Kind == 0:
                node.Children.Add(model.NewNode(2));
                break;
            case 3 when node.Children.Count > 0:
                node.Children.RemoveAt(random.Next(node.Children.Count));
                break;
            case 4 when node.Children.Count > 1:
                node.Children.Reverse();
                break;
        }
    }

    public static TheoryData<int, bool> Seeds() => [.. Enumerable.Range(0, 40).Select(i => (i, i % 2 == 0))];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void ReusedLayoutMatchesAFreshLayout(int seed, bool cacheViews)
    {
        var model = new Model(new Random(seed));
        for (int i = 0; i < 3; i++)
        {
            model.ViewRoots.Add(model.NewNode(1));
        }
        for (int i = 0; i < 4; i++)
        {
            model.Root.Children.Add(model.NewNode(1));
        }
        for (int i = 0; i < 3; i++)
        {
            model.Root.Children[model.Random.Next(model.Root.Children.Count)].Children.Add(new Node { View = i });
        }

        var cx = new TestAppContext(0, Plex());
        TestWindowHandle<RootView> Open() => cx.OpenWindow((_, app) =>
        {
            var root = new RootView(model, cacheViews);
            for (int i = 0; i < model.ViewRoots.Count; i++)
            {
                int index = i;
                root.Views.Add(app.New(() => new ChildView(model, index)));
            }
            return app.New(() => root);
        }, new Size<Pixels>(700, 900));
        TestWindowHandle<RootView> reused = Open();
        TestWindowHandle<RootView> fresh = Open();

        for (int frame = 0; frame < 30; frame++)
        {
            int mutations = model.Random.Next(0, 3);
            for (int i = 0; i < mutations; i++)
            {
                Mutate(model);
            }
            int notifyView = model.Random.Next(model.ViewRoots.Count + 1);
            foreach (TestWindowHandle<RootView> window in new[] { reused, fresh })
            {
                cx.Update(app =>
                {
                    RootView root = window.RootView.Read(app);
                    // Some frames re-render a child view (whose subtree may have changed); the rest reuse it.
                    if (notifyView < root.Views.Count)
                    {
                        root.Views[notifyView].Update(app, (_, vcx) => vcx.Notify());
                    }
                    window.RootView.Update(app, (_, vcx) => vcx.Notify());
                });
                if (window == fresh)
                {
                    fresh.Window.LayoutEngine.ClearLayoutCache();
                }
                window.DrawIfDirty();
            }

            List<Bounds<Pixels>> expected = cx.Update(app => fresh.RootView.Read(app).Painted);
            List<Bounds<Pixels>> actual = cx.Update(app => reused.RootView.Read(app).Painted);
            Assert.Equal(expected, actual);
            Assert.Equal(fresh.Scene.Quads.Count, reused.Scene.Quads.Count);
            Assert.Equal(fresh.Scene.MonochromeSprites.Count, reused.Scene.MonochromeSprites.Count);
            for (int i = 0; i < fresh.Scene.MonochromeSprites.Count; i++)
            {
                Assert.Equal(fresh.Scene.MonochromeSprites[i].Bounds, reused.Scene.MonochromeSprites[i].Bounds);
            }
        }
    }

    private sealed class Labels(int count) : IRender<Labels>
    {
        public int Count = count;
        public string Last = "The quick brown fox jumps over the lazy dog.";

        public IIntoElement Render(Window window, Context<Labels> cx)
        {
            Div root = Div().Flex().FlexCol().SizeFull().TextSize(Px(14));
            for (int i = 0; i < Count; i++)
            {
                root.Child(Div().Flex().Gap2().Child("Row").Child(i == Count - 1 ? Last : "The quick brown fox jumps over the lazy dog."));
            }
            return root;
        }
    }

    private static void Redraw<T>(TestAppContext cx, TestWindowHandle<T> window, Action<T>? change = null) where T : class, IRender<T>
    {
        cx.Update(app => window.RootView.Update(app, (view, vcx) =>
        {
            change?.Invoke(view);
            vcx.Notify();
        }));
        window.DrawIfDirty();
    }

    [Fact]
    public void UnchangedTextIsNotMeasuredAgain()
    {
        var cx = new TestAppContext(0, Plex());
        var window = cx.OpenWindow((_, app) => app.New(() => new Labels(20)), new Size<Pixels>(800, 600));
        LayoutEngine engine = window.Window.LayoutEngine;
        int firstFrame = engine.MeasureCalls;
        Redraw(cx, window);

        int before = engine.MeasureCalls;
        Redraw(cx, window);
        Assert.Equal(before, engine.MeasureCalls);

        // Changing one label measures it again, and the labels whose constraints changed with it, not all 40.
        Redraw(cx, window, view => view.Last = "Changed text");
        Assert.InRange(engine.MeasureCalls - before, 1, (firstFrame / 2) - 1);
    }

    [Fact]
    public void NodesNoElementRequestsAreEvicted()
    {
        var cx = new TestAppContext(0, Plex());
        var window = cx.OpenWindow((_, app) => app.New(() => new Labels(20)), new Size<Pixels>(800, 600));
        Redraw(cx, window);
        int nodes = window.Window.LayoutEngine.NodeCount;

        Redraw(cx, window, view => view.Count = 5);
        Redraw(cx, window);

        // Root + 5 rows of (row, two labels).
        Assert.Equal(1 + (5 * 3), window.Window.LayoutEngine.NodeCount);
        Assert.True(nodes > window.Window.LayoutEngine.NodeCount);
    }

    private sealed class Row(int index) : IRender<Row>
    {
        public IIntoElement Render(Window window, Context<Row> cx) => Div().Flex().Gap2().Child($"Row {index}").Child("label");
    }

    private sealed class CachedRows : IRender<CachedRows>
    {
        public required List<Entity<Row>> Rows;

        public IIntoElement Render(Window window, Context<CachedRows> cx)
        {
            Div root = Div().Flex().FlexCol().SizeFull();
            foreach (Entity<Row> row in Rows)
            {
                root.Child(row.Cached(new StyleRefinement().WFull().H(Px(20))));
            }
            return root;
        }
    }

    [Fact]
    public void ReusedCachedViewsKeepTheirLayoutNodes()
    {
        var cx = new TestAppContext(0, Plex());
        var window = cx.OpenWindow((_, app) => app.New(() => new CachedRows { Rows = [.. Enumerable.Range(0, 10).Select(i => app.New(() => new Row(i)))] }), new Size<Pixels>(800, 600));
        Redraw(cx, window);
        LayoutEngine engine = window.Window.LayoutEngine;
        // Root, 10 placeholders, and each row's own tree (row, two labels).
        Assert.Equal(1 + 10 + (10 * 3), engine.NodeCount);

        // The rows replay their output: their nodes survive frames that don't request them.
        Redraw(cx, window);
        Redraw(cx, window);
        Assert.Equal(1 + 10 + (10 * 3), engine.NodeCount);

        // A row that renders again reuses its nodes and their measurements.
        int measured = engine.MeasureCalls;
        cx.Update(app => window.RootView.Read(app).Rows[3].Update(app, (_, vcx) => vcx.Notify()));
        window.DrawIfDirty();
        Assert.Equal(1 + 10 + (10 * 3), engine.NodeCount);
        Assert.Equal(measured, engine.MeasureCalls);
    }
}
