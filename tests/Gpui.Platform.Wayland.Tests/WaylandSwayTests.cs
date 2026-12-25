using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// Protocols Weston 13 doesn't have, against a real wlroots compositor (headless Sway): primary
/// selection, xdg-activation, text-input-v3 (with a test input method on input-method-v2),
/// xdg-decoration and cursor-shape-v1. <see cref="SeatClient"/> provides the keyboard, pointer and
/// input method.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandSwayTests(SwayFixture sway) : IClassFixture<SwayFixture>
{
    private const uint KeyA = 30, KeyE = 18, KeyApostrophe = 40;

    private static void Require(string tool)
    {
        if (CompositorFixture.FindOnPath(tool) is null)
        {
            Assert.Skip($"{tool} is not installed.");
        }
    }

    private WaylandWindow PresentedWindow(WaylandPlatform platform, WindowOptions? options = null)
    {
        WaylandWindow window = OpenRawWindow(platform, options: options);
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = _ => window.Draw(scene);
        window.Callbacks.Input = _ => new DispatchEventResult(true, false);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0, describe: sway.ReadLog);
        return window;
    }

    /// <summary>Runs <paramref name="work"/> on the seat client while the platform keeps dispatching.</summary>
    private static void OnSeat(WaylandPlatform platform, Action work) =>
        RunUntilCompleted(platform, () => Task.Run(() =>
        {
            work();
            return true;
        }));

    private static SeatClient Seat(SwayFixture sway, WaylandPlatform platform)
    {
        SeatClient? seat = null;
        OnSeat(platform, () => seat = new SeatClient(sway));
        return seat!;
    }

    [Fact]
    public void BindsTheProtocolsWestonLacks()
    {
        using WaylandPlatform platform = Connect(sway);
        Assert.NotEqual(0, platform.Seat);
        Assert.NotEqual(0, platform.PrimarySelectionDeviceManager);
        Assert.NotEqual(0, platform.PrimarySelectionDevice);
        Assert.NotEqual(0, platform.Activation);
        Assert.NotEqual(0, platform.TextInputManager);
        Assert.NotEqual(0, platform.CursorShapeManager);
        Assert.NotEqual(0, platform.DecorationManager);
        Assert.NotEqual(0, platform.FractionalScaleManager);
        Assert.NotEqual(0, platform.Viewporter);
    }

    [Fact]
    public void BackgroundAppearanceChangesTheOpaqueRegionAndBufferFormat()
    {
        using WaylandPlatform platform = Connect(sway);
        WaylandWindow window = PresentedWindow(platform);
        Assert.True(window.HasOpaqueRegion);
        int frames = window.CommittedFrames;
        window.SetBackgroundAppearance(WindowBackgroundAppearance.Transparent);
        Assert.Equal(WindowBackgroundAppearance.Transparent, window.BackgroundAppearance);
        RunUntil(platform, () => window.CommittedFrames > frames, describe: sway.ReadLog);
        Assert.False(window.HasOpaqueRegion);
        Assert.Equal(ShmFormat.Argb8888, window.LastCommittedBuffer!.Format);
        frames = window.CommittedFrames;
        window.SetBackgroundAppearance(WindowBackgroundAppearance.Opaque);
        RunUntil(platform, () => window.CommittedFrames > frames, describe: sway.ReadLog);
        Assert.True(window.HasOpaqueRegion);
        Assert.Equal(ShmFormat.Xrgb8888, window.LastCommittedBuffer!.Format);
    }

    [Fact]
    public void EnteringAnOutputReportsTheWindowsDisplay()
    {
        using WaylandPlatform platform = Connect(sway);
        WaylandWindow window = OpenRawWindow(platform);
        int changes = 0;
        window.Callbacks.DisplayChanged = () => changes++;
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = _ => window.Draw(scene);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0 && changes > 0, describe: sway.ReadLog);
        Assert.Equal(1, changes);
        Assert.Contains(platform.Outputs, o => o.ProxyHandle == window.DisplayOutput);
        Assert.Equal(WindowVisibility.Visible, window.Visibility);
    }

    [Fact]
    public void PrimarySelectionWriteIsReadableByOtherClients()
    {
        Require("wl-paste");
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        OnSeat(platform, () => seat.AddKeyboard());
        WaylandWindow window = PresentedWindow(platform);
        RunUntil(platform, () => window.IsActive, describe: sway.ReadLog);
        // set_selection needs the serial of a recent press.
        OnSeat(platform, () => seat.Tap(KeyA));
        RunUntil(platform, () => platform.SelectionSerial != 0);

        const string primary = "primary from GPUI ✓", clipboard = "clipboard from GPUI";
        platform.WriteClipboard(ClipboardKind.Primary, new ClipboardItem(primary));
        platform.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(clipboard));
        Assert.True(platform.Clipboard.OwnsPrimary);
        Assert.Equal(primary, platform.ReadClipboard(ClipboardKind.Primary)?.Text);

        var (exit, output) = RunUntilCompleted(platform, () => sway.RunToolAsync("wl-paste", ["--primary", "--no-newline"]));
        Assert.True(exit == 0, output);
        Assert.Equal(primary, output);
        (exit, output) = RunUntilCompleted(platform, () => sway.RunToolAsync("wl-paste", ["--no-newline"]));
        Assert.Equal(clipboard, output);
    }

    [Fact]
    public void PrimarySelectionReadsOtherClientsSelection()
    {
        Require("wl-copy");
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        OnSeat(platform, () => seat.AddKeyboard());
        WaylandWindow window = PresentedWindow(platform);
        RunUntil(platform, () => window.IsActive, describe: sway.ReadLog);

        const string text = "selected by wl-copy — ünïcode";
        var (exit, _) = RunUntilCompleted(platform, () => sway.RunToolAsync("sh", ["-c", "wl-copy --primary \"$0\" >/dev/null 2>&1 </dev/null", text]));
        Assert.Equal(0, exit);
        RunUntil(platform, () => !platform.Clipboard.OwnsPrimary && platform.Clipboard.PrimaryMimeTypes.Count > 0, describe: sway.ReadLog);
        Assert.Contains("text/plain;charset=utf-8", platform.Clipboard.PrimaryMimeTypes);
        Assert.Equal(text, platform.ReadClipboard(ClipboardKind.Primary)?.Text);
    }

    [Fact]
    public void ActivateTakesFocusWithATokenFromTheLatestPress()
    {
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        OnSeat(platform, () => seat.AddKeyboard());
        WaylandWindow first = PresentedWindow(platform, new WindowOptions { AppId = "dev.gpui.test" });
        WaylandWindow second = PresentedWindow(platform);
        // Sway focuses the newest window.
        RunUntil(platform, () => second.IsActive && !first.IsActive, describe: sway.ReadLog);
        OnSeat(platform, () => seat.Tap(KeyA));
        RunUntil(platform, () => platform.ActivationContext is not null);

        first.Activate();
        Assert.Equal(1, first.PendingActivationTokens);
        RunUntil(platform, () => first.IsActive && !second.IsActive, describe: sway.ReadLog);
        Assert.Equal(0, first.PendingActivationTokens);
        Assert.Equal(1, first.ActivationRequests);
    }

    // Rust's request_attention: a token without the press's serial, so the compositor marks the window rather than
    // focusing it; nothing at all for the active window.
    [Fact]
    public void RequestAttentionAsksForATokenWithoutThePressesSerial()
    {
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        OnSeat(platform, () => seat.AddKeyboard());
        WaylandWindow first = PresentedWindow(platform, new WindowOptions { AppId = "dev.gpui.test" });
        WaylandWindow second = PresentedWindow(platform);
        RunUntil(platform, () => second.IsActive && !first.IsActive, describe: sway.ReadLog);
        OnSeat(platform, () => seat.Tap(KeyA));
        RunUntil(platform, () => platform.ActivationContext is not null);

        second.RequestAttention();
        Assert.Equal(0, second.PendingActivationTokens);

        first.RequestAttention();
        Assert.Equal(1, first.PendingActivationTokens);
        Assert.False(first.LastActivationTokenHadSerial);
        RunUntil(platform, () => first.ActivationRequests == 1, describe: sway.ReadLog);
        // Sway marks the window urgent instead of focusing it: two roundtrips later, focus hasn't moved.
        platform.Roundtrip();
        platform.Roundtrip();
        Assert.True(second.IsActive);
        Assert.False(first.IsActive);
    }

    // Rust's open_uri/reveal_path: after a press, an activation token for it is asked for and handed to the opener;
    // with no press, the URL opens at once without one.
    [Fact]
    public void OpeningAUrlAfterAPressHandsTheOpenerAnActivationToken()
    {
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        OnSeat(platform, () => seat.AddKeyboard());
        WaylandWindow window = PresentedWindow(platform);
        RunUntil(platform, () => window.IsActive, describe: sway.ReadLog);
        // No real opener runs; the portal isn't reachable from the test either.
        platform.OpenCommands = ["true"];
        platform.OpenUrl("gpui-test-scheme:none");
        Assert.Equal([null], platform.LaunchTokens);

        OnSeat(platform, () => seat.Tap(KeyA));
        RunUntil(platform, () => platform.ActivationContext is not null);
        platform.RevealPath("/nonexistent/gpui-test-path");
        RunUntil(platform, () => platform.LaunchTokens.Count == 2, describe: sway.ReadLog);
        Assert.False(string.IsNullOrEmpty(platform.LaunchTokens[1]));
    }

    [Fact]
    public void ImeComposesIntoTheInputHandlerAndTracksTheCaret()
    {
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        OnSeat(platform, () =>
        {
            seat.AddKeyboard();
            seat.AddInputMethod();
        });
        WaylandWindow window = PresentedWindow(platform);
        var handler = new RecordingInputHandler();
        window.SetInputHandler(handler);
        RunUntil(platform, () => platform.ImeEnabled, describe: () => $"text input {platform.TextInputProxy}, entered {platform.TextInputSurface}\n{sway.ReadLog()}");
        Assert.Equal(handler.CaretBounds, platform.LastImeRectangle);
        OnSeat(platform, () => Assert.True(seat.WaitFor(s => s.Active), "the input method was not activated"));

        // Pre-edit: "かな" with the cursor after it (byte offsets 6..6 → UTF-16 2..2).
        OnSeat(platform, () => seat.Preedit("かな", 6, 6));
        RunUntil(platform, () => handler.Calls.Count > 0);
        Assert.Equal("mark \"かな\" sel 2..2", handler.Calls[0]);
        Assert.Equal("かな", handler.Text);

        // The caret moved: the next frame sends a new cursor rectangle.
        handler.CaretBounds = new Bounds<Pixels>(new Point<Pixels>(70, 20), new Size<Pixels>(2, 16));
        window.RequestFrame();
        RunUntil(platform, () => platform.LastImeRectangle == handler.CaretBounds);

        // Commit replaces the marked text.
        OnSeat(platform, () => seat.CommitString("仮名"));
        RunUntil(platform, () => handler.Text == "仮名", describe: () => string.Join("; ", handler.Calls));
        Assert.Contains("replace none \"仮名\"", handler.Calls);
        Assert.Null(handler.Marked);

        // One ASCII character arrives as a key press, so bindings see it; unhandled, it is typed.
        OnSeat(platform, () => seat.CommitString("x"));
        RunUntil(platform, () => handler.Text == "仮名x", describe: () => string.Join("; ", handler.Calls));

        // No input handler: the text input is disabled and the input method deactivated.
        window.SetInputHandler(null);
        Assert.False(platform.ImeEnabled);
        OnSeat(platform, () => Assert.True(seat.WaitFor(s => !s.Active), "the input method stayed active"));
    }

    [Fact]
    public void SurroundingTextReachesTheInputMethodWhichCanDeleteAroundTheCursor()
    {
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        OnSeat(platform, () =>
        {
            seat.AddKeyboard();
            seat.AddInputMethod();
        });
        WaylandWindow window = PresentedWindow(platform);
        var handler = new RecordingInputHandler { Text = "héllo wörld", Caret = 11 };
        window.SetInputHandler(handler);
        RunUntil(platform, () => platform.ImeEnabled, describe: sway.ReadLog);
        // Offsets are UTF-8 bytes: "héllo wörld" is 13 bytes.
        Assert.Equal(("héllo wörld", 13, 13), platform.LastSurroundingText);
        OnSeat(platform, () => Assert.True(seat.WaitFor(s => s.Active && s.Surrounding is not null), "no surrounding text arrived"));
        Assert.Equal(("héllo wörld", 13u, 13u), seat.Surrounding);

        // "wörld" is 6 bytes before the cursor: the input method replaces it.
        OnSeat(platform, () => seat.DeleteSurroundingAndCommit(6, 0, "there"));
        RunUntil(platform, () => handler.Text == "héllo there", describe: () => handler.Text + " / " + string.Join("; ", handler.Calls));
        Assert.Contains("replace 6..11 \"\"", handler.Calls);

        // After the change the next frame sends the new surrounding text.
        window.RequestFrame();
        RunUntil(platform, () => platform.LastSurroundingText == ("héllo there", 12, 12), describe: () => $"{platform.LastSurroundingText} enabled {platform.ImeEnabled} caret {handler.Caret}");
        OnSeat(platform, () => Assert.True(seat.WaitFor(s => s.Surrounding == ("héllo there", 12u, 12u)), "the update didn't arrive"));

        // Text after the cursor: with the caret at the start, "héllo" (6 bytes) goes and "Hi" is typed there.
        handler.Caret = 0;
        window.RequestFrame();
        RunUntil(platform, () => platform.LastSurroundingText == ("héllo there", 0, 0));
        OnSeat(platform, () => Assert.True(seat.WaitFor(s => s.Surrounding == ("héllo there", 0u, 0u)), "the moved caret didn't arrive"));
        OnSeat(platform, () => seat.DeleteSurroundingAndCommit(0, 6, "Hi"));
        RunUntil(platform, () => handler.Text == "Hi there", describe: () => handler.Text + " / " + string.Join("; ", handler.Calls));
        Assert.Equal(2, handler.Caret);
    }

    [Fact]
    public void DeadKeysComposeThroughTheInputHandler()
    {
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        OnSeat(platform, () => seat.AddKeyboard("us", "intl"));
        WaylandWindow window = PresentedWindow(platform);
        var handler = new RecordingInputHandler();
        window.SetInputHandler(handler);
        RunUntil(platform, () => window.IsActive && platform.Keyboard.HasKeymap);
        if (!platform.Keyboard.HasCompose)
        {
            Assert.Skip("No Compose table for this locale.");
        }
        Assert.Equal("English (US, intl., with dead keys)", platform.KeyboardLayout.Name);

        OnSeat(platform, () => seat.Tap(KeyApostrophe, KeyE));
        RunUntil(platform, () => handler.Text == "é", describe: () => string.Join("; ", handler.Calls));
        Assert.Equal(["mark \"´\" sel none", "replace none \"é\""], handler.Calls);
    }

    [Fact]
    public void ServerSideDecorationsAreNegotiated()
    {
        using WaylandPlatform platform = Connect(sway);
        // Sway draws borders on tiled windows whatever the client asks; floating ones get their choice.
        WaylandWindow window = PresentedWindow(platform, new WindowOptions { WindowDecorations = WindowDecorations.Server, AppId = "floating" });
        RunUntil(platform, () => window.ServerSideDecorations, describe: sway.ReadLog);
        Assert.Equal(Decorations.Server, window.Decorations);

        window.RequestDecorations(WindowDecorations.Client);
        RunUntil(platform, () => !window.ServerSideDecorations, describe: sway.ReadLog);
        Assert.Equal(WindowDecorations.Client, window.Decorations.Kind);
    }

    [Fact]
    public void KeyboardLayoutSwitchesNotifyGpui()
    {
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        int notified = 0;
        platform.OnKeyboardLayoutChange(() => notified++);
        OnSeat(platform, () => seat.AddKeyboard("us,de"));
        WaylandWindow window = PresentedWindow(platform);
        RunUntil(platform, () => window.IsActive && platform.Keyboard.HasKeymap, describe: sway.ReadLog);
        Assert.Contains("English", platform.KeyboardLayout.Name, StringComparison.Ordinal);
        // The first keymap only makes the layout known.
        Assert.Equal(0, notified);
        // Locking the second group switches to German.
        OnSeat(platform, () => seat.SetModifiers(0, 0, 0, 1));
        RunUntil(platform, () => notified == 1, describe: () => platform.KeyboardLayout.Name);
        Assert.Contains("German", platform.KeyboardLayout.Name, StringComparison.Ordinal);
        // Modifiers alone don't count.
        OnSeat(platform, () => seat.SetModifiers(1, 0, 0, 1));
        platform.Roundtrip();
        platform.ProcessPendingEvents();
        Assert.Equal(1, notified);
    }

    [Fact]
    public void ToplevelsAreExportedForPortalDialogs()
    {
        using WaylandPlatform platform = Connect(sway);
        Assert.SkipWhen(platform.XdgExporter == 0, "This compositor has no zxdg_exporter_v2.");
        WaylandWindow window = PresentedWindow(platform);
        RunUntil(platform, () => window.ExportedHandle is not null, describe: sway.ReadLog);
        Assert.NotEmpty(window.ExportedHandle!);
        // FileChooser/OpenURI get "wayland:<handle>" as their parent_window.
        Assert.Equal("wayland:" + window.ExportedHandle, platform.PortalParentWindow);
        window.Dispose();
        platform.Roundtrip();
    }

    [Fact]
    public void PinchGesturesBecomePinchEventsWithScaleDeltas()
    {
        using WaylandPlatform platform = Connect(sway);
        Assert.SkipWhen(platform.PointerGestures == 0, "This compositor has no zwp_pointer_gestures_v1.");
        using SeatClient seat = Seat(sway, platform);
        var pinches = new List<PinchEvent>();
        WaylandWindow window = PresentedWindow(platform);
        window.Callbacks.Input = input =>
        {
            if (input is PinchEvent pinch)
            {
                pinches.Add(pinch);
            }
            return new DispatchEventResult(true, false);
        };
        OnSeat(platform, () => seat.AddPointer(100, 100, SwayFixture.OutputWidth, SwayFixture.OutputHeight));
        RunUntil(platform, () => platform.HasPointer && platform.PinchGesture != 0, describe: sway.ReadLog);
        // A virtual pointer can't pinch: feed the decoded events the listener produces.
        platform.OnPointerEnter(0, window.Surface, 30, 40);
        platform.OnPinch(TouchPhase.Started, 1);
        platform.OnPinch(TouchPhase.Moved, 1.25);
        platform.OnPinch(TouchPhase.Moved, 1.5);
        platform.OnPinch(TouchPhase.Ended, 1);
        platform.ProcessPendingEvents();
        Assert.Equal([TouchPhase.Started, TouchPhase.Moved, TouchPhase.Moved, TouchPhase.Ended], pinches.Select(p => p.Phase));
        Assert.Equal([0f, 0.25f, 0.25f, 0f], pinches.Select(p => p.Delta));
        Assert.Equal(new Point<Pixels>(30, 40), pinches[0].Position);
        platform.Roundtrip();
    }

    [Fact]
    public void SystemBellRingsWhenTheCompositorHasOne()
    {
        using WaylandPlatform platform = Connect(sway);
        WaylandWindow window = PresentedWindow(platform);
        window.PlaySystemBell();
        Assert.Equal(platform.SystemBell != 0 ? 1 : 0, window.BellsRung);
        platform.Roundtrip();
    }

    [Fact]
    public void CursorShapesGoThroughTheCursorShapeProtocol()
    {
        using WaylandPlatform platform = Connect(sway);
        using SeatClient seat = Seat(sway, platform);
        WaylandWindow window = PresentedWindow(platform);
        OnSeat(platform, () => seat.AddPointer(100, 100, SwayFixture.OutputWidth, SwayFixture.OutputHeight));
        RunUntil(platform, () => platform.HasPointer && platform.CursorShapeDevice != 0, describe: sway.ReadLog);
        // Headless Sway doesn't route the virtual pointer's motion to clients, so enter by hand: the
        // compositor ignores set_shape from an unfocused client but rejects unknown shapes with a
        // protocol error, which checks every mapped value.
        platform.OnPointerEnter(0, window.Surface, 10, 10);
        foreach (CursorStyle style in Enum.GetValues<CursorStyle>().Where(s => s != CursorStyle.None))
        {
            window.SetCursorStyle(style);
            Assert.Equal(WaylandPlatform.CursorShape(style), platform.LastCursorShape);
        }
        platform.Roundtrip();
        Assert.Equal(9u, WaylandPlatform.CursorShape(CursorStyle.IBeam));
        Assert.Equal(4u, WaylandPlatform.CursorShape(CursorStyle.PointingHand));
    }
}

