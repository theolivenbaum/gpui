using Gpui.Examples.SystemNotifications;
using static Gpui.ColorFunctions;

namespace Gpui.Examples.Tests;

/// <summary>system_notifications on the test platform, which records notifications like Rust's.</summary>
public class NotificationExampleTests
{
    private static Point<Pixels> ButtonCenter(Scene scene, int index)
    {
        Quad[] buttons = [.. scene.Quads.AsSpan().ToArray().Where(q => q.Background.SolidColor == (Hsla)Rgb(0x3f3f46)).OrderBy(q => q.Bounds.Origin.X.Value)];
        Bounds<ScaledPixels> b = buttons[index].Bounds;
        return new Point<Pixels>(b.Origin.X.Value + (b.Size.Width.Value / 2), b.Origin.Y.Value + (b.Size.Height.Value / 2));
    }

    private static string Status(TestAppContext cx, TestWindowHandle<SystemNotificationExample> window) =>
        cx.Update(app => window.RootView.Read(app).Status);

    [Fact]
    public void ShowReplaceRespondAndDismiss()
    {
        var cx = new TestAppContext(0);
        Entity<SystemNotificationExample> view = cx.Update(SystemNotificationExample.Init);
        Assert.Equal(("dev.zed.gpui.system-notifications", "GPUI Notifications"), cx.Platform.AppIdentity);
        var window = cx.OpenWindow((_, _) => view, new Size<Pixels>(560, 360));
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal("No notification posted yet", Status(cx, window));
        // Hovering changes a button's color, so find both first.
        Point<Pixels> show = ButtonCenter(window.Scene, 0), dismiss = ButtonCenter(window.Scene, 1);

        window.SimulateClick(show);
        window.SimulateClick(show);
        Assert.Equal("Posted notification revision 2", Status(cx, window));
        Assert.Equal(["Example notification 1", "Example notification 2"], cx.Platform.ShownSystemNotifications.Select(n => n.Title));
        SystemNotification delivered = Assert.Single(cx.Platform.DeliveredSystemNotifications);
        Assert.Equal(new SystemNotification(SystemNotificationExample.NotificationTag, "Example notification 2",
            "This notification was posted by the GPUI example.",
            [new SystemNotificationAction("open", "Open"), new SystemNotificationAction("snooze", "Snooze")]), delivered);

        cx.Platform.SimulateSystemNotificationResponse(new SystemNotificationResponse(SystemNotificationExample.NotificationTag, "snooze"));
        Assert.Equal("Received action 'snooze' for tag 'gpui-system-notification-example'", Status(cx, window));
        cx.Platform.SimulateSystemNotificationResponse(new SystemNotificationResponse(SystemNotificationExample.NotificationTag, null));
        Assert.Equal("Notification body clicked for tag 'gpui-system-notification-example'", Status(cx, window));

        window.SimulateClick(dismiss);
        Assert.Equal("Dismissed the notification", Status(cx, window));
        Assert.Equal([SystemNotificationExample.NotificationTag], cx.Platform.DismissedSystemNotifications);
        Assert.Empty(cx.Platform.DeliveredSystemNotifications);
    }
}
