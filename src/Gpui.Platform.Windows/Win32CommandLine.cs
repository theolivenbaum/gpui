using System.Text;

namespace Gpui.Platform.Windows;

/// <summary>Windows command lines, which pass every argument as one string that the receiver splits.</summary>
internal static class Win32CommandLine
{
    /// <summary>
    /// Joins <paramref name="arguments"/> into a command line that <c>CommandLineToArgvW</c> (and the C runtime) split
    /// back into the same arguments (Rust's <c>encode_arguments</c>): each argument is quoted, a quote inside it is
    /// escaped with a backslash, and backslashes are doubled where they precede a quote, including the closing one,
    /// so <c>D:\</c> becomes <c>"D:\\"</c> rather than <c>"D:\"</c>, which would read as <c>D:"</c>. For jump-list
    /// entries (recent folders, 6a3233f) and restarts, which the Win32 backend doesn't implement yet.
    /// </summary>
    public static string EncodeArguments(IReadOnlyList<string> arguments)
    {
        var encoded = new StringBuilder();
        for (int index = 0; index < arguments.Count; index++)
        {
            if (index > 0)
            {
                encoded.Append(' ');
            }
            encoded.Append('"');
            int backslashes = 0;
            foreach (char c in arguments[index])
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                encoded.Append('\\', c == '"' ? (backslashes * 2) + 1 : backslashes);
                backslashes = 0;
                encoded.Append(c);
            }
            encoded.Append('\\', backslashes * 2);
            encoded.Append('"');
        }
        return encoded.ToString();
    }
}
