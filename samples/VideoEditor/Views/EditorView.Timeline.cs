using System.Globalization;
using Gpui.Samples.VideoEditor.Media;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Views;

/// <summary>Timeline metrics shared by rendering and hit-testing.</summary>
public static class TimelineLayout
{
    public const float HeaderWidth = 148;
    public const float RulerHeight = 28;
    public const float ClipInsetY = 4;
    /// <summary>How close to a clip edge (px) a press starts a trim instead of a move.</summary>
    public const float TrimZone = 7;

    public static float TrackHeight(TrackKind kind) => kind switch
    {
        TrackKind.Video => 64,
        TrackKind.Overlay => 52,
        TrackKind.Text => 40,
        TrackKind.Audio => 52,
    };

    public static float LabelHeight(TrackKind kind) => kind switch
    {
        TrackKind.Video => 18,
        TrackKind.Overlay or TrackKind.Audio => 16,
        TrackKind.Text => 0,
    };

    public static float TotalHeight(Project project) => RulerHeight + project.Tracks.Sum(t => TrackHeight(t.Kind)) + 10;
}

public sealed partial class EditorView
{
    /// <summary>The tint of clips on a track.</summary>
    public static Hsla ClipColor(Theme theme, TrackKind kind) => kind switch
    {
        TrackKind.Video => theme.Blue,
        TrackKind.Overlay => theme.Purple,
        TrackKind.Text => theme.Orange,
        TrackKind.Audio => theme.Green,
    };

    /// <summary>The track row's vertical extent in window coordinates (from the last painted lanes bounds).</summary>
    public (float Top, float Bottom)? TrackRows(TrackId track)
    {
        if (!_bounds.TryGetValue("lanes", out Bounds<Pixels> lanes))
        {
            return null;
        }
        float y = lanes.Top.Value + TimelineLayout.RulerHeight;
        foreach (Track t in Project.Tracks)
        {
            float h = TimelineLayout.TrackHeight(t.Kind);
            if (t.Id == track)
            {
                return (y, y + h);
            }
            y += h;
        }
        return null;
    }

    /// <summary>Where a clip is drawn, in window coordinates (for hit-testing and tests).</summary>
    public Bounds<Pixels>? ClipBounds(ClipId id)
    {
        if (Project.Find(id) is not { } found || TrackRows(found.Track.Id) is not { } rows || !_bounds.TryGetValue("lanes", out Bounds<Pixels> lanes))
        {
            return null;
        }
        float x = lanes.Left.Value + (float)Scale.ToX(found.Clip.Start);
        float w = (float)(found.Clip.Duration * PixelsPerSecond);
        return new Bounds<Pixels>(new Point<Pixels>(Px(x), Px(rows.Top + TimelineLayout.ClipInsetY)), new Size<Pixels>(Px(w), Px(rows.Bottom - rows.Top - (2 * TimelineLayout.ClipInsetY))));
    }

    /// <summary>The timeline x (window coordinates) of <paramref name="time"/>.</summary>
    public float TimeToWindowX(double time) => _bounds.TryGetValue("lanes", out Bounds<Pixels> lanes) ? lanes.Left.Value + (float)Scale.ToX(time) : 0;

    private Track? TrackAtY(float y)
    {
        foreach (Track track in Project.Tracks)
        {
            if (TrackRows(track.Id) is { } rows && y >= rows.Top && y < rows.Bottom)
            {
                return track;
            }
        }
        return null;
    }

    /// <summary>The clip under <paramref name="x"/> on <paramref name="track"/>: one containing it, else one within 2 px.</summary>
    private (Clip Clip, Bounds<Pixels> Bounds)? HitClip(Track track, float x)
    {
        (Clip, Bounds<Pixels>)? near = null;
        foreach (Clip clip in track.Clips)
        {
            if (ClipBounds(clip.Id) is not { } b)
            {
                continue;
            }
            if (x >= b.Left.Value && x <= b.Right.Value)
            {
                return (clip, b);
            }
            if (x >= b.Left.Value - 2 && x <= b.Right.Value + 2)
            {
                near ??= (clip, b);
            }
        }
        return near;
    }

    private double TimeAtX(float x) => _bounds.TryGetValue("lanes", out Bounds<Pixels> lanes) ? Scale.ToSeconds(x - lanes.Left.Value) : 0;

