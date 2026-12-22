using Gpui.Samples.VideoEditor.Views;

namespace Gpui.Samples.VideoEditor;

/// <summary>
/// <c>VideoEditor [--demo] [--no-ffmpeg] [files...]</c>: opens the demo project (generated clips, no ffmpeg needed), or a
/// new project with <paramref name="args"/>' media files imported and laid out on the timeline. <c>--no-ffmpeg</c>
/// forces the fallbacks. <see cref="SampleApp"/> adds <c>--screenshot</c>, <c>--light</c> and <c>--dark</c>.
/// </summary>
public static class Program
{
    public static void Main(string[] args)
    {
        if (args.Contains("--no-ffmpeg"))
        {
            Media.Ffmpeg.Disabled = true;
        }
        List<string> files = [];
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--screenshot")
            {
                i++;
            }
            else if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                files.Add(Path.GetFullPath(args[i]));
            }
        }
        EditorView.StartupFiles = args.Contains("--demo") ? [] : files;
        SampleApp.Run(args, EditorView.Launch);
    }
}
