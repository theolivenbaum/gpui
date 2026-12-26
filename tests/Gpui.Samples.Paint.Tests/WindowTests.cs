using Gpui.Samples;
using Gpui.Text;

namespace Gpui.Samples.Paint.Tests;

/// <summary>Drives the paint window headlessly: keys, mouse on the canvas, clipboard, text, zoom, resize, files.</summary>
public class WindowTests
{
    private sealed class BlockText : ITextRasterizer
    {
        public TextMask? Rasterize(string text, float fontSize)
        {
            int w = text.Length * 4;
            byte[] alpha = new byte[w * 6];
            alpha.AsSpan().Fill(255);
            return new TextMask(0, 2, w, 6, alpha);
        }

        public float LineHeight(float fontSize) => 10;
    }

    internal static (TestAppContext Cx, TestWindowHandle<PaintWindow> Window, PaintState State) Open(PaintState? state = null, bool realText = false,
        UiStyle style = UiStyle.MacOS, bool dark = false)
    {
        TestAppContext cx = realText ? new TestAppContext(0, new OpenTypeTextSystem(new HarfBuzz.Collection.FontCollection())) : new TestAppContext(0);
        cx.Update(app =>
        {
            SampleApp.Install(app);
            PaintKeys.Bind(app);
        });
        state ??= new PaintState(new Document(300, 200)) { TextRasterizer = realText ? null : new BlockText() };
        TestWindowHandle<PaintWindow> window = cx.OpenWindow((w, app) =>
        {
            Theme.Override(w, style, dark);
            Entity<PaintWindow> view = PaintWindow.Build(w, app, state);
            w.Focus(view.Read(app).FocusHandle);
            return view;
        }, new Size<Pixels>(Px(1100), Px(720)));
        cx.RunUntilParked();
        window.DrawIfDirty();
        return (cx, window, state);
    }

    internal static PaintWindow View(TestAppContext cx, TestWindowHandle<PaintWindow> window) => window.RootView.Read(cx.App);

    internal static void Drag(TestAppContext cx, TestWindowHandle<PaintWindow> window, Vector2 from, Vector2 to, MouseButton button = MouseButton.Left, Modifiers modifiers = Modifiers.None)
    {
        PaintWindow view = View(cx, window);
        Point<Pixels> start = view.WindowPoint(from), end = view.WindowPoint(to);
        window.SimulateMouseMove(start);
        window.SimulateInput(new MouseDownEvent(button, start, modifiers));
        for (int i = 1; i <= 4; i++)
        {
            Point<Pixels> p = new(start.X + ((end.X - start.X) * (i / 4f)), start.Y + ((end.Y - start.Y) * (i / 4f)));
            window.SimulateInput(new MouseMoveEvent(p, button, modifiers));
        }
        window.SimulateInput(new MouseUpEvent(button, end, modifiers));
        cx.RunUntilParked();
        window.DrawIfDirty();
    }

