using System.Collections.Immutable;

namespace Gpui.Samples.VideoEditor.Model;

// The project model, after Cut's `model.rs`: a canvas, tracks of clips and a media pool (the bin). Everything is
// immutable, so an edit builds a new Project and undo keeps whole-project snapshots, as Cut's CommandEngine does.

public readonly record struct ClipId(int Value);

public readonly record struct TrackId(int Value);

public readonly record struct AssetId(int Value);

/// <summary>What a track holds and how it composites: video at the base, overlays and text above, audio mixed.</summary>
public enum TrackKind
{
    Video,
    Overlay,
    Text,
    Audio,
}

/// <summary>What a media asset is.</summary>
public enum MediaKind
{
    /// <summary>Moving pictures: a file decoded by ffmpeg, or a generated animation.</summary>
    Video,
    /// <summary>A still image: shows for as long as the clip lasts.</summary>
    Image,
    /// <summary>Sound only: a file, or a generated tone bed.</summary>
    Audio,
    /// <summary>A text title rendered by the app's text system.</summary>
    Title,
}

/// <summary>Procedural media used when there is no file (the demo project works without ffmpeg).</summary>
public enum GeneratorKind
{
    Aurora,
    Orbits,
    Waves,
    Sunset,
    Pulse,
    Ambient,
}

/// <summary>A media item in the bin. Generated assets have no <see cref="Path"/>.</summary>
public sealed record MediaAsset
{
    public required AssetId Id { get; init; }
    public required string Name { get; init; }
    public required MediaKind Kind { get; init; }
    /// <summary>Source length in seconds; infinite for stills and titles, which can be stretched freely.</summary>
    public required double Duration { get; init; }
    public string? Path { get; init; }
    public GeneratorKind? Generator { get; init; }
    public int Width { get; init; } = 1920;
    public int Height { get; init; } = 1080;
    public double FrameRate { get; init; } = 30;
    /// <summary>Whether a video file also carries sound (mixed into exports with the clip's volume).</summary>
    public bool HasAudio { get; init; }

    public bool IsVisual => Kind is MediaKind.Video or MediaKind.Image;

    public bool HasFiniteDuration => double.IsFinite(Duration);
}

/// <summary>How the canvas behind the clips is filled.</summary>
public enum BackgroundKind
{
    Solid,
    Gradient,
}

/// <summary>The output frame: aspect, background, and Cap-style inset (padding) and rounded corners for the video.</summary>
public sealed record CanvasSettings
{
    public int Width { get; init; } = 1920;
    public int Height { get; init; } = 1080;
    public BackgroundKind Background { get; init; } = BackgroundKind.Gradient;
    /// <summary>Solid color, or the gradient's start (0xRRGGBB).</summary>
    public uint ColorA { get; init; } = 0x4f7cff;
    public uint ColorB { get; init; } = 0xc86dd7;
    public double GradientAngle { get; init; } = 135;
    /// <summary>Inset of the video area as a fraction of the canvas's short side (0..0.25).</summary>
    public double Padding { get; init; } = 0.06;
    /// <summary>Corner radius of the video area as a fraction of its short side (0..0.25).</summary>
    public double Rounding { get; init; } = 0.035;

    public double Aspect => (double)Width / Height;
}

public sealed record Clip
{
    public required ClipId Id { get; init; }
    public required AssetId Asset { get; init; }
    public required string Name { get; init; }
    public required double Start { get; init; }
    public required double Duration { get; init; }
    /// <summary>Where in the source the clip starts, in seconds.</summary>
    public double SourceIn { get; init; }
    /// <summary>Horizontal offset of the layer's center from the canvas center, as a fraction of the canvas width.</summary>
    public double X { get; init; }
    /// <summary>Vertical offset, as a fraction of the canvas height.</summary>
    public double Y { get; init; }
    public double Scale { get; init; } = 1;
    public double Opacity { get; init; } = 1;
    public double Volume { get; init; } = 1;
    /// <summary>Title text (text clips).</summary>
    public string? Text { get; init; }
    public uint TextColor { get; init; } = 0xffffff;
    /// <summary>Text height as a fraction of the canvas height.</summary>
    public double TextSize { get; init; } = 0.09;

    public double End => Start + Duration;

    /// <summary>The source time shown at timeline time <paramref name="time"/>.</summary>
    public double SourceTimeAt(double time) => SourceIn + (time - Start);

    public bool Contains(double time) => time >= Start && time < End;
}

public sealed record Track
{
    public required TrackId Id { get; init; }
    public required string Name { get; init; }
    public required TrackKind Kind { get; init; }
    public ImmutableArray<Clip> Clips { get; init; } = [];
    public bool Muted { get; init; }
    public bool Hidden { get; init; }

    /// <summary>Whether <paramref name="kind"/> media can be placed on this track.</summary>
    public bool Accepts(MediaKind kind) => Kind switch
    {
        TrackKind.Video or TrackKind.Overlay => kind is MediaKind.Video or MediaKind.Image,
        TrackKind.Text => kind is MediaKind.Title,
        TrackKind.Audio => kind is MediaKind.Audio,
    };

    public Clip? ClipAt(double time)
    {
        foreach (Clip clip in Clips)
        {
            if (clip.Contains(time))
            {
                return clip;
            }
        }
        return null;
    }
}

public sealed record Project
{
    public string Name { get; init; } = "Untitled";
    public double FrameRate { get; init; } = 30;
    public CanvasSettings Canvas { get; init; } = new();
    public ImmutableArray<MediaAsset> Assets { get; init; } = [];
    /// <summary>Tracks from top (drawn last) to bottom, as the timeline lists them.</summary>
    public ImmutableArray<Track> Tracks { get; init; } = [];
    public int NextId { get; init; } = 1;

    /// <summary>End of the last clip.</summary>
    public double Duration
    {
        get
        {
            double end = 0;
            foreach (Track track in Tracks)
            {
                foreach (Clip clip in track.Clips)
                {
                    end = Math.Max(end, clip.End);
                }
            }
            return end;
        }
    }

    public MediaAsset? Asset(AssetId id)
    {
        foreach (MediaAsset asset in Assets)
        {
            if (asset.Id == id)
            {
                return asset;
            }
        }
        return null;
    }

    public Track? Track(TrackId id)
    {
        foreach (Track track in Tracks)
        {
            if (track.Id == id)
            {
                return track;
            }
        }
        return null;
    }

    /// <summary>The clip and the track holding it.</summary>
    public (Clip Clip, Track Track)? Find(ClipId id)
    {
        foreach (Track track in Tracks)
        {
            foreach (Clip clip in track.Clips)
            {
                if (clip.Id == id)
                {
                    return (clip, track);
                }
            }
        }
        return null;
    }

    public Clip? Clip(ClipId id) => Find(id)?.Clip;

    public IEnumerable<Clip> AllClips => Tracks.SelectMany(t => t.Clips);
}
