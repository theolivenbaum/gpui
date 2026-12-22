namespace Gpui.Samples.DatabaseExplorer;

public static class Program
{
    public static void Main(string[] args) => SampleApp.Run(args, cx => ExplorerView.Launch(cx, args));
}
