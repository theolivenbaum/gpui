using static Gpui.Elements;

namespace Gpui.Tests;

/// <summary>
/// Port-only <see cref="Window.KeepFocusedInputVisible"/>: the focused text input scrolls out from under the soft keyboard
/// (an IME inset) as in Chrome on Android, only as far as needed, through nested scroll containers, without fighting the
/// user's scrolling or scrolling back when the keyboard closes. Off by default, as Rust GPUI leaves this to apps.
/// </summary>
public sealed class FocusedInputRevealTests
{
    private const float LineHeight = 20;
    // The test window is 400 × 600; the keyboard covers the bottom 300 px, so with the 8 px margin the input must end at 292.
    private static readonly WindowInsets Keyboard = new(default, new Edges<Pixels>(0, 0, 300, 0), default);
    private static readonly WindowInsets NoKeyboard = default;

    /// <summary>A text input of <see cref="Lines"/> lines with the caret at the start of line <see cref="Caret"/> (index = line).</summary>
    private sealed class Field : IEntityInputHandler<Field>, IRender<Field>
    {
        public FocusHandle Focus { get; } = new();
        public int Lines = 2;
        public int Caret;
        public Bounds<Pixels> Painted;
        // Selection and caret queries (the platform's IME queries none on the test platform).
        public int Queries;

        public IIntoElement Render(Window window, Context<Field> cx) =>
            Div().WFull().H(Px(Lines * LineHeight)).FlexShrink0().TrackFocus(Focus).Child(Canvas((bounds, w, app) =>
            {
                Painted = bounds;
                w.HandleInput(Focus, new ElementInputHandler<Field>(cx.Entity, bounds));
            }).SizeFull());

        public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<Field> cx)
        {
            adjustedRange = range;
            return "";
        }

