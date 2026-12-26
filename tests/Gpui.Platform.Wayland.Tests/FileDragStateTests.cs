using Gpui.Platform.Linux.Wayland;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>The incoming file drag's state machine (Rust's <c>DragState</c> tests); needs no compositor.</summary>
public sealed class FileDragStateTests
{
    private static readonly IReadOnlyList<string> Paths = ["/tmp/file"];

    // Port of Rust's motion_during_uri_read_updates_enter_and_drop_positions (66dc689).
    [Fact]
    public void MotionDuringUriReadUpdatesEnterAndDropPositions()
    {
        var drag = new FileDragState<string>();
        ulong generation = drag.BeginUriRead(new Point<Pixels>(120, 180));
        var latest = new Point<Pixels>(460, 180);
        // No window holds the drag while its file list loads, so nothing is reported yet.
        Assert.Null(drag.HandleMotion(latest));

        Assert.True(drag.IsUriReadCurrent(generation));
        FileDropEvent entered = drag.CompleteUriRead(1, "window A", Paths);
        Assert.Equal(FileDropPhase.Entered, entered.Phase);
        Assert.Equal(latest, entered.Position);

        Assert.Equal(("window A", (nint)1, FileDropPhase.Submit, latest),
            drag.End(FileDropPhase.Submit) is var (window, offer, submit) ? (window, offer, submit.Phase, submit.Position) : default);
        Assert.Null(drag.Window);
    }

    // Port of Rust's leave_discards_pending_drag_uri_read and stale_completion_preserves_newer_drag_destination.
    [Fact]
    public void LeaveSupersedesTheReadInFlight()
    {
        var drag = new FileDragState<string>();
        ulong first = drag.BeginUriRead(default);
        Assert.Null(drag.End(FileDropPhase.Exited));
        Assert.False(drag.IsUriReadCurrent(first));

        ulong second = drag.BeginUriRead(default);
        Assert.True(drag.IsUriReadCurrent(second));
        Assert.False(drag.IsUriReadCurrent(first));
        drag.CompleteUriRead(2, "window B", Paths);
        Assert.Equal("window B", drag.Window);
        Assert.Equal(("window B", FileDropPhase.Pending), drag.HandleMotion(new Point<Pixels>(5, 6)) is var (w, e) ? (w, e.Phase) : default);
    }
}
