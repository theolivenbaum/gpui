using static Gpui.Elements;

namespace Gpui.Tests;

/// <summary>
/// Port-only <see cref="Window.TouchHover"/>: by default a tap leaves GPUI's pointer where it landed, as in Rust, so a row
/// that appears there later is hovered; <see cref="TouchHover.TappedElements"/> keeps hover on what was tapped, as
/// Chromium on a phone does, until the next touch.
/// </summary>
public sealed class TouchHoverTests
{
    private const uint Plain = 0x0000ff;
    private const uint Hovered = 0xff0000;

    private sealed class Rows : IRender<Rows>
    {
        public bool Inserted;
        public int Clicks;

        private static Div Row(string id) =>
            Div().WithId(id).WFull().H(Px(50)).FlexShrink0().Bg(Rgb(Plain)).Hover(s => s.Background = Rgb(Hovered));

        public IIntoElement Render(Window window, Context<Rows> cx)
        {
            Div rows = Div().WithId("rows").Size(Px(400)).Flex().FlexCol();
            if (Inserted)
            {
                rows = rows.Child(Row("new"));
            }
            return rows.Child(Row("row0").OnClick((_, _, _) => Clicks++)).Child(Row("row1")).Child(Row("row2"));
        }
    }

    private static TouchEvent Touch(ulong id, TouchPhase phase, float x, float y) => new(new TouchId(id), phase, new Point<Pixels>(x, y));

    private static (TestWindowHandle<Rows> Window, Rows View) Open(TouchHover mode)
    {
        var cx = new TestAppContext(0);
        Rows? view = null;
        var window = cx.OpenWindow((w, app) =>
        {
            w.TouchHover = mode;
            return app.New(() => view = new Rows());
        });
        window.DrawIfDirty();
        return (window, view!);
    }

    private static void Tap(TestWindowHandle<Rows> window, ulong id, float x, float y)
    {
        window.SimulateInput(Touch(id, TouchPhase.Started, x, y));
        window.DrawIfDirty();
        window.SimulateInput(Touch(id, TouchPhase.Ended, x, y));
        window.DrawIfDirty();
        // The hover style is applied from the state the previous paint recorded: one more frame settles it.
        window.Window.Refresh();
        window.DrawIfDirty();
    }

    private static float[] HoveredTops(TestWindowHandle<Rows> window) =>
        [.. window.Scene.Quads.AsSpan().ToArray().Where(q => q.Background.SolidColor == (Hsla)Rgb(Hovered)).Select(q => q.Bounds.Top.Value)];

    private static void Insert(TestWindowHandle<Rows> window, Rows view)
    {
        view.Inserted = true;
        window.Window.Refresh();
        window.DrawIfDirty();
        window.Window.Refresh();
        window.DrawIfDirty();
    }

    [Fact]
    public void ByDefaultWhateverEndsUpUnderTheLastTapIsHoveredAsInRust()
    {
        (TestWindowHandle<Rows> window, Rows view) = Open(TouchHover.FollowsPointer);
        Tap(window, 1, 20, 25);
        Assert.Equal(1, view.Clicks);
        Assert.Equal([0f], HoveredTops(window));
        // A row inserted above pushes the tapped one down: the new row, now under the pointer, is hovered.
        Insert(window, view);
        Assert.Equal([0f], HoveredTops(window));
    }

    [Fact]
    public void TappedElementsKeepsHoverOnTheTappedRowUntilTheNextTouch()
    {
        (TestWindowHandle<Rows> window, Rows view) = Open(TouchHover.TappedElements);
        Tap(window, 1, 20, 25);
        // The tap still clicks, and hovers the row it landed on.
        Assert.Equal(1, view.Clicks);
        Assert.Equal([0f], HoveredTops(window));
        // The new row under the tap isn't hovered; the tapped row, moved down, still is.
        Insert(window, view);
        Assert.Equal([50f], HoveredTops(window));

        // The next touch takes hover away as it begins, and its tap hovers what it landed on.
        window.SimulateInput(Touch(2, TouchPhase.Started, 20, 125));
        window.DrawIfDirty();
        window.Window.Refresh();
        window.DrawIfDirty();
        Assert.Empty(HoveredTops(window));
        window.SimulateInput(Touch(2, TouchPhase.Ended, 20, 125));
        window.DrawIfDirty();
        window.Window.Refresh();
        window.DrawIfDirty();
        Assert.Equal([100f], HoveredTops(window));
    }

    [Fact]
    public void APanHoversNothingAndTheMouseBringsBackPointerHover()
    {
        (TestWindowHandle<Rows> window, Rows view) = Open(TouchHover.TappedElements);
        Tap(window, 1, 20, 25);
        window.SimulateInput(Touch(2, TouchPhase.Started, 20, 75));
        window.SimulateInput(Touch(2, TouchPhase.Moved, 20, 125));
        window.SimulateInput(Touch(2, TouchPhase.Ended, 20, 125));
        window.DrawIfDirty();
        window.Window.Refresh();
        window.DrawIfDirty();
        Assert.Empty(HoveredTops(window));
        Assert.Equal(1, view.Clicks);

        window.SimulateMouseMove(new Point<Pixels>(20, 130));
        window.Window.Refresh();
        window.DrawIfDirty();
        Assert.Equal([100f], HoveredTops(window));
    }
}

/// <summary>Rust's <c>on_pinch_fires_after_keyboard_input_and_respects_occlusion</c> (upstream #1258).</summary>
public sealed class PinchListenerTests
{
    private sealed class PinchView : IRender<PinchView>
    {
        public readonly List<float> Deltas = [];

        public IIntoElement Render(Window window, Context<PinchView> cx) =>
            Div().Relative().Size(Px(100)).OnPinch((e, _, _) => Deltas.Add(e.Delta))
                .Child(Div().WithId("occluder").Absolute().Left(Px(50)).Top(Px(0)).Size(Px(50)).Occlude())
                .Child(Div().WithId("blocker").Absolute().Left(Px(50)).Top(Px(50)).Size(Px(50)).BlockMouseExceptScroll());
    }

    [Fact]
    public void OnPinchFiresAfterKeyboardInputAndRespectsOcclusion()
    {
        var cx = new TestAppContext(0);
        PinchView? view = null;
        var window = cx.OpenWindow((_, app) => app.New(() => view = new PinchView()));
        window.DrawIfDirty();
        // Keyboard modality, without moving the mouse.
        window.SimulateKeystrokes("a");
        window.SimulateInput(new PinchEvent(new Point<Pixels>(20, 20), 0.25f, Modifiers.None, TouchPhase.Moved));
        window.SimulateInput(new PinchEvent(new Point<Pixels>(75, 20), 0.5f, Modifiers.None, TouchPhase.Moved));
        window.SimulateInput(new PinchEvent(new Point<Pixels>(75, 75), 0.75f, Modifiers.None, TouchPhase.Moved));
        Assert.Equal([0.25f], view!.Deltas);
    }
}
