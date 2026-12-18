namespace Gpui.Text.OpenType;

/// <summary>Thrown when font data is malformed or uses an unsupported format.</summary>
public sealed class FontFormatException : Exception
{
    public FontFormatException() { }

    public FontFormatException(string message) : base(message) { }

    public FontFormatException(string message, Exception innerException) : base(message, innerException) { }
}
