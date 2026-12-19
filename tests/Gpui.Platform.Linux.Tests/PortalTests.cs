// Portal calls here are bounded by the bus's own timeouts; the test token adds nothing.
#pragma warning disable xUnit1051
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;
using Gpui.Platform.Linux.X11;

namespace Gpui.Platform.Linux.Tests;

/// <summary>The XDG desktop portal client against a fake portal on a private dbus-daemon.</summary>
[SupportedOSPlatform("linux")]
public sealed class PortalTests(DBusDaemonFixture fixture) : IClassFixture<DBusDaemonFixture>, IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gpui-portal").FullName;

    private string Bus => fixture.Daemon.RequireBus();

    private FileDialogTool FakeTool(string output)
    {
        string path = Path.Combine(_dir, "zenity");
        File.WriteAllText(path, $"#!/bin/sh\ntouch \"{path}.ran\"\nprintf '{output}'\nexit 0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new FileDialogTool(FileDialogToolKind.Zenity, path);
    }

    private bool ToolRan => File.Exists(Path.Combine(_dir, "zenity.ran"));

    private static Dictionary<object, object> Options(DBusMessage call) => (Dictionary<object, object>)call.Body[2];

    private static object Option(DBusMessage call, string key) => ((DBusVariant)Options(call)[key]).Value;

    [Fact]
    public async Task OpenFileSendsOptionsAndReturnsLocalPaths()
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus);
        using var portal = new XdgDesktopPortal(Bus);
        PortalReply<IReadOnlyList<string>> reply = await portal.OpenFileAsync("x11:2a", new PathPromptOptions(Files: false, Directories: true, Multiple: true, Prompt: "Choose"));
        Assert.Equal(PortalOutcome.Success, reply.Outcome);
        Assert.Equal(["/tmp/picked file.txt"], reply.Value);
        DBusMessage call = fake.WaitForCall("OpenFile");
        Assert.Equal("ssa{sv}", call.Signature);
        Assert.Equal(("x11:2a", "Open Folder"), ((string)call.Body[0], (string)call.Body[1]));
        Assert.Equal(true, Option(call, "directory"));
        Assert.Equal(true, Option(call, "multiple"));
        Assert.Equal(true, Option(call, "modal"));
        Assert.Equal("Choose", Option(call, "accept_label"));
        Assert.StartsWith("gpui", (string)Option(call, "handle_token"));
    }

    [Fact]
    public async Task ResponsesThatRaceTheReplyOrUseAnotherPathArrive()
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus);
        using var portal = new XdgDesktopPortal(Bus);
        fake.RespondBeforeReply = true;
        Assert.Equal(["/tmp/picked file.txt"], (await portal.OpenFileAsync("", new PathPromptOptions()).WaitAsync(TimeSpan.FromSeconds(10))).Value);
        fake.RespondBeforeReply = false;
        fake.IgnoreHandleToken = true;
        Assert.Equal(["/tmp/picked file.txt"], (await portal.OpenFileAsync("", new PathPromptOptions()).WaitAsync(TimeSpan.FromSeconds(10))).Value);
    }

    [Fact]
    public async Task SaveFileSendsTheFolderAsBytes()
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus);
        using var portal = new XdgDesktopPortal(Bus);
        fake.Respond = _ => (0, new Dictionary<string, DBusVariant> { ["uris"] = new DBusVariant("as", new object[] { "file:///home/u/new%C3%A9.txt" }) });
        PortalReply<string> reply = await portal.SaveFileAsync("", "/home/u", "new.txt");
        Assert.Equal((PortalOutcome.Success, "/home/u/newé.txt"), (reply.Outcome, reply.Value));
        DBusMessage call = fake.WaitForCall("SaveFile");
        Assert.Equal("Save File", call.Body[1]);
        Assert.Equal("/home/u\0"u8.ToArray(), (byte[])Option(call, "current_folder"));
        Assert.Equal("new.txt", Option(call, "current_name"));
    }

    [Fact]
    public async Task CancelledDialogsReturnNullWithoutFallingBack()
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus);
        using var portal = new XdgDesktopPortal(Bus);
        fake.Respond = _ => (1, []);
        FileDialogTool tool = FakeTool("/from/zenity\\n");
        Assert.Null(await LinuxFileDialogs.PromptForPaths(new PathPromptOptions(), "", portal, tool));
        Assert.Null(await LinuxFileDialogs.PromptForNewPath("/tmp", null, "", portal, tool));
        Assert.False(ToolRan);
        fake.Respond = _ => (2, []);
        Assert.Equal(PortalOutcome.Failed, (await portal.OpenFileAsync("", new PathPromptOptions())).Outcome);
    }

    [Fact]
    public async Task WithoutAPortalDialogsFallBackToTheTool()
    {
        FileDialogTool tool = FakeTool("/from/zenity\\n");
        // A bus with nobody owning the portal name.
        using (var portal = new XdgDesktopPortal(Bus))
        {
            Assert.Equal(PortalOutcome.Unavailable, (await portal.OpenFileAsync("", new PathPromptOptions())).Outcome);
            Assert.Equal(["/from/zenity"], await LinuxFileDialogs.PromptForPaths(new PathPromptOptions(), "", portal, tool));
        }
        // A portal without a FileChooser backend.
        await using (FakePortal fake = await FakePortal.StartAsync(Bus))
        {
            fake.Interfaces.Remove(XdgDesktopPortal.FileChooserInterface);
            using var portal = new XdgDesktopPortal(Bus);
            Assert.Equal("/from/zenity", await LinuxFileDialogs.PromptForNewPath("/tmp", "a", "", portal, tool));
        }
        // No bus at all.
        using (var portal = new XdgDesktopPortal("unix:path=/nonexistent/gpui-bus"))
        {
            Assert.Equal(PortalOutcome.Unavailable, (await portal.OpenFileAsync("", new PathPromptOptions())).Outcome);
            Assert.Null(await portal.ReadAppearanceAsync());
            Assert.Null(await portal.WatchAppearanceAsync(_ => { }));
        }
    }

    [Fact]
    public async Task OpenUriFallsBackToThePortalWhenNoCommandOpensIt()
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus);
        using var portal = new XdgDesktopPortal(Bus);
        Assert.True(await LinuxFileDialogs.OpenUri("https://example.com/a?b=c", "x11:5", portal, ["/nonexistent/xdg-open", "false"]));
        DBusMessage call = fake.WaitForCall("OpenURI");
        Assert.Equal(("x11:5", "https://example.com/a?b=c"), ((string)call.Body[0], (string)call.Body[1]));

        Assert.True(await LinuxFileDialogs.OpenUri("https://example.com/2", "", portal, ["true"]));
        Assert.Single(fake.Calls, c => c.Member == "OpenURI");
        fake.Respond = _ => (2, []);
        Assert.False(await LinuxFileDialogs.OpenUri("https://example.com/3", "", portal, ["false"]));
    }

    [Fact]
    public async Task RevealPathPassesADescriptorToOpenDirectory()
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus);
        using var portal = new XdgDesktopPortal(Bus);
        string file = Path.Combine(_dir, "reveal me.txt");
        File.WriteAllText(file, "x");
        Assert.True(await LinuxFileDialogs.RevealPath(file, "x11:7", portal, ["false"]));
        DBusMessage call = fake.WaitForCall("OpenDirectory");
        Assert.Equal("sha{sv}", call.Signature);
        Assert.Equal("x11:7", (string)call.Body[0]);
        Assert.Equal(("OpenDirectory", file), Assert.Single(fake.OpenedDescriptors));
    }

    [Fact]
    public async Task OpenWithSystemFallsBackToOpenFileWithADescriptor()
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus);
        using var portal = new XdgDesktopPortal(Bus);
        string file = Path.Combine(_dir, "open me.txt");
        File.WriteAllText(file, "x");
        Assert.True(await LinuxFileDialogs.OpenWithSystem(file, "", portal, ["/nonexistent/xdg-open", "false"]));
        Assert.Equal(("OpenFile", file), Assert.Single(fake.OpenedDescriptors));
        // A command that opens it leaves the portal alone.
        Assert.True(await LinuxFileDialogs.OpenWithSystem(file, "", portal, ["true"]));
        Assert.Single(fake.OpenedDescriptors);
        // Missing files can't be handed over.
        Assert.False(await LinuxFileDialogs.OpenWithSystem(Path.Combine(_dir, "missing"), "", portal, ["false"]));
    }

    [Fact]
    public async Task RevealPathFallsBackToOpeningTheFolder()
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus);
        fake.Interfaces.Remove(XdgDesktopPortal.OpenUriInterface);
        using var portal = new XdgDesktopPortal(Bus);
        string file = Path.Combine(_dir, "a.txt");
        File.WriteAllText(file, "x");
        string log = Path.Combine(_dir, "opened");
        string opener = Path.Combine(_dir, "opener");
        File.WriteAllText(opener, $"#!/bin/sh\nprintf '%s' \"$1\" > \"{log}\"\n");
        File.SetUnixFileMode(opener, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.True(await LinuxFileDialogs.RevealPath(file, "", portal, [opener]));
        Assert.Equal(_dir, File.ReadAllText(log));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DesktopSettingsAreReadAndFollowed(bool readOne)
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus, settingsReadOne: readOne);
        fake.ColorScheme = 1;
        fake.Settings[(XdgDesktopPortal.GnomeInterfaceNamespace, "cursor-theme")] = DBusVariant.String("Adwaita");
        fake.Settings[(XdgDesktopPortal.GnomeInterfaceNamespace, "cursor-size")] = DBusVariant.Int32(32);
        fake.Settings[(XdgDesktopPortal.GnomeWmPreferencesNamespace, "button-layout")] = DBusVariant.String("close:minimize");
        fake.Settings[(XdgDesktopPortal.GnomeInterfaceNamespace, "text-scaling-factor")] = new DBusVariant("d", 1.25);
        using var portal = new XdgDesktopPortal(Bus);
        var dispatcher = new InlineDispatcher();
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var handlers = new DesktopSettingsHandlers(
            Appearance: a => seen.Enqueue("appearance " + a),
            CursorTheme: t => seen.Enqueue("theme " + t),
            CursorSize: n => seen.Enqueue("size " + n),
            ButtonLayout: l => seen.Enqueue("layout " + l),
            TextScaleFactor: f => seen.Enqueue("text " + f.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        using IDisposable? watch = await portal.FollowSettingsAsync(dispatcher, handlers);
        Assert.NotNull(watch);
        Assert.Equal(["appearance Dark", "theme Adwaita", "size 32", "layout close:minimize", "text 1.25"], seen);

        seen.Clear();
        await fake.ChangeSettingAsync(XdgDesktopPortal.GnomeInterfaceNamespace, "text-scaling-factor", new DBusVariant("d", 9.0));
        await fake.ChangeSettingAsync(XdgDesktopPortal.GnomeWmPreferencesNamespace, "button-layout", DBusVariant.String(":close"));
        // Unrelated settings and non-factors are ignored.
        await fake.ChangeSettingAsync("org.example", "other", DBusVariant.String("x"));
        await fake.ChangeSettingAsync(XdgDesktopPortal.GnomeInterfaceNamespace, "text-scaling-factor", new DBusVariant("d", 0.0));
        await fake.ChangeSettingAsync(XdgDesktopPortal.GnomeInterfaceNamespace, "cursor-theme", DBusVariant.String("DMZ"));
        X11TestApp.Poll(() => seen.Count >= 3, "the changes arrived");
        Assert.Equal(["text 3", "layout :close", "theme DMZ"], seen);
    }

    /// <summary>Runs "main thread" work right away, on whatever thread posts it.</summary>
    private sealed class InlineDispatcher : Gpui.Scheduler.IDispatcher
    {
        public bool IsMainThread => true;

        public bool IsTest => true;

        public TimeSpan Now => TimeSpan.Zero;

        public void Dispatch(Gpui.Scheduler.Runnable runnable, Gpui.Scheduler.Priority priority) => runnable.Run();

        public void DispatchOnMainThread(Gpui.Scheduler.Runnable runnable, Gpui.Scheduler.Priority priority) => runnable.Run();

        public void DispatchAfter(TimeSpan delay, Gpui.Scheduler.Runnable runnable) => runnable.Run();
    }

    [Theory]
    [InlineData(0.0, null)]
    [InlineData(-1.0, null)]
    [InlineData(double.NaN, null)]
    [InlineData(double.PositiveInfinity, null)]
    [InlineData(0.1, 0.5f)]
    [InlineData(1.25, 1.25f)]
    [InlineData(10.0, 3f)]
    public void TextScaleFactorIsClampedLikeRust(double value, float? expected) => Assert.Equal(expected, XdgDesktopPortal.TextScaleFactor(value));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ColorSchemeIsReadAndFollowed(bool readOne)
    {
        await using FakePortal fake = await FakePortal.StartAsync(Bus, settingsReadOne: readOne);
        using var portal = new XdgDesktopPortal(Bus);
        fake.ColorScheme = 1;
        Assert.Equal(WindowAppearance.Dark, await portal.ReadAppearanceAsync());
        fake.ColorScheme = 2;
        Assert.Equal(WindowAppearance.Light, await portal.ReadAppearanceAsync());
        Assert.Contains(fake.Calls, c => c.Member == (readOne ? "ReadOne" : "Read"));

        var seen = new System.Collections.Concurrent.ConcurrentQueue<WindowAppearance>();
        using IDisposable? watch = await portal.WatchAppearanceAsync(seen.Enqueue);
        Assert.NotNull(watch);
        await fake.ChangeColorSchemeAsync(1);
        await fake.ChangeColorSchemeAsync(0);
        X11TestApp.Poll(() => seen.Count == 2, "both changes arrived");
        Assert.Equal([WindowAppearance.Dark, WindowAppearance.Light], seen);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}

/// <summary>The X11 platform using the portal: window appearance and file dialogs.</summary>
[SupportedOSPlatform("linux")]
public sealed class X11PortalTests(XvfbFixture xvfb, DBusDaemonFixture dbus) : IClassFixture<XvfbFixture>, IClassFixture<DBusDaemonFixture>
{
    [Fact]
    public async Task WindowsFollowTheColorScheme()
    {
        string bus = dbus.Daemon.RequireBus();
        await using FakePortal fake = await FakePortal.StartAsync(bus);
        fake.ColorScheme = 1;
        using X11TestApp app = X11TestApp.Start(xvfb.Server, new X11PlatformOptions { ScaleFactor = 1, SessionBusAddress = bus });
        var window = app.OpenWindow(() => new FillView(0x101010));
        app.WaitUntil(a => window.Window(a).Appearance == WindowAppearance.Dark, "the window took the portal's dark scheme");
        Assert.Equal(WindowAppearance.Dark, app.Invoke(_ => app.Platform.WindowAppearance));
        int changes = 0;
        app.Invoke(a =>
        {
            Action? previous = window.X11(a).Callbacks.AppearanceChanged;
            window.X11(a).Callbacks.AppearanceChanged = () =>
            {
                changes++;
                previous?.Invoke();
            };
        });
        await fake.ChangeColorSchemeAsync(2);
        app.WaitUntil(a => window.Window(a).Appearance == WindowAppearance.Light && changes == 1, "the window switched to light");
    }

    [Fact]
    public async Task ButtonLayoutFollowsThePortal()
    {
        string bus = dbus.Daemon.RequireBus();
        await using FakePortal fake = await FakePortal.StartAsync(bus);
        fake.Settings[(XdgDesktopPortal.GnomeWmPreferencesNamespace, "button-layout")] = DBusVariant.String("close,minimize:maximize");
        using X11TestApp app = X11TestApp.Start(xvfb.Server, new X11PlatformOptions { ScaleFactor = 1, SessionBusAddress = bus });
        app.WaitUntil(a => a.ButtonLayout?.ToString() == "close,minimize:maximize", "the initial layout was read");
        // Subscribed only after the initial read: it may land before the test could subscribe.
        var layouts = new List<string?>();
        app.Invoke(a => a.OnButtonLayoutChange(cx => layouts.Add(cx.ButtonLayout?.ToString())).Detach());
        // Unparseable layouts fall back to the Linux default, as in Rust.
        await fake.ChangeSettingAsync(XdgDesktopPortal.GnomeWmPreferencesNamespace, "button-layout", DBusVariant.String("bogus"));
        app.WaitUntil(a => a.ButtonLayout == WindowButtonLayout.LinuxDefault, "the layout fell back to the default");
        Assert.Equal([":minimize,maximize,close"], app.Invoke(_ => layouts.ToArray()));
        // X11 leaves the text scale to Xft.dpi.
        await fake.ChangeSettingAsync(XdgDesktopPortal.GnomeInterfaceNamespace, "text-scaling-factor", new DBusVariant("d", 2.0));
        Assert.Equal(1f, app.Invoke(a => a.TextScaleFactor));
    }

    [Fact]
    public async Task FileDialogsGoThroughThePortalWithTheFocusedWindowAsParent()
    {
        string bus = dbus.Daemon.RequireBus();
        await using FakePortal fake = await FakePortal.StartAsync(bus);
        using X11TestApp app = X11TestApp.Start(xvfb.Server, new X11PlatformOptions { ScaleFactor = 1, SessionBusAddress = bus });
        var window = app.OpenWindow(() => new FillView(0x101010));
        app.WaitUntil(a => window.X11(a).IsActive, "the window has focus");
        Task<IReadOnlyList<string>?> paths = app.Invoke(_ => app.Platform.PromptForPaths(new PathPromptOptions()));
        Assert.Equal(["/tmp/picked file.txt"], await paths.WaitAsync(TimeSpan.FromSeconds(10)));
        DBusMessage call = fake.WaitForCall("OpenFile");
        Assert.Equal("x11:" + window.XWindow.ToString("x"), call.Body[0]);
    }
}