/// <summary>wp_fractional_scale_v1 + wp_viewporter on a real compositor (Weston 13 has no fractional scaling).</summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandFractionalScaleTests(FractionalSway sway) : IClassFixture<FractionalSway>
{
    [Fact]
    public void FractionalScaleDrawsDevicePixelBuffersThroughTheViewport()
    {
        using WaylandPlatform platform = Connect(sway);
        WaylandWindow window = OpenRawWindow(platform);
        var scene = new Scene();
        scene.Finish();
        window.Callbacks.RequestFrame = _ => window.Draw(scene);
        float? reportedScale = null;
        window.Callbacks.Resize = (_, scale) => reportedScale = scale;
        window.RequestFrame();
        RunUntil(platform, () => window.ScaleFactor == 1.5f && window.LastCommittedBuffer is not null, describe: sway.ReadLog);
        platform.ProcessPendingEvents();
        Assert.Equal(1.5f, reportedScale);
        window.RequestFrame();
        int expectedWidth = (int)MathF.Round(window.ContentSize.Width.Value * 1.5f);
        RunUntil(platform, () => window.LastCommittedBuffer?.Width == expectedWidth, describe: () => $"{window.LastCommittedBuffer?.Width} for {window.ContentSize}");
        // The output is 640 device pixels wide at 1.5: the tiled window is that wide in logical pixels / 1.5.
        Assert.InRange(window.ContentSize.Width.Value, SwayFixture.OutputWidth / 1.5f - 1, SwayFixture.OutputWidth / 1.5f);
        platform.Roundtrip();
    }
}
