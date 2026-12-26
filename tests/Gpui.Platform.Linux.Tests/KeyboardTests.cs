using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>An Xvfb with a short auto-repeat delay, so held keys repeat quickly.</summary>
public sealed class KeyboardFixture : XvfbFixture
{
    protected override string[] ExtraArgs => ["-ardelay", "150", "-arinterval", "30"];
}

[SupportedOSPlatform("linux")]
public sealed class KeyboardTests(KeyboardFixture fixture) : IClassFixture<KeyboardFixture>
{
    private XvfbServer Server => fixture.Server;

    private static (X11TestApp App, TestWindow<ProbeView> Window, XClient X) Open(XvfbServer server, X11PlatformOptions? options = null)
    {
        X11TestApp app = X11TestApp.Start(server, options);
        var window = app.OpenWindow(() => new ProbeView());
        app.WaitUntil(a => window.X11(a).IsActive, "the window has keyboard focus");
        app.Invoke(a => window.Handle.RootView(a).Read(a).Focus.Focus(window.Window(a)));
        var x = new XClient(server.Display!);
        // Keep the pointer inside so PointerRoot-style focus can't move away.
        x.MoveTo(200, 150);
        return (app, window, x);
    }

    private static Keystroke[] KeyDowns(X11TestApp app, TestWindow<ProbeView> window) =>
        app.Invoke(a => window.Handle.RootView(a).Read(a).KeyDowns.Select(k => k.Keystroke).ToArray());

    [Fact]
    public void TypingProducesKeysAndCharacters()
    {
        (X11TestApp app, TestWindow<ProbeView> window, XClient x) = Open(Server);
        using (app)
        using (x)
        {
            x.Type("aB1!;");
            app.WaitUntil(a => window.Handle.RootView(a).Read(a).KeyDowns.Count == 5, "five key downs arrived");
            Keystroke[] keys = KeyDowns(app, window);
            Assert.Equal(new Keystroke(Modifiers.None, "a", "a"), keys[0]);
            // Shift stays for letters (it changes the case) and goes for symbols.
            Assert.Equal(new Keystroke(Modifiers.Shift, "b", "B"), keys[1]);
            Assert.Equal(new Keystroke(Modifiers.None, "1", "1"), keys[2]);
            Assert.Equal(new Keystroke(Modifiers.None, "!", "!"), keys[3]);
            Assert.Equal(new Keystroke(Modifiers.None, ";", ";"), keys[4]);
            Assert.All(window.Read(v => v.KeyDowns.ToArray()), k => Assert.False(k.IsHeld));
            app.WaitUntil(a => window.Handle.RootView(a).Read(a).KeyUps.Count == 5, "five key ups arrived");
        }
    }

    [Fact]
    public void ControlAndNamedKeys()
    {
        (X11TestApp app, TestWindow<ProbeView> window, XClient x) = Open(Server);
        using (app)
        using (x)
        {
            x.Key(XClient.ControlL, true);
            x.Tap('a');
            x.Key(XClient.ControlL, false);
            x.Tap(XClient.Return);
            x.Tap(XClient.BackSpace);
            x.Tap(XClient.Escape);
            x.Tap(XClient.Left);
            x.Tap(' ');
            app.WaitUntil(a => window.Handle.RootView(a).Read(a).KeyDowns.Count == 6, "six key downs arrived");
            Keystroke[] keys = KeyDowns(app, window);
            Assert.Equal(new Keystroke(Modifiers.Control, "a", null), keys[0]);
            Assert.Equal(["enter", "backspace", "escape", "left", "space"], keys[1..].Select(k => k.Key));
            Assert.Equal(" ", keys[5].KeyChar);
            Assert.Null(keys[1].KeyChar);
        }
    }

    [Fact]
    public void ModifierKeysReportModifiersChanged()
    {
        (X11TestApp app, TestWindow<ProbeView> window, XClient x) = Open(Server);
        using (app)
        using (x)
        {
            var changes = new List<Modifiers>();
            app.Invoke(a =>
            {
                PlatformWindowCallbacks callbacks = window.X11(a).Callbacks;
                Func<PlatformInput, DispatchEventResult> inner = callbacks.Input!;
                callbacks.Input = input =>
                {
                    if (input is ModifiersChangedEvent changed)
                    {
                        changes.Add(changed.Modifiers);
                    }
                    return inner(input);
                };
            });
            x.Key(XClient.ShiftL, true);
            x.Key(XClient.ControlL, true);
            x.Key(XClient.ControlL, false);
            x.Key(XClient.ShiftL, false);
            app.WaitUntil(_ => changes.Count == 4, "four modifier changes arrived");
            Assert.Equal([Modifiers.Shift, Modifiers.Shift | Modifiers.Control, Modifiers.Shift, Modifiers.None], app.Invoke(_ => changes.ToArray()));
            // Modifier keys aren't keys of their own.
            Assert.Empty(KeyDowns(app, window));
        }
    }

