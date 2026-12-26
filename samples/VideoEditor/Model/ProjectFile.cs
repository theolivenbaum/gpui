using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gpui.Samples.VideoEditor.Model;

/// <summary>A project file that can't be read (not JSON, not a project, a newer version).</summary>
public sealed class ProjectFileException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Saves and loads projects as JSON (<c>.vproj</c>), with System.Text.Json's source generator (no reflection, so it
/// works trimmed and AOT-compiled). Media paths are stored relative to the project file's folder when they're under
/// it or beside it, so a project folder can be moved or shared with its media; other paths stay absolute. Colors are
/// <c>#rrggbb</c>; infinite durations (stills, titles) are omitted.
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".vproj";
    public const string Format = "gpui-video-editor";
    public const int CurrentVersion = 1;

    public static string Serialize(Project project, string projectPath)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? "";
        var document = new ProjectDocument
        {
            Format = Format,
            Version = CurrentVersion,
            Name = project.Name,
            FrameRate = project.FrameRate,
            NextId = project.NextId,
            Canvas = new CanvasDocument
            {
                Width = project.Canvas.Width,
                Height = project.Canvas.Height,
                Background = project.Canvas.Background,
                ColorA = Hex(project.Canvas.ColorA),
                ColorB = Hex(project.Canvas.ColorB),
                GradientAngle = project.Canvas.GradientAngle,
                Padding = project.Canvas.Padding,
                Rounding = project.Canvas.Rounding,
            },
            Assets = [.. project.Assets.Select(a => new AssetDocument
            {
                Id = a.Id.Value,
                Name = a.Name,
                Kind = a.Kind,
                Duration = a.HasFiniteDuration ? a.Duration : null,
                Path = a.Path is { } path ? RelativePath(folder, path) : null,
                Generator = a.Generator,
                Width = a.Width,
                Height = a.Height,
                FrameRate = a.FrameRate,
                HasAudio = a.HasAudio,
            })],
            Tracks = [.. project.Tracks.Select(t => new TrackDocument
            {
                Id = t.Id.Value,
                Name = t.Name,
                Kind = t.Kind,
                Muted = t.Muted,
                Hidden = t.Hidden,
                Clips = [.. t.Clips.Select(c => new ClipDocument
                {
                    Id = c.Id.Value,
                    Asset = c.Asset.Value,
                    Name = c.Name,
                    Start = c.Start,
                    Duration = c.Duration,
                    SourceIn = c.SourceIn,
                    X = c.X,
                    Y = c.Y,
                    Scale = c.Scale,
                    Opacity = c.Opacity,
                    Volume = c.Volume,
                    Text = c.Text,
                    TextColor = c.Text is null ? null : Hex(c.TextColor),
                    TextSize = c.Text is null ? null : c.TextSize,
                })],
            })],
        };
        return JsonSerializer.Serialize(document, ProjectJsonContext.Default.ProjectDocument);
    }

    public static Project Deserialize(string json, string projectPath)
    {
        ProjectDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(json, ProjectJsonContext.Default.ProjectDocument);
        }
        catch (JsonException e)
        {
            throw new ProjectFileException("The file isn't a valid project: " + e.Message, e);
        }
        if (document is null || document.Format != Format)
        {
            throw new ProjectFileException("The file isn't a Video Editor project.");
        }
        if (document.Version > CurrentVersion)
        {
            throw new ProjectFileException($"The project was saved by a newer version (format {document.Version}).");
        }
        string folder = Path.GetDirectoryName(Path.GetFullPath(projectPath)) ?? "";
        CanvasDocument canvas = document.Canvas ?? new CanvasDocument();
        var project = new Project
        {
            Name = document.Name ?? Path.GetFileNameWithoutExtension(projectPath),
            FrameRate = document.FrameRate is > 0 and < 240 ? document.FrameRate : 30,
            Canvas = new CanvasSettings
            {
                Width = Math.Clamp(canvas.Width, 16, 8192),
                Height = Math.Clamp(canvas.Height, 16, 8192),
                Background = canvas.Background,
                ColorA = ParseHex(canvas.ColorA, 0x4f7cff),
                ColorB = ParseHex(canvas.ColorB, 0xc86dd7),
                GradientAngle = canvas.GradientAngle,
                Padding = canvas.Padding,
                Rounding = canvas.Rounding,
            },
            Assets = [.. (document.Assets ?? []).Select(a => new MediaAsset
            {
                Id = new AssetId(a.Id),
                Name = a.Name ?? "Media",
                Kind = a.Kind,
                Duration = a.Duration ?? double.PositiveInfinity,
                Path = a.Path is { } path ? Path.GetFullPath(Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar))) : null,
                Generator = a.Generator,
                Width = a.Width,
                Height = a.Height,
                FrameRate = a.FrameRate,
                HasAudio = a.HasAudio,
            })],
            Tracks = [.. (document.Tracks ?? []).Select(t => new Track
            {
                Id = new TrackId(t.Id),
                Name = t.Name ?? t.Kind.ToString(),
                Kind = t.Kind,
                Muted = t.Muted,
                Hidden = t.Hidden,
                Clips = [.. (t.Clips ?? []).OrderBy(c => c.Start).Select(c => new Clip
                {
                    Id = new ClipId(c.Id),
                    Asset = new AssetId(c.Asset),
                    Name = c.Name ?? "Clip",
                    Start = c.Start,
                    Duration = c.Duration,
                    SourceIn = c.SourceIn,
                    X = c.X,
                    Y = c.Y,
                    Scale = c.Scale,
                    Opacity = c.Opacity,
                    Volume = c.Volume,
                    Text = c.Text,
                    TextColor = ParseHex(c.TextColor, 0xffffff),
                    TextSize = c.TextSize ?? 0.09,
                })],
            })],
        };
        int maxId = project.Assets.Select(a => a.Id.Value).Concat(project.Tracks.Select(t => t.Id.Value))
            .Concat(project.AllClips.Select(c => c.Id.Value)).DefaultIfEmpty(0).Max();
        project = project with { NextId = Math.Max(document.NextId, maxId + 1) };
        foreach (Track track in project.Tracks)
        {
            foreach (Clip clip in track.Clips)
            {
                if (project.Asset(clip.Asset) is not { } asset || !track.Accepts(asset.Kind))
                {
                    throw new ProjectFileException($"The project is damaged: clip {clip.Id.Value} has no usable media.");
                }
            }
        }
        try
        {
            Edits.Validate(project);
        }
        catch (EditException e)
        {
            throw new ProjectFileException("The project is damaged: " + e.Message, e);
        }
        return project;
    }

    /// <summary>Writes the project (call off the foreground thread): to a temporary file, then moved over the target, so a failed save never leaves half a file.</summary>
    public static void Save(Project project, string path)
    {
        string json = Serialize(project, path);
        string temporary = path + ".saving";
        File.WriteAllText(temporary, json);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Reads a project file (call off the foreground thread).</summary>
    public static Project Load(string path) => Deserialize(File.ReadAllText(path), path);

    /// <summary><paramref name="path"/> relative to <paramref name="folder"/> (with <c>/</c>) when it's under it or a sibling folder; else absolute.</summary>
    public static string RelativePath(string folder, string path)
    {
        if (folder.Length == 0)
        {
            return path;
        }
        string relative = Path.GetRelativePath(folder, path);
        if (Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar + "..", StringComparison.Ordinal))
        {
            return path;
        }
        return relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static string Hex(uint rgb) => "#" + (rgb & 0xFFFFFF).ToString("x6", CultureInfo.InvariantCulture);

    private static uint ParseHex(string? text, uint fallback) =>
        text is ['#', .. var digits] && uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value) ? value & 0xFFFFFF : fallback;
}