    private void LanesMouseDown(MouseDownEvent e, Window window, Context<EditorView> cx)
    {
        window.Focus(FocusHandle);
        if (!_bounds.TryGetValue("lanes", out Bounds<Pixels> lanes))
        {
            return;
        }
        float x = e.Position.X.Value, y = e.Position.Y.Value;
        if (y < lanes.Top.Value + TimelineLayout.RulerHeight)
        {
            BeginDrag(new EditorDrag(DragKind.Scrub, NextGesture()), cx);
            Seek(TimeAtX(x), cx);
            return;
        }
        if (TrackAtY(y) is { } track && HitClip(track, x) is { } hit)
        {
            (Clip clip, Bounds<Pixels> b) = hit;
            float zone = Math.Min(TimelineLayout.TrimZone, b.Size.Width.Value / 4);
            DragKind kind = x <= b.Left.Value + zone ? DragKind.TrimStart : x >= b.Right.Value - zone ? DragKind.TrimEnd : DragKind.Move;
            Select(clip.Id, cx);
            // The grab offset keeps the grabbed point under the mouse: from the start for moves, from the edge for trims.
            double anchor = kind switch
            {
                DragKind.TrimEnd => clip.End,
                DragKind.Move or DragKind.TrimStart or DragKind.Scrub => clip.Start,
            };
            BeginDrag(new EditorDrag(kind, NextGesture(), clip.Id, TimeAtX(x) - anchor), cx);
            return;
        }
        // Empty space: deselect and scrub, like clicking the ruler.
        Select(null, cx);
        BeginDrag(new EditorDrag(DragKind.Scrub, NextGesture()), cx);
        Seek(TimeAtX(x), cx);
    }

    private void TimelineDragTo(EditorDrag drag, Point<Pixels> position, Modifiers modifiers, Context<EditorView> cx)
    {
        double time = TimeAtX(position.X.Value);
        // Shift (or the magnet toggle) disables snapping for this move.
        bool snap = SnappingEnabled ^ modifiers.Has(Modifiers.Shift);
        double threshold = Snapping.ThresholdPixels / PixelsPerSecond;
        if (drag.Kind == DragKind.Scrub)
        {
            Seek(time, cx);
            return;
        }
        if (drag.Clip is not { } id || Project.Find(id) is not { } found)
        {
            return;
        }
        (Clip clip, Track track) = found;
        List<double> targets = snap ? Snapping.Targets(Project, Playhead, id) : [];
        string key = $"drag:{drag.Gesture}";
        switch (drag.Kind)
        {
            case DragKind.Move:
            {
                double start = Math.Max(0, time - drag.GrabOffset);
                (start, double? guide) = Snapping.SnapRange(start, clip.Duration, targets, threshold);
                start = Math.Max(0, start);
                Track target = TrackAtY(position.Y.Value) is { } over && Project.Asset(clip.Asset) is { } asset && over.Accepts(asset.Kind) ? over : track;
                if (!Edits.IsFree(target, start, clip.Duration, id))
                {
                    // Blocked by a neighbor: slide up against it instead of jumping over.
                    start = NearestFreeStart(target, id, clip, start);
                    guide = null;
                }
                SnapGuide = guide;
                if (Math.Abs(start - clip.Start) > 1e-9 || target.Id != track.Id)
                {
                    Apply(p => Edits.MoveClip(p, id, target.Id, start), cx, key);
                }
                break;
            }
            case DragKind.TrimStart:
            {
                (double minStart, _) = Edits.TrimLimits(Project, id);
                double edge = time - drag.GrabOffset;
                double? guide = Snapping.Nearest(edge, targets, threshold);
                double start = Math.Clamp(guide ?? edge, minStart, clip.End - Edits.MinDuration);
                SnapGuide = guide is not null && Math.Abs(start - guide.Value) < 1e-9 ? guide : null;
                Apply(p => Edits.TrimClip(p, id, start, clip.End), cx, key);
                break;
            }
            case DragKind.TrimEnd:
            {
                (_, double maxEnd) = Edits.TrimLimits(Project, id);
                double edge = time - drag.GrabOffset;
                double? guide = Snapping.Nearest(edge, targets, threshold);
                double end = Math.Clamp(guide ?? edge, clip.Start + Edits.MinDuration, maxEnd);
                SnapGuide = guide is not null && Math.Abs(end - guide.Value) < 1e-9 ? guide : null;
                Apply(p => Edits.TrimClip(p, id, clip.Start, end), cx, key);
                break;
            }
            case DragKind.Scrub:
                break;
        }
    }

