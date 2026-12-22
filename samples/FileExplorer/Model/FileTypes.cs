namespace Gpui.Samples.FileExplorer.Model;

/// <summary>The broad file types the browser draws a distinct icon for.</summary>
public enum FileType
{
    Folder,
    Text,
    Code,
    Image,
    Pdf,
    Document,
    Spreadsheet,
    Presentation,
    Archive,
    Audio,
    Video,
    Application,
    Other,
}

/// <summary>Maps extensions to <see cref="FileType"/>s, Finder-style "Kind" descriptions, icons and preview support.</summary>
public static class FileTypes
{
    private static readonly Dictionary<string, (FileType Type, string Kind)> s_byExtension = new(StringComparer.Ordinal)
    {
        ["txt"] = (FileType.Text, "Plain Text"),
        ["md"] = (FileType.Text, "Markdown Document"),
        ["markdown"] = (FileType.Text, "Markdown Document"),
        ["log"] = (FileType.Text, "Log File"),
        ["rtf"] = (FileType.Document, "Rich Text Document"),
        ["csv"] = (FileType.Spreadsheet, "CSV Document"),
        ["tsv"] = (FileType.Spreadsheet, "TSV Document"),
        ["xlsx"] = (FileType.Spreadsheet, "Excel Workbook"),
        ["numbers"] = (FileType.Spreadsheet, "Numbers Spreadsheet"),
        ["docx"] = (FileType.Document, "Word Document"),
        ["doc"] = (FileType.Document, "Word Document"),
        ["pages"] = (FileType.Document, "Pages Document"),
        ["odt"] = (FileType.Document, "OpenDocument Text"),
        ["pptx"] = (FileType.Presentation, "PowerPoint Presentation"),
        ["key"] = (FileType.Presentation, "Keynote Presentation"),
        ["pdf"] = (FileType.Pdf, "PDF Document"),
        ["png"] = (FileType.Image, "PNG Image"),
        ["jpg"] = (FileType.Image, "JPEG Image"),
        ["jpeg"] = (FileType.Image, "JPEG Image"),
        ["gif"] = (FileType.Image, "GIF Image"),
        ["bmp"] = (FileType.Image, "BMP Image"),
        ["svg"] = (FileType.Image, "SVG Image"),
        ["webp"] = (FileType.Image, "WebP Image"),
        ["heic"] = (FileType.Image, "HEIC Image"),
        ["psd"] = (FileType.Image, "Photoshop Document"),
        ["zip"] = (FileType.Archive, "ZIP Archive"),
        ["gz"] = (FileType.Archive, "GZip Archive"),
        ["tgz"] = (FileType.Archive, "Tar Archive"),
        ["tar"] = (FileType.Archive, "Tar Archive"),
        ["7z"] = (FileType.Archive, "7-Zip Archive"),
        ["rar"] = (FileType.Archive, "RAR Archive"),
        ["dmg"] = (FileType.Archive, "Disk Image"),
        ["iso"] = (FileType.Archive, "Disk Image"),
        ["mp3"] = (FileType.Audio, "MP3 Audio"),
        ["wav"] = (FileType.Audio, "WAV Audio"),
        ["flac"] = (FileType.Audio, "FLAC Audio"),
        ["m4a"] = (FileType.Audio, "MPEG-4 Audio"),
        ["ogg"] = (FileType.Audio, "Ogg Audio"),
        ["mp4"] = (FileType.Video, "MPEG-4 Movie"),
        ["mov"] = (FileType.Video, "QuickTime Movie"),
        ["mkv"] = (FileType.Video, "Matroska Video"),
        ["webm"] = (FileType.Video, "WebM Video"),
        ["app"] = (FileType.Application, "Application"),
        ["exe"] = (FileType.Application, "Windows Application"),
        ["msi"] = (FileType.Application, "Windows Installer"),
        ["deb"] = (FileType.Application, "Debian Package"),
        ["appimage"] = (FileType.Application, "AppImage"),
        ["sh"] = (FileType.Code, "Shell Script"),
        ["cs"] = (FileType.Code, "C# Source"),
        ["csproj"] = (FileType.Code, "C# Project"),
        ["rs"] = (FileType.Code, "Rust Source"),
        ["toml"] = (FileType.Code, "TOML Document"),
        ["json"] = (FileType.Code, "JSON Document"),
        ["xml"] = (FileType.Code, "XML Document"),
        ["yaml"] = (FileType.Code, "YAML Document"),
        ["yml"] = (FileType.Code, "YAML Document"),
        ["html"] = (FileType.Code, "HTML Document"),
        ["css"] = (FileType.Code, "CSS Style Sheet"),
        ["js"] = (FileType.Code, "JavaScript"),
        ["ts"] = (FileType.Code, "TypeScript"),
        ["py"] = (FileType.Code, "Python Script"),
        ["swift"] = (FileType.Code, "Swift Source"),
        ["c"] = (FileType.Code, "C Source"),
        ["h"] = (FileType.Code, "C Header"),
        ["cpp"] = (FileType.Code, "C++ Source"),
        ["go"] = (FileType.Code, "Go Source"),
        ["java"] = (FileType.Code, "Java Source"),
        ["sql"] = (FileType.Code, "SQL Script"),
        ["ini"] = (FileType.Code, "Configuration File"),
    };

    /// <summary>Text the preview pane can show even though its type is not <see cref="FileType.Text"/>.</summary>
    private static readonly HashSet<string> s_textual = new(StringComparer.Ordinal) { "csv", "tsv", "svg", "rtf" };

    /// <summary>Images the port's image loader decodes (PNG, JPEG, GIF, BMP, SVG).</summary>
    private static readonly HashSet<string> s_decodable = new(StringComparer.Ordinal) { "png", "jpg", "jpeg", "gif", "bmp", "svg" };

    public static FileType Classify(string extension) =>
        s_byExtension.TryGetValue(extension, out (FileType Type, string Kind) known) ? known.Type : FileType.Other;

    /// <summary>The "Kind" column text, as Finder writes it ("Folder", "PNG Image", "Document" for unknown types).</summary>
    public static string Describe(FileEntry entry)
    {
        if (entry.IsFolder)
        {
            return "Folder";
        }
        if (s_byExtension.TryGetValue(entry.Extension, out (FileType Type, string Kind) known))
        {
            return known.Kind;
        }
        return entry.Extension.Length > 0 ? entry.Extension.ToUpperInvariant() + " File" : "Document";
    }

    /// <summary>Whether the preview pane shows the file as an image thumbnail.</summary>
    public static bool HasImagePreview(FileEntry entry) => !entry.IsFolder && s_decodable.Contains(entry.Extension);

    /// <summary>Whether the preview pane reads the start of the file as text.</summary>
    public static bool HasTextPreview(FileEntry entry) =>
        !entry.IsFolder && (entry.Type is FileType.Text or FileType.Code || s_textual.Contains(entry.Extension) || entry.Extension.Length == 0);

    /// <summary>The embedded icon for a file type.</summary>
    public static string IconPath(FileType type) => type switch
    {
        FileType.Folder => Icons.Folder,
        FileType.Text => Icons.Text,
        FileType.Code => Icons.Code,
        FileType.Image => Icons.Image,
        FileType.Pdf => Icons.Pdf,
        FileType.Document => Icons.Document,
        FileType.Spreadsheet => Icons.Spreadsheet,
        FileType.Presentation => Icons.Presentation,
        FileType.Archive => Icons.Archive,
        FileType.Audio => Icons.Audio,
        FileType.Video => Icons.Video,
        FileType.Application => Icons.Application,
        FileType.Other => Icons.Document,
    };
}
