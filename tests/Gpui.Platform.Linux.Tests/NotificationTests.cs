// Calls here are bounded by the bus's own timeouts; the test token adds nothing.
#pragma warning disable xUnit1051
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;
using Gpui.Platform.Linux.X11;
using Gpui.Scheduler;

namespace Gpui.Platform.Linux.Tests;

/// <summary>System notifications over <c>org.freedesktop.Notifications</c>, against a fake daemon on a private bus.</summary>
[SupportedOSPlatform("linux")]
public sealed class NotificationTests(DBusDaemonFixture fixture) : IClassFixture<DBusDaemonFixture>
{
    private string Bus => fixture.Daemon.RequireBus();

    private static readonly SystemNotification Example = new("example-tag", "Example notification 1", "Posted by the test.",
        [new SystemNotificationAction("open", "Open"), new SystemNotificationAction("snooze", "Snooze")]);

    /// <summary>Drains <paramref name="dispatcher"/> on this (its main) thread until <paramref name="done"/> completes.</summary>
    private static void PumpUntil(MainThreadDispatcher dispatcher, Task done)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(50));
            if (done.IsCompleted)
            {
                dispatcher.DrainMainThreadQueue(TimeSpan.FromMilliseconds(50));
                return;
            }
            dispatcher.WaitForWork(TimeSpan.FromMilliseconds(20));
        }
        Assert.Fail("timed out");
    }

    [Fact]
    public void CallerActionIdsDoNotCollideWithTransportActionIds()
    {
        var actionIds = new Dictionary<string, string> { ["gpui-action-0"] = "default", ["gpui-action-1"] = "__closed" };
        Assert.Equal((true, (string?)null), FreedesktopNotifications.ResponseActionId(FreedesktopNotifications.DefaultAction, actionIds));
        Assert.Equal((true, "default"), FreedesktopNotifications.ResponseActionId("gpui-action-0", actionIds));
        Assert.Equal((true, "__closed"), FreedesktopNotifications.ResponseActionId("gpui-action-1", actionIds));
        Assert.Equal((false, (string?)null), FreedesktopNotifications.ResponseActionId("unknown", actionIds));
    }

    // Port of Rust's desktop_entry_hint_is_set_from_app_id (1c98be3).
    [Fact]
    public void DesktopEntryHintIsSetFromAppId()
    {
        Assert.Equal(DBusVariant.String("dev.zed.Zed"), FreedesktopNotifications.BuildHints("dev.zed.Zed")["desktop-entry"]);
        Assert.Empty(FreedesktopNotifications.BuildHints(null));
        Assert.Empty(FreedesktopNotifications.BuildHints(""));
    }

    [Fact]
    public async Task NotifySendsTheTitleBodyAndActions()
    {
        await using FakeNotificationServer server = await FakeNotificationServer.StartAsync(Bus);
        using var notifications = new FreedesktopNotifications(new MainThreadDispatcher(), Bus) { AppName = "GPUI Notifications" };
        Task shown = notifications.ShowAsync(Example);
        (DBusMessage call, uint id) = server.NextNotification();
        Assert.Equal("susssasa{sv}i", call.Signature);
        Assert.Equal("GPUI Notifications", call.Body[0]);
        Assert.Equal(0u, call.Body[1]);
        Assert.Equal("", call.Body[2]);
        Assert.Equal("Example notification 1", call.Body[3]);
        Assert.Equal("Posted by the test.", call.Body[4]);
        Assert.Equal(["default", "default", "gpui-action-0", "Open", "gpui-action-1", "Snooze"], ((object[])call.Body[5]).Cast<string>());
        Assert.Empty((Dictionary<object, object>)call.Body[6]);
        Assert.Equal(-1, call.Body[7]);
        await server.CloseAsync(id);
        await shown.WaitAsync(TimeSpan.FromSeconds(10));
    }

    // Rust keeps notifications in `LinuxCommon`: shown in every mode, headless included, whatever the connection.
    [Fact]
    public async Task TheLinuxPlatformShowsNotificationsInEveryMode()
    {
        await using FakeNotificationServer server = await FakeNotificationServer.StartAsync(Bus);
        using var linux = new LinuxPlatform(new Gpui.Text.OpenTypeTextSystem(), WindowingModes.All, Bus);
        linux.SetAppIdentity("dev.gpui.test", "GPUI Linux");
        linux.ShowSystemNotification(Example);
        (DBusMessage call, uint id) = server.NextNotification();
        Assert.Equal("GPUI Linux", call.Body[0]);
        Assert.Equal("Example notification 1", call.Body[3]);
        // 1c98be3: the identifier names the desktop entry.
        Assert.Equal(DBusVariant.String("dev.gpui.test"), Assert.Single((Dictionary<object, object>)call.Body[6], h => (string)h.Key == "desktop-entry").Value);
        await server.CloseAsync(id);
    }

    [Fact]
    public async Task WithoutAnIdentityTheExecutableNamesTheApp()
    {
        await using FakeNotificationServer server = await FakeNotificationServer.StartAsync(Bus);
        using var notifications = new FreedesktopNotifications(new MainThreadDispatcher(), Bus);
        Task shown = notifications.ShowAsync(Example);
        (DBusMessage call, uint id) = server.NextNotification();
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), call.Body[0]);
        await server.CloseAsync(id);
        await shown.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task ButtonsAndTheBodyRespondOnTheMainThread()
    {
        await using FakeNotificationServer server = await FakeNotificationServer.StartAsync(Bus);
        var dispatcher = new MainThreadDispatcher();
        using var notifications = new FreedesktopNotifications(dispatcher, Bus);
        var responses = new List<(SystemNotificationResponse Response, bool OnMainThread)>();
        notifications.OnResponse(r => responses.Add((r, dispatcher.IsMainThread)));

        Task first = notifications.ShowAsync(Example);
        (_, uint firstId) = server.NextNotification();
        Task second = notifications.ShowAsync(Example with { Tag = "other" });
        (_, uint secondId) = server.NextNotification();

        // A signal for another notification doesn't end this one.
        await server.InvokeAsync(secondId, "gpui-action-1");
        PumpUntil(dispatcher, second);
        Assert.False(first.IsCompleted);
        await server.InvokeAsync(firstId, FreedesktopNotifications.DefaultAction);
        PumpUntil(dispatcher, first);
        Assert.Equal([(new SystemNotificationResponse("other", "snooze"), true), (new SystemNotificationResponse("example-tag", null), true)], responses);
    }

    [Fact]
    public async Task OnlyTheFirstSignalCountsAndClosingRespondsWithNothing()
    {
        await using FakeNotificationServer server = await FakeNotificationServer.StartAsync(Bus);
        var dispatcher = new MainThreadDispatcher();
        using var notifications = new FreedesktopNotifications(dispatcher, Bus);
        var responses = new List<SystemNotificationResponse>();
        notifications.OnResponse(responses.Add);

        Task shown = notifications.ShowAsync(Example);
        (_, uint id) = server.NextNotification();
        await server.CloseAsync(id);
        PumpUntil(dispatcher, shown);
        await server.InvokeAsync(id, "gpui-action-0");
        Task again = notifications.ShowAsync(Example);
        (_, uint next) = server.NextNotification();
        await server.InvokeAsync(next, "not-an-action");
        PumpUntil(dispatcher, again);
        Assert.Empty(responses);
    }

    [Fact]
    public async Task AnActionInvokedBeforeNotifyRepliesStillArrives()
    {
        await using FakeNotificationServer server = await FakeNotificationServer.StartAsync(Bus);
        server.InvokeBeforeReply = "gpui-action-0";
        var dispatcher = new MainThreadDispatcher();
        using var notifications = new FreedesktopNotifications(dispatcher, Bus);
        var responses = new List<SystemNotificationResponse>();
        notifications.OnResponse(responses.Add);
        Task shown = notifications.ShowAsync(Example);
        PumpUntil(dispatcher, shown);
        Assert.Equal([new SystemNotificationResponse("example-tag", "open")], responses);
    }

    [Fact]
    public async Task WithoutADaemonShowingFailsQuietly()
    {
        using var notifications = new FreedesktopNotifications(new MainThreadDispatcher(), Bus);
        await notifications.ShowAsync(Example).WaitAsync(TimeSpan.FromSeconds(10));
        using var noBus = new FreedesktopNotifications(new MainThreadDispatcher(), "unix:path=/nonexistent/gpui-bus");
        await noBus.ShowAsync(Example).WaitAsync(TimeSpan.FromSeconds(10));
    }
}

