namespace Gpui.Samples.VideoEditor.Tests;

/// <summary>The editing model: Cut's commands, validation and snapshot undo.</summary>
public class EditsTests
{
    private static (Project Project, AssetId Video, AssetId Title, AssetId Audio) Setup()
    {
        Project p = DemoProject.Empty();
        (p, AssetId video) = Edits.AddAsset(p, DemoProject.Generated("Clip", GeneratorKind.Aurora, 10));
        (p, AssetId title) = Edits.AddAsset(p, new MediaAsset { Id = default, Name = "Title", Kind = MediaKind.Title, Duration = double.PositiveInfinity });
        (p, AssetId audio) = Edits.AddAsset(p, new MediaAsset { Id = default, Name = "Tone", Kind = MediaKind.Audio, Duration = 8, Generator = GeneratorKind.Pulse });
        return (p, video, title, audio);
    }

    [Fact]
    public void AddClipTakesTheFirstFreeSpotAndChecksTheTrackKind()
    {
        (Project p, AssetId video, AssetId title, _) = Setup();
        (p, ClipId a) = Edits.AddClip(p, DemoProject.VideoTrack, video, 0, 4);
        (p, ClipId b) = Edits.AddClip(p, DemoProject.VideoTrack, video, 2, 3);
        Assert.Equal(4, p.Clip(b)!.Start);
        Assert.Equal(7, p.Duration);
        Assert.Throws<EditException>(() => Edits.AddClip(p, DemoProject.VideoTrack, title, 0));
        Assert.Throws<EditException>(() => Edits.AddClip(p, DemoProject.AudioTrack, video, 0));
        // Titles are stills: 5 s by default, and carry their text.
        (p, ClipId t) = Edits.AddClip(p, DemoProject.TitlesTrack, title, 1);
        Assert.Equal((5.0, "Title"), (p.Clip(t)!.Duration, p.Clip(t)!.Text));
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void MoveRejectsOverlapsAndIncompatibleTracks()
    {
        (Project p, AssetId video, _, _) = Setup();
        (p, ClipId a) = Edits.AddClip(p, DemoProject.VideoTrack, video, 0, 4);
        (p, ClipId b) = Edits.AddClip(p, DemoProject.VideoTrack, video, 6, 2);
        Assert.Throws<EditException>(() => Edits.MoveClip(p, b, DemoProject.VideoTrack, 3));
        Assert.Throws<EditException>(() => Edits.MoveClip(p, b, DemoProject.TitlesTrack, 3));
        Assert.Throws<EditException>(() => Edits.MoveClip(p, b, DemoProject.VideoTrack, -1));
        Project moved = Edits.MoveClip(p, b, DemoProject.OverlayTrack, 1);
        Assert.Equal(DemoProject.OverlayTrack, moved.Find(b)!.Value.Track.Id);
        Assert.Equal(1, moved.Clip(b)!.Start);
        Assert.Single(moved.Track(DemoProject.VideoTrack)!.Clips);
        Assert.Equal(a, moved.Track(DemoProject.VideoTrack)!.Clips[0].Id);
    }

    [Fact]
    public void TrimMovesTheSourceInPointWithTheStartEdgeAndStaysInsideTheMedia()
    {
        (Project p, AssetId video, _, _) = Setup();
        (p, ClipId a) = Edits.AddClip(p, DemoProject.VideoTrack, video, 2, 6);
        Project trimmed = Edits.TrimClip(p, a, 3, 8);
        Assert.Equal((3.0, 5.0, 1.0), (trimmed.Clip(a)!.Start, trimmed.Clip(a)!.Duration, trimmed.Clip(a)!.SourceIn));
        // Back out again, then too far: before the media's first frame.
        Assert.Equal(0, Edits.TrimClip(trimmed, a, 2, 8).Clip(a)!.SourceIn);
        Assert.Throws<EditException>(() => Edits.TrimClip(trimmed, a, 1, 8));
        // The media is 10 s long.
        Assert.Throws<EditException>(() => Edits.TrimClip(p, a, 2, 12.5));
        Assert.Throws<EditException>(() => Edits.TrimClip(p, a, 4, 4.01));
        (double minStart, double maxEnd) = Edits.TrimLimits(p, a);
        Assert.Equal((2.0, 12.0), (minStart, maxEnd));
    }

    [Fact]
    public void TrimLimitsStopAtNeighbors()
    {
        (Project p, AssetId video, _, _) = Setup();
        (p, ClipId a) = Edits.AddClip(p, DemoProject.VideoTrack, video, 0, 3);
        (p, ClipId b) = Edits.AddClip(p, DemoProject.VideoTrack, video, 5, 2);
        p = Edits.UpdateClip(p, b, c => c with { SourceIn = 4 });
        (p, ClipId c) = Edits.AddClip(p, DemoProject.VideoTrack, video, 8, 1);
        Assert.Equal((3.0, 8.0), Edits.TrimLimits(p, b));
        Assert.Throws<EditException>(() => Edits.TrimClip(p, b, 5, 8.5));
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void SplitCutsAClipInTwoContinuousHalves()
    {
        (Project p, AssetId video, _, _) = Setup();
        (p, ClipId a) = Edits.AddClip(p, DemoProject.VideoTrack, video, 1, 6);
        p = Edits.UpdateClip(p, a, c => c with { SourceIn = 0.5, Opacity = 0.7 });
        (Project split, ClipId right) = Edits.SplitClip(p, a, 3);
        Clip left = split.Clip(a)!, r = split.Clip(right)!;
        Assert.Equal((1.0, 2.0, 0.5), (left.Start, left.Duration, left.SourceIn));
        Assert.Equal((3.0, 4.0, 2.5, 0.7), (r.Start, r.Duration, r.SourceIn, r.Opacity));
        Assert.Throws<EditException>(() => Edits.SplitClip(p, a, 1));
        Assert.Throws<EditException>(() => Edits.SplitClip(p, a, 7));
        // SplitAt splits every clip under the playhead unless one is named.
        (p, _) = Edits.AddClip(p, DemoProject.OverlayTrack, video, 2, 4);
        Assert.Equal(4, Edits.SplitAt(p, 3).AllClips.Count());
        Assert.Equal(3, Edits.SplitAt(p, 3, a).AllClips.Count());
        Assert.Throws<EditException>(() => Edits.SplitAt(p, 20));
    }

    [Fact]
    public void RippleDeleteClosesTheGap()
    {
        (Project p, AssetId video, _, _) = Setup();
        (p, ClipId a) = Edits.AddClip(p, DemoProject.VideoTrack, video, 0, 2);
        (p, ClipId b) = Edits.AddClip(p, DemoProject.VideoTrack, video, 2, 3);
        (p, ClipId c) = Edits.AddClip(p, DemoProject.VideoTrack, video, 6, 1);
        Project rippled = Edits.RippleDelete(p, b);
        Assert.Null(rippled.Clip(b));
        Assert.Equal(3, rippled.Clip(c)!.Start);
        Assert.Equal(0, rippled.Clip(a)!.Start);
        Project deleted = Edits.DeleteClip(p, b);
        Assert.Equal(6, deleted.Clip(c)!.Start);
    }

    [Fact]
    public void UpdateClipClampsPropertiesAndRefusesTimingChanges()
    {
        (Project p, AssetId video, _, _) = Setup();
        (p, ClipId a) = Edits.AddClip(p, DemoProject.VideoTrack, video, 0, 2);
        Project updated = Edits.UpdateClip(p, a, c => c with { Opacity = 3, Scale = 0, X = 9 });
        Assert.Equal((1.0, 0.05, 1.0), (updated.Clip(a)!.Opacity, updated.Clip(a)!.Scale, updated.Clip(a)!.X));
        Assert.Throws<EditException>(() => Edits.UpdateClip(p, a, c => c with { Start = 1 }));
    }

    [Fact]
    public void HistoryUndoesRedoesAndCoalescesGestures()
    {
        (Project p, AssetId video, _, _) = Setup();
        (p, ClipId a) = Edits.AddClip(p, DemoProject.VideoTrack, video, 0, 2);
        var history = new EditHistory(p);
        Assert.False(history.CanUndo);
        // One drag: many moves under one key, one undo step.
        for (int i = 1; i <= 5; i++)
        {
            Assert.True(history.Execute(x => Edits.MoveClip(x, a, DemoProject.VideoTrack, i), "drag:1"));
        }
        history.EndGesture();
        Assert.True(history.Execute(x => Edits.MoveClip(x, a, DemoProject.VideoTrack, 7), "drag:1"));
        Assert.Equal(7, history.Project.Clip(a)!.Start);
        Assert.True(history.Undo());
        Assert.Equal(5, history.Project.Clip(a)!.Start);
        Assert.True(history.Undo());
        Assert.Equal(0, history.Project.Clip(a)!.Start);
        Assert.False(history.Undo());
        Assert.True(history.Redo());
        Assert.Equal(5, history.Project.Clip(a)!.Start);
        // A failing edit changes nothing; a new edit clears redo.
        int version = history.Version;
        Assert.False(history.TryExecute(x => Edits.TrimClip(x, a, 5, 40), null, out string? error));
        Assert.NotNull(error);
        Assert.Equal(version, history.Version);
        Assert.True(history.Execute(x => Edits.DeleteClip(x, a)));
        Assert.False(history.CanRedo);
        Assert.True(history.Undo());
        Assert.NotNull(history.Project.Clip(a));
    }

    [Fact]
    public void SnappingPicksTheCloserEdgeWithinTheThreshold()
    {
        List<double> targets = [0, 5, 10];
        Assert.Equal((5.0, 5.0), Snapping.SnapRange(5.1, 2, targets, 0.2));
        // The end edge (8.9 + 1 = 9.9) is closer to 10 than the start is to anything.
        Assert.Equal((9.0, 10.0), Snapping.SnapRange(8.95, 1, targets, 0.2));
        Assert.Equal((7.0, null), Snapping.SnapRange(7, 1, targets, 0.2));
        Assert.Null(Snapping.Nearest(2.5, targets, 0.2));
        (Project p, AssetId video, _, _) = Setup();
        (p, ClipId a) = Edits.AddClip(p, DemoProject.VideoTrack, video, 1, 2);
        (p, _) = Edits.AddClip(p, DemoProject.OverlayTrack, video, 4, 2);
        Assert.Equal([0, 3.5, 4, 6], Snapping.Targets(p, 3.5, a).Order().ToArray());
    }

    [Fact]
    public void TimecodesAndRulerSteps()
    {
        Assert.Equal("0:00.00", Timecode.Format(0));
        Assert.Equal("0:02.15", Timecode.Format(2.5));
        Assert.Equal("1:05.29", Timecode.Format(65.99));
        Assert.Equal("5s", Timecode.RulerLabel(5));
        Assert.Equal("1:30", Timecode.RulerLabel(90));
        Assert.Equal(2.0, new TimelineScale(40, 0).RulerStep());
        Assert.Equal(0.5, new TimelineScale(200, 0).RulerStep());
        Assert.Equal(100, new TimelineScale(50, 2).ToX(4));
        Assert.Equal(4, new TimelineScale(50, 2).ToSeconds(100));
        Assert.Equal(120, TimelineScale.SliderToZoom(TimelineScale.ZoomToSlider(120)), 6);
    }

    [Fact]
    public void TheDemoProjectIsValid()
    {
        Project demo = DemoProject.Create();
        Edits.Validate(demo);
        Assert.Equal(26, demo.Duration, 6);
        Assert.Equal(4, demo.Tracks.Length);
        Assert.All(demo.AllClips, c => Assert.NotNull(demo.Asset(c.Asset)));
        Assert.Contains(demo.Track(DemoProject.TitlesTrack)!.Clips, c => c.Text == "Golden Hour");
        // Every visual asset is generated, so the demo works without ffmpeg.
        Assert.All(demo.Assets.Where(a => a.Kind != MediaKind.Title), a => Assert.NotNull(a.Generator));
    }
}