    /// <summary>The free start on <paramref name="track"/> closest to <paramref name="desired"/> for <paramref name="clip"/>.</summary>
    private static double NearestFreeStart(Track track, ClipId id, Clip clip, double desired)
    {
        double best = clip.Start;
        double bestDistance = double.MaxValue;
        List<double> candidates = [desired];
        foreach (Clip other in track.Clips)
        {
            if (other.Id != id)
            {
                candidates.Add(other.End);
                candidates.Add(other.Start - clip.Duration);
            }
        }
        foreach (double candidate in candidates)
        {
            if (candidate >= 0 && Edits.IsFree(track, candidate, clip.Duration, id) && Math.Abs(candidate - desired) < bestDistance)
            {
                best = candidate;
                bestDistance = Math.Abs(candidate - desired);
            }
        }
        return best;
    }

    /// <summary>Where a drag over the timeline would drop at <paramref name="position"/> (snapped like a move), or null outside the lanes.</summary>
    public DropTarget? DropTargetAt(Point<Pixels> position, MediaKind? kind)
    {
        if (!_bounds.TryGetValue("lanes", out Bounds<Pixels> lanes) || !lanes.Contains(position))
        {
            return null;
        }
        double time = Math.Max(0, TimeAtX(position.X.Value));
        if (SnappingEnabled && Snapping.Nearest(time, Snapping.Targets(Project, Playhead, null), Snapping.ThresholdPixels / PixelsPerSecond) is { } snapped)
        {
            time = snapped;
        }
        Track? track = TrackAtY(position.Y.Value);
        return new DropTarget(kind is { } k && track?.Accepts(k) == false ? null : track?.Id, time);
    }

    /// <summary>The drop indicator while media is dragged over the timeline (bin items and OS files).</summary>
    public DropTarget? DropHover { get; private set; }

    /// <summary>The name shown on the drop indicator.</summary>
    public string? DropHoverLabel { get; private set; }

    private void DragHover(Point<Pixels> position, MediaKind? kind, string label, Context<EditorView> cx)
    {
        DropTarget? target = DropTargetAt(position, kind);
        if (target != DropHover || label != DropHoverLabel)
        {
            DropHover = target;
            DropHoverLabel = target is null ? null : label;
            cx.Notify();
        }
    }

    private void DropMedia(MediaDrag drag, Point<Pixels> position, Context<EditorView> cx)
    {
        DropHover = null;
        DropTarget target = DropTargetAt(position, drag.Kind) ?? new DropTarget(null, Math.Max(0, TimeAtX(position.X.Value)));
        AddToTimeline(drag.Asset, target.Time, target.Track, cx);
    }

    private static string DropLabel(IReadOnlyList<string> paths) =>
        paths.Count == 1 ? Path.GetFileName(paths[0]) : $"{paths.Count} files";

    private void ScrollTimeline(ScrollWheelEvent e, Context<EditorView> cx)
    {
        Point<Pixels> delta = e.Delta.PixelDelta(Px(20));
        if (e.Modifiers.Has(ModifiersExtensions.Secondary) || e.Modifiers.Has(Modifiers.Control))
        {
            SetZoom(PixelsPerSecond * Math.Pow(1.0025, delta.Y.Value), cx, TimeAtX(e.Position.X.Value));
            return;
        }
        float amount = Math.Abs(delta.X.Value) > Math.Abs(delta.Y.Value) ? delta.X.Value : delta.Y.Value;
        double maxScroll = Math.Max(0, Project.Duration - 2);
        ScrollSeconds = Math.Clamp(ScrollSeconds - (amount / PixelsPerSecond), 0, maxScroll);
        cx.Notify();
    }

    // ---- Rendering -------------------------------------------------------------------------

