using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// The real input and clipboard paths: Weston's X11 backend inside Xvfb provides a wl_seat; xdotool
/// injects X input that Weston forwards as wl_pointer/wl_keyboard events, and wl-clipboard is the
/// other side of the selection.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandSeatTests(SeatWeston weston) : IClassFixture<SeatWeston>
{
    private static void Require(string tool)
    {
        if (WestonFixture.FindOnPath(tool) is null)
        {
            Assert.Skip($"{tool} is not installed.");
        }
    }

    /// <summary>Opens a window and runs until it has presented and holds keyboard focus.</summary>
    private static WaylandWindow FocusedWindow(WaylandPlatform platform)
    {
        WaylandWindow window = OpenRawWindow(platform);
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = _ => window.Draw(scene);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0 && window.IsActive);
        return window;
    }

    [Fact]
    public void BindsTheSeatWithPointerKeyboardAndDataDevice()
    {
        using WaylandPlatform platform = Connect(weston);
        Assert.NotEqual(0, platform.Seat);
        Assert.True(platform.HasPointer);
        Assert.True(platform.HasKeyboard);
        Assert.NotEqual(0, platform.DataDevice);
        Assert.True(platform.Keyboard.HasKeymap);
    }

    [Fact]
    public void InputRegionLetsClicksOutsideItThrough()
    {
        Require("xdotool");
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = FocusedWindow(platform);
        var downs = new List<MouseDownEvent>();
        window.Callbacks.Input = input =>
        {
            if (input is MouseDownEvent down)
            {
                downs.Add(down);
            }
            return new DispatchEventResult(true, false);
        };
        window.SetInputRegion([new Bounds<Pixels>(new Point<Pixels>(0, 0), new Size<Pixels>(100, 100))]);
        // Outside the region the press reaches no one; inside it reaches the window.
        var (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousemove", "300", "300", "click", "1", "mousemove", "50", "60", "click", "1"]));
        Assert.True(exit == 0, output);
        RunUntil(platform, () => downs.Count >= 1);
        platform.Roundtrip();
        platform.ProcessPendingEvents();
        Assert.Equal([new Point<Pixels>(50, 60)], downs.Select(d => d.Position));

        window.SetInputRegion(null);
        (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousemove", "300", "300", "click", "1"]));
        Assert.True(exit == 0, output);
        RunUntil(platform, () => downs.Count >= 2);
        Assert.Equal(new Point<Pixels>(300, 300), downs[^1].Position);
    }

    [Fact]
    public void CursorThemeAndSizeFromThePortalReloadTheCursor()
    {
        Require("xdotool");
        if (!Directory.Exists("/usr/share/icons/Adwaita/cursors"))
        {
            Assert.Skip("The Adwaita cursor theme is not installed.");
        }
        using WaylandPlatform platform = Connect(weston);
        Assert.SkipWhen(platform.CursorShapeManager != 0, "The compositor draws cursors itself (cursor-shape-v1).");
        WaylandWindow window = FocusedWindow(platform);
        var (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousemove", "40", "40"]));
        Assert.True(exit == 0, output);
        RunUntil(platform, () => window.IsHovered);
        // What the portal's cursor-theme and cursor-size settings do.
        platform.SetCursorTheme("Adwaita");
        platform.SetCursorSize(48);
        Assert.Equal(("Adwaita", 48), platform.CursorThemeSettings);
        Assert.Equal((48u, 48u), platform.LastCursorImageSize);
        platform.SetCursorSize(24);
        Assert.Equal((24u, 24u), platform.LastCursorImageSize);
    }

    [Fact]
    public void ClipboardWriteIsReadableByOtherClients()
    {
        Require("wl-paste");
        using WaylandPlatform platform = Connect(weston);
        FocusedWindow(platform);
        const string text = "héllo from GPUI on Wayland ✓";
        platform.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(text));
        Assert.True(platform.Clipboard.OwnsSelection);
        // Our own selection reads back without a round trip.
        Assert.Equal(text, platform.ReadClipboard(ClipboardKind.Standard)?.Text);

        var (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("wl-paste", ["--no-newline"]));
        Assert.Equal(0, exit);
        Assert.Equal(text, output);
    }

    [Fact]
    public void ClipboardReadsOtherClientsSelection()
    {
        Require("wl-copy");
        using WaylandPlatform platform = Connect(weston);
        FocusedWindow(platform);
        const string text = "copied by wl-copy — ünïcode";
        // wl-copy forks a server that outlives the command; detach its stdio so the command can finish.
        var (exit, _) = RunUntilCompleted(platform, () => weston.RunToolAsync("sh", ["-c", "wl-copy \"$0\" >/dev/null 2>&1 </dev/null", text]));
        Assert.Equal(0, exit);
        // Another test's wl-copy may still offer something else until this one's selection arrives.
        RunUntil(platform, () => !platform.Clipboard.OwnsSelection && platform.Clipboard.SelectionMimeTypes.Contains("text/plain;charset=utf-8"));
        // wl-copy may replace its selection right after setting it; reading must use the newest offer.
        Assert.Equal(text, platform.ReadClipboard(ClipboardKind.Standard)?.Text);
    }

    /// <summary>PNG-signed bytes with NULs and high bytes: the clipboard moves them untouched.</summary>
    private static byte[] ImageBytes(int length)
    {
        byte[] bytes = new byte[length];
        new Random(7).NextBytes(bytes);
        "\x89PNG\r\n\x1a\n"u8.ToArray().CopyTo(bytes, 0);
        bytes[9] = 0;
        return bytes;
    }

    // Rust's Clipboard::mime_types/send: an image is offered under its own MIME type, alone when the item has no text.
    [Fact]
    public void ClipboardImagesAreReadableByOtherClients()
    {
        Require("wl-paste");
        using WaylandPlatform platform = Connect(weston);
        FocusedWindow(platform);
        byte[] png = ImageBytes(200_000);
        platform.WriteClipboard(ClipboardKind.Standard, ClipboardItem.FromImage(new Image(ImageFormat.Png, png)));
        var (exit, types) = RunUntilCompleted(platform, () => weston.RunToolAsync("wl-paste", ["--list-types"]));
        Assert.Equal(0, exit);
        Assert.Equal(["image/png"], types.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        string file = Path.GetTempFileName();
        try
        {
            (exit, string output) = RunUntilCompleted(platform, () => weston.RunToolAsync("sh", ["-c", "wl-paste --type image/png > \"$0\"", file]));
            Assert.True(exit == 0, output);
            Assert.Equal(png, File.ReadAllBytes(file));
        }
        finally
        {
            File.Delete(file);
        }
        Assert.Equal(png, platform.ReadClipboard(ClipboardKind.Standard)?.Image?.Bytes);
    }

    // Rust's read_text().or_else(read_image): with no text offered, the best-ranked image is read.
    [Fact]
    public void OtherClientsClipboardImagesAreRead()
    {
        Require("wl-copy");
        using WaylandPlatform platform = Connect(weston);
        FocusedWindow(platform);
        byte[] png = ImageBytes(300_000);
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, png);
            var (exit, _) = RunUntilCompleted(platform, () => weston.RunToolAsync("sh", ["-c", "wl-copy --type image/png < \"$0\" >/dev/null 2>&1", file]));
            Assert.Equal(0, exit);
            RunUntil(platform, () => !platform.Clipboard.OwnsSelection && platform.Clipboard.SelectionMimeTypes.Contains("image/png"));
            ClipboardItem? item = platform.ReadClipboard(ClipboardKind.Standard);
            Assert.Equal(ImageFormat.Png, item?.Image?.Format);
            Assert.Equal(png, item?.Image?.Bytes);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void InjectedPointerAndKeyboardInputReachTheView()
    {
        Require("xdotool");
        using WaylandPlatform platform = Connect(weston);
        var app = new App(platform);
        ProbeView? view = null;
        RunUntil(platform,
            () => platform.Windows.FirstOrDefault() is { CommittedFrames: > 0, IsActive: true },
            () => app.Updating(() => app.OpenWindow(new WindowOptions(), (w, a) =>
            {
                Entity<ProbeView> entity = a.New(() => view = new ProbeView());
                // Keys go to the focused element's dispatch path.
                w.Focus(view!.Focus);
                return entity;
            })));
        Assert.NotNull(view);

        // Weston's X11 output window sits at the Xvfb origin and the kiosk shell puts our toplevel at
        // the output origin, so X screen coordinates are surface coordinates.
        WaylandWindow window = Assert.Single(platform.Windows);
        var (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousemove", "25", "35"]));
        Assert.True(exit == 0, $"xdotool on DISPLAY={weston.XDisplay} failed: {output}");
        // Weston assigns pointer focus after the move is processed; clicking before wl_pointer.enter
        // would go nowhere.
        RunUntil(platform, () => window.IsHovered);
        (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool",
            ["click", "1", "key", "a", "key", "shift+b", "click", "5"]));
        Assert.True(exit == 0, $"xdotool on DISPLAY={weston.XDisplay} failed: {output}");
        RunUntil(platform, () => view.MouseDowns.Count >= 1 && view.KeyDowns.Count >= 2 && view.Scrolls.Count >= 1,
            describe: () => $"downs [{string.Join(", ", view.MouseDowns)}] keys [{string.Join(", ", view.KeyDowns)}] scrolls [{string.Join(", ", view.Scrolls)}]");

        MouseDownEvent click = view.MouseDowns[0];
        Assert.Equal(MouseButton.Left, click.Button);
        Assert.Equal(new Point<Pixels>(25, 35), click.Position);
        Assert.Equal(new Keystroke(Modifiers.None, "a", "a"), view.KeyDowns[0].Keystroke);
        Assert.Equal(new Keystroke(Modifiers.Shift, "b", "B"), view.KeyDowns[1].Keystroke);
        Assert.Equal(ScrollDelta.FromLines(0, -3), view.Scrolls[0].Delta);
    }

    [Fact]
    public void WindowMoveResizeAndMenuRequestsAreAcceptedByTheCompositor()
    {
        Require("xdotool");
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = FocusedWindow(platform);
        var (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousemove", "20", "20"]));
        Assert.True(exit == 0, output);
        RunUntil(platform, () => window.IsHovered);
        (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousedown", "1"]));
        Assert.True(exit == 0, output);
        RunUntil(platform, () => platform.LastInputSerial != 0);

        // Each request carries the seat and the press's serial; a malformed one is a protocol error
        // that kills the connection at the next roundtrip.
        window.StartWindowMove();
        window.StartWindowResize(ResizeEdge.BottomRight);
        window.ShowWindowMenu(new Point<Pixels>(10, 10));
        platform.Roundtrip();
        _ = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mouseup", "1"]));
        platform.Roundtrip();
        // Weston 13 has no xdg-decoration, so the app draws its own decorations.
        Assert.Equal(platform.DecorationManager == 0 ? WindowDecorations.Client : WindowDecorations.Server, window.Decorations.Kind);
    }

    [Fact]
    public void DroppedFilesArriveAsFileDropEvents()
    {
        Require("xdotool");
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = FocusedWindow(platform);
        var drops = new List<FileDropEvent>();
        window.Callbacks.Input = input =>
        {
            if (input is FileDropEvent drop)
            {
                drops.Add(drop);
            }
            return new DispatchEventResult(true, false);
        };
        var (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousemove", "30", "40"]));
        Assert.True(exit == 0, output);
        RunUntil(platform, () => window.IsHovered);
        (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousedown", "1"]));
        Assert.True(exit == 0, output);
        RunUntil(platform, () => platform.LastPointerPressSerial is not null);

        // The kiosk shell shows one toplevel, so the drag comes from this window itself (the outgoing
        // path, Rust's start_external_drag); Weston gives the drag to the surface under the pointer.
        string[] paths = ["/tmp/gpui drop/a file.txt", "/tmp/ünï.rs"];
        Assert.True(window.CanStartExternalDrag);
        Assert.True(window.StartExternalDrag(new ExternalDragPayload.Files(new FileDragPaths(paths.Select(p => (p, false))))));
        RunUntil(platform, () => drops.Count >= 1, describe: () => $"offer {platform.Clipboard.DragOffer}\n{weston.ReadLog()}");
        Assert.Equal(FileDropPhase.Entered, drops[0].Phase);
        Assert.Equal(paths, drops[0].Paths);
        Assert.Equal(new Point<Pixels>(30, 40), drops[0].Position);

        _ = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousemove", "60", "70"]));
        RunUntil(platform, () => drops.Any(d => d.Phase == FileDropPhase.Pending));
        Assert.Equal(new Point<Pixels>(60, 70), drops.First(d => d.Phase == FileDropPhase.Pending).Position);

        _ = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mouseup", "1"]));
        RunUntil(platform, () => drops.Any(d => d.Phase == FileDropPhase.Submit), describe: () => string.Join(", ", drops.Select(d => d.Phase)));
        FileDropEvent submit = drops.First(d => d.Phase == FileDropPhase.Submit);
        Assert.Equal(paths, submit.Paths);
        Assert.Equal(new Point<Pixels>(60, 70), submit.Position);
        Assert.Equal(0, platform.Clipboard.DragOffer);
        // The source hears the drop was finished, goes away, and the window hears the native drag ended.
        RunUntil(platform, () => !platform.Clipboard.IsDragging && drops[^1].Phase == FileDropPhase.Ended,
            describe: () => string.Join(", ", drops.Select(d => d.Phase)));
    }

    private sealed class DropTargetView : IRender<DropTargetView>
    {
        public readonly List<string> Dropped = [];

        public IIntoElement Render(Window window, Context<DropTargetView> cx) =>
            Elements.Div().SizeFull().Child(Elements.Div().Size(Units.Px(150)).OnDrop<ExternalPaths>((paths, _, _) => Dropped.AddRange(paths.Paths)));
    }

    [Fact]
    public void DroppedFilesReachAnElementsDropListener()
    {
        Require("xdotool");
        using WaylandPlatform platform = Connect(weston);
        var app = new App(platform);
        DropTargetView? view = null;
        RunUntil(platform,
            () => platform.Windows.FirstOrDefault() is { CommittedFrames: > 0, IsActive: true },
            () => app.Updating(() => app.OpenWindow(new WindowOptions(), (_, a) => a.New(() => view = new DropTargetView()))));
        WaylandWindow window = Assert.Single(platform.Windows);
        _ = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousemove", "30", "40"]));
        RunUntil(platform, () => window.IsHovered);
        _ = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousedown", "1"]));
        RunUntil(platform, () => platform.LastPointerPressSerial is not null);
        // A native drag the app didn't start (the kiosk shell has no other client to drag from): to the app it is
        // files coming from outside, an ExternalPaths drag.
        Assert.True(window.StartExternalDrag(new ExternalDragPayload.Files(new FileDragPaths([("/tmp/clip.mp4", false)]))));
        RunUntil(platform, () => app.ActiveDragValue<ExternalPaths>() is not null, describe: () => weston.ReadLog());
        _ = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mousemove", "60", "70"]));
        _ = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["mouseup", "1"]));
        RunUntil(platform, () => view!.Dropped.Count > 0);
        Assert.Equal(["/tmp/clip.mp4"], view!.Dropped);
        RunUntil(platform, () => !platform.Clipboard.IsDragging && !app.HasActiveDrag);
    }
}