    // Rust's capslock: XKB state notifications (effective Lock modifier) reach GPUI as a modifiers change carrying it.
    [Fact]
    public void CapsLockIsReportedWithTheModifiers()
    {
        (X11TestApp app, TestWindow<ProbeView> window, XClient x) = Open(Server);
        using (app)
        using (x)
        {
            const nuint capsLock = 0xFFE5;
            var changes = new List<ModifiersChangedEvent>();
            app.Invoke(a =>
            {
                PlatformWindowCallbacks callbacks = window.X11(a).Callbacks;
                Func<PlatformInput, DispatchEventResult> inner = callbacks.Input!;
                callbacks.Input = input =>
                {
                    if (input is ModifiersChangedEvent changed)
                    {
                        changes.Add(changed);
                    }
                    return inner(input);
                };
            });
            try
            {
                x.Tap(capsLock);
                app.WaitUntil(a => window.Window(a).Capslock.On, "caps lock turned on");
                Assert.Contains(app.Invoke(_ => changes.ToArray()), c => c.Capslock.On && c.Modifiers == Modifiers.None);
                Assert.True(app.Invoke(a => window.X11(a).Capslock.On));
                // Modifier changes made meanwhile carry it too.
                x.Key(XClient.ShiftL, true);
                x.Key(XClient.ShiftL, false);
                app.WaitUntil(_ => changes.Any(c => c.Modifiers == Modifiers.Shift), "shift arrived");
                Assert.True(app.Invoke(_ => changes.First(c => c.Modifiers == Modifiers.Shift)).Capslock.On);
            }
            finally
            {
                x.Tap(capsLock);
            }
            app.WaitUntil(a => !window.Window(a).Capslock.On, "caps lock turned off");
        }
    }

    public static TheoryData<bool> AutoRepeatModes => [false, true];

    [Theory]
    [MemberData(nameof(AutoRepeatModes))]
    public void ServerAutoRepeatIsReportedAsHeld(bool disableDetectableAutoRepeat)
    {
        (X11TestApp app, TestWindow<ProbeView> window, XClient x) = Open(Server,
            new X11PlatformOptions { ScaleFactor = 1, DisableDetectableAutoRepeat = disableDetectableAutoRepeat });
        using (app)
        using (x)
        {
            // Real elapsed time is the behavior under test here: the server repeats after its
            // auto-repeat delay (150ms on this Xvfb). Wait for repeats, then release.
            x.Key('r', true);
            try
            {
                app.WaitUntil(a => window.Handle.RootView(a).Read(a).KeyDowns.Count(k => k.IsHeld) >= 2, "the held key repeated", TimeSpan.FromSeconds(5));
            }
            finally
            {
                x.Key('r', false);
            }
            KeyDownEvent[] downs = window.Read(v => v.KeyDowns.ToArray());
            Assert.False(downs[0].IsHeld);
            Assert.All(downs.Skip(1), d => Assert.True(d.IsHeld));
            // With detectable auto-repeat (or the release/press pairing fallback) there is exactly
            // one release, at the end.
            app.WaitUntil(a => window.Handle.RootView(a).Read(a).KeyUps.Count >= 1, "the release arrived");
            Assert.Equal(1, window.Read(v => v.KeyUps.Count));
        }
    }

    [Fact]
    public void UnhandledKeysTypeIntoTheInputHandler()
    {
        (X11TestApp app, TestWindow<ProbeView> window, XClient x) = Open(Server);
        using (app)
        using (x)
        {
            var handler = new RecordingInputHandler();
            app.Invoke(a => window.X11(a).SetInputHandler(handler));
            x.Type("Hi");
            x.Key(XClient.ControlL, true);
            x.Tap('c');
            x.Key(XClient.ControlL, false);
            x.Tap(XClient.Return);
            app.WaitUntil(a => window.Handle.RootView(a).Read(a).KeyDowns.Count == 4, "four key downs arrived");
            // Text arrives through the input method lookup; ctrl-c and enter type nothing.
            Assert.Equal("Hi", app.Invoke(_ => handler.Text));

            // A listener that stops propagation keeps the text from the handler.
            app.Invoke(a => window.Handle.RootView(a).Read(a).StopKeyPropagation = true);
            x.Type("z");
            app.WaitUntil(a => window.Handle.RootView(a).Read(a).KeyDowns.Count == 5, "the fifth key down arrived");
            Assert.Equal("Hi", app.Invoke(_ => handler.Text));
        }
    }

