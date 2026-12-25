using Gpui.Scheduler;

namespace Gpui.Testing;

/// <summary>
/// Configures a test app with its own foreground session (Rust's <c>TestAppBuilder</c>): from
/// <see cref="TestAppContext.Builder"/> for a standalone app (seed from <c>SEED</c>, default 0), or
/// <see cref="TestAppContext.NewAppBuilder"/> for a peer on an existing scheduler.
/// </summary>
public sealed class TestAppBuilder
{
    private ulong? _seed;
    private TestDispatcher? _scheduler;
    private string? _testFunctionName;
    private IPlatformTextSystem? _textSystem;
    private IAssetSource? _assets;

    internal TestAppBuilder(TestDispatcher? scheduler, string? testFunctionName)
    {
        _scheduler = scheduler;
        _testFunctionName = testFunctionName;
    }

    /// <summary>Selects an independent scheduler with this seed, replacing any shared scheduler.</summary>
    public TestAppBuilder WithSeed(ulong seed)
    {
        (_seed, _scheduler, _testFunctionName) = (seed, null, null);
        return this;
    }

    /// <summary>Joins an existing scheduler in a fresh foreground session, replacing any seed.</summary>
    public TestAppBuilder WithScheduler(TestDispatcher scheduler)
    {
        (_seed, _scheduler, _testFunctionName) = (null, scheduler, null);
        return this;
    }

    /// <summary>Replaces the default fake text system (<see cref="TestTextSystem"/>), e.g. with a real one.</summary>
    public TestAppBuilder WithTextSystem(IPlatformTextSystem textSystem)
    {
        _textSystem = textSystem;
        return this;
    }

    /// <summary>Supplies assets to the app.</summary>
    public TestAppBuilder WithAssets(IAssetSource assets)
    {
        _assets = assets;
        return this;
    }

    /// <summary>Starts the configured app.</summary>
    public TestAppContext Build()
    {
        TestDispatcher scheduler = _scheduler ?? (_seed is { } seed ? new TestDispatcher(seed) : TestDispatcher.FromEnvironment());
        var cx = new TestAppContext(scheduler, _textSystem, _testFunctionName);
        if (_assets is { } assets)
        {
            cx.App.SetAssetSource(assets);
        }
        return cx;
    }
}
