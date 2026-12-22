namespace Gpui.Samples.VideoEditor;

using Gpui.Samples.VideoEditor.Views;

public static class Program
{
    public static void Main(string[] args)
    {
        if (args.Contains("--no-ffmpeg"))
        {
            Media.Ffmpeg.Disabled = true;
        }
        SampleApp.Run(args, EditorView.Launch);
    }
}
