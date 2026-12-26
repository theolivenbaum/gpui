namespace Gpui.Examples.SystemNotifications;

/// <summary>
/// Posts, replaces, dismisses and responds to system notifications. On Linux they go to the desktop's notification
/// daemon over D-Bus; as in Rust, posting again adds a notification rather than replacing it, and Dismiss does nothing.
/// </summary>
public sealed class SystemNotificationExample : IRender<SystemNotificationExample>
{
    public const string NotificationTag = "gpui-system-notification-example";

    public int Revision { get; private set; }

    public string Status { get; private set; } = "No notification posted yet";

    public IIntoElement Render(Window window, Context<SystemNotificationExample> cx) =>
        Div()
            .Flex()
            .FlexCol()
            .SizeFull()
            .Gap4()
            .P8()
            .Bg(Rgb(0x18181b))
            .TextColor(Rgb(0xf4f4f5))
            .Child(Div().Text2xl().Child("GPUI system notifications"))
            .Child(Div().TextSm().TextColor(Rgb(0xa1a1aa)).Child(
                "Post repeatedly to replace the notification with the same tag. Click the "
                + "notification body or an action button to send a response back to GPUI."))
            .Child(
                Div()
                    .Flex()
                    .Gap3()
                    .Child(Button("show", "Show or replace").OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.Show(c))))
                    .Child(Button("dismiss", "Dismiss").OnClick(cx.Listener<ClickEvent>((v, _, _, c) => v.Dismiss(c)))))
            .Child(
                Div()
                    .Mt2()
                    .P4()
                    .RoundedMd()
                    .Bg(Rgb(0x27272a))
                    .Child(Status))
            .When(OperatingSystem.IsMacOS(), d => d.Child(Div().Mt2().TextXs().TextColor(Rgb(0x71717a)).Child(
                "macOS only delivers notifications when this example runs from an app bundle.")));

    private void Show(Context<SystemNotificationExample> cx)
    {
        Revision++;
        int revision = Revision;
        cx.App.ShowSystemNotification(new SystemNotification(
            NotificationTag,
            $"Example notification {revision}",
            "This notification was posted by the GPUI example.",
            [new SystemNotificationAction("open", "Open"), new SystemNotificationAction("snooze", "Snooze")]));
        Status = $"Posted notification revision {revision}";
        cx.Notify();
    }

    private void Dismiss(Context<SystemNotificationExample> cx)
    {
        _ = cx.App.DismissSystemNotification(NotificationTag);
        Status = "Dismissed the notification";
        cx.Notify();
    }

    private static Div Button(string id, string label) =>
        Div()
            .WithId(id)
            .Px4()
            .Py2()
            .RoundedMd()
            .Bg(Rgb(0x3f3f46))
            .Hover(s => s.Bg(Rgb(0x52525b)))
            .Active(s => s.Bg(Rgb(0x71717a)))
            .CursorPointer()
            .Child(label);

    /// <summary>The app identity and the response handler, which shows each response in the view.</summary>
    public static Entity<SystemNotificationExample> Init(App cx)
    {
        cx.SetAppIdentity("dev.zed.gpui.system-notifications", "GPUI Notifications");
        Entity<SystemNotificationExample> view = cx.New(() => new SystemNotificationExample());
        cx.OnSystemNotificationResponse((response, app) => view.Update(app, (v, c) =>
        {
            v.Status = response.ActionId is { } actionId
                ? $"Received action '{actionId}' for tag '{response.Tag}'"
                : $"Notification body clicked for tag '{response.Tag}'";
            c.Notify();
        }));
        return view;
    }

    public static void Launch(App cx)
    {
        Entity<SystemNotificationExample> view = Init(cx);
        _ = cx.OpenWindow(
            new WindowOptions
            {
                WindowBounds = WindowBounds.Windowed(ExampleApp.Centered(cx, new Size<Pixels>(Px(560), Px(360)))),
                Titlebar = new TitlebarOptions("System Notifications Example"),
            },
            (_, _) => view);
        cx.Activate(true);
    }
}