    private Div RenderTimeline(Window window, Context<EditorView> cx, Theme theme)
    {
        Project project = Project;
        Div headers = Div()
            .Flex()
            .FlexCol()
            .W(Px(TimelineLayout.HeaderWidth))
            .FlexShrink0()
            .Bg(theme.Sidebar)
            .BorderR1()
            .BorderColor(theme.Separator)
            .Child(Div().H(Px(TimelineLayout.RulerHeight)).FlexShrink0().BorderB1().BorderColor(theme.Separator));
        foreach (Track track in project.Tracks)
        {
            headers = headers.Child(TrackHeader(track, theme, cx));
        }

        Div lanes = Div()
            .WithId("timeline-lanes")
            .Relative()
            .Flex()
            .FlexCol()
            .Flex1()
            .MinW0()
            .OverflowHidden()
            .Child(Probe("lanes"))
            .Child(RenderRuler(theme))
            .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((v, e, w, c) => v.LanesMouseDown(e, w, c)))
            .OnScrollWheel(cx.Listener<ScrollWheelEvent>((v, e, _, c) => v.ScrollTimeline(e, c)))
            .OnDrop(cx.Listener<MediaDrag>((v, drag, w, c) => v.DropMedia(drag, w.MousePosition, c)))
            .OnDrop(cx.Listener<ExternalPaths>((v, paths, w, c) =>
                v.DropFiles(paths.Paths, DropPlacement.AtTime, v.DropTargetAt(w.MousePosition, null) ?? default, c)))
            .OnDragMove(cx.Listener<DragMoveEvent<MediaDrag>>((v, e, _, c) => v.DragHover(e.Event.Position, e.Drag.Kind, e.Drag.Name, c)))
            .OnDragMove(cx.Listener<DragMoveEvent<ExternalPaths>>((v, e, _, c) => v.DragHover(e.Event.Position, null, DropLabel(e.Drag.Paths), c)))
            .DragOver<MediaDrag>(s => s.Bg(theme.Accent.Opacity(0.05f)))
            .DragOver<ExternalPaths>(s => s.Bg(theme.Accent.Opacity(0.05f)))
            .Cursor(Drag?.Kind is DragKind.Move ? CursorStyle.ClosedHand : Drag?.Kind is DragKind.TrimStart or DragKind.TrimEnd ? CursorStyle.ResizeLeftRight : CursorStyle.Arrow);
        foreach (Track track in project.Tracks)
        {
            lanes = lanes.Child(TrackLane(track, theme));
        }
        if (SnapGuide is { } guide)
        {
            lanes = lanes.Child(Div().Absolute().Top(Px(0)).Bottom(Px(0)).W(Px(1)).Left(Px((float)Scale.ToX(guide))).Bg(theme.Yellow));
        }
        if (DropHover is { } drop)
        {
            lanes = lanes.Child(DropIndicator(drop, theme));
        }
        lanes = lanes.Child(PlayheadMarker(theme));

