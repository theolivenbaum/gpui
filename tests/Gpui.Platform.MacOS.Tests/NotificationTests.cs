using Gpui.Platform.MacOS.Notifications;

namespace Gpui.Platform.MacOS.Tests;

public sealed class NotificationTests
{
    [Fact]
    public void NotificationsWithTheSameButtonsShareACategory()
    {
        var categories = new NotificationCategories();
        var created = new List<string>();
        nint Create(string id)
        {
            created.Add(id);
            return created.Count;
        }

        SystemNotificationAction[] replyOrLater = [new("reply", "Reply"), new("later", "Later")];
        Assert.Equal(("gpui-system-notification-0", true), categories.Register(replyOrLater, Create));
        // Equal actions in another list are the same category, and nothing is registered again.
        Assert.Equal(("gpui-system-notification-0", false), categories.Register([new("reply", "Reply"), new("later", "Later")], Create));
        // Another label, or another order, is another category.
        Assert.Equal(("gpui-system-notification-1", true), categories.Register([new("reply", "Answer"), new("later", "Later")], Create));
        Assert.Equal(("gpui-system-notification-2", true), categories.Register([new("later", "Later"), new("reply", "Reply")], Create));

        Assert.Equal(["gpui-system-notification-0", "gpui-system-notification-1", "gpui-system-notification-2"], created);
        // macOS replaces the whole registered set, so every category so far is registered each time.
        Assert.Equal([1, 2, 3], categories.All.Select(c => (int)c));
    }

    [Fact]
    public void TheDefaultActionMeansTheBodyWasClicked()
    {
        const string defaultAction = "com.apple.UNNotificationDefaultActionIdentifier";
        Assert.Null(NotificationResponses.ResponseActionId(defaultAction, defaultAction));
        Assert.Equal("reply", NotificationResponses.ResponseActionId("reply", defaultAction));
    }
}
