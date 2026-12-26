namespace Gpui.Samples.Gallery;

/// <summary>
/// The shared controls gallery: every control of <c>samples/Shared/Controls</c> in each of its states, in the macOS
/// or Windows 11 style, light or dark (switchable in the window).
/// <c>Controls [--style macos|windows] [--dark|--light] [--state menu|sheet|prompt|&lt;section&gt;] [--screenshot out.png]</c>.
/// </summary>
public static class Program
{
    public static void Main(string[] args) => SampleApp.Run(args, Launch);

    public static void Launch(App cx)
    {
        GalleryView.BindKeys(cx);
        _ = cx.OpenWindow(SampleApp.WindowOptions(cx, "Controls", 1440, 1180, 900, 600), (window, app) => Build(window, app, SampleApp.State));
        cx.Activate(true);
    }

    public static Entity<GalleryView> Build(Window window, App cx, string? state = null)
    {
        Entity<GalleryView> view = cx.New<GalleryView>(c => new GalleryView(c));
        view.Update(cx, (v, c) => v.ApplyState(state, window, c));
        return view;
    }
}
