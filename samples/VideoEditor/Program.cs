using Gpui.Samples.VideoEditor.Audio;
using Gpui.Samples.VideoEditor.Views;

namespace Gpui.Samples.VideoEditor;

/// <summary>
/// <c>VideoEditor [--demo] [--no-ffmpeg] [--no-audio] [project.vproj | files...]</c>: opens the demo project (generated
/// clips, no ffmpeg needed), a saved project, or a new project with the media files imported and laid out on the
/// timeline. <c>--no-ffmpeg</c> forces the fallbacks; <c>--no-audio</c> previews silently. <see cref="SampleApp"/> adds
/// <c>--screenshot</c>, <c>--light</c>/<c>--dark</c>, <c>--style macos|windows</c> and <c>--state</c>.
/// </summary>
public static class Program
{
    public static void Main(string[] args)
    {
        if (args.Contains("--no-ffmpeg"))
        {
            Media.Ffmpeg.Disabled = true;
        }
        if (args.Contains("--no-audio") || args.Contains("--screenshot"))
        {
            AudioOutput.Disabled = true;
        }
        List<string> files = [.. SampleApp.PositionalArguments(args).Select(Path.GetFullPath)];
        EditorView.StartupFiles = args.Contains("--demo") ? [] : files;
        SampleApp.Run(args, EditorView.Launch);
    }
}
