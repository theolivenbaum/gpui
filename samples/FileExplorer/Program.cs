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
/// <item><c>--state tabs|menu|sort-menu|conflict|progress</c>: open with three tabs, the item context menu, the Sort
/// menu, the "keep both or replace" dialog, or a copy in progress (for screenshots).</item>
/// </list>
/// </summary>
public static class Program
{
    public static void Main(string[] args)
    {
        string? root = SampleApp.ArgumentAfter(args, "--root");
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
        if (SampleApp.ArgumentAfter(args, "--select") is { } select)
        {
            options = options with { Select = select };
        }
        if (SampleApp.ArgumentAfter(args, "--state") == "tabs")
        {
            options = options with { ExtraTabs = [Path.Combine(options.Home, "Downloads"), Path.Combine(options.Home, "Pictures")] };
        }

        SampleApp.Run(args, cx => Launch(cx, options));
    }

    public static void Launch(App cx, ExplorerOptions options)
    {
        cx.SetAssetSource(new EmbeddedResourceAssetSource(typeof(Program).Assembly));
        ExplorerKeys.Bind(cx);
        cx.BindKeys(KeyBinding.Create("secondary-q", new Quit()));
        cx.OnAction<Quit>((_, app) => app.Quit());
        _ = cx.OpenWindow(SampleApp.WindowOptions(cx, "File Explorer", 1180, 720, 640, 400) with { Focus = true }, (window, app) =>
        {
            Entity<ExplorerView> view = ExplorerView.Build(window, app, options);
            // The screenshot waits for the folder, the preview (an image's dimensions) and any state to be shown.
            SampleApp.ScreenshotWhen(a => view.Read(a) is { IsLoading: false, PreviewPending: false } v && v.Tabs.All(t => !t.IsLoading) && StateShown(v, a));
            if (SampleApp.State is { } state)
            {
                ShowState(view, state, window, app);
            }
            return view;
        });
        cx.Activate(true);
    }

    private static bool s_stateShown;

    private static bool StateShown(ExplorerView view, App cx) => SampleApp.State switch
    {
        "conflict" => view.PendingConflict is not null,
        "menu" or "sort-menu" => s_stateShown,
        _ => true,
    };

    /// <summary>Opens the <c>--state</c> once the folder is loaded.</summary>
    private static void ShowState(Entity<ExplorerView> view, string state, Window window, App cx)
    {
        WindowId id = window.Id;
        _ = cx.Spawn(async acx =>
        {
            while (acx.Update(app => view.Read(app).IsLoading || view.Read(app).PreviewPending))
            {
                await acx.Timer(TimeSpan.FromMilliseconds(20));
            }
            acx.Update(app => app.UpdateWindow(id, (w, a) =>
            {
                view.Update(a, (v, c) =>
                {
                    switch (state)
                    {
                        case "menu":
                            Theme theme = Theme.For(w);
                            int index = v.Folder.CursorIndex;
                            float top = v.ContentTop(theme) + ExplorerView.HeaderHeightFor(theme) + 4 + ((index + 0.6f) * ExplorerView.RowHeightFor(theme));
                            v.ShowContextMenuForTest(new Point<Pixels>(Px(theme.Metrics.SidebarWidth + 200), Px(top)), c);
                            break;
                        case "sort-menu":
                            v.ToggleToolbarMenu(ToolbarMenu.Sort, c);
                            break;
                        case "conflict":
                            List<string> sources = [.. v.Folder.SelectedEntries.Select(e => e.FullPath)];
                            string other = Path.Combine(v.Home, "Desktop");
                            foreach (string source in sources)
                            {
                                File.Copy(source, Path.Combine(other, Path.GetFileName(source)), overwrite: true);
                            }
                            v.StartTransfer(new Model.TransferJob(sources, other, Model.TransferKind.Copy), c);
                            break;
                        case "progress":
                            // A copy frozen part way, to show the status bar's progress.
                            List<string> pictures = [.. Directory.GetFiles(Path.Combine(v.Home, "Pictures"))];
                            RunningTransfer frozen = new(new Model.TransferJob(pictures, Path.Combine(v.Home, "Desktop"), Model.TransferKind.Copy));
                            frozen.Progress.TotalItems = pictures.Count;
                            frozen.Progress.SetTotalBytes(pictures.Sum(p => new FileInfo(p).Length));
                            frozen.Progress.AddBytes(frozen.Progress.TotalBytes * 3 / 5);
                            frozen.Progress.Current(Path.GetFileName(pictures[0]));
                            v.Transfers.Add(frozen);
                            c.Notify();
                            break;
                        default:
                            break;
                    }
                    s_stateShown = true;
                });
                return true;
            }));
        });
    }
}

public sealed record Quit : IAction;