public sealed class ProjectDocument
{
    public string? Format { get; set; }
    public int Version { get; set; }
    public string? Name { get; set; }
    public double FrameRate { get; set; } = 30;
    public int NextId { get; set; }
    public CanvasDocument? Canvas { get; set; }
    public List<AssetDocument>? Assets { get; set; }
    public List<TrackDocument>? Tracks { get; set; }
}

public sealed class CanvasDocument
{
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public BackgroundKind Background { get; set; } = BackgroundKind.Gradient;
    public string? ColorA { get; set; }
    public string? ColorB { get; set; }
    public double GradientAngle { get; set; } = 135;
    public double Padding { get; set; } = 0.06;
    public double Rounding { get; set; } = 0.035;
}

public sealed class AssetDocument
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public MediaKind Kind { get; set; }
    public double? Duration { get; set; }
    public string? Path { get; set; }
    public GeneratorKind? Generator { get; set; }
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public double FrameRate { get; set; } = 30;
    public bool HasAudio { get; set; }
}

public sealed class TrackDocument
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public TrackKind Kind { get; set; }
    public bool Muted { get; set; }
    public bool Hidden { get; set; }
    public List<ClipDocument>? Clips { get; set; }
}

public sealed class ClipDocument
{
    public int Id { get; set; }
    public int Asset { get; set; }
    public string? Name { get; set; }
    public double Start { get; set; }
    public double Duration { get; set; }
    public double SourceIn { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Scale { get; set; } = 1;
    public double Opacity { get; set; } = 1;
    public double Volume { get; set; } = 1;
    public string? Text { get; set; }
    public string? TextColor { get; set; }
    public double? TextSize { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(ProjectDocument))]
internal sealed partial class ProjectJsonContext : JsonSerializerContext;
