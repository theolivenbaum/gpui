namespace Gpui.Platform.MacOS;

/// <summary>
/// Work that AppKit callbacks record for the event loop to apply once the callback has returned (platform callbacks
/// never update the app synchronously). AppKit calls some of them from run loop sources while the loop waits in
/// <c>nextEventMatchingMask:untilDate:inMode:dequeue:</c> rather than from <c>sendEvent:</c> (accessibility requests,
/// notifications, a window manager's close request under Darling), and no event follows to end that wait: the first
/// action recorded therefore wakes the loop. Main thread only.
/// </summary>
internal sealed class DeferredActions(Action wakeEventLoop)
{
    private readonly Queue<Action> _actions = new();

    public void Enqueue(Action action)
    {
        _actions.Enqueue(action);
        if (_actions.Count == 1)
        {
            wakeEventLoop();
        }
    }

    public bool TryDequeue([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out Action action) => _actions.TryDequeue(out action);
}
