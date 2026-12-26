namespace Gpui.Platform.Windows.Tests;

public sealed class CommandLineTests
{
    // Rust's test_encode_arguments, plus the cases of 6a3233f (folders at the root of a drive).
    [Theory]
    [InlineData(new string[0], "")]
    [InlineData(new[] { "--user-data-dir", @"C:\App Data" }, @"""--user-data-dir"" ""C:\App Data""")]
    [InlineData(new[] { @"C:\" }, @"""C:\\""")]
    [InlineData(new[] { @"D:\", @"C:\code\project" }, @"""D:\\"" ""C:\code\project""")]
    [InlineData(new[] { @"say ""hi""" }, @"""say \""hi\""""")]
    [InlineData(new[] { @"a\\""b" }, @"""a\\\\\""b""")]
    public void EncodeArgumentsQuotesEachArgument(string[] arguments, string expected) =>
        Assert.Equal(expected, Win32CommandLine.EncodeArguments(arguments));

    /// <summary>The arguments <c>CommandLineToArgvW</c> reads from <paramref name="commandLine"/> (its documented rules).</summary>
    private static List<string> ParseLikeCommandLineToArgvW(string commandLine)
    {
        var arguments = new List<string>();
        int i = 0;
        while (i < commandLine.Length)
        {
            while (i < commandLine.Length && commandLine[i] == ' ')
            {
                i++;
            }
            if (i == commandLine.Length)
            {
                break;
            }
            var argument = new System.Text.StringBuilder();
            bool quoted = false;
            while (i < commandLine.Length && (quoted || commandLine[i] != ' '))
            {
                int backslashes = 0;
                while (i < commandLine.Length && commandLine[i] == '\\')
                {
                    backslashes++;
                    i++;
                }
                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    argument.Append('\\', backslashes / 2);
                    if (backslashes % 2 == 1)
                    {
                        argument.Append('"');
                    }
                    else
                    {
                        quoted = !quoted;
                    }
                    i++;
                }
                else
                {
                    argument.Append('\\', backslashes);
                    if (i < commandLine.Length && (quoted || commandLine[i] != ' '))
                    {
                        argument.Append(commandLine[i]);
                        i++;
                    }
                }
            }
            arguments.Add(argument.ToString());
        }
        return arguments;
    }

    [Theory]
    [InlineData((object)new[] { @"D:\" })]
    [InlineData((object)new[] { @"D:\", @"E:\work\", "plain" })]
    [InlineData((object)new[] { @"C:\App Data\", @"tab	and ""quotes""\" })]
    public void EncodedArgumentsRoundTrip(string[] arguments) =>
        Assert.Equal(arguments, ParseLikeCommandLineToArgvW(Win32CommandLine.EncodeArguments(arguments)));
}
