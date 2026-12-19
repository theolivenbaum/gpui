namespace Gpui;

/// <summary>A keystroke after it was dispatched, and the action it triggered, if any (GPUI's <c>KeystrokeEvent</c>).</summary>
public sealed record KeystrokeEvent(Keystroke Keystroke, IAction? Action);

public sealed partial class App
{
    private readonly List<(ulong Id, Action<KeystrokeEvent, Window, App> Observer)> _keystrokeObservers = [];
    private ulong _nextKeystrokeObserverId;

    /// <summary>
    /// Calls <paramref name="observer"/> after every key down a window dispatches, whether or not a
    /// binding or listener handled it. Port of <c>observe_keystrokes</c>.
    /// </summary>
    public Subscription ObserveKeystrokes(Action<KeystrokeEvent, Window, App> observer)
    {
        ulong id = _nextKeystrokeObserverId++;
        _keystrokeObservers.Add((id, observer));
        return new Subscription(() => _keystrokeObservers.RemoveAll(o => o.Id == id));
    }

    internal void DispatchKeystrokeObservers(KeystrokeEvent evt, Window window)
    {
        if (_keystrokeObservers.Count == 0)
        {
            return;
        }
        foreach (var (_, observer) in _keystrokeObservers.ToArray())
        {
            observer(evt, window, this);
        }
    }

    /// <summary>The platform's active keyboard layout.</summary>
    public KeyboardLayout KeyboardLayout => PlatformCore.KeyboardLayout;
}
