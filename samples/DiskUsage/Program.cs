namespace Gpui.Samples.DiskUsage;

/// <summary>
/// Disk Usage: scans a folder and shows where the space went, as a sortable tree, a sunburst and a treemap.
/// <c>DiskUsage [folder] [--demo] [--view sunburst|treemap] [--dark|--light] [--style macos|windows] [--screenshot out.png]</c>.
/// </summary>
public static class Program
{
    public static void Main(string[] args)
    {
        LaunchOptions options = LaunchOptions.Parse(args);
        if (options.Demo && options.Path is null)
        {
            options = options with { Path = DemoTree.EnsureCreated() };
        }
        SampleApp.Run(args, cx => Launch(cx, options));
    }

    public static void Launch(App cx, LaunchOptions options)
    {
        DiskUsageView.BindKeys(cx);
        _ = cx.OpenWindow(SampleApp.WindowOptions(cx, "Disk Usage", 1180, 760, 900, 560), (window, app) =>
        {
            Entity<DiskUsageView> view = Build(window, app, options, SystemTrash.Create());
            // Screenshots wait for the scan to finish.
            SampleApp.ScreenshotWhen(a => view.Read(a).State != ScanState.Scanning);
            return view;
        });
        cx.Activate(true);
    }

    public static Entity<DiskUsageView> Build(Window window, App cx, LaunchOptions options, ITrash trash)
    {
        Entity<DiskUsageView> view = cx.New<DiskUsageView>(c => new DiskUsageView(c, options, trash));
        string start = options.Path ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        view.Update(cx, (v, c) =>
        {
            if (options.Path is not null)
            {
                v.StartScan(start, c);
            }
            else
            {
                v.PathField.Update(c, (field, fc) => field.SetText(start, fc));
            }
        });
        window.Focus(view.Read(cx).ListFocus);
        return view;
    }
}