        return Div()
            .Flex()
            .FlexRow()
            .H(Px(TimelineLayout.TotalHeight(project)))
            .FlexShrink0()
            .Bg(theme.Surface)
            .BorderT1()
            .BorderColor(theme.Separator)
            .Child(headers)
            .Child(lanes);
    }

    /// <summary>Where a drag would drop: the target track row tinted and outlined, a line at the time with the media's name.</summary>
    private Div DropIndicator(DropTarget drop, Theme theme)
    {
        float x = (float)Scale.ToX(drop.Time);
        Div layer = Div().Absolute().Inset(Px(0));
        if (drop.Track is { } trackId && TrackRows(trackId) is { } rows && _bounds.TryGetValue("lanes", out Bounds<Pixels> lanes))
        {
            float top = rows.Top - lanes.Top.Value;
            layer = layer.Child(Div().Absolute().Left(Px(0)).Right(Px(0)).Top(Px(top)).H(Px(rows.Bottom - rows.Top))
                .Bg(theme.Accent.Opacity(theme.IsDark ? 0.16f : 0.09f)).Border1().BorderColor(theme.Accent.Opacity(0.6f)));
        }
        return layer
            .Child(Div().Absolute().Top(Px(0)).Bottom(Px(0)).Left(Px(x - 1)).W(Px(2)).Bg(theme.Accent))
            .Child(Div().Absolute().Top(Px(TimelineLayout.RulerHeight + 2)).Left(Px(x + 4)).Px(Px(6)).H(Px(20)).Flex().ItemsCenter()
                .Rounded(Px(theme.Metrics.SmallRadius)).Bg(theme.Accent).TextColor(theme.OnAccent).TextSize(Px(theme.Metrics.CaptionText))
                .WhitespaceNowrap().Child(DropHoverLabel ?? "Media"));
    }

    private Div TrackHeader(Track track, Theme theme, Context<EditorView> cx)
    {
        IconSource icon = track.Kind switch
        {
            TrackKind.Video => Icons.Source(Icon.Film),
            TrackKind.Overlay => Icons.Source(Icon.Layers),
            TrackKind.Text => Icons.Source(Icon.Text),
            TrackKind.Audio => Icons.Source(Icon.Music),
        };
        bool audio = track.Kind == TrackKind.Audio;
        bool off = audio ? track.Muted : track.Hidden;
        TrackId id = track.Id;
        return Div()
            .Flex()
            .FlexRow()
            .ItemsCenter()
            .Gap(Px(8))
            .H(Px(TimelineLayout.TrackHeight(track.Kind)))
            .FlexShrink0()
            .Pl(Px(12))
            .Pr(Px(6))
            .BorderB1()
            .BorderColor(theme.Separator)
            .Child(Div().Flex().ItemsCenter().JustifyCenter().Size(Px(22)).Rounded(Px(theme.Metrics.SmallRadius)).Bg(ClipColor(theme, track.Kind).Opacity(theme.IsDark ? 0.25f : 0.14f))
                .Child(Controls.Icon(icon, ClipColor(theme, track.Kind), 14)))
            .Child(Div().Flex1().MinW0().Truncate().TextColor(off ? theme.TertiaryText : theme.Text).Child(track.Name))
            .Child(Controls.IconButton($"track-toggle-{id.Value}", theme, audio ? Icons.Source(off ? Icon.SpeakerOff : Icon.Speaker) : off ? Icons.Source(Icon.EyeOff) : Symbol.Eye,
                cx.Listener<ClickEvent>((v, _, _, c) => v.Apply(p => Edits.UpdateTrack(p, id, t => audio ? t with { Muted = !t.Muted } : t with { Hidden = !t.Hidden }), c,
                    done: audio ? (off ? "Unmuted " : "Muted ") + track.Name : (off ? "Showing " : "Hid ") + track.Name)),
                ControlSize.Small, tooltip: audio ? (off ? "Unmute" : "Mute") : off ? "Show" : "Hide", color: off ? theme.TertiaryText : theme.SecondaryText));
    }

    private Div RenderRuler(Theme theme)
    {
        TimelineScale scale = Scale;
        double step = scale.RulerStep();
        double minor = step / (step >= 1 && step % 5 == 0 ? 5 : 2);
        Hsla tick = theme.TertiaryText;
        Div ruler = Div()
            .Relative()
            .H(Px(TimelineLayout.RulerHeight))
            .FlexShrink0()
            .WFull()
            .BorderB1()
            .BorderColor(theme.Separator)
            .OverflowHidden()
            .Child(Canvas((bounds, window, _) =>
            {
                double first = Math.Floor(scale.ScrollSeconds / minor) * minor;
                for (double t = first; scale.ToX(t) < bounds.Size.Width.Value + 1; t += minor)
                {
                    float x = bounds.Left.Value + (float)scale.ToX(t);
                    bool major = Math.Abs((t / step) - Math.Round(t / step)) < 1e-6;
                    float h = major ? 8 : 4;
                    window.PaintQuad(PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(Px(MathF.Round(x)), bounds.Bottom - Px(h)), new Size<Pixels>(Px(1), Px(h))), tick.Opacity(major ? 0.9f : 0.5f)));
                }
            }).Absolute().Inset(Px(0)));
        double label = Math.Ceiling(scale.ScrollSeconds / step) * step;
        for (int i = 0; label + (i * step) <= scale.ToSeconds(4000) && i < 80; i++)
        {
            double t = label + (i * step);
            ruler = ruler.Child(Div().Absolute().Top(Px(5)).Left(Px((float)scale.ToX(t) + 4)).TextSize(Px(10)).TextColor(theme.SecondaryText).WhitespaceNowrap()
                .Child(Timecode.RulerLabel(t)));
        }
        return ruler;
    }

    private Div PlayheadMarker(Theme theme)
    {
        float x = (float)Scale.ToX(Playhead);
        return Div()
            .Absolute()
            .Top(Px(0))
            .Bottom(Px(0))
            .Left(Px(x - 6))
            .W(Px(12))
            .Flex()
            .FlexCol()
            .ItemsCenter()
            .Child(Div().W(Px(12)).H(Px(14)).Mt(Px(4)).Rounded(Px(3)).Bg(theme.Red).Shadow(theme.ControlShadow))
            .Child(Div().W(Px(2)).Flex1().Bg(theme.Red));
    }

    private Div TrackLane(Track track, Theme theme)
    {
        float height = TimelineLayout.TrackHeight(track.Kind);
        Div lane = Div()
            .Relative()
            .H(Px(height))
            .FlexShrink0()
            .WFull()
            .BorderB1()
            .BorderColor(theme.Separator)
            .When(track.Hidden || track.Muted, d => d.Opacity(0.5f));
        float width = _bounds.TryGetValue("lanes", out Bounds<Pixels> lanes) ? lanes.Size.Width.Value : 4000;
        foreach (Clip clip in track.Clips)
        {
            float x = (float)Scale.ToX(clip.Start), w = (float)(clip.Duration * PixelsPerSecond);
            if (x > width || x + w < 0 || Project.Asset(clip.Asset) is not { } asset)
            {
                continue;
            }
            lane = lane.Child(ClipBlock(clip, track, asset, x, w, height - (2 * TimelineLayout.ClipInsetY), theme));
        }
        return lane;
    }

    private Div ClipBlock(Clip clip, Track track, MediaAsset asset, float x, float w, float h, Theme theme)
    {
        bool selected = Selected == clip.Id;
        Hsla tint = ClipColor(theme, track.Kind);
        Hsla fill = theme.IsDark ? tint.Opacity(0.26f) : tint.Opacity(0.16f);
        Hsla labelColor = theme.IsDark ? theme.Text : tint with { L = tint.L * 0.55f };
        const float Radius = 6;
        float labelHeight = TimelineLayout.LabelHeight(track.Kind);
        string duration = clip.Duration.ToString(clip.Duration < 10 ? "0.0s" : "0s", CultureInfo.InvariantCulture);
        Div block = Div()
            .Absolute()
            .Left(Px(x))
            .Top(Px(TimelineLayout.ClipInsetY))
            .W(Px(Math.Max(2, w)))
            .H(Px(h))
            .Rounded(Px(Radius))
            .Bg(fill)
            .Border1()
            .BorderColor(tint.Opacity(theme.IsDark ? 0.65f : 0.5f))
            .OverflowHidden()
            .Flex()
            .FlexCol();
        if (track.Kind == TrackKind.Text)
        {
            block = block.FlexRow().ItemsCenter().Gap(Px(6)).Px(Px(8))
                .Child(Icons.Of(Icon.Text, labelColor, 13))
                .Child(Div().Flex1().MinW0().Truncate().TextSize(Px(12)).FontWeight(FontWeight.Medium).TextColor(labelColor).Child(clip.Text ?? clip.Name));
        }
        else
        {
            block = block
                .Child(Div().Flex().FlexRow().ItemsCenter().Gap(Px(6)).H(Px(labelHeight)).FlexShrink0().Px(Px(7))
                    .Child(Div().Flex1().MinW0().Truncate().TextSize(Px(11)).FontWeight(FontWeight.Medium).TextColor(labelColor).Child(clip.Name))
                    .When(w > 90, d => d.Child(Div().TextSize(Px(10)).TextColor(labelColor.Opacity(0.7f)).Child(duration))))
                .Child(track.Kind == TrackKind.Audio ? Waveform(clip, asset, tint) : Filmstrip(clip, asset, Radius - 1));
        }
        if (selected)
        {
            // A selection ring drawn over the content, with trim handles at both ends.
            block = block
                .Child(Div().Absolute().Inset(Px(0)).Rounded(Px(Radius)).Border2().BorderColor(theme.Accent))
                .Child(Div().Absolute().Left(Px(3)).Top(Px((h / 2) - 7)).W(Px(3)).H(Px(14)).RoundedFull().Bg(theme.Accent))
                .Child(Div().Absolute().Right(Px(3)).Top(Px((h / 2) - 7)).W(Px(3)).H(Px(14)).RoundedFull().Bg(theme.Accent));
        }
        return block;
    }

    private static Hsla Hex(uint rgb, float alpha = 1) => Theme.FromHex(rgb, alpha);

    /// <summary>Thumbnails across the clip, each showing the frame at its middle.</summary>
    private Canvas Filmstrip(Clip clip, MediaAsset asset, float radius)
    {
        MediaLibrary media = Media;
        double pps = PixelsPerSecond;
        return (Canvas)Canvas((bounds, window, _) =>
        {
            float h = bounds.Size.Height.Value;
            if (h <= 2)
            {
                return;
            }
            float thumbW = h * 16 / 9;
            float left = bounds.Left.Value, right = bounds.Right.Value;
            float visibleLeft = Math.Max(left, window.ContentMask.Bounds.Left.Value);
            float visibleRight = Math.Min(right, window.ContentMask.Bounds.Right.Value);
            int first = Math.Max(0, (int)((visibleLeft - left) / thumbW));
            for (int k = first; left + (k * thumbW) < visibleRight; k++)
            {
                float x = left + (k * thumbW);
                double sourceTime = clip.SourceIn + ((((k * thumbW) + (thumbW / 2)) / pps));
                if (media.Thumbnail(asset, Math.Min(sourceTime, clip.SourceIn + clip.Duration)) is not { } image)
                {
                    continue;
                }
                var tile = new Bounds<Pixels>(new Point<Pixels>(Px(x), bounds.Top), new Size<Pixels>(Px(thumbW), Px(h)));
                var visible = new Bounds<Pixels>(new Point<Pixels>(Px(x), bounds.Top), new Size<Pixels>(Px(Math.Min(thumbW, right - x)), Px(h)));
                Pixels bl = k == 0 ? Px(radius) : Px(0), br = x + thumbW >= right ? Px(radius) : Px(0);
                window.PaintImage(visible, tile, new Corners<Pixels>(Px(0), Px(0), br, bl), image, 0, false);
            }
        }).WFull().Flex1();
    }

    /// <summary>The clip's audio peaks as centered bars.</summary>
    private Canvas Waveform(Clip clip, MediaAsset asset, Hsla tint)
    {
        float[]? peaks = Media.Peaks(asset);
        double pps = PixelsPerSecond;
        return (Canvas)Canvas((bounds, window, _) =>
        {
            if (peaks is null || peaks.Length == 0)
            {
                return;
            }
            float h = bounds.Size.Height.Value - 4, mid = bounds.Top.Value + 2 + (h / 2);
            float left = Math.Max(bounds.Left.Value, window.ContentMask.Bounds.Left.Value);
            float right = Math.Min(bounds.Right.Value, window.ContentMask.Bounds.Right.Value);
            const float Bar = 2, Gap = 1;
            float start = bounds.Left.Value + (MathF.Floor((left - bounds.Left.Value) / (Bar + Gap)) * (Bar + Gap));
            for (float x = start; x < right; x += Bar + Gap)
            {
                double t0 = clip.SourceIn + ((x - bounds.Left.Value) / pps), t1 = t0 + ((Bar + Gap) / pps);
                int i0 = (int)(t0 * MediaLibrary.PeaksPerSecond), i1 = Math.Max(i0 + 1, (int)(t1 * MediaLibrary.PeaksPerSecond));
                float peak = 0;
                for (int i = Math.Max(0, i0); i < Math.Min(peaks.Length, i1); i++)
                {
                    peak = Math.Max(peak, peaks[i]);
                }
                float bh = Math.Max(1, peak * h * (float)Math.Min(1, clip.Volume));
                window.PaintQuad(PaintQuad.Fill(new Bounds<Pixels>(new Point<Pixels>(Px(x), Px(mid - (bh / 2))), new Size<Pixels>(Px(Bar), Px(bh))), tint.Opacity(0.75f)).WithCornerRadii(Corners<Pixels>.All(Px(1))));
            }
        }).WFull().Flex1();
    }
}
