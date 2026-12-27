// Port of crates/gpui/examples/svg/svg.rs.
using Gpui;
using Gpui.Platform;
using static Gpui.ColorFunctions;
using static Gpui.Elements;
using static Gpui.Units;

string? screenshot = args.SkipWhile(a => a != "--screenshot").Skip(1).FirstOrDefault();
Application application = Application.Create(screenshot is null ? PlatformKind.Native : PlatformKind.Headless);

application.Run(cx =>
{
    cx.SetAssetSource(new FileSystemAssetSource(Path.Combine(AppContext.BaseDirectory, "Assets")));
    var bounds = Bounds<Pixels>.CenteredAt(cx.PrimaryDisplay?.VisibleBounds.Center ?? default, Size(Px(300), Px(300)));
    Task<WindowHandle<SvgExample>> open = cx.OpenWindow(
        new WindowOptions { WindowBounds = WindowBounds.Windowed(bounds) },
        (_, app) => app.New(() => new SvgExample()));
    cx.Activate(true);

    if (screenshot is not null && application.Platform is HeadlessPlatform headless)
    {
        // SVG icons render synchronously, so the first frame is complete.
        headless.Windows[^1].WhenPresented(presented =>
        {
            presented.SavePng(screenshot);
            Console.WriteLine($"Saved {Path.GetFullPath(screenshot)}");
            cx.Quit();
        });
    }
    _ = open;
});

sealed class SvgExample : IRender<SvgExample>
{
    public IIntoElement Render(Window window, Context<SvgExample> cx) =>
        Div()
            .Flex()
            .FlexRow()
            .SizeFull()
            .JustifyCenter()
            .ItemsCenter()
            .Gap8()
            .Bg(Rgb(0xffffff))
            .Child(Svg().Path("svg/dragon.svg").Size8().TextColor(Rgb(0xff0000)))
            .Child(Svg().Path("svg/dragon.svg").Size8().TextColor(Rgb(0x00ff00)))
            .Child(Svg().Path("svg/dragon.svg").Size8().TextColor(Rgb(0x0000ff)));
}
