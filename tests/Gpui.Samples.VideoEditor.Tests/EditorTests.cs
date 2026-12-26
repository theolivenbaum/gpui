using Gpui.Samples.VideoEditor.Views;

namespace Gpui.Samples.VideoEditor.Tests;

/// <summary>The editor window driven through simulated input on the test platform.</summary>
public class EditorTests
{
    private static (TestAppContext Cx, TestWindowHandle<EditorView> Window, EditorView View) Open(Project? project = null)
    {
        var cx = new TestAppContext(0);
        cx.Update(SampleApp.Install);
        cx.Update(EditorView.BindKeys);
        Project demo = project ?? DemoProject.Create();
        TestWindowHandle<EditorView> window = cx.OpenWindow((w, a) => EditorView.Build(w, a, demo), new Size<Pixels>(1320, 840));
        cx.RunUntilParked();
        window.DrawIfDirty();
        EditorView view = window.RootView.Read(cx.App);
        cx.Update(app => window.Window.Focus(view.FocusHandle));
        window.DrawIfDirty();
        return (cx, window, view);
    }

    private static Point<Pixels> Center(Bounds<Pixels> b) => new(b.Left + (b.Size.Width / 2), b.Top + (b.Size.Height / 2));

    private static Point<Pixels> P(float x, float y) => new(Px(x), Px(y));

    private static ClipId ClipNamed(EditorView view, string name, TrackId? track = null) =>
        view.Project.Tracks.Where(t => track is null || t.Id == track).SelectMany(t => t.Clips).First(c => c.Name == name).Id;

    [Fact]
    public void OpensAndPaintsThePreviewAtTheWindowsPixelSize()
    {
        (_, _, EditorView view) = Open();
        Assert.True(view.PreviewRenders >= 1);
        VideoFrame frame = view.PreviewFrame!;
        Assert.True(frame.Width > 400 && frame.Height > 200);
        Assert.InRange((double)frame.Width / frame.Height, 1.7, 1.85);
        Assert.True(frame.Pixels.ToArray().Distinct().Count() > 100, "the preview shows a real frame");
        Assert.True(view.LayoutBounds.ContainsKey("lanes"));
        // The whole 26 s project fits the timeline on open.
        Assert.True(view.TimeToWindowX(view.Project.Duration) <= view.LayoutBounds["lanes"].Right.Value);
    }

