using System.Collections.Immutable;

namespace Gpui.Samples.VideoEditor.Model;

/// <summary>The project the editor opens with: generated clips and titles, so it works (and screenshots) without ffmpeg.</summary>
public static class DemoProject
{
    public static readonly TrackId TitlesTrack = new(1);
    public static readonly TrackId OverlayTrack = new(2);
    public static readonly TrackId VideoTrack = new(3);
    public static readonly TrackId AudioTrack = new(4);

    /// <summary>An empty project with the four standard tracks.</summary>
    public static Project Empty(string name = "Untitled") => new()
    {
        Name = name,
        Tracks =
        [
            new Track { Id = TitlesTrack, Name = "Titles", Kind = TrackKind.Text },
            new Track { Id = OverlayTrack, Name = "Overlay", Kind = TrackKind.Overlay },
            new Track { Id = VideoTrack, Name = "Video", Kind = TrackKind.Video },
            new Track { Id = AudioTrack, Name = "Audio", Kind = TrackKind.Audio },
        ],
        NextId = 100,
    };

    public static Project Create()
    {
        Project p = Empty("Weekend Trip");
        AssetId sunset, aurora, waves, orbits, title, lowerThird, ambient;
        (p, sunset) = Edits.AddAsset(p, Generated("Golden Hour", GeneratorKind.Sunset, 14));
        (p, aurora) = Edits.AddAsset(p, Generated("Northern Lights", GeneratorKind.Aurora, 16));
        (p, waves) = Edits.AddAsset(p, Generated("Ocean Waves", GeneratorKind.Waves, 18));
        (p, orbits) = Edits.AddAsset(p, Generated("Orbits", GeneratorKind.Orbits, 12));
        (p, title) = Edits.AddAsset(p, new MediaAsset { Id = default, Name = "Title", Kind = MediaKind.Title, Duration = double.PositiveInfinity });
        (p, lowerThird) = Edits.AddAsset(p, new MediaAsset { Id = default, Name = "Lower Third", Kind = MediaKind.Title, Duration = double.PositiveInfinity });
        (p, ambient) = Edits.AddAsset(p, new MediaAsset { Id = default, Name = "Ambient Pad", Kind = MediaKind.Audio, Duration = 40, Generator = GeneratorKind.Ambient });
        (p, _) = Edits.AddAsset(p, new MediaAsset { Id = default, Name = "Soft Pulse", Kind = MediaKind.Audio, Duration = 30, Generator = GeneratorKind.Pulse });

        ClipId c;
        (p, c) = Edits.AddClip(p, VideoTrack, sunset, 0, 6.5);
        p = Edits.TrimClip(p, c, 0, 6.5);
        (p, _) = Edits.AddClip(p, VideoTrack, aurora, 6.5, 7.5);
        (p, c) = Edits.AddClip(p, VideoTrack, waves, 14, 6);
        (p, _) = Edits.AddClip(p, VideoTrack, orbits, 20, 6);

        (p, c) = Edits.AddClip(p, OverlayTrack, orbits, 9, 4.5);
        p = Edits.UpdateClip(p, c, clip => clip with { Name = "Orbits inset", Scale = 0.32, X = 0.28, Y = 0.24, SourceIn = 0 });

        (p, c) = Edits.AddClip(p, TitlesTrack, title, 0.6, 4.4);
        p = Edits.UpdateClip(p, c, clip => clip with { Text = "Golden Hour", Name = "Golden Hour", TextSize = 0.12 });
        (p, c) = Edits.AddClip(p, TitlesTrack, lowerThird, 7.5, 4.5);
        p = Edits.UpdateClip(p, c, clip => clip with { Text = "Northern Lights · Tromsø", Name = "Northern Lights", TextSize = 0.055, Y = 0.3 });
        (p, c) = Edits.AddClip(p, TitlesTrack, title, 21.5, 4.5);
        p = Edits.UpdateClip(p, c, clip => clip with { Text = "See you soon", Name = "See you soon", TextColor = 0xfff4d6 });

        (p, _) = Edits.AddClip(p, AudioTrack, ambient, 0, 26);
        return p;
    }

    public static MediaAsset Generated(string name, GeneratorKind kind, double duration) => new()
    {
        Id = default,
        Name = name,
        Kind = MediaKind.Video,
        Duration = duration,
        Generator = kind,
    };

    /// <summary>Generated media offered in the bin's "Generate" section, so an empty project can still be edited.</summary>
    public static ImmutableArray<MediaAsset> Generators =>
    [
        Generated("Aurora", GeneratorKind.Aurora, 20),
        Generated("Orbits", GeneratorKind.Orbits, 20),
        Generated("Waves", GeneratorKind.Waves, 20),
        Generated("Sunset", GeneratorKind.Sunset, 20),
    ];
}
