// Port of crates/gpui/examples/image/image.rs. The remote (HTTP) image of the original is
// replaced by a local file: the port has no HTTP client yet.
using Gpui;
using Gpui.Platform;
using static Gpui.ColorFunctions;
using static Gpui.Elements;
using static Gpui.Units;

string? screenshot = args.SkipWhile(a => a != "--screenshot").Skip(1).FirstOrDefault();
Application application = Application.Create(screenshot is null ? PlatformKind.Native : PlatformKind.Headless);
string assets = Path.Combine(AppContext.BaseDirectory, "Assets");

application.Run(cx =>
{
    cx.SetAssetSource(new FileSystemAssetSource(assets));
    var bounds = new Bounds<Pixels>(new Point<Pixels>(200, 200), Size(Px(1100), Px(600)));
    Task<WindowHandle<ImageShowcase>> open = cx.OpenWindow(
        new WindowOptions { WindowBounds = WindowBounds.Windowed(bounds), Titlebar = new TitlebarOptions("Image Example") },
        (_, app) => app.New(() => new ImageShowcase
        {
            LocalResource = ImageSource.File(Path.Combine(assets, "image", "exif-orientation-rotate-180.jpg")),
            FileUri = new Uri(Path.Combine(assets, "image", "color.svg")).AbsoluteUri,
            AssetResource = "image/color.svg",
        }));
    cx.Activate(true);

    if (screenshot is not null && application.Platform is HeadlessPlatform headless)
    {
        // Images decode on the background executor; give them a moment, then capture the next frame.
        _ = cx.Spawn(async async =>
        {
            await async.Timer(TimeSpan.FromSeconds(1));
            headless.Windows[^1].Presented += presented =>
            {
                presented.SavePng(screenshot);
                Console.WriteLine($"Saved {Path.GetFullPath(screenshot)}");
                cx.Quit();
            };
            async.Update(app => app.Refresh());
        });
    }
    _ = open;
});

sealed class ImageContainer(string text, ImageSource source) : IRenderOnce
{
    public IIntoElement Render(Window window, App cx) =>
        Div().Child(Div().FlexRow().SizeFull().Gap4().Child(text).Child(Img(source).Size(Px(256))));
}

sealed class ImageShowcase : IRender<ImageShowcase>
{
    public required ImageSource LocalResource { get; init; }

    public required string FileUri { get; init; }

    public required string AssetResource { get; init; }

    public IIntoElement Render(Window window, Context<ImageShowcase> cx) =>
        Div()
            .WithId("main")
            .Bg(White())
            .OverflowYScroll()
            .P5()
            .SizeFull()
            .Child(
                Div()
                    .Flex()
                    .FlexCol()
                    .JustifyCenter()
                    .ItemsCenter()
                    .Gap8()
                    .Child(Img("image/arrow_circle.svg").Size(Px(48)))
                    .Child(
                        Div()
                            .Flex()
                            .FlexRow()
                            .JustifyCenter()
                            .ItemsCenter()
                            .Gap8()
                            .Child(new ImageContainer("Image loaded from a local file with EXIF orientation", LocalResource))
                            .Child(new ImageContainer("Image loaded from a file:// URI", FileUri))
                            .Child(new ImageContainer("Image loaded from an asset", AssetResource)))
                    .Child(
                        Div()
                            .Flex()
                            .FlexRow()
                            .Gap8()
                            .Child(Div().FlexCol().Child("Auto Width").Child(Img(FileUri).H(Px(180))))
                            .Child(Div().FlexCol().Child("Auto Height").Child(Img(FileUri).W(Px(180))))
                            .Child(Div().FlexCol().Child("Animated GIF").Child(Img("image/animated.gif").WithId("gif").H(Px(64)))))
                    .Child(
                        Div()
                            .Flex()
                            .FlexCol()
                            .JustifyCenter()
                            .ItemsCenter()
                            .WFull()
                            .Border1()
                            .BorderColor(Rgb(0xC0C0C0))
                            .Child("image with max width 100%")
                            .Child(Img(FileUri).MaxWFull())));
}