    [Fact]
    public void ShowsTheCanvasAsTilesFittedToTheWindow()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        Assert.True(View(cx, window).Renderer.TileCount > 0);
        Assert.True(window.Scene.PolychromeSprites.Count > 0);
        Assert.Equal(1, state.Viewport.Zoom);
        // Centered in the canvas area.
        Assert.True(state.Viewport.Offset.X > 100 && state.Viewport.Offset.Y > 100);
    }

    [Fact]
    public void DrawingOnTheCanvasRedrawsOnlyNearbyTiles()
    {
        PaintState state = new(new Document(1600, 1200));
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, _) = Open(state);
        cx.Update(app => window.RootView.Update(app, (v, c) => v.ZoomActual(c)));
        window.DrawIfDirty();
        int before = View(cx, window).Renderer.TilesRendered;
        int tiles = View(cx, window).Renderer.TileCount;
        Assert.True(tiles > 8);
        state.Primary = PaintColor.FromRgb(0xff0000);
        // A dot in the middle of one tile (the canvas shows at 1:1 here) redraws just that tile.
        float perTile = CanvasRenderer.TileSize / window.Window.ScaleFactor;
        Vector2 dot = new(perTile * 1.5f, perTile * 1.5f);
        Point<Pixels> at = View(cx, window).WindowPoint(dot);
        window.SimulateMouseMove(at);
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, at, Modifiers.None));
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, at, Modifiers.None));
        window.DrawIfDirty();
        Assert.NotEqual(0u, state.Document.Pixels[(int)dot.X, (int)dot.Y]);
        // Once for the press and once for the release, which finishes the stroke: the same single tile.
        Assert.InRange(View(cx, window).Renderer.TilesRendered - before, 1, 2);
        Assert.Equal(tiles, View(cx, window).Renderer.TileCount);
    }

    [Fact]
    public void ToolKeysStrokesAndUndo()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        window.SimulateKeystrokes("p");
        Assert.Equal(Tool.Pencil, state.Tool);
        window.SimulateKeystrokes("b");
        Assert.Equal(Tool.Brush, state.Tool);
        state.Edge = BrushTip.Hard;
        Drag(cx, window, new Vector2(20, 20), new Vector2(120, 20));
        Assert.Equal(state.Primary.Premultiplied, state.Document.Pixels[60, 20]);
        Assert.True(state.IsModified);
        window.SimulateKeystrokes("secondary-z");
        Assert.Equal(0u, state.Document.Pixels[60, 20]);
        window.SimulateKeystrokes("secondary-shift-z");
        Assert.Equal(state.Primary.Premultiplied, state.Document.Pixels[60, 20]);
        window.SimulateKeystrokes("]");
        Assert.Equal(PaintState.MaxStrokeWidth >= 14 ? 14 : PaintState.MaxStrokeWidth, state.Width);
        window.SimulateKeystrokes("x");
        Assert.Equal(PaintColor.White, state.Primary);
    }

    [Fact]
    public void TheRightButtonPaintsWithTheSecondaryColor()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        window.SimulateKeystrokes("p");
        state.Secondary = PaintColor.FromRgb(0x00ff00);
        Drag(cx, window, new Vector2(10.5f, 10.5f), new Vector2(30.5f, 10.5f), MouseButton.Right);
        Assert.Equal(state.Secondary.Premultiplied, state.Document.Pixels[20, 10]);
    }

    [Fact]
    public void SelectCopyPasteThroughTheClipboard()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        state.Document.Pixels.Fill(new PixelRect(0, 0, 10, 10), PaintColor.Black.Premultiplied);
        window.SimulateKeystrokes("m");
        Drag(cx, window, new Vector2(0, 0), new Vector2(9.5f, 9.5f));
        Assert.Equal(new PixelRect(0, 0, 10, 10), state.Selection?.Rect);
        window.SimulateKeystrokes("secondary-c");
        Assert.NotNull(cx.App.ReadClipboard(ClipboardKind.Standard)?.Image);
        window.SimulateKeystrokes("secondary-v");
        Assert.True(state.Selection!.IsFloating);
        Drag(cx, window, new Vector2(5, 5), new Vector2(105, 55));
        window.SimulateKeystrokes("enter");
        Assert.Null(state.Selection);
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[102, 52]);
        Assert.Equal(PaintColor.Black.Premultiplied, state.Document.Pixels[2, 2]);
        Assert.Equal("Paste", state.Document.History.UndoLabel);
    }

    [Fact]
    public void DeleteKeyClearsTheSelection()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        state.Document.Pixels.Fill(PaintColor.Black.Premultiplied);
        window.SimulateKeystrokes("secondary-a");
        Assert.Equal(state.Document.Bounds, state.Selection?.Rect);
        window.SimulateKeystrokes("backspace");
        Assert.All(state.Document.Pixels.Pixels, p => Assert.Equal(0u, p));
    }

    [Fact]
    public void TypingTextPlacesItOnTheCanvas()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        window.SimulateKeystrokes("t");
        Assert.Equal(Tool.Text, state.Tool);
        Drag(cx, window, new Vector2(50, 50), new Vector2(50, 50));
        Assert.NotNull(state.Text);
        window.SimulateInput("Hi");
        Assert.Equal("Hi", state.Text!.Text);
        Assert.Equal(state.Primary.Premultiplied, state.Document.Pixels[52, 48]);
        // Tool keys type into the field instead of switching tools.
        window.SimulateInput("b");
        Assert.Equal(Tool.Text, state.Tool);
        window.SimulateKeystrokes("enter");
        Assert.Null(state.Text);
        Assert.Equal("Text", state.Document.History.UndoLabel);
        window.SimulateKeystrokes("b");
        Assert.Equal(Tool.Brush, state.Tool);
    }

    [Fact]
    public void RealTextIsRasterizedWithInter()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open(realText: true);
        GpuiTextRasterizer rasterizer = new(cx.App.TextSystem);
        TextMask? mask = rasterizer.Rasterize("Paint", 32);
        Assert.NotNull(mask);
        Assert.InRange(mask.Value.Width, 60, 110);
        Assert.InRange(mask.Value.Height, 18, 40);
        Assert.Contains(mask.Value.Alpha, a => a == 255);
    }

    [Fact]
    public void ZoomShortcutsAndWheel()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        window.SimulateKeystrokes("secondary-=");
        Assert.Equal(1.5f, state.Viewport.Zoom);
        window.SimulateKeystrokes("secondary--");
        window.SimulateKeystrokes("secondary--");
        Assert.Equal(0.75f, state.Viewport.Zoom);
        window.SimulateKeystrokes("secondary-1");
        Assert.Equal(1, state.Viewport.Zoom);
        Point<Pixels> over = View(cx, window).WindowPoint(new Vector2(150, 100));
        // As in GPUI, the key presses above suppress hover until the pointer moves, and pinches need the canvas hovered.
        window.SimulateMouseMove(over);
        window.SimulateInput(new ScrollWheelEvent(over, ScrollDelta.FromLines(0, 1), ModifiersExtensions.Secondary));
        Assert.Equal(1.5f, state.Viewport.Zoom);
        window.SimulateInput(new PinchEvent(over, 1f, Modifiers.None, TouchPhase.Moved));
        Assert.Equal(3f, state.Viewport.Zoom, 3);
        window.DrawIfDirty();
        // The pixel grid shows from 800%.
        window.SimulateKeystrokes("secondary-0");
        Assert.True(state.Viewport.Zoom <= 1);
    }

    [Fact]
    public void DraggingTheCornerHandleResizesTheCanvas()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        Point<Pixels> corner = View(cx, window).WindowPoint(new Vector2(300, 200));
        Point<Pixels> handle = new(corner.X + Px(6), corner.Y + Px(6));
        window.SimulateMouseMove(handle);
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, handle, Modifiers.None));
        Point<Pixels> to = new(handle.X + Px(50), handle.Y + Px(-40));
        window.SimulateInput(new MouseMoveEvent(to, MouseButton.Left, Modifiers.None));
        Assert.NotNull(View(cx, window).ResizePreview);
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, to, Modifiers.None));
        Assert.InRange(state.Document.Width, 354, 358);
        Assert.InRange(state.Document.Height, 164, 168);
        Assert.Equal("Resize Canvas", state.Document.History.UndoLabel);
    }

    [Fact]
    public void TheSizePopoverResizesTheCanvas()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        cx.Update(app => window.Window.Let(w => window.RootView.Update(app, (v, c) => v.ToggleSizePopover(w, c))));
        window.DrawIfDirty();
        Assert.True(View(cx, window).SizePopoverOpen);
        window.SimulateKeystrokes("secondary-a");
        window.SimulateInput("640");
        window.SimulateKeystrokes("enter");
        Assert.Equal((640, 200), (state.Document.Width, state.Document.Height));
        Assert.False(View(cx, window).SizePopoverOpen);
    }

    [Fact]
    public void SaveWritesAPngThatOpensAgain()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        state.Document.Pixels.Fill(new PixelRect(0, 0, 50, 50), PaintColor.FromRgb(0x336699).Premultiplied);
        string path = Path.Combine(Path.GetTempPath(), $"paint-test-{Guid.NewGuid():N}.png");
        try
        {
            state.FilePath = path;
            window.SimulateKeystrokes("secondary-s");
            cx.RunUntilParked();
            Assert.True(File.Exists(path));
            Assert.False(state.IsModified);

            PaintState reopened = new();
            (TestAppContext cx2, TestWindowHandle<PaintWindow> window2, _) = Open(reopened);
            cx2.Update(app => window2.RootView.Update(app, (v, c) => _ = c.Spawn((weak, acx) => PaintWindow.LoadFile(weak, acx, path))));
            cx2.RunUntilParked();
            Assert.Equal((300, 200), (reopened.Document.Width, reopened.Document.Height));
            Assert.Equal(PaintColor.FromRgb(0x336699), PaintColor.FromPremultiplied(reopened.Document.Pixels[10, 10]));
            Assert.Equal("paint-test", reopened.DocumentName[..10]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheColorPickerEditsTheClickedWell()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        cx.Update(app => window.Window.Let(w => window.RootView.Update(app, (v, c) => v.OpenColorPicker(ColorSlot.Secondary, w, c))));
        window.DrawIfDirty();
        Assert.Equal(ColorSlot.Secondary, View(cx, window).PickerSlot);
        // Typing a hex value sets the color.
        cx.Update(app => window.Window.Focus(View(cx, window).HexField.Read(app).FocusHandle));
        window.SimulateKeystrokes("secondary-a");
        window.SimulateInput("#ff8800");
        Assert.Equal(PaintColor.FromRgb(0xff8800), state.Secondary);
        window.SimulateKeystrokes("enter");
        Assert.Null(View(cx, window).PickerSlot);
        Assert.Equal(PaintColor.FromRgb(0x1d1d1f), state.Primary);
    }

    [Theory]
    [InlineData(UiStyle.MacOS, false)]
    [InlineData(UiStyle.MacOS, true)]
    [InlineData(UiStyle.Windows11, false)]
    [InlineData(UiStyle.Windows11, true)]
    public void RendersInEveryStyleAndAppearance(UiStyle style, bool dark)
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open(style: style, dark: dark);
        Assert.True(window.Scene.Quads.Count > 0);
        Assert.True(View(cx, window).Renderer.TileCount > 0);
        // Icons: the ten tools and the commands around them.
        Assert.True(window.Scene.MonochromeSprites.Count > 20);
        // The menus, the size popover and the color picker open in both styles.
        cx.Update(app => window.Window.Let(w => window.RootView.Update(app, (v, c) => v.ToggleMenu(PaintMenu.Rotate, c))));
        window.DrawIfDirty();
        cx.Update(app => window.Window.Let(w => window.RootView.Update(app, (v, c) => v.ToggleSizePopover(w, c))));
        window.DrawIfDirty();
        Assert.Null(View(cx, window).OpenMenu);
        cx.Update(app => window.Window.Let(w => window.RootView.Update(app, (v, c) => v.OpenColorPicker(ColorSlot.Primary, w, c))));
        window.DrawIfDirty();
        Assert.Equal(ColorSlot.Primary, View(cx, window).PickerSlot);
        Assert.False(View(cx, window).SizePopoverOpen);
        _ = state;
    }

    [Fact]
    public void WindowsCaptionButtonsAreNotTheDragArea()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, _) = Open(style: UiStyle.Windows11);
        WindowControlArea? At(float x, float y) => window.Window.WindowControlAreaAt(new Point<Pixels>(Px(x), Px(y)));
        // The File menu button (after the 14 px inset and the 20 px icon) and the empty caption.
        Assert.Null(At(70, 24));
        Assert.Equal(WindowControlArea.Drag, At(700, 24));
        Assert.Equal(WindowControlArea.Close, At(1100 - 23, 16));
        window.SimulateClick(new Point<Pixels>(Px(70), Px(24)));
        Assert.Equal(PaintMenu.File, View(cx, window).OpenMenu);
    }
}

internal static class Let_
{
    public static void Let<T>(this T value, Action<T> action) => action(value);
}
