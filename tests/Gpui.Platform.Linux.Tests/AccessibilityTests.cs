// Bus calls are bounded by their own timeouts; the test token adds nothing.
#pragma warning disable xUnit1051
using System.Runtime.Versioning;
using Gpui.Platform.Linux.Accessibility;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>
/// The AT-SPI bridge end to end: a real X11 app under Xvfb, at-spi2-core's bus launcher and registry,
/// and a client that walks the app's tree over the accessibility bus and performs actions, as a
/// screen reader does.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class AccessibilityTests(AtSpiFixture fixture) : IClassFixture<AtSpiFixture>
{
    private const string Title = "GPUI Accessibility Test";

    // AtspiRole and AtspiStateType values.
    private const uint RoleApplication = 75, RoleFrame = 23, RoleHeading = 83, RoleLabel = 29, RoleSpinButton = 52, RolePushButton = 43, RoleToggleButton = 62;
    private const int StateChecked = 4, StateEnabled = 8, StateFocusable = 11, StateFocused = 12, StateShowing = 25, StateVisible = 30;
    private const uint CoordScreen = 0, CoordWindow = 1;

    private sealed class DemoView : IRender<DemoView>
    {
        public int Count;
        public bool Enabled;
        public readonly FocusHandle CounterFocus = new();
        public readonly FocusHandle ResetFocus = new();

        public IIntoElement Render(Window window, Context<DemoView> cx)
        {
            Entity<DemoView> self = cx.Entity;
            return Div().WithId("root").Role(Role.Group).AriaLabel("Demo").SizeFull().Flex().FlexCol().P4().Gap2()
                .Bg(Rgb(0xffffff)).TextColor(Rgb(0x000000))
                .Child(Div().WithId("heading").Role(Role.Heading).AriaLevel(1).AriaLabel("Accessibility Demo").H(Px(24))
                    .Child(AccessibleText("Accessibility Demo")))
                .Child(Div().WithId("counter").Role(Role.SpinButton).AriaLabel($"Counter: {Count}")
                    .AriaNumericValue(Count).AriaMinNumericValue(0).TrackFocus(CounterFocus).W(Px(120)).H(Px(24))
                    .OnA11yAction(AccessibleAction.Increment, (_, _, app) => self.Update(app, (v, c) =>
                    {
                        v.Count++;
                        c.Notify();
                    }))
                    .Child($"Count: {Count}"))
                .Child(Div().WithId("reset").Role(Role.Button).AriaLabel("Reset").TrackFocus(ResetFocus).W(Px(60)).H(Px(24))
                    .OnClick((_, _, app) => self.Update(app, (v, c) =>
                    {
                        v.Count = 0;
                        c.Notify();
                    }))
                    .Child("Reset"))
                .Child(Div().WithId("toggle").Role(Role.Switch).AriaLabel("Enable feature").W(Px(44)).H(Px(24))
                    .AriaToggled(Enabled ? Toggled.True : Toggled.False)
                    .OnClick((_, _, app) => self.Update(app, (v, c) =>
                    {
                        v.Enabled = !v.Enabled;
                        c.Notify();
                    })));
        }
    }

    private static WindowOptions Options => new()
    {
        WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(0, 0), new Size<Pixels>(400, 300))),
        Titlebar = new TitlebarOptions(Title),
    };

    private static async Task<AtSpiRef> WaitForNameAsync(AtSpiClient client, AtSpiRef root, string name)
    {
        DateTime deadline = DateTime.UtcNow + X11TestApp.DefaultTimeout;
        while (true)
        {
            if (await client.FindByNameAsync(root, name) is { } found)
            {
                return found;
            }
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"No accessible named '{name}' appeared.");
            }
            await Task.Delay(10);
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string description)
    {
        DateTime deadline = DateTime.UtcNow + X11TestApp.DefaultTimeout;
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting until {description}.");
            }
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task AScreenReaderSeesTheTreeAndPerformsActions()
    {
        (string session, string accessibilityBus) = fixture.Bus.Require();
        await fixture.Bus.SetEnabledAsync(true);
        using X11TestApp app = X11TestApp.Start(fixture.Server, new X11PlatformOptions { ScaleFactor = 1, SessionBusAddress = session });
        TestWindow<DemoView> window = app.OpenWindow(() => new DemoView(), Options);
        AtSpiBridge bridge = app.Platform.Accessibility;
        await bridge.Activated.WaitAsync(X11TestApp.DefaultTimeout);

        await using AtSpiClient client = await AtSpiClient.ConnectAsync(accessibilityBus);
        AtSpiRef application = await client.WaitForApplicationAsync(bridge.BusName);
        Assert.Equal(RoleApplication, await client.RoleAsync(application));
        // Embedded in the registry's desktop (named by the registry's unique name).
        Assert.Equal(AtSpiClient.Desktop.Path, (await client.ParentAsync(application)).Path);
        AtSpiRef frame = Assert.Single(await client.ChildrenAsync(application));
        Assert.Equal((RoleFrame, Title), (await client.RoleAsync(frame), await client.NameAsync(frame)));
        Assert.Equal(application, await client.ParentAsync(frame));

        // The first full tree arrives with the frame drawn after activation.
        AtSpiRef heading = await WaitForNameAsync(client, frame, "Accessibility Demo");
        Assert.Equal(RoleHeading, await client.RoleAsync(heading));
        AtSpiRef label = Assert.Single(await client.ChildrenAsync(heading));
        Assert.Equal((RoleLabel, "Accessibility Demo"), (await client.RoleAsync(label), await client.TextAsync(label)));

        AtSpiRef counter = await WaitForNameAsync(client, frame, "Counter: 0");
        Assert.Equal((RoleSpinButton, "spin button"), (await client.RoleAsync(counter), await client.RoleNameAsync(counter)));
        Assert.Contains("org.a11y.atspi.Value", await client.InterfacesAsync(counter));
        Assert.Equal(["increment"], await client.ActionNamesAsync(counter));
        HashSet<int> states = await client.StatesAsync(counter);
        Assert.Superset(new HashSet<int> { StateEnabled, StateFocusable, StateVisible, StateShowing }, states);
        Assert.DoesNotContain(StateFocused, states);

        (int x, int y, int w, int h) = await client.ExtentsAsync(counter, CoordWindow);
        Assert.Equal((120, 24), (w, h));
        Assert.Equal((16, 16 + 24 + 8), (x, y)); // p-4, then the 24 px heading and a gap-2
        (int sx, int sy, _, _) = await client.ExtentsAsync(counter, CoordScreen);
        Point<Pixels> origin = app.Invoke(a => window.Window(a).PlatformWindow.Bounds.Origin);
        Assert.Equal(((int)origin.X.Value + x, (int)origin.Y.Value + y), (sx, sy));
        Assert.Equal(counter, await client.AccessibleAtPointAsync(frame, x + 5, y + 5, CoordWindow));

        using AtSpiClient.EventLog events = await client.RecordEventsAsync();

        // A custom action: the view's listener runs on the foreground thread.
        Assert.True(await client.DoActionAsync(counter, "increment"));
        X11TestApp.Poll(() => window.Read(v => v.Count) == 1, "the counter incremented");
        await WaitUntilAsync(async () => await client.NameAsync(counter) == "Counter: 1", "the counter's name changed");
        events.WaitFor(e => e.Path == counter.Path && e.Member == "PropertyChange" && e.Detail == "accessible-name" && (string)e.Data == "Counter: 1",
            "an accessible-name change was announced");

        // Focus: GrabFocus focuses the element's handle and announces it.
        AtSpiRef reset = await WaitForNameAsync(client, frame, "Reset");
        Assert.Equal(RolePushButton, await client.RoleAsync(reset));
        Assert.True(await client.GrabFocusAsync(reset));
        FocusId resetFocus = window.Read(v => v.ResetFocus).Id;
        app.WaitUntil(a => window.Window(a).FocusedId == resetFocus, "the reset button has focus");
        events.WaitFor(e => e.Path == reset.Path && e.Member == "StateChanged" && e.Detail == "focused" && e.Detail1 == 1, "the focus change was announced");
        Assert.Contains(StateFocused, await client.StatesAsync(reset));

        // Click without a listener of its own clicks the element.
        Assert.True(await client.DoActionAsync(reset, "click"));
        X11TestApp.Poll(() => window.Read(v => v.Count) == 0, "the counter reset");
        await WaitUntilAsync(async () => await client.NameAsync(counter) == "Counter: 0", "the counter's name changed back");

        AtSpiRef toggle = await WaitForNameAsync(client, frame, "Enable feature");
        Assert.Equal(RoleToggleButton, await client.RoleAsync(toggle));
        Assert.DoesNotContain(StateChecked, await client.StatesAsync(toggle));
        Assert.True(await client.DoActionAsync(toggle, "click"));
        await WaitUntilAsync(async () => (await client.StatesAsync(toggle)).Contains(StateChecked), "the switch is checked");
        events.WaitFor(e => e.Path == toggle.Path && e.Member == "StateChanged" && e.Detail == "checked" && e.Detail1 == 1, "the check was announced");
    }

    private sealed class ListView : IRender<ListView>
    {
        public int Selected;

        public IIntoElement Render(Window window, Context<ListView> cx)
        {
            Entity<ListView> self = cx.Entity;
            Div list = Div().WithId("list").Role(Role.ListBox).AriaLabel("Fruits").SizeFull().Flex().FlexCol();
            string[] names = ["Apple", "Banana", "Cherry"];
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                list = list.Child(Div().WithId(names[i]).Role(Role.ListBoxOption).AriaLabel(names[i]).AriaSelected(Selected == i).H(Px(20))
                    .OnClick((_, _, app) => self.Update(app, (v, c) =>
                    {
                        v.Selected = index;
                        c.Notify();
                    }))
                    .Child(names[i]));
            }
            return list;
        }
    }

    // accesskit_atspi_common's Selection interface on containers with selectable children: selected items are counted and
    // listed, selecting a child clicks it, and the container announces selection changes.
    [Fact]
    public async Task ListBoxesExposeTheirSelection()
    {
        (string session, string accessibilityBus) = fixture.Bus.Require();
        await fixture.Bus.SetEnabledAsync(true);
        using X11TestApp app = X11TestApp.Start(fixture.Server, new X11PlatformOptions { ScaleFactor = 1, SessionBusAddress = session });
        TestWindow<ListView> window = app.OpenWindow(() => new ListView(), Options);
        AtSpiBridge bridge = app.Platform.Accessibility;
        await bridge.Activated.WaitAsync(X11TestApp.DefaultTimeout);
        await using AtSpiClient client = await AtSpiClient.ConnectAsync(accessibilityBus);
        AtSpiRef application = await client.WaitForApplicationAsync(bridge.BusName);
        AtSpiRef frame = Assert.Single(await client.ChildrenAsync(application));
        AtSpiRef list = await WaitForNameAsync(client, frame, "Fruits");
        const string selection = "org.a11y.atspi.Selection";
        Assert.Contains(selection, await client.InterfacesAsync(list));
        AtSpiRef apple = await WaitForNameAsync(client, frame, "Apple");
        AtSpiRef cherry = await WaitForNameAsync(client, frame, "Cherry");
        Assert.DoesNotContain(selection, await client.InterfacesAsync(apple));
        Assert.Equal(1, (int)await client.PropertyAsync(list, selection, "NSelectedChildren"));
        Assert.Equal(apple, AtSpiRef.From((await client.CallAsync(list, selection, "GetSelectedChild", "i", 0)).Body[0]));
        Assert.True((bool)(await client.CallAsync(list, selection, "IsChildSelected", "i", 0)).Body[0]);
        Assert.False((bool)(await client.CallAsync(list, selection, "IsChildSelected", "i", 2)).Body[0]);

        using AtSpiClient.EventLog events = await client.RecordEventsAsync();
        Assert.True((bool)(await client.CallAsync(list, selection, "SelectChild", "i", 2)).Body[0]);
        X11TestApp.Poll(() => window.Read(v => v.Selected) == 2, "the click selected the cherry");
        await WaitUntilAsync(async () => (bool)(await client.CallAsync(list, selection, "IsChildSelected", "i", 2)).Body[0], "the cherry is selected");
        events.WaitFor(e => e.Path == list.Path && e.Member == "SelectionChanged", "the list announced the selection change");
        Assert.Equal(cherry, AtSpiRef.From((await client.CallAsync(list, selection, "GetSelectedChild", "i", 0)).Body[0]));
        // Already selected: nothing to do. Select-all and clear-selection aren't supported, as in AccessKit.
        Assert.True((bool)(await client.CallAsync(list, selection, "SelectChild", "i", 2)).Body[0]);
        Assert.False((bool)(await client.CallAsync(list, selection, "SelectAll")).Body[0]);
        Assert.False((bool)(await client.CallAsync(list, selection, "ClearSelection")).Body[0]);
    }

    [Fact]
    public async Task TheBridgeStartsOnlyOnceAssistiveTechnologyIsEnabled()
    {
        (string session, string accessibilityBus) = fixture.Bus.Require();
        await fixture.Bus.SetEnabledAsync(false);
        using X11TestApp app = X11TestApp.Start(fixture.Server, new X11PlatformOptions { ScaleFactor = 1, SessionBusAddress = session });
        TestWindow<DemoView> window = app.OpenWindow(() => new DemoView(), Options);
        AtSpiBridge bridge = app.Platform.Accessibility;
        X11TestApp.Poll(() => bridge.Status is not null || bridge.IsActive, "the bridge read org.a11y.Status");
        Assert.Equal("Assistive technology is not enabled (org.a11y.Status).", bridge.Status);
        Assert.False(bridge.IsActive);
        Assert.Equal("", bridge.BusName);
        Assert.False(app.Invoke(a => window.Window(a).IsA11yActive));

        // Turning accessibility on later (a screen reader starting) connects the bridge.
        await fixture.Bus.SetEnabledAsync(true);
        await bridge.Activated.WaitAsync(X11TestApp.DefaultTimeout);
        await using AtSpiClient client = await AtSpiClient.ConnectAsync(accessibilityBus);
        AtSpiRef application = await client.WaitForApplicationAsync(bridge.BusName);
        AtSpiRef frame = Assert.Single(await client.ChildrenAsync(application));
        await WaitForNameAsync(client, frame, "Reset");
        app.WaitUntil(a => window.Window(a).IsA11yActive, "the window builds its tree");

        // And off again: the window stops building it.
        await fixture.Bus.SetEnabledAsync(false);
        app.WaitUntil(a => !window.Window(a).IsA11yActive, "the window stopped building its tree");
        X11TestApp.Poll(() => !bridge.IsActive, "the bridge disconnected");
    }

    private const string PyAtSpiScript = """
        import sys, time, pyatspi

        def find(acc, name):
            for child in acc:
                if child is None:
                    continue
                if child.name == name:
                    return child
                found = find(child, name)
                if found is not None:
                    return found
            return None

        def dump(acc, depth):
            print("  " * depth + acc.getRoleName() + "|" + acc.name)
            for child in acc:
                dump(child, depth + 1)

        title = sys.argv[1]
        deadline = time.time() + 10
        frame = None
        while frame is None and time.time() < deadline:
            desktop = pyatspi.Registry.getDesktop(0)
            for app in desktop:
                if app is not None and app.name == sys.argv[2]:
                    frame = next((f for f in app if f is not None and f.name == title), None)
            if frame is None or find(frame, "Reset") is None:
                frame = None
                time.sleep(0.02)
        dump(frame, 0)
        counter = find(frame, "Counter: 0")
        action = counter.queryAction()
        names = [action.getName(i) for i in range(action.nActions)]
        print("actions|" + ",".join(names))
        action.doAction(names.index("increment"))
        while counter.name != "Counter: 1" and time.time() < deadline:
            time.sleep(0.02)
        print("after|" + counter.name)
        print("extents|%d,%d" % counter.queryComponent().getSize())
        print("states|" + ",".join(sorted(pyatspi.stateToString(s) for s in counter.getState().getStates())))
        """;

    private static string? FindPyAtSpi()
    {
        foreach (string python in new[] { "/usr/bin/python3", "/usr/bin/python3.12", "/usr/bin/python3.13", "/usr/bin/python3.11" })
        {
            if (!File.Exists(python))
            {
                continue;
            }
            var probe = new System.Diagnostics.ProcessStartInfo(python) { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (string arg in (string[])["-I", "-c", "import pyatspi"])
            {
                probe.ArgumentList.Add(arg);
            }
            using var process = System.Diagnostics.Process.Start(probe)!;
            process.WaitForExit(TimeSpan.FromSeconds(30));
            if (process.HasExited && process.ExitCode == 0)
            {
                return python;
            }
        }
        return null;
    }

    [Fact]
    public async Task PyAtSpiReadsTheTreeAndActsThroughLibatspi()
    {
        (string session, string accessibilityBus) = fixture.Bus.Require();
        string? python = FindPyAtSpi();
        Assert.SkipWhen(python is null, "python3-pyatspi is not installed.");
        await fixture.Bus.SetEnabledAsync(true);
        using X11TestApp app = X11TestApp.Start(fixture.Server, new X11PlatformOptions { ScaleFactor = 1, SessionBusAddress = session });
        TestWindow<DemoView> window = app.OpenWindow(() => new DemoView(), Options);
        AtSpiBridge bridge = app.Platform.Accessibility;
        await bridge.Activated.WaitAsync(X11TestApp.DefaultTimeout);

        string script = Path.Combine(Directory.CreateTempSubdirectory("gpui-pyatspi-").FullName, "walk.py");
        await File.WriteAllTextAsync(script, PyAtSpiScript);
        var info = new System.Diagnostics.ProcessStartInfo(python!) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in (string[])["-I", script, Title, bridge.ApplicationName])
        {
            info.ArgumentList.Add(arg);
        }
        info.Environment["DBUS_SESSION_BUS_ADDRESS"] = session;
        info.Environment["AT_SPI_BUS_ADDRESS"] = accessibilityBus;
        using var process = System.Diagnostics.Process.Start(info)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(30)), "pyatspi did not finish");
        string stdout = await output;
        Assert.True(process.ExitCode == 0, $"pyatspi failed:\n{stdout}\n{await errors}");
        string[] lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(
            [
                "frame|" + Title,
                "  panel|Demo",
                "    heading|Accessibility Demo",
                "      label|Accessibility Demo",
                "    spin button|Counter: 0",
                "    push button|Reset",
                "    toggle button|Enable feature",
                "actions|increment",
                "after|Counter: 1",
                "extents|120,24",
            ],
            lines[..^1]);
        Assert.Contains("focusable", lines[^1]);
        Assert.Contains("enabled", lines[^1]);
        X11TestApp.Poll(() => window.Read(v => v.Count) == 1, "the counter incremented");
    }
}
