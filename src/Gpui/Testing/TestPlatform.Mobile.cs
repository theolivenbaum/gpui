namespace Gpui.Testing;

// Mobile lifecycle notifications on the test platform.
public sealed partial class TestPlatform
{
    private Action<AppLifecyclePhase>? _appLifecycle;
    private Action? _memoryWarning;

    public void OnAppLifecycle(Action<AppLifecyclePhase> callback) => _appLifecycle = callback;

    public void OnMemoryWarning(Action callback) => _memoryWarning = callback;

    /// <summary>Reports a lifecycle transition, as iOS's scene delegate or Android's activity callbacks do.</summary>
    public void SimulateAppLifecycle(AppLifecyclePhase phase) => _appLifecycle?.Invoke(phase);

    /// <summary>Reports memory pressure, as <c>applicationDidReceiveMemoryWarning:</c> or <c>onTrimMemory</c> do.</summary>
    public void SimulateMemoryWarning() => _memoryWarning?.Invoke();

    /// <summary>The gesture services the test platform reports; null (the default tuning) unless a test sets them.</summary>
    public IPlatformGestures? Gestures { get; set; }
}
