namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// A 400×300 view: dark background, a blue 100×50 button at (20, 20) that turns red on hover and
/// counts clicks, a green 60×60 square at (300, 200), and a focusable area recording keys.
/// Everything recorded is only touched on the main thread.
/// </summary>
public sealed class ProbeView : IRender<ProbeView>
{
    public const uint Background = 0x202020, ButtonColor = 0x0000FF, HoverColor = 0xFF0000, SquareColor = 0x00FF00;

    public readonly FocusHandle Focus = new();
    public readonly List<ClickEvent> Clicks = [];
    public readonly List<MouseDownEvent> RightDowns = [];
    public readonly List<MouseMoveEvent> Moves = [];
    public readonly List<ScrollWheelEvent> Scrolls = [];
    public readonly List<KeyDownEvent> KeyDowns = [];
    public readonly List<KeyUpEvent> KeyUps = [];
    public bool StopKeyPropagation;
    public int Renders;

    public IIntoElement Render(Window window, Context<ProbeView> cx)
    {
        Renders++;
        return Div().WithId("root").Relative().SizeFull().Bg(Rgb(Background))
            .TrackFocus(Focus)
            .OnKeyDown(cx.Listener<KeyDownEvent>((view, e, w, _) =>
            {
                view.KeyDowns.Add(e);
                if (view.StopKeyPropagation)
                {
                    w.StopPropagation();
                }
            }))
            .OnKeyUp(cx.Listener<KeyUpEvent>((view, e, _, _) => view.KeyUps.Add(e)))
            .OnMouseMove(cx.Listener<MouseMoveEvent>((view, e, _, _) => view.Moves.Add(e)))
            .OnScrollWheel(cx.Listener<ScrollWheelEvent>((view, e, _, _) => view.Scrolls.Add(e)))
            .OnMouseDown(MouseButton.Right, cx.Listener<MouseDownEvent>((view, e, _, _) => view.RightDowns.Add(e)))
            .Child(Div().WithId("button").Absolute().Left(Px(20)).Top(Px(20)).W(Px(100)).H(Px(50))
                .Bg(Rgb(ButtonColor))
                .Hover(s => s.Background = Rgb(HoverColor))
                .CursorPointer()
                .OnClick(cx.Listener<ClickEvent>((view, e, _, vcx) =>
                {
                    view.Clicks.Add(e);
                    vcx.Notify();
                })))
            .Child(Div().Absolute().Left(Px(300)).Top(Px(200)).Size(Px(60)).Bg(Rgb(SquareColor)));
    }
}

/// <summary>A full-size view of one color, for resize and scale tests.</summary>
public sealed class FillView(uint color) : IRender<FillView>
{
    public int Renders;

    public IIntoElement Render(Window window, Context<FillView> cx)
    {
        Renders++;
        return Div().SizeFull().Bg(Rgb(color))
            .Child(Div().Absolute().Left(Px(10)).Top(Px(10)).Size(Px(20)).Bg(Rgb(0xFFFF00)));
    }
}

/// <summary>A 100px-tall scroll container of ten 30px rows with distinct colors.</summary>
public sealed class ScrollListView : IRender<ScrollListView>
{
    public static uint RowColor(int i) => (uint)((i * 25) << 16) | 0x80;

    public IIntoElement Render(Window window, Context<ScrollListView> cx)
    {
        Div list = Div().WithId("list").Flex().FlexCol().W(Px(100)).H(Px(100)).OverflowYScroll().Bg(Rgb(0x000000));
        for (int i = 0; i < 10; i++)
        {
            list.Child(Div().H(Px(30)).FlexShrink0().Bg(Rgb(RowColor(i))));
        }
        return Div().SizeFull().Bg(Rgb(0xFFFFFF)).Child(list);
    }
}

/// <summary>Records every call the platform makes on a text input handler.</summary>
public sealed class RecordingInputHandler : IPlatformInputHandler
{
    public readonly List<string> Calls = [];

    public string Text { get; private set; } = "";

    public string? Marked { get; private set; }

    public void ReplaceTextInRange(Range? range, string text)
    {
        if (range is not null && Marked is not null && text.Length == 0)
        {
            Calls.Add("delete-marked");
            Marked = null;
            return;
        }
        Calls.Add($"replace:{text}");
        Marked = null;
        Text += text;
    }

    public void ReplaceAndMarkTextInRange(Range? range, string text, Range? newSelectedRange)
    {
        Calls.Add($"mark:{text}");
        Marked = text.Length == 0 ? null : text;
    }

    public void UnmarkText()
    {
        Calls.Add("unmark");
        Marked = null;
    }

    public Bounds<Pixels>? BoundsForRange(Range range) => new Bounds<Pixels>(new Point<Pixels>(40 + (range.Start.Value * 8), 50), new Size<Pixels>(8, 16));

    public Utf16Selection? SelectedTextRange() => new Utf16Selection(new Range(Text.Length, Text.Length), false);

    public Range? MarkedTextRange() => Marked is null ? null : new Range(Text.Length, Text.Length + Marked.Length);

    public string? TextForRange(Range range) => null;

    public int? CharacterIndexForPoint(Point<Pixels> point) => null;
}
