using Gpui.Samples.FileExplorer.Model;

namespace Gpui.Samples.FileExplorer;

/// <summary>
/// A Finder-like file browser. Command line (plus <see cref="SampleApp"/>'s <c>--screenshot</c>, <c>--dark</c>,
/// <c>--light</c>):
/// <list type="bullet">
/// <item><c>--root &lt;dir&gt;</c>: open this folder (default: your home folder).</item>
/// <item><c>--demo</c>: generate a demo home folder in a temporary directory and browse it (with <c>--demo</c>, a relative
/// <c>--root</c> is a folder of the demo home, e.g. <c>--root Pictures</c>).</item>
/// <item><c>--select &lt;name&gt;</c>: select this item of the start folder.</item>
/// <item><c>--icons</c>: start in icon view.</item>
/// </list>
/// </summary>
public static class Program
{
    public static void Main(string[] args)
    {
        string? root = Argument(args, "--root");
        bool demo = args.Contains("--demo");
        ExplorerOptions options;
        if (demo)
        {
            string home = DemoTree.Create();
            options = new ExplorerOptions
            {
                Home = home,
                StartPath = Path.Combine(home, root ?? "Documents"),
                Select = root is null ? "Cover Art.png" : null,
            };
        }
        else
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            options = new ExplorerOptions { Home = home, StartPath = root is null ? home : Path.GetFullPath(root) };
        }
        if (args.Contains("--icons"))
        {
            options = options with { Mode = ViewMode.Icons };
        }
        if (Argument(args, "--select") is { } select)
        {
            options = options with { Select = select };
        }

        SampleApp.Run(args, cx => Launch(cx, options));
    }

    public static void Launch(App cx, ExplorerOptions options)
    {
        cx.SetAssetSource(new EmbeddedResourceAssetSource(typeof(Program).Assembly));
        ExplorerKeys.Bind(cx);
        cx.BindKeys(KeyBinding.Create("secondary-q", new Quit()));
        cx.OnAction<Quit>((_, app) => app.Quit());
        _ = cx.OpenWindow(SampleApp.WindowOptions(cx, "File Explorer", 1180, 720, 640, 400) with { Focus = true },
            (window, app) => ExplorerView.Build(window, app, options));
        cx.Activate(true);
    }

    private static string? Argument(string[] args, string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
}

public sealed record Quit : IAction;
