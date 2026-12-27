namespace Gpui.Platform.iOS.Tests;

/// <summary>Ports of Rust's <c>application.rs</c> tests, plus how lifecycle phases reach windows.</summary>
public sealed class IosApplicationStateTests
{
    private sealed class FakeWindow(List<string> log, string name) : IIosSceneWindow
    {
        public Action? OnActive;

        public void NotifyVisibilityChange(WindowVisibility visibility) => log.Add($"{name} {visibility}");

        public void NotifyActiveStatusChange(bool active)
        {
            log.Add($"{name} active={active}");
            OnActive?.Invoke();
        }

        public void RequestFrame() => log.Add($"{name} frame");
    }

    [Fact]
    public void ABrowsingActivityDeliversItsUrlWithQueryAndFragment()
    {
        var state = new IosApplicationState();
        var received = new List<string>();
        state.OpenUrls.Set(urls => received.AddRange(urls));
        const string browsing = "NSUserActivityTypeBrowsingWeb";
        const string url = "https://example.com/thread/123?source=link#selection";
        state.ContinueUserActivity(browsing, browsing, null);
        Assert.Empty(received);
        state.ContinueUserActivity(browsing, browsing, url);
        Assert.Equal([url], received);
        state.ContinueUserActivity("com.example.edit", browsing, url);
        Assert.Equal([url], received);
    }

    [Fact]
    public void TheLaunchCallbackRunsOnceAndCanRegisterCallbacks()
    {
        var state = new IosApplicationState();
        int launches = 0;
        state.SetFinishLaunching(() =>
        {
            launches++;
            state.MemoryWarning.Set(() => { });
        });
        state.FinishLaunching();
        state.FinishLaunching();
        Assert.Equal(1, launches);
        Assert.NotNull(state.MemoryWarning.Take());
    }

    [Fact]
    public void ALifecycleCallbackReplacementSurvivesDispatch()
    {
        var state = new IosApplicationState();
        var events = new List<(int, AppLifecyclePhase)>();
        state.AppLifecycle.Set(phase =>
        {
            events.Add((0, phase));
            state.AppLifecycle.Set(next => events.Add((1, next)));
        });
        state.NotifyAppLifecycle(AppLifecyclePhase.Foreground);
        state.NotifyAppLifecycle(AppLifecyclePhase.Active);
        Assert.Equal([(0, AppLifecyclePhase.Foreground), (1, AppLifecyclePhase.Active)], events);
    }

    [Fact]
    public void TheMemoryWarningCallbackIsRestoredAfterDispatch()
    {
        var state = new IosApplicationState();
        int warnings = 0;
        state.MemoryWarning.Set(() =>
        {
            warnings++;
            state.Quit.Set(() => { });
        });
        state.NotifyMemoryWarning();
        state.NotifyMemoryWarning();
        Assert.Equal(2, warnings);
        Assert.NotNull(state.Quit.Take());
    }

    [Fact]
    public void LifecycleRemovalSurvivesReentrantDispatch()
    {
        var state = new IosApplicationState();
        var events = new List<AppLifecyclePhase>();
        state.AppLifecycle.Set(phase =>
        {
            events.Add(phase);
            state.AppLifecycle.Take();
            state.NotifyAppLifecycle(AppLifecyclePhase.Inactive);
        });
        state.NotifyAppLifecycle(AppLifecyclePhase.Disconnected);
        state.NotifyAppLifecycle(AppLifecyclePhase.Foreground);
        Assert.Equal([AppLifecyclePhase.Disconnected], events);
    }

    [Fact]
    public void ApplicationCallbacksAreNotSharedBetweenPlatforms()
    {
        var first = new IosApplicationState();
        var second = new IosApplicationState();
        int warnings = 0;
        first.MemoryWarning.Set(() => warnings++);
        second.NotifyMemoryWarning();
        Assert.Equal(0, warnings);
        first.NotifyMemoryWarning();
        Assert.Equal(1, warnings);
    }

    [Fact]
    public void LifecyclePhasesReachWindowsBeforeTheApp()
    {
        var state = new IosApplicationState();
        var log = new List<string>();
        state.RegisterWindow(new FakeWindow(log, "a"));
        state.AppLifecycle.Set(phase => log.Add($"app {phase}"));
        state.NotifyAppLifecycle(AppLifecyclePhase.Foreground);
        state.NotifyAppLifecycle(AppLifecyclePhase.Active);
        state.NotifyAppLifecycle(AppLifecyclePhase.Inactive);
        state.NotifyAppLifecycle(AppLifecyclePhase.Background);
        Assert.Equal([
            "a Visible", "app Foreground",
            "a active=True", "app Active",
            "a active=False", "app Inactive",
            "a active=False", "a Hidden", "app Background",
        ], log);
    }

    [Fact]
    public void AWindowClosedByAnActivationObserverIsSkipped()
    {
        var state = new IosApplicationState();
        var log = new List<string>();
        var a = new FakeWindow(log, "a");
        var b = new FakeWindow(log, "b");
        a.OnActive = () => state.UnregisterWindow(b);
        state.RegisterWindow(a);
        state.RegisterWindow(b);
        state.NotifyAppLifecycle(AppLifecyclePhase.Disconnected);
        Assert.Equal(["a active=False", "a Hidden"], log);
        Assert.Equal(1, state.WindowCount);
    }

    [Fact]
    public void AnEmptyUrlSetIsNotDelivered()
    {
        var state = new IosApplicationState();
        int deliveries = 0;
        state.OpenUrls.Set(_ => deliveries++);
        state.DeliverUrls([]);
        state.DeliverUrls(["myapp://open"]);
        Assert.Equal(1, deliveries);
    }
}
