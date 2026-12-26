namespace Gpui;

/// <summary>A button offered on a <see cref="SystemNotification"/> (Rust's <c>SystemNotificationAction</c>).</summary>
/// <param name="Id">Identifies the action in <see cref="SystemNotificationResponse.ActionId"/> when the user presses this button.</param>
/// <param name="Label">The button's user-visible label.</param>
public sealed record SystemNotificationAction(string Id, string Label);

/// <summary>
/// A notification posted to the operating system's notification center rather than rendered as in-app UI (Rust's
/// <c>SystemNotification</c>).
/// </summary>
/// <param name="Tag">
/// Stable identity for the notification: posting another with the same tag replaces it where the platform supports
/// it, and responses carry the tag back.
/// </param>
/// <param name="Title">The headline.</param>
/// <param name="Body">Text below the title.</param>
/// <param name="Actions">Buttons offered on the notification; platforms that can't show buttons leave them out.</param>
public sealed record SystemNotification(string Tag, string Title, string Body, IReadOnlyList<SystemNotificationAction> Actions)
{
    public bool Equals(SystemNotification? other) =>
        other is not null && Tag == other.Tag && Title == other.Title && Body == other.Body && Actions.SequenceEqual(other.Actions);

    public override int GetHashCode() => HashCode.Combine(Tag, Title, Body, Actions.Count);
}

/// <summary>The user's activation of a <see cref="SystemNotification"/> (Rust's <c>SystemNotificationResponse</c>).</summary>
/// <param name="Tag">The activated notification's <see cref="SystemNotification.Tag"/>.</param>
/// <param name="ActionId">The pressed button's <see cref="SystemNotificationAction.Id"/>, or null when the body was activated.</param>
public sealed record SystemNotificationResponse(string Tag, string? ActionId);

public sealed partial class App
{
    /// <summary>
    /// Sets the application's process-wide identity and user-visible name (Rust's <c>set_app_identity</c>): the
    /// identifier for mechanisms such as the Windows AppUserModelID, the name wherever the OS presents the app (on
    /// Linux, the notifications' app name). Call it once, early, before opening windows or posting notifications.
    /// </summary>
    public void SetAppIdentity(string identifier, string name) => PlatformCore.SetAppIdentity(identifier, name);

    /// <summary>
    /// Posts a notification to the OS's notification center (Rust's <c>show_system_notification</c>). One with the
    /// tag of an earlier one replaces it where the platform supports that. Does nothing without notification support.
    /// </summary>
    public void ShowSystemNotification(SystemNotification notification) => PlatformCore.ShowSystemNotification(notification);

    /// <summary>
    /// Removes the delivered or pending notification with this tag, where the platform can (Rust's
    /// <c>dismiss_system_notification</c>). Completes once the platform calls return.
    /// </summary>
    public Task DismissSystemNotification(string tag) => PlatformCore.DismissSystemNotification(tag);

    /// <summary>
    /// Sets the handler called when the user activates a system notification's body or one of its buttons (Rust's
    /// <c>on_system_notification_response</c>). A later registration replaces it.
    /// </summary>
    public void OnSystemNotificationResponse(Action<SystemNotificationResponse, App> callback) =>
        PlatformCore.OnSystemNotificationResponse(response => Updating(() => callback(response, this)));
}
