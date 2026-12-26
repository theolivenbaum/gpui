using System.Text;

namespace Gpui.Samples.FileExplorer.Model;

/// <summary>The start of a text file for the preview pane (rustyfiles' <c>textload</c>): a few KB, binary detected.</summary>
public static class TextPreview
{
    public const int MaxBytes = 8 * 1024;
    public const int MaxLines = 80;
    public const int MaxLineLength = 160;

    /// <summary>The first lines of <paramref name="path"/>, or null when it can't be read or looks binary.</summary>
    public static string? Load(string path)
    {
        byte[] buffer = new byte[MaxBytes];
        int read;
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return Decode(buffer.AsSpan(0, read));
    }

    /// <summary>Decodes UTF-8 text; null when it holds NUL bytes (binary). Tabs become spaces, long lines are cut.</summary>
    public static string? Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IndexOf((byte)0) >= 0)
        {
            return null;
        }
        if (bytes.StartsWith("\xEF\xBB\xBF"u8))
        {
            bytes = bytes[3..];
        }
        string text = Encoding.UTF8.GetString(bytes);
        StringBuilder result = new();
        int lines = 0;
        foreach (ReadOnlySpan<char> line in text.AsSpan().EnumerateLines())
        {
            if (lines++ == MaxLines)
            {
                break;
            }
            string expanded = line.ToString().Replace("\t", "    ", StringComparison.Ordinal);
            if (expanded.Length > MaxLineLength)
            {
                expanded = expanded[..MaxLineLength];
            }
            result.Append(expanded).Append('\n');
        }
        return result.ToString().TrimEnd('\n', '\uFFFD');
    }
}