    [Fact]
    public void PreviewIsCachedUntilSomethingChanges()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        int renders = view.PreviewRenders;
        window.Refresh();
        window.DrawIfDirty();
        Assert.Equal(renders, view.PreviewRenders);
        window.SimulateKeystrokes("right");
        Assert.Equal(renders + 1, view.PreviewRenders);
        _ = cx;
    }

    [Fact]
    public void ClickingAClipSelectsItAndSplitDeleteUndoWork()
    {
        (_, TestWindowHandle<EditorView> window, EditorView view) = Open();
        ClipId aurora = ClipNamed(view, "Northern Lights", DemoProject.VideoTrack);
        Bounds<Pixels> bounds = view.ClipBounds(aurora)!.Value;
        window.SimulateClick(Center(bounds));
        Assert.Equal(aurora, view.Selected);
        Assert.Equal(InspectorTab.Clip, view.Tab);
        Assert.Null(view.Drag);
        Assert.Equal(6.5, view.Project.Clip(aurora)!.Start);

        // Put the playhead inside the clip (the click also left it where it was) and split.
        int clips = view.Project.AllClips.Count();
        window.SimulateClick(P(view.TimeToWindowX(10), view.LayoutBounds["lanes"].Top.Value + 10));
        Assert.Equal(10, view.Playhead, 1);
        Assert.Equal(6.5, view.Project.Clip(aurora)!.Start);
        window.SimulateClick(Center(view.ClipBounds(aurora)!.Value));
        Assert.Equal((10.0, 6.5), (view.Playhead, view.Project.Clip(aurora)!.Start));
        window.SimulateKeystrokes("s");
        Assert.Equal(clips + 1, view.Project.AllClips.Count());
        Assert.Equal(10 - 6.5, view.Project.Clip(aurora)!.Duration, 1);

        window.SimulateKeystrokes("backspace");
        Assert.Null(view.Project.Clip(aurora));
        Assert.Null(view.Selected);

        window.SimulateKeystrokes("secondary-z");
        Assert.NotNull(view.Project.Clip(aurora));
        window.SimulateKeystrokes("secondary-z");
        Assert.Equal(clips, view.Project.AllClips.Count());
        window.SimulateKeystrokes("secondary-shift-z");
        Assert.Equal(clips + 1, view.Project.AllClips.Count());
    }

    [Fact]
    public void DraggingAClipMovesItAndSnapsToEdges()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        ClipId inset = ClipNamed(view, "Orbits inset");
        Clip before = view.Project.Clip(inset)!;
        Point<Pixels> start = Center(view.ClipBounds(inset)!.Value);
        double pps = view.PixelsPerSecond;
        window.SimulateMouseMove(start);
        window.Visual.SimulateMouseDown(start);
        // 1.5 s to the right, in two steps (one undo step for the whole drag).
        window.Visual.SimulateMouseMove(P(start.X.Value + (float)(0.7 * pps), start.Y.Value), MouseButton.Left);
        window.Visual.SimulateMouseMove(P(start.X.Value + (float)(1.5 * pps), start.Y.Value), MouseButton.Left);
        window.Visual.SimulateMouseUp(P(start.X.Value + (float)(1.5 * pps), start.Y.Value));
        Clip after = view.Project.Clip(inset)!;
        Assert.Equal(before.Start + 1.5, after.Start, 1);
        Assert.Null(view.Drag);

        // Drag so the start lands just past a video cut (14 s): it snaps onto it.
        start = Center(view.ClipBounds(inset)!.Value);
        double delta = 14.08 - after.Start;
        window.Visual.SimulateMouseDown(start);
        window.Visual.SimulateMouseMove(P(start.X.Value + (float)(delta * pps), start.Y.Value), MouseButton.Left);
        Assert.Equal(14, view.Project.Clip(inset)!.Start, 6);
        Assert.Equal(14, view.SnapGuide!.Value, 6);
        window.Visual.SimulateMouseUp(P(start.X.Value + (float)(delta * pps), start.Y.Value));
        Assert.Null(view.SnapGuide);

        window.SimulateKeystrokes("secondary-z");
        Assert.Equal(after.Start, view.Project.Clip(inset)!.Start, 6);
        window.SimulateKeystrokes("secondary-z");
        Assert.Equal(before.Start, view.Project.Clip(inset)!.Start, 6);
        _ = cx;
    }

    [Fact]
    public void DraggingAClipOntoAnotherTrackMovesItThere()
    {
        (_, TestWindowHandle<EditorView> window, EditorView view) = Open();
        ClipId inset = ClipNamed(view, "Orbits inset");
        Point<Pixels> start = Center(view.ClipBounds(inset)!.Value);
        // Down onto the video track, over the Northern Lights clip: blocked there, so it stays on its track...
        (float top, float bottom) = view.TrackRows(DemoProject.TitlesTrack)!.Value;
        window.Visual.SimulateMouseDown(start);
        // ...and titles don't take video: dragging over the titles track keeps it on the overlay track.
        window.Visual.SimulateMouseMove(P(start.X.Value, (top + bottom) / 2), MouseButton.Left);
        window.Visual.SimulateMouseUp(P(start.X.Value, (top + bottom) / 2));
        Assert.Equal(DemoProject.OverlayTrack, view.Project.Find(inset)!.Value.Track.Id);

        // Move it right after the end of the project on the video track: free there.
        (top, bottom) = view.TrackRows(DemoProject.VideoTrack)!.Value;
        start = Center(view.ClipBounds(inset)!.Value);
        float target = view.TimeToWindowX(26) + (float)(view.Project.Clip(inset)!.Duration / 2 * view.PixelsPerSecond) + 1;
        window.Visual.SimulateMouseDown(start);
        window.Visual.SimulateMouseMove(P(target, (top + bottom) / 2), MouseButton.Left);
        window.Visual.SimulateMouseUp(P(target, (top + bottom) / 2));
        Assert.Equal(DemoProject.VideoTrack, view.Project.Find(inset)!.Value.Track.Id);
        Assert.Equal(26, view.Project.Clip(inset)!.Start, 6);
    }

    [Fact]
    public void DraggingAnEdgeTrimsTheClipWithinItsNeighbors()
    {
        (_, TestWindowHandle<EditorView> window, EditorView view) = Open();
        ClipId waves = ClipNamed(view, "Ocean Waves");
        Clip before = view.Project.Clip(waves)!;
        Bounds<Pixels> b = view.ClipBounds(waves)!.Value;
        var edge = P(b.Right.Value - 2, Center(b).Y.Value);
        window.Visual.SimulateMouseDown(edge);
        Assert.Equal(DragKind.TrimEnd, view.Drag!.Kind);
        // Pull the end 1.2 s left (Shift: no snapping).
        window.Visual.SimulateMouseMove(P(edge.X.Value - (float)(1.2 * view.PixelsPerSecond), edge.Y.Value), MouseButton.Left, Modifiers.Shift);
        window.Visual.SimulateMouseUp(edge);
        Assert.Equal(before.Duration - 1.2, view.Project.Clip(waves)!.Duration, 1);

        // The start edge can't pass the previous clip's end.
        b = view.ClipBounds(waves)!.Value;
        edge = P(b.Left.Value + 2, Center(b).Y.Value);
        window.Visual.SimulateMouseDown(edge);
        Assert.Equal(DragKind.TrimStart, view.Drag!.Kind);
        window.Visual.SimulateMouseMove(P(edge.X.Value - (float)(3 * view.PixelsPerSecond), edge.Y.Value), MouseButton.Left);
        window.Visual.SimulateMouseUp(edge);
        Clip trimmed = view.Project.Clip(waves)!;
        Assert.Equal(before.Start, trimmed.Start, 6);
    }

    [Fact]
    public void PlaybackFollowsTheExecutorClock()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        window.SimulateKeystrokes("home");
        Assert.Equal(0, view.Playhead);
        window.SimulateKeystrokes("space");
        Assert.True(view.Playing);
        int renders = view.PreviewRenders;
        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.InRange(view.Playhead, 0.95, 1.05);
        Assert.True(view.PreviewRenders > renders);
        window.SimulateKeystrokes("space");
        Assert.False(view.Playing);
        double paused = view.Playhead;
        cx.AdvanceClock(TimeSpan.FromSeconds(1));
        cx.RunUntilParked();
        Assert.Equal(paused, view.Playhead);

        // Playing to the end stops there.
        window.SimulateKeystrokes("end left left left space");
        cx.AdvanceClock(TimeSpan.FromSeconds(2));
        cx.RunUntilParked();
        Assert.False(view.Playing);
        Assert.Equal(view.Project.Duration, view.Playhead, 6);
    }

    [Fact]
    public void TransportKeysStepAndJumpBetweenEdits()
    {
        (_, TestWindowHandle<EditorView> window, EditorView view) = Open();
        window.SimulateKeystrokes("home right right");
        Assert.Equal(2.0 / 30, view.Playhead, 6);
        window.SimulateKeystrokes("down");
        Assert.Equal(0.6, view.Playhead, 6); // the first title starts at 0.6 s
        window.SimulateKeystrokes("down down");
        Assert.Equal(6.5, view.Playhead, 6);
        window.SimulateKeystrokes("up");
        Assert.Equal(5.0, view.Playhead, 6);
        window.SimulateKeystrokes("end");
        Assert.Equal(26, view.Playhead, 6);
    }

    [Fact]
    public void InspectorSlidersEditTheSelectedClipInOneUndoStep()
    {
        (_, TestWindowHandle<EditorView> window, EditorView view) = Open();
        ClipId inset = ClipNamed(view, "Orbits inset");
        window.SimulateClick(Center(view.ClipBounds(inset)!.Value));
        Bounds<Pixels> slider = view.LayoutBounds["opacity"];
        var left = P(slider.Left.Value + 1, Center(slider).Y.Value);
        window.Visual.SimulateMouseDown(Center(slider));
        Assert.Equal(0.5, view.Project.Clip(inset)!.Opacity, 2);
        window.Visual.SimulateMouseMove(left, MouseButton.Left);
        window.Visual.SimulateMouseMove(P(slider.Left.Value - 40, left.Y.Value), MouseButton.Left);
        window.Visual.SimulateMouseUp(left);
        Assert.Equal(0, view.Project.Clip(inset)!.Opacity, 6);
        window.SimulateKeystrokes("secondary-z");
        Assert.Equal(1, view.Project.Clip(inset)!.Opacity, 6);
    }

    [Fact]
    public void EditingATitleUpdatesTheClipText()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        ClipId title = view.Project.AllClips.First(c => c.Text == "Golden Hour").Id;
        window.SimulateClick(Center(view.ClipBounds(title)!.Value));
        Assert.Equal("Golden Hour", view.TitleField.Read(cx.App).Content);
        cx.Update(_ => window.Window.Focus(view.TitleField.Read(cx.App).FocusHandle));
        window.SimulateKeystrokes("end");
        window.SimulateInput("s now");
        Assert.Equal("Golden Hours now", view.Project.Clip(title)!.Text);
        // Typing a space or "s" in the field didn't play or split.
        Assert.False(view.Playing);
        window.SimulateKeystrokes("backspace backspace backspace backspace");
        Assert.Equal("Golden Hours", view.Project.Clip(title)!.Text);
        // The whole typing session is one undo step.
        cx.Update(_ => window.Window.Focus(view.FocusHandle));
        window.SimulateKeystrokes("secondary-z");
        Assert.Equal("Golden Hour", view.Project.Clip(title)!.Text);
        Assert.Equal("Golden Hour", view.TitleField.Read(cx.App).Content);
    }

    [Fact]
    public void CanvasTabChangesTheBackground()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        window.RootView.Update(cx.App, (v, c) =>
        {
            v.Tab = InspectorTab.Canvas;
            c.Notify();
        });
        window.DrawIfDirty();
        Bounds<Pixels> padding = view.LayoutBounds["padding"];
        window.Visual.SimulateMouseDown(P(padding.Left.Value + 1, Center(padding).Y.Value));
        window.Visual.SimulateMouseUp(P(padding.Left.Value + 1, Center(padding).Y.Value));
        Assert.Equal(0, view.Project.Canvas.Padding, 2);
        Assert.True(view.History.CanUndo);
    }

    [Fact]
    public void MediaCanBeAddedAtThePlayhead()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        window.SimulateKeystrokes("end");
        AssetId pulse = view.Project.Assets.First(a => a.Name == "Soft Pulse").Id;
        window.RootView.Update(cx.App, (v, c) => v.AddToTimeline(pulse, v.Playhead, null, c));
        Clip added = view.Project.AllClips.Single(c => c.Asset == pulse);
        Assert.Equal(26, added.Start, 6);
        Assert.Equal(DemoProject.AudioTrack, view.Project.Find(added.Id)!.Value.Track.Id);
        Assert.Equal(added.Id, view.Selected);
    }

    [Fact]
    public void DraggingFromTheBinDropsOnTheTrackUnderTheMouse()
    {
        (_, TestWindowHandle<EditorView> window, EditorView view) = Open();
        AssetId waves = view.Project.Assets.First(a => a.Name == "Ocean Waves").Id;
        Point<Pixels> from = Center(view.LayoutBounds[$"media-{waves.Value}"]);
        (float top, float bottom) = view.TrackRows(DemoProject.OverlayTrack)!.Value;
        var to = P(view.TimeToWindowX(18), (top + bottom) / 2);
        window.Visual.SimulateMouseMove(from);
        window.Visual.SimulateMouseDown(from);
        window.Visual.SimulateMouseMove(P(from.X.Value + 40, from.Y.Value + 40), MouseButton.Left);
        window.Visual.SimulateMouseMove(to, MouseButton.Left);
        window.Visual.SimulateMouseUp(to);
        Clip added = view.Project.Track(DemoProject.OverlayTrack)!.Clips.Single(c => c.Asset == waves);
        Assert.Equal(18, added.Start, 1);
        Assert.Equal(added.Id, view.Selected);
    }

    [Fact]
    public void ExportSheetOpensWithDefaultsAndCloses()
    {
        (TestAppContext cx, TestWindowHandle<EditorView> window, EditorView view) = Open();
        window.RootView.Update(cx.App, (v, c) => v.OpenExport(window.Window, c));
        window.DrawIfDirty();
        Assert.NotNull(view.Export);
        Assert.Equal((1920, 1080), EditorView.ExportSize(view.Project.Canvas, 1080));
        Assert.Equal((720, 1280), EditorView.ExportSize(view.Project.Canvas with { Width = 1080, Height = 1920 }, 720));
        Assert.EndsWith(view.Export!.Format == Media.ExportFormat.Mp4 ? ".mp4" : " frames", view.Export.OutputPath, StringComparison.Ordinal);
        window.RootView.Update(cx.App, (v, c) => v.CloseExport(c));
        Assert.Null(view.Export);
    }

    [Fact]
    public void ScrollingPansAndModifierScrollZooms()
    {
        (_, TestWindowHandle<EditorView> window, EditorView view) = Open();
        Bounds<Pixels> lanes = view.LayoutBounds["lanes"];
        double zoom = view.PixelsPerSecond;
        window.SimulateKeystrokes("secondary-= secondary-=");
        Assert.Equal(zoom * 1.25 * 1.25, view.PixelsPerSecond, 3);
        window.SimulateScroll(Center(lanes), P(0, -200));
        Assert.True(view.ScrollSeconds > 0);
    }
}
