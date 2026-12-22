namespace Gpui.Samples.Paint;

/// <summary>
/// Opens the paint window. Command line: an image path to open, <c>--demo</c> for a demo drawing (also with
/// <c>--screenshot</c>), <c>--zoom 800</c> to start at a zoom (percent).
/// </summary>
public static class PaintApp
{
    public static void Launch(App cx, string[] args)
    {
        PaintKeys.Bind(cx);
        bool demo = args.Contains("--demo") || args.Contains("--screenshot");
        // The first argument that names an existing file (other than the screenshot's output) is opened.
        string? path = args.Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && (i == 0 || args[i - 1] != "--screenshot"))
            .FirstOrDefault(File.Exists);
        Task<WindowHandle<PaintWindow>> opening = cx.OpenWindow(SampleApp.WindowOptions(cx, "Paint", 1240, 820, 760, 480), (window, app) =>
        {
            PaintState state = new();
            Entity<PaintWindow> view = PaintWindow.Build(window, app, state);
            if (demo && path is null)
            {
                DemoDrawing.Draw(state);
            }
            if (path is not null)
            {
                view.Update(app, (v, c) =>
                {
                    _ = c.Spawn((weak, acx) => PaintWindow.LoadFile(weak, acx, path));
                });
            }
            int zoomAt = Array.IndexOf(args, "--zoom");
            if (zoomAt >= 0 && zoomAt + 1 < args.Length && float.TryParse(args[zoomAt + 1], System.Globalization.CultureInfo.InvariantCulture, out float percent))
            {
                view.Update(app, (v, _) => v.StartZoom = percent / 100);
            }
            window.Focus(view.Read(app).FocusHandle);
            return view;
        });
        _ = cx.Spawn(async acx =>
        {
            await opening;
            acx.Update(app => app.Activate(true));
        });
    }
}
