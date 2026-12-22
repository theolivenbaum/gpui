namespace Gpui.Samples.Paint;

/// <summary>
/// Opens the paint window. Command line: an image path to open, <c>--demo</c> for a demo drawing (also with
/// <c>--screenshot</c>), <c>--zoom 800</c> to start at a zoom (percent), <c>--state</c> for a screenshot of a state:
/// <c>picker</c>, <c>size</c>, <c>menu</c> (File on Windows), <c>rotate</c>, <c>close</c> (the save prompt).
/// </summary>
public static class PaintApp
{
    public static void Launch(App cx, string[] args)
    {
        PaintKeys.Bind(cx);
        bool demo = args.Contains("--demo") || args.Contains("--screenshot");
        // The first positional argument that names an existing file is opened.
        string? path = SampleApp.PositionalArguments(args, "--zoom").FirstOrDefault(File.Exists);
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
                // Screenshots wait for the image to be read and decoded (or to fail).
                SampleApp.ScreenshotWhen(a => view.Read(a).State.FilePath is not null || view.Read(a).Notice is not null);
            }
            if (SampleApp.ArgumentAfter(args, "--zoom") is { } zoom && float.TryParse(zoom, System.Globalization.CultureInfo.InvariantCulture, out float percent))
            {
                view.Update(app, (v, _) => v.StartZoom = percent / 100);
            }
            window.Focus(view.Read(app).FocusHandle);
            if (SampleApp.State is { } shown)
            {
                // Once laid out, so popovers attach to their buttons.
                app.Defer(a => view.Update(a, (v, c) => v.ShowState(shown, window, c)));
            }
            return view;
        });
        _ = cx.Spawn(async acx =>
        {
            await opening;
            acx.Update(app => app.Activate(true));
        });
    }
}
