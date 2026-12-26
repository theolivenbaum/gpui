namespace Gpui.Examples.GifViewer;

/// <summary>Plays an animated GIF filling the window.</summary>
public sealed class GifViewerExample(string gifPath) : IRender<GifViewerExample>
{
    public static string DefaultGifPath => Path.Combine(System.AppContext.BaseDirectory, "Assets", "image", "black-cat-typing.gif");

    public IIntoElement Render(Window window, Context<GifViewerExample> cx) =>
        Div().SizeFull().Child(Img(ImageSource.File(gifPath)).SizeFull().ObjectFit(Gpui.ObjectFit.Contain).WithId("gif"));

    public static Entity<GifViewerExample> Build(Window window, App cx) => cx.New(() => new GifViewerExample(DefaultGifPath));

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 640, 480), Build);
        cx.Activate(true);
    }
}
