using System.Collections.Immutable;

namespace Gpui.Samples.VideoEditor.Model;

/// <summary>An edit that can't be applied (overlap, out of range, wrong track kind): the project is left unchanged.</summary>
public sealed class EditException(string message) : Exception(message);

/// <summary>
/// The editing operations, after Cut's <c>commands.rs</c> (MoveClip, TrimClip, SplitClip, DeleteClip, RippleDelete,
/// AddToMediaPool...). Each returns a new project and throws <see cref="EditException"/> when the result would be
/// invalid; <see cref="Validate"/> runs after every edit so no command leaves overlapping clips behind.
/// </summary>
public static class Edits
{
    /// <summary>Shortest clip an edit may leave (one frame at 30 fps, rounded up).</summary>
    public const double MinDuration = 0.05;

    private const double Epsilon = 1e-6;

    public static (Project Project, AssetId Id) AddAsset(Project project, MediaAsset asset)
    {
        var id = new AssetId(project.NextId);
        return (project with { Assets = project.Assets.Add(asset with { Id = id }), NextId = project.NextId + 1 }, id);
    }

    /// <summary>
    /// Places <paramref name="assetId"/> on <paramref name="trackId"/> at the first free spot at or after
    /// <paramref name="start"/> (Cut's <c>first_free_start</c>).
    /// </summary>
    public static (Project Project, ClipId Id) AddClip(Project project, TrackId trackId, AssetId assetId, double start, double? duration = null)
    {
        Track track = project.Track(trackId) ?? throw new EditException("no such track");
        MediaAsset asset = project.Asset(assetId) ?? throw new EditException("no such media");
        if (!track.Accepts(asset.Kind))
        {
            throw new EditException($"{asset.Kind} media can't go on a {track.Kind} track");
        }
        double length = duration ?? (asset.HasFiniteDuration ? asset.Duration : 5);
        if (asset.HasFiniteDuration)
        {
            length = Math.Min(length, asset.Duration);
        }
        var id = new ClipId(project.NextId);
        var clip = new Clip
        {
            Id = id,
            Asset = assetId,
            Name = asset.Name,
            Start = FirstFreeStart(track, Math.Max(0, start), length),
            Duration = length,
            Text = asset.Kind == MediaKind.Title ? asset.Name : null,
        };
        Project next = ReplaceTrack(project, track with { Clips = Sorted(track.Clips.Add(clip)) }) with { NextId = project.NextId + 1 };
        Validate(next);
        return (next, id);
    }

    /// <summary>Moves a clip to <paramref name="newStart"/> on <paramref name="targetTrack"/>, which must accept its media and have room.</summary>
    public static Project MoveClip(Project project, ClipId clipId, TrackId targetTrack, double newStart)
    {
        if (!double.IsFinite(newStart) || newStart < -Epsilon)
        {
            throw new EditException("move target must be finite and non-negative");
        }
        (Clip clip, Track source) = project.Find(clipId) ?? throw new EditException("no such clip");
        Track target = project.Track(targetTrack) ?? throw new EditException("no such track");
        MediaAsset asset = project.Asset(clip.Asset) ?? throw new EditException("no such media");
        if (!target.Accepts(asset.Kind))
        {
            throw new EditException($"{asset.Kind} media can't go on a {target.Kind} track");
        }
        Clip moved = clip with { Start = Math.Max(0, newStart) };
        Project next = ReplaceTrack(project, source with { Clips = source.Clips.Remove(clip) });
        Track targetNow = next.Track(targetTrack)!;
        next = ReplaceTrack(next, targetNow with { Clips = Sorted(targetNow.Clips.Add(moved)) });
        Validate(next);
        return next;
    }

    /// <summary>
    /// Sets a clip's timeline range to [<paramref name="newStart"/>, <paramref name="newEnd"/>), moving its source in-point
    /// with the start edge (Cut's TrimClip). The range must stay inside the source media.
    /// </summary>
    public static Project TrimClip(Project project, ClipId clipId, double newStart, double newEnd)
    {
        if (!double.IsFinite(newStart) || !double.IsFinite(newEnd) || newStart < -Epsilon || newEnd - newStart < MinDuration - Epsilon)
        {
            throw new EditException("trim range must be finite and at least one frame long");
        }
        (Clip clip, Track track) = project.Find(clipId) ?? throw new EditException("no such clip");
        MediaAsset asset = project.Asset(clip.Asset) ?? throw new EditException("no such media");
        double sourceIn = clip.SourceIn + (newStart - clip.Start);
        if (sourceIn < -Epsilon)
        {
            throw new EditException("trim extends before the start of the media");
        }
        if (asset.HasFiniteDuration && sourceIn + (newEnd - newStart) > asset.Duration + Epsilon)
        {
            throw new EditException("trim extends past the end of the media");
        }
        Clip trimmed = clip with { Start = Math.Max(0, newStart), Duration = newEnd - Math.Max(0, newStart), SourceIn = Math.Max(0, sourceIn) };
        Project next = ReplaceClip(project, track, clip, trimmed);
        Validate(next);
        return next;
    }