        public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<Field> cx)
        {
            Queries++;
            return new(new Range(Caret, Caret), false);
        }
        public Range? MarkedTextRange(Window window, Context<Field> cx) => null;
        public void UnmarkText(Window window, Context<Field> cx) { }

        // Each insertion is a newline: one more line, the caret on it.
        public void ReplaceTextInRange(Range? range, string text, Window window, Context<Field> cx)
        {
            Lines++;
            Caret++;
            cx.Notify();
        }

        public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<Field> cx) { }

        public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<Field> cx) =>
            new(new Point<Pixels>(elementBounds.Origin.X, elementBounds.Origin.Y.Value + (rangeUtf16.Start.Value * LineHeight)), new Size<Pixels>(1, LineHeight));

        public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<Field> cx) => null;
    }

    /// <summary>A scrolling page: <paramref name="above"/> px, the field (inside an inner scroll box when given), then 800 px.</summary>
    private sealed class Page(Entity<Field> field, Entity<Field>? second, float above, float secondGap, ScrollHandle page, (float Height, float Above)? inner) : IRender<Page>
    {
        public IIntoElement Render(Window window, Context<Page> cx)
        {
            Div content = inner is { } box
                ? Div().WithId("inner").WFull().H(Px(box.Height)).FlexShrink0().Flex().FlexCol().OverflowYScroll()
                    .Child(Div().H(Px(box.Above)).FlexShrink0())
                    .Child(field.AsView())
                    .Child(Div().H(Px(100)).FlexShrink0())
                : Div().FlexShrink0().Child(field.AsView());
            Div root = Div().WithId("page").SizeFull().Flex().FlexCol().OverflowYScroll().TrackScroll(page)
                .Child(Div().H(Px(above)).FlexShrink0())
                .Child(content);
            if (second is { } other)
            {
                root = root.Child(Div().H(Px(secondGap)).FlexShrink0()).Child(Div().FlexShrink0().Child(other.AsView()));
            }
            return root.Child(Div().H(Px(800)).FlexShrink0());
        }
    }

    private sealed record Setup(TestWindowHandle<Page> Window, Field Field, Field? Second, ScrollHandle Scroll)
    {
        public Window W => Window.Window;

        /// <summary>Draws until nothing is pending (a reveal redraws once more).</summary>
        public void Settle()
        {
            for (int i = 0; i < 10 && W.IsDirty; i++)
            {
                Window.DrawIfDirty();
            }
            Assert.False(W.IsDirty);
        }

        public void SetInsets(WindowInsets insets)
        {
            Window.PlatformWindow.SimulateInsetsChange(insets);
            Settle();
        }

        public float CaretBottom => Field.Painted.Top.Value + ((Field.Caret + 1) * LineHeight);
    }

    private static Setup Open(float above, bool keepVisible = true, int lines = 2, (float Height, float Above)? inner = null, float? secondAt = null)
    {
        var cx = new TestAppContext(0);
        var scroll = new ScrollHandle();
        Entity<Field> fieldEntity = default;
        Entity<Field>? secondEntity = null;
        var window = cx.OpenWindow((w, app) =>
        {
            w.KeepFocusedInputVisible = keepVisible;
            fieldEntity = app.New(() => new Field { Lines = lines });
            secondEntity = secondAt is null ? null : app.New(() => new Field());
            return app.New(() => new Page(fieldEntity, secondEntity, above, secondAt ?? 0, scroll, inner));
        }, new Size<Pixels>(400, 600));
        var setup = new Setup(window, fieldEntity.Read(cx.App), secondEntity?.Read(cx.App), scroll);
        window.Window.Focus(setup.Field.Focus);
        setup.Settle();
        return setup;
    }

    [Fact]
    public void AFieldTheKeyboardCoversScrollsJustAboveIt()
    {
        Setup s = Open(above: 500);
        Assert.Equal(500, s.Field.Painted.Top.Value);
        s.SetInsets(Keyboard);
        // Only as far as needed: the field's bottom at the keyboard's top less the margin.
        Assert.Equal(292, s.Field.Painted.Bottom.Value, 2);
        Assert.Equal(-248, s.Scroll.Offset.Y.Value, 2);

        // Closing the keyboard scrolls nothing back (Chrome doesn't).
        s.SetInsets(NoKeyboard);
        Assert.Equal(-248, s.Scroll.Offset.Y.Value, 2);
    }

    [Fact]
    public void ItIsOffByDefault()
    {
        Assert.False(new TestAppContext(0).OpenWindow((_, app) => app.New(() => new Field())).Window.KeepFocusedInputVisible);
        Setup s = Open(above: 500, keepVisible: false);
        s.SetInsets(Keyboard);
        Assert.Equal(0, s.Scroll.Offset.Y.Value);
        Assert.Equal(500, s.Field.Painted.Top.Value);
    }

    [Fact]
    public void AnAlreadyVisibleFieldDoesNotScroll()
    {
        Setup s = Open(above: 100);
        s.SetInsets(Keyboard);
        Assert.Equal(0, s.Scroll.Offset.Y.Value);
        Assert.Equal(100, s.Field.Painted.Top.Value);
    }

    [Fact]
    public void NestedScrollContainersEachScrollAsLittleAsNeeded()
    {
        // The inner box (450..570) is under the keyboard and its field (at 650 inside it) below its own fold.
        Setup s = Open(above: 450, inner: (120, 200));
        s.SetInsets(Keyboard);
        // The inner box brings the field to its bottom edge (scrolled by 120 of its 220), the page brings the box up.
        Assert.Equal(292, s.Field.Painted.Bottom.Value, 2);
        Assert.Equal(-278, s.Scroll.Offset.Y.Value, 2);
    }

    [Fact]
    public void FocusMovingToAnotherCoveredFieldWhileTheKeyboardIsOpenScrollsToIt()
    {
        // The first field (100..140) stays visible; the second, 400 px below it (540..580), is under the keyboard.
        Setup s = Open(above: 100, secondAt: 400);
        s.SetInsets(Keyboard);
        Assert.Equal(0, s.Scroll.Offset.Y.Value);
        Assert.Equal(540, s.Second!.Painted.Top.Value);
        s.W.Focus(s.Second.Focus);
        s.Settle();
        Assert.Equal(292, s.Second.Painted.Bottom.Value, 2);
        Assert.Equal(-288, s.Scroll.Offset.Y.Value, 2);
    }

    [Fact]
    public void TypingMovesTheCaretOfATallInputAboveTheKeyboardWithoutFightingTheUser()
    {
        // 30 lines (600 px) don't fit above the keyboard: the caret is what must stay visible.
        Setup s = Open(above: 100, lines: 30);
        s.SetInsets(Keyboard);
        Assert.Equal(0, s.Scroll.Offset.Y.Value);
        IPlatformInputHandler input = s.Window.PlatformWindow.InputHandler!;
        for (int i = 0; i < 8; i++)
        {
            input.ReplaceTextInRange(null, "\n");
            s.Settle();
            // Lines 0..8 end at 120..280: still above 292.
            Assert.Equal(0, s.Scroll.Offset.Y.Value);
        }
        input.ReplaceTextInRange(null, "\n");
        s.Settle();
        // Line 9 ends at 300: scrolled by 8 so it ends at 292.
        Assert.Equal(292, s.CaretBottom, 2);
        Assert.Equal(-8, s.Scroll.Offset.Y.Value, 2);
        input.ReplaceTextInRange(null, "\n");
        s.Settle();
        Assert.Equal(292, s.CaretBottom, 2);
        Assert.Equal(-28, s.Scroll.Offset.Y.Value, 2);

        // The user scrolls the caret away under the keyboard: taps and redraws that don't move the caret leave it there.
        s.Window.SimulateInput(new ScrollWheelEvent(new Point<Pixels>(10, 10), ScrollDelta.FromPixels(new Point<Pixels>(0, 200)), Modifiers.None));
        s.Settle();
        Assert.Equal(0, s.Scroll.Offset.Y.Value);
        s.Window.SimulateInput(new KeyDownEvent(Keystroke.Parse("shift"), false));
        s.W.Refresh();
        s.Settle();
        Assert.Equal(0, s.Scroll.Offset.Y.Value);
        // Typing again brings it back.
        input.ReplaceTextInRange(null, "\n");
        s.Settle();
        Assert.Equal(292, s.CaretBottom, 2);
    }

    [Fact]
    public void SteadyFramesWithTheKeyboardOpenAllocateAndQueryNothingMore()
    {
        long Measure(bool keepVisible)
        {
            Setup s = Open(above: 500, keepVisible: keepVisible);
            s.SetInsets(Keyboard);
            int queries = s.Field.Queries;
            for (int i = 0; i < 20; i++)
            {
                s.W.Refresh();
                s.W.Draw();
            }
            long best = long.MaxValue;
            for (int i = 0; i < 10; i++)
            {
                s.W.Refresh();
                long before = GC.GetAllocatedBytesForCurrentThread();
                s.W.Draw();
                best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
            }
            // Redraws that follow no input don't ask the input where its caret is.
            Assert.Equal(queries, s.Field.Queries);
            return best;
        }

        long off = Measure(keepVisible: false);
        long on = Measure(keepVisible: true);
        Assert.True(on <= off, $"A frame allocates {on} bytes with KeepFocusedInputVisible and {off} without.");
    }

    // ---- Virtualized lists and painted transforms ---------------------------------------------------------------------

    public enum ListKind : byte
    {
        Uniform,
        Variable,
    }

    /// <summary>A full-window list of 30 rows of 50 px with the field in row <see cref="FieldRow"/>.</summary>
    private sealed class ListPage(Entity<Field> field, ListKind kind, UniformListScrollHandle uniform, ListState list) : IRender<ListPage>
    {
        public const int FieldRow = 9;

        private IIntoElement Row(int index) =>
            Div().WFull().H(Px(50)).Child(index == FieldRow ? field.AsView() : Div().H(Px(40)));

        public IIntoElement Render(Window window, Context<ListPage> cx) => kind switch
        {
            ListKind.Uniform => new UniformList("rows", 30, (range, _, _) => Enumerable.Range(range.Start.Value, range.End.Value - range.Start.Value).Select(Row))
                .TrackScroll(uniform).SizeFull(),
            ListKind.Variable => new List(list, (index, _, _) => Row(index)).SizeFull(),
        };
    }

    private static (TestWindowHandle<ListPage> Window, Field Field) OpenList(ListKind kind, UniformListScrollHandle uniform, ListState list, bool keepVisible = true)
    {
        var cx = new TestAppContext(0);
        Entity<Field> fieldEntity = default;
        var window = cx.OpenWindow((w, app) =>
        {
            w.KeepFocusedInputVisible = keepVisible;
            fieldEntity = app.New(() => new Field());
            return app.New(() => new ListPage(fieldEntity, kind, uniform, list));
        }, new Size<Pixels>(400, 600));
        Field field = fieldEntity.Read(cx.App);
        window.Window.Focus(field.Focus);
        Settle(window);
        return (window, field);
    }

    private static void Settle<T>(TestWindowHandle<T> window) where T : class
    {
        for (int i = 0; i < 10 && window.Window.IsDirty; i++)
        {
            window.DrawIfDirty();
        }
        Assert.False(window.Window.IsDirty);
    }

    [Theory]
    [InlineData(ListKind.Uniform)]
    [InlineData(ListKind.Variable)]
    public void AFieldInAListRowScrollsTheListJustAboveTheKeyboard(ListKind kind)
    {
        var uniform = new UniformListScrollHandle();
        var list = new ListState(30);
        (TestWindowHandle<ListPage> window, Field field) = OpenList(kind, uniform, list);
        // Row 9 spans 450..500; its field 450..490.
        Assert.Equal(450, field.Painted.Top.Value);
        window.PlatformWindow.SimulateInsetsChange(Keyboard);
        Settle(window);
        Assert.Equal(292, field.Painted.Bottom.Value, 2);
        float scrollTop = kind switch
        {
            ListKind.Uniform => uniform.ScrollOffset.Value,
            ListKind.Variable => -list.ScrollPxOffsetForScrollbar.Y.Value,
        };
        Assert.Equal(198, scrollTop, 2);
        if (kind == ListKind.Variable)
        {
            // A list keeps its position as an item and an offset into it.
            Assert.Equal(new ListOffset(3, new Pixels(48)), list.LogicalScrollTop);
        }
    }

    [Theory]
    [InlineData(ListKind.Uniform)]
    [InlineData(ListKind.Variable)]
    public void ListsDoNotScrollWhenItIsOff(ListKind kind)
    {
        var uniform = new UniformListScrollHandle();
        var list = new ListState(30);
        (TestWindowHandle<ListPage> window, Field field) = OpenList(kind, uniform, list, keepVisible: false);
        window.PlatformWindow.SimulateInsetsChange(Keyboard);
        Settle(window);
        Assert.Equal(450, field.Painted.Top.Value);
        Assert.Equal(0, uniform.ScrollOffset.Value);
        Assert.Equal(0, list.ScrollPxOffsetForScrollbar.Y.Value);
    }

    /// <summary>A scrolling page whose field sits at <paramref name="above"/> in layout but is painted moved by <paramref name="transform"/>.</summary>
    private sealed class TransformedPage(Entity<Field> field, float above, ElementTransform transform, ScrollHandle page) : IRender<TransformedPage>
    {
        public IIntoElement Render(Window window, Context<TransformedPage> cx) =>
            Div().WithId("page").SizeFull().Flex().FlexCol().OverflowYScroll().TrackScroll(page)
                .Child(Div().H(Px(above)).FlexShrink0())
                .Child(Div().FlexShrink0().Transform(transform).Child(field.AsView()))
                .Child(Div().H(Px(800)).FlexShrink0());
    }

    [Fact]
    public void AFieldPaintedUnderTheKeyboardByATransformScrollsByWhereItIsPainted()
    {
        var cx = new TestAppContext(0);
        var scroll = new ScrollHandle();
        Entity<Field> fieldEntity = default;
        // Laid out at 200..240, above the keyboard, but painted 150 px lower, under it.
        var window = cx.OpenWindow((w, app) =>
        {
            w.KeepFocusedInputVisible = true;
            fieldEntity = app.New(() => new Field());
            return app.New(() => new TransformedPage(fieldEntity, 200, ElementTransform.Identity with { Translation = new Point<Pixels>(0, 150) }, scroll));
        }, new Size<Pixels>(400, 600));
        Field field = fieldEntity.Read(cx.App);
        window.Window.Focus(field.Focus);
        Settle(window);
        window.PlatformWindow.SimulateInsetsChange(Keyboard);
        Settle(window);
        // Painted bottom 390 → 292.
        Assert.Equal(-98, scroll.Offset.Y.Value, 2);
        Assert.Equal(142, field.Painted.Bottom.Value, 2);
    }

    [Fact]
    public void AScaledScrollContainerScrollsByTheUnscaledDistance()
    {
        var cx = new TestAppContext(0);
        var scroll = new ScrollHandle();
        Entity<Field> fieldEntity = default;
        var window = cx.OpenWindow((w, app) =>
        {
            w.KeepFocusedInputVisible = true;
            fieldEntity = app.New(() => new Field());
            return app.New(() => new ScaledPage(fieldEntity, scroll));
        }, new Size<Pixels>(400, 600));
        Field field = fieldEntity.Read(cx.App);
        window.Window.Focus(field.Focus);
        Settle(window);
        window.PlatformWindow.SimulateInsetsChange(Keyboard);
        Settle(window);
        // The page is drawn at twice its size from the top left: the field, laid out at 250..290, is painted at
        // 500..580 and must end at 292, 288 px higher on screen: 144 px of the page's own scrolling.
        Assert.Equal(-144, scroll.Offset.Y.Value, 2);
    }

    private sealed class ScaledPage(Entity<Field> field, ScrollHandle page) : IRender<ScaledPage>
    {
        public IIntoElement Render(Window window, Context<ScaledPage> cx) =>
            Div().WithId("page").SizeFull().Flex().FlexCol().OverflowYScroll().TrackScroll(page)
                .Transform(ElementTransform.Identity with { ScaleX = 2, ScaleY = 2, OriginX = 0, OriginY = 0 })
                .Child(Div().H(Px(250)).FlexShrink0())
                .Child(Div().FlexShrink0().Child(field.AsView()))
                .Child(Div().H(Px(800)).FlexShrink0());
    }
}