    [Fact]
    public void ComposeSequenceCommitsComposedText()
    {
        (X11TestApp app, TestWindow<ProbeView> window, XClient x) = Open(Server);
        using (app)
        using (x)
        {
            Assert.True(app.Invoke(_ => app.Platform.HasInputMethod), "Xlib's built-in input method should open");
            const nuint MultiKey = 0xFF20;
            if (x.Keycode(MultiKey) == 0 && !x.TryMapKeysym(200, MultiKey))
            {
                Assert.Skip("This X server ignores keymap changes, so a Compose key can't be mapped.");
            }
            var handler = new RecordingInputHandler();
            app.Invoke(a => window.X11(a).SetInputHandler(handler));
            x.Tap(MultiKey);
            x.Tap('\'');
            x.Tap('e');
            app.WaitUntil(_ => handler.Text == "é", "the composed character was committed");
        }
    }

    [Fact]
    public void PreeditCallbacksMarkTextAndFocusLossDeletesIt()
    {
        // No IM server runs under Xvfb, so drive the preedit callbacks the way XIM would (they only
        // record; the event loop applies them) and check what reaches the input handler.
        (X11TestApp app, TestWindow<ProbeView> window, XClient x) = Open(Server);
        using (app)
        using (x)
        {
            var handler = new RecordingInputHandler();
            app.Invoke(a =>
            {
                X11Window w = window.X11(a);
                w.SetInputHandler(handler);
                w.OnPreeditStart();
                w.OnPreeditDraw(1, 0, 0, "n");
                w.OnPreeditDraw(2, 1, 0, "i");
                w.FlushPendingIme();
            });
            Assert.Equal("ni", app.Invoke(_ => handler.Marked));
            Assert.Equal(["mark:n", "mark:ni"], app.Invoke(_ => handler.Calls.ToArray()));
            Assert.NotNull(app.Invoke(a => window.X11(a).LastImeSpot));

            // Focus moves to another client: uncommitted text is deleted.
            nuint other = x.CreateWindow(500, 400, 50, 50, 0);
            X11TestApp.Poll(() => x.Attributes(other).Viewable, "the other window is mapped");
            Xlib.XSetInputFocus(x.Display, other, Xlib.RevertToParent, 0);
            x.Sync();
            app.WaitUntil(a => !window.X11(a).IsActive, "the window lost focus");
            Assert.Null(app.Invoke(_ => handler.Marked));
            Assert.Contains("delete-marked", app.Invoke(_ => handler.Calls.ToArray()));
            x.Destroy(other);
        }
    }

    [Fact]
    public void KeyBindingDispatchesActionThroughTheRealKeyboard()
    {
        X11TestApp app = X11TestApp.Start(Server);
        using (app)
        {
            var window = app.OpenWindow(() => new ActionView());
            app.WaitUntil(a => window.X11(a).IsActive, "the window has keyboard focus");
            app.Invoke(a =>
            {
                a.BindKeys(KeyBinding.Create("ctrl-shift-k", new ActionView.Bump(), "ActionView"));
                window.Handle.RootView(a).Read(a).Focus.Focus(window.Window(a));
            });
            using var x = new XClient(Server.Display!);
            x.MoveTo(100, 100);
            x.Key(XClient.ControlL, true);
            x.Key(XClient.ShiftL, true);
            x.Tap('k');
            x.Key(XClient.ShiftL, false);
            x.Key(XClient.ControlL, false);
            app.WaitUntil(a => window.Handle.RootView(a).Read(a).Bumps == 1, "the action ran");
        }
    }

    public sealed class ActionView : IRender<ActionView>
    {
        public sealed record Bump : IAction;

        public readonly FocusHandle Focus = new();
        public int Bumps;

        public IIntoElement Render(Window window, Context<ActionView> cx) =>
            Div().SizeFull().TrackFocus(Focus).KeyContext("ActionView")
                .OnAction<Bump>((_, _, app) => cx.Entity.Update(app, (v, _) => v.Bumps++));
    }
}