    /// <summary>
    /// The start/end a trim drag can reach for <paramref name="clipId"/>: limited by its neighbors on the track and by
    /// the source media (used to clamp drags so they never produce an invalid edit).
    /// </summary>
    public static (double MinStart, double MaxEnd) TrimLimits(Project project, ClipId clipId)
    {
        (Clip clip, Track track) = project.Find(clipId) ?? throw new EditException("no such clip");
        MediaAsset? asset = project.Asset(clip.Asset);
        double minStart = Math.Max(0, clip.Start - clip.SourceIn);
        double maxEnd = asset is { HasFiniteDuration: true } ? clip.Start - clip.SourceIn + asset.Duration : double.PositiveInfinity;
        foreach (Clip other in track.Clips)
        {
            if (other.Id == clip.Id)
            {
                continue;
            }
            if (other.End <= clip.Start + Epsilon)
            {
                minStart = Math.Max(minStart, other.End);
            }
            else if (other.Start >= clip.End - Epsilon)
            {
                maxEnd = Math.Min(maxEnd, other.Start);
            }
        }
        return (minStart, maxEnd);
    }

    /// <summary>Cuts a clip in two at timeline time <paramref name="at"/>; the right half gets a new id (returned).</summary>
    public static (Project Project, ClipId Right) SplitClip(Project project, ClipId clipId, double at)
    {
        (Clip clip, Track track) = project.Find(clipId) ?? throw new EditException("no such clip");
        if (at <= clip.Start + MinDuration - Epsilon || at >= clip.End - MinDuration + Epsilon)
        {
            throw new EditException("split point must be inside the clip");
        }
        double leftDuration = at - clip.Start;
        Clip left = clip with { Duration = leftDuration };
        var rightId = new ClipId(project.NextId);
        Clip right = clip with { Id = rightId, Start = at, Duration = clip.Duration - leftDuration, SourceIn = clip.SourceIn + leftDuration };
        Track updated = track with { Clips = Sorted(track.Clips.Replace(clip, left).Add(right)) };
        Project next = ReplaceTrack(project, updated) with { NextId = project.NextId + 1 };
        Validate(next);
        return (next, rightId);
    }

    /// <summary>Splits every clip under the playhead on unlocked tracks, or only <paramref name="only"/> when given.</summary>
    public static Project SplitAt(Project project, double at, ClipId? only = null)
    {
        Project next = project;
        bool any = false;
        foreach (Track track in project.Tracks)
        {
            foreach (Clip clip in track.Clips)
            {
                if ((only is null || only == clip.Id) && at > clip.Start + MinDuration && at < clip.End - MinDuration)
                {
                    next = SplitClip(next, clip.Id, at).Project;
                    any = true;
                }
            }
        }
        return any ? next : throw new EditException("nothing under the playhead to split");
    }

    public static Project DeleteClip(Project project, ClipId clipId)
    {
        (Clip clip, Track track) = project.Find(clipId) ?? throw new EditException("no such clip");
        return ReplaceTrack(project, track with { Clips = track.Clips.Remove(clip) });
    }

    /// <summary>Deletes a clip and pulls the later clips on its track left to close the gap (Cut's RippleDeleteClip).</summary>
    public static Project RippleDelete(Project project, ClipId clipId)
    {
        (Clip clip, Track track) = project.Find(clipId) ?? throw new EditException("no such clip");
        ImmutableArray<Clip>.Builder clips = ImmutableArray.CreateBuilder<Clip>();
        foreach (Clip other in track.Clips)
        {
            if (other.Id == clipId)
            {
                continue;
            }
            clips.Add(other.Start >= clip.End - Epsilon ? other with { Start = other.Start - clip.Duration } : other);
        }
        Project next = ReplaceTrack(project, track with { Clips = clips.ToImmutable() });
        Validate(next);
        return next;
    }

    /// <summary>Applies <paramref name="update"/> to a clip's properties (transform, opacity, text...); timing must not change.</summary>
    public static Project UpdateClip(Project project, ClipId clipId, Func<Clip, Clip> update)
    {
        (Clip clip, Track track) = project.Find(clipId) ?? throw new EditException("no such clip");
        Clip updated = update(clip);
        if (updated.Id != clip.Id || updated.Start != clip.Start || updated.Duration != clip.Duration)
        {
            throw new EditException("use move/trim to change timing");
        }
        updated = updated with
        {
            Scale = Math.Clamp(updated.Scale, 0.05, 4),
            Opacity = Math.Clamp(updated.Opacity, 0, 1),
            Volume = Math.Clamp(updated.Volume, 0, 2),
            X = Math.Clamp(updated.X, -1, 1),
            Y = Math.Clamp(updated.Y, -1, 1),
            TextSize = Math.Clamp(updated.TextSize, 0.02, 0.4),
        };
        return ReplaceClip(project, track, clip, updated);
    }

    public static Project SetCanvas(Project project, CanvasSettings canvas) => project with
    {
        Canvas = canvas with
        {
            Padding = Math.Clamp(canvas.Padding, 0, 0.25),
            Rounding = Math.Clamp(canvas.Rounding, 0, 0.25),
        },
    };

