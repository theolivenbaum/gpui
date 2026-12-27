namespace Gpui.Platform.MacOS.Tests;

/// <summary>
/// Work AppKit callbacks defer must not wait for an unrelated event: under Darling a window manager's close request
/// reached <c>windowShouldClose:</c> inside <c>nextEventMatchingMask:</c>, and the window closed only at the next
/// mouse click.
/// </summary>
public sealed class DeferredActionsTests
{
    [Fact]
    public void TheFirstDeferredActionWakesTheEventLoopAndLaterOnesDoNot()
    {
        int wakes = 0;
        var actions = new DeferredActions(() => wakes++);
        var ran = new List<int>();
        actions.Enqueue(() => ran.Add(1));
        Assert.Equal(1, wakes);
        actions.Enqueue(() => ran.Add(2));
        Assert.Equal(1, wakes);

        while (actions.TryDequeue(out Action? action))
        {
            action();
        }
        Assert.Equal([1, 2], ran);

        // Once drained, the next callback's work wakes the loop again.
        actions.Enqueue(() => ran.Add(3));
        Assert.Equal(2, wakes);
    }
}
