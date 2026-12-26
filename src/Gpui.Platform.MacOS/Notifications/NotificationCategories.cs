namespace Gpui.Platform.MacOS.Notifications;

/// <summary>
/// The notification categories registered so far (Rust's <c>NotificationCenter::categories</c>): notifications with the
/// same buttons share one, because macOS replaces the whole registered set whenever a category is added, so the union
/// of every category is registered each time a new one appears.
/// </summary>
internal sealed class NotificationCategories
{
    private readonly List<(SystemNotificationAction[] Actions, string Identifier, nint Category)> _categories = [];

    public int Count => _categories.Count;

    /// <summary>All registered categories, in the order they were added.</summary>
    public IEnumerable<nint> All => _categories.Select(c => c.Category);

    /// <summary>
    /// The identifier of the category for <paramref name="actions"/>, registering a new one (named
    /// <c>gpui-system-notification-N</c>, N counting from 0) with <paramref name="create"/> if there is none. Returns
    /// whether it was new, in which case the caller registers <see cref="All"/> with the notification center.
    /// </summary>
    public (string Identifier, bool Added) Register(IReadOnlyList<SystemNotificationAction> actions, Func<string, nint> create)
    {
        foreach ((SystemNotificationAction[] known, string identifier, _) in _categories)
        {
            if (known.AsSpan().SequenceEqual(actions is SystemNotificationAction[] array ? array : [.. actions]))
            {
                return (identifier, false);
            }
        }
        string id = "gpui-system-notification-" + _categories.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _categories.Add(([.. actions], id, create(id)));
        return (id, true);
    }
}

internal static class NotificationResponses
{
    /// <summary>
    /// What a response's <c>actionIdentifier</c> means: null for <c>UNNotificationDefaultActionIdentifier</c> (the body
    /// was clicked), else the button's id. The dismiss identifier never arrives: GPUI's categories don't ask for it.
    /// </summary>
    public static string? ResponseActionId(string actionIdentifier, string defaultActionIdentifier) =>
        actionIdentifier == defaultActionIdentifier ? null : actionIdentifier;
}
