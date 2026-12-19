using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// wl_pointer/wl_keyboard events → GPUI input, driven through the same handlers the listeners call.
/// The headless compositor has no seat, so these feed the protocol events directly;
/// <see cref="WaylandSeatTests"/> covers the real path with injected X11 input.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandInputTranslationTests(HeadlessWeston weston) : IClassFixture<HeadlessWeston>
{
    private const uint BtnLeft = 0x110, BtnRight = 0x111;
    private const uint KeyA = 30, KeyLeftShift = 42, KeyEnter = 28;

    private static (WaylandWindow Window, List<PlatformInput> Inputs) Window(WaylandPlatform platform)
    {
        WaylandWindow window = OpenRawWindow(platform);
        var inputs = new List<PlatformInput>();
        window.Callbacks.Input = input =>
        {
            inputs.Add(input);
            return new DispatchEventResult(true, false);
        };
        return (window, inputs);
    }

    [Fact]
    public void PointerEnterMotionAndLeave()
    {
        using WaylandPlatform platform = Connect(weston);
        var (window, inputs) = Window(platform);
        bool? hovered = null;
        window.Callbacks.HoverStatusChange = h => hovered = h;

        platform.OnPointerEnter(1, window.Surface, 10.5, 20.25);
        platform.OnPointerMotion(100, 30, 40);
        Assert.Empty(inputs); // queued until after dispatch
        platform.ProcessPendingEvents();

        Assert.True(hovered);
        Assert.True(window.IsHovered);
        Assert.Equal(new Point<Pixels>(10.5f, 20.25f), Assert.IsType<MouseMoveEvent>(inputs[0]).Position);
        Assert.Equal(new Point<Pixels>(30, 40), Assert.IsType<MouseMoveEvent>(inputs[1]).Position);
        Assert.Equal(new Point<Pixels>(30, 40), window.MousePosition);

        platform.OnPointerLeave(2, window.Surface);
        platform.ProcessPendingEvents();
        Assert.IsType<MouseExitEvent>(inputs[2]);
        Assert.False(hovered);
    }

    [Fact]
    public void ButtonsCountClicksWithinIntervalAndDistance()
    {
        using WaylandPlatform platform = Connect(weston);
        var (window, inputs) = Window(platform);
        platform.OnPointerEnter(1, window.Surface, 50, 50);

        platform.OnPointerButton(2, 1000, BtnLeft, 1);
        platform.OnPointerButton(3, 1050, BtnLeft, 0);
        platform.OnPointerButton(4, 1200, BtnLeft, 1);   // 200 ms later: double click
        platform.OnPointerButton(5, 1250, BtnLeft, 0);
        platform.OnPointerButton(6, 2000, BtnLeft, 1);   // 800 ms later: a new single click
        platform.OnPointerButton(7, 2010, BtnLeft, 0);
        platform.OnPointerButton(8, 2100, BtnRight, 1);  // other button: single click
        platform.ProcessPendingEvents();

        MouseDownEvent[] downs = [.. inputs.OfType<MouseDownEvent>()];
        Assert.Equal([1, 2, 1, 1], downs.Select(d => d.ClickCount));
        Assert.Equal(MouseButton.Right, downs[3].Button);
        Assert.Equal(2, inputs.OfType<MouseUpEvent>().ElementAt(1).ClickCount);
        Assert.Equal(8u, platform.LastInputSerial);

        // A move while pressed reports the pressed button.
        platform.OnPointerMotion(2200, 60, 60);
        platform.ProcessPendingEvents();
        Assert.Equal(MouseButton.Right, Assert.IsType<MouseMoveEvent>(inputs[^1]).PressedButton);
    }

    [Fact]
    public void WheelStepsBecomeLinesAndContinuousScrollBecomesPixels()
    {
        using WaylandPlatform platform = Connect(weston);
        var (window, inputs) = Window(platform);
        platform.OnPointerEnter(1, window.Surface, 5, 5);

        // A wheel detent down: axis_source(wheel), axis (ignored for wheels), axis_discrete, frame.
        platform.OnPointerAxisSource(0);
        platform.OnPointerAxisDiscrete(0, 1);
        platform.OnPointerFrame();
        // A finger scroll right on a touchpad.
        platform.OnPointerAxisSource(1);
        platform.OnPointerAxis(0, 1, 4.0);
        platform.OnPointerFrame();
        platform.ProcessPendingEvents();

        ScrollWheelEvent[] scrolls = [.. inputs.OfType<ScrollWheelEvent>()];
        Assert.Equal(2, scrolls.Length);
        Assert.Equal(ScrollDelta.FromLines(0, -3), scrolls[0].Delta);
        Assert.Equal(new ScrollDelta(ScrollDeltaKind.Pixels, -12, 0), scrolls[1].Delta);
    }

    [Fact]
    public void KeysProduceKeystrokesModifiersAndRepeats()
    {
        using WaylandPlatform platform = Connect(weston);
        if (!platform.Keyboard.LoadKeymapFromNames("us"))
        {
            Assert.Skip("xkeyboard-config data is not installed.");
        }
        var (window, inputs) = Window(platform);
        bool? active = null;
        window.Callbacks.ActiveStatusChange = a => active = a;

        platform.OnRepeatInfo(1, 0); // one repeat per second, after no delay
        platform.OnKeyboardEnter(10, window.Surface);
        platform.OnKey(11, 0, KeyA, 1);
        platform.FireKeyRepeat();         // delay 0: the first repeat is due immediately
        platform.OnKey(12, 0, KeyA, 0);
        platform.FireKeyRepeat();         // released: no more repeats
        platform.ProcessPendingEvents();

        Assert.True(active);
        var down = Assert.IsType<KeyDownEvent>(inputs[0]);
        Assert.Equal(new Keystroke(Modifiers.None, "a", "a"), down.Keystroke);
        Assert.False(down.IsHeld);
        var held = Assert.IsType<KeyDownEvent>(inputs[1]);
        Assert.True(held.IsHeld);
        Assert.Equal("a", held.Keystroke.Key);
        Assert.IsType<KeyUpEvent>(inputs[2]);
        Assert.Equal(3, inputs.Count);
        Assert.Equal(11u, platform.LastInputSerial);

        // Shift via wl_keyboard.modifiers (Shift is mod index 0 in xkeyboard-config keymaps); the
        // shift key itself produces no key event.
        inputs.Clear();
        platform.OnKey(13, 0, KeyLeftShift, 1);
        platform.OnModifiers(14, 1, 0, 0, 0);
        platform.OnKey(15, 0, KeyA, 1);
        platform.OnKey(16, 0, KeyA, 0);
        platform.OnModifiers(17, 0, 0, 0, 0);
        platform.OnKey(18, 0, KeyEnter, 1);
        platform.ProcessPendingEvents();
        Assert.Equal(new ModifiersChangedEvent(Modifiers.Shift), inputs[0]);
        Assert.Equal(new Keystroke(Modifiers.Shift, "a", "A"), Assert.IsType<KeyDownEvent>(inputs[1]).Keystroke);
        Assert.Equal(new ModifiersChangedEvent(Modifiers.None), inputs[3]);
        Assert.Equal("enter", Assert.IsType<KeyDownEvent>(inputs[4]).Keystroke.Key);

        // Caps Lock locked (Lock is mod index 1): a modifiers change carrying it, as Rust's capslock_from_xkb.
        inputs.Clear();
        platform.OnModifiers(20, 0, 0, 2, 0);
        platform.ProcessPendingEvents();
        Assert.Equal(new ModifiersChangedEvent(Modifiers.None, new Capslock(true)), Assert.Single(inputs));
        Assert.True(window.Capslock.On);
        platform.OnModifiers(21, 0, 0, 0, 0);
        platform.ProcessPendingEvents();
        Assert.Equal(new ModifiersChangedEvent(Modifiers.None, new Capslock(false)), inputs[1]);

        platform.OnKeyboardLeave(19, window.Surface);
        platform.ProcessPendingEvents();
        Assert.False(active);
    }

    [Fact]
    public void EventsForUnknownSurfacesAreDropped()
    {
        using WaylandPlatform platform = Connect(weston);
        var (_, inputs) = Window(platform);
        platform.OnPointerEnter(1, 0x1234, 1, 1);
        platform.OnPointerButton(2, 0, BtnLeft, 1);
        platform.OnPointerFrame();
        platform.ProcessPendingEvents();
        Assert.Empty(inputs);
        Assert.Equal(2u, platform.LastInputSerial);
    }

    [Fact]
    public void CursorNamesCoverEveryStyle()
    {
        foreach (CursorStyle style in Enum.GetValues<CursorStyle>())
        {
            string[] names = WaylandPlatform.CursorNames(style);
            Assert.Equal(style == CursorStyle.None, names.Length == 0);
        }
    }
}