    public static Project UpdateTrack(Project project, TrackId trackId, Func<Track, Track> update)
    {
        Track track = project.Track(trackId) ?? throw new EditException("no such track");
        Track updated = update(track);
        return updated.Id != track.Id || updated.Clips != track.Clips ? throw new EditException("track id and clips can't change here") : ReplaceTrack(project, updated);
    }

    /// <summary>Throws when two clips on one track overlap or a clip is degenerate (Cut's <c>validate_for_edit</c>).</summary>
    public static void Validate(Project project)
    {
        foreach (Track track in project.Tracks)
        {
            Clip? previous = null;
            foreach (Clip clip in track.Clips)
            {
                if (!double.IsFinite(clip.Start) || clip.Start < -Epsilon || clip.Duration < MinDuration - Epsilon)
                {
                    throw new EditException($"invalid clip {clip.Name}");
                }
                if (previous is not null && clip.Start < previous.End - Epsilon)
                {
                    throw new EditException($"{previous.Name} and {clip.Name} would overlap on {track.Name}");
                }
                previous = clip;
            }
        }
    }

    /// <summary>The first start at or after <paramref name="desired"/> where a clip of <paramref name="duration"/> fits.</summary>
    public static double FirstFreeStart(Track track, double desired, double duration)
    {
        double start = Math.Max(0, desired);
        bool moved = true;
        while (moved)
        {
            moved = false;
            foreach (Clip clip in track.Clips)
            {
                if (start < clip.End - Epsilon && clip.Start < start + duration - Epsilon)
                {
                    start = clip.End;
                    moved = true;
                }
            }
        }
        return start;
    }

    /// <summary>Whether [start, start+duration) is free on <paramref name="track"/>, ignoring <paramref name="ignore"/>.</summary>
    public static bool IsFree(Track track, double start, double duration, ClipId? ignore = null)
    {
        foreach (Clip clip in track.Clips)
        {
            if (clip.Id != ignore && start < clip.End - Epsilon && clip.Start < start + duration - Epsilon)
            {
                return false;
            }
        }
        return start >= -Epsilon;
    }

    private static ImmutableArray<Clip> Sorted(ImmutableArray<Clip> clips) => clips.Sort((a, b) => a.Start.CompareTo(b.Start));

    private static Project ReplaceClip(Project project, Track track, Clip clip, Clip updated) =>
        ReplaceTrack(project, track with { Clips = Sorted(track.Clips.Replace(clip, updated)) });

    private static Project ReplaceTrack(Project project, Track updated)
    {
        int index = project.Tracks.FindIndex(t => t.Id == updated.Id);
        return project with { Tracks = project.Tracks.SetItem(index, updated) };
    }

    private static int FindIndex(this ImmutableArray<Track> tracks, Func<Track, bool> match)
    {
        for (int i = 0; i < tracks.Length; i++)
        {
            if (match(tracks[i]))
            {
                return i;
            }
        }
        throw new EditException("no such track");
    }
}

/// <summary>
/// Applies edits transactionally with undo/redo, like Cut's <c>CommandEngine</c>: whole-project snapshots (cheap here,
/// the project is immutable), and consecutive edits with the same coalesce key (one drag, one slider gesture) fold into
/// a single undo step.
/// </summary>
public sealed class EditHistory(Project project)
{
    private readonly List<Project> _undo = [];
    private readonly List<Project> _redo = [];
    private string? _lastCoalesceKey;

    public const int Limit = 200;

    public Project Project { get; private set; } = project;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>Bumped on every change (edit, undo, redo), so views can cache per version.</summary>
    public int Version { get; private set; }

    /// <summary>Applies <paramref name="edit"/>; returns false (and changes nothing) when it throws <see cref="EditException"/>.</summary>
    public bool Execute(Func<Project, Project> edit, string? coalesceKey = null) => TryExecute(edit, coalesceKey, out _);

    public bool TryExecute(Func<Project, Project> edit, string? coalesceKey, out string? error)
    {
        Project next;
        try
        {
            next = edit(Project);
            Edits.Validate(next);
        }
        catch (EditException e)
        {
            error = e.Message;
            return false;
        }
        error = null;
        if (next == Project)
        {
            return true;
        }
        bool coalesce = coalesceKey is not null && coalesceKey == _lastCoalesceKey;
        if (!coalesce)
        {
            _undo.Add(Project);
            if (_undo.Count > Limit)
            {
                _undo.RemoveAt(0);
            }
        }
        _lastCoalesceKey = coalesceKey;
        _redo.Clear();
        Project = next;
        Version++;
        return true;
    }

    /// <summary>Ends the current coalescing gesture, so the next edit starts a new undo step.</summary>
    public void EndGesture() => _lastCoalesceKey = null;

    public bool Undo()
    {
        _lastCoalesceKey = null;
        if (_undo.Count == 0)
        {
            return false;
        }
        _redo.Add(Project);
        Project = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Version++;
        return true;
    }

    public bool Redo()
    {
        _lastCoalesceKey = null;
        if (_redo.Count == 0)
        {
            return false;
        }
        _undo.Add(Project);
        Project = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        Version++;
        return true;
    }
}