/// <summary>The App API on the X11 platform, through to the notification daemon and back.</summary>
[SupportedOSPlatform("linux")]
public sealed class X11NotificationTests(XvfbFixture xvfb, DBusDaemonFixture dbus) : IClassFixture<XvfbFixture>, IClassFixture<DBusDaemonFixture>
{
    [Fact]
    public async Task TheAppPostsNotificationsAndReceivesResponses()
    {
        string bus = dbus.Daemon.RequireBus();
        await using FakeNotificationServer server = await FakeNotificationServer.StartAsync(bus);
        using X11TestApp app = X11TestApp.Start(xvfb.Server, new X11PlatformOptions { ScaleFactor = 1, SessionBusAddress = bus });
        var responses = new List<SystemNotificationResponse>();
        app.Invoke(a =>
        {
            a.SetAppIdentity("dev.zed.gpui.system-notifications", "GPUI Notifications");
            a.OnSystemNotificationResponse((response, cx) =>
            {
                Assert.Same(a, cx);
                responses.Add(response);
            });
            a.ShowSystemNotification(new SystemNotification("tag", "Title", "Body", [new SystemNotificationAction("open", "Open")]));
        });
        (DBusMessage call, uint id) = server.NextNotification();
        Assert.Equal("GPUI Notifications", call.Body[0]);
        await server.InvokeAsync(id, "gpui-action-0");
        app.WaitUntil(_ => responses.Count == 1, "the response arrived");
        Assert.Equal(new SystemNotificationResponse("tag", "open"), app.Invoke(_ => responses[0]));
        // Dismissing does nothing on Linux, as in Rust, and completes at once.
        Assert.True(app.Invoke(a => a.DismissSystemNotification("tag").IsCompletedSuccessfully));
    }
}
