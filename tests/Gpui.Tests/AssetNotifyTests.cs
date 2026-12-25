using System.Runtime.CompilerServices;

namespace Gpui.Tests;

/// <summary>
/// Upstream 3c84fe6 (#799): a load that lands after its waiting view was released leaves no per-entity notification
/// state behind. The port never kept Rust's per-entity invalidator map, so this is a regression test only.
/// </summary>
public sealed class AssetNotifyTests
{
    private sealed class PendingAsset : IAsset<int, int>
    {
        public static TaskCompletionSource<int> Completion { get; set; } = new();

        public static Task<int> Load(int source, App cx) => Completion.Task;
    }

    private sealed class View;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (EntityId Id, WeakReference Handle) WaitWithAView(TestAppContext cx)
    {
        Entity<View> view = cx.New(() => new View());
        cx.Update(app => Assert.False(app.AssetCache().Entry<PendingAsset, int, int>(5, app).TryUse(view.EntityId, out _)));
        return (view.EntityId, new WeakReference(view));
    }

    [Fact]
    public void LoadLandingAfterItsViewIsReleasedLeavesNoNotificationEntry()
    {
        var cx = new TestAppContext(0);
        PendingAsset.Completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        (EntityId viewId, WeakReference handle) = WaitWithAView(cx);

        cx.App.CollectReleasedEntities();
        Assert.False(handle.IsAlive);
        Assert.False(cx.App.HasNotificationEntry(viewId));

        PendingAsset.Completion.SetResult(42);
        cx.RunUntilParked();

        Assert.False(cx.App.HasNotificationEntry(viewId));
    }
}
