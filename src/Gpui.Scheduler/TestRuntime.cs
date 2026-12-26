namespace Gpui.Scheduler;

/// <summary>
/// Owns a test's <see cref="TestDispatcher"/> (gpui_scheduler's <c>TestRuntime</c>): disposing it cancels every pending
/// task without running it, and anything queued afterwards — from destructors, late wakes or other threads — is dropped
/// unrun. <see cref="Finish"/> also reports non-determinism. Keep it alive until the test's apps have shut down;
/// <c>GpuiTest</c> and <c>GpuiTest.Property</c> do this for you.
/// </summary>
public sealed class TestRuntime(ulong seed) : IDisposable
{
    /// <summary>The scheduler this runtime owns.</summary>
    public TestDispatcher Scheduler { get; } = new(seed);

    /// <summary>Ends the test: throws the first non-determinism the scheduler saw, then cancels pending tasks (Rust's <c>finish</c>).</summary>
    public void Finish()
    {
        try
        {
            Scheduler.CheckDeterminism();
        }
        finally
        {
            Dispose();
        }
    }

    /// <summary>Cancels every pending task without running it; later work is dropped unrun.</summary>
    public void Dispose() => Scheduler.Shutdown();
}
