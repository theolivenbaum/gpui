// Port of crates/gpui/examples/hello_world.rs.
using Gpui;
using Gpui.Platform;
using static Gpui.ColorFunctions;
using static Gpui.Elements;
using static Gpui.Units;

string? screenshot = args.SkipWhile(a => a != "--screenshot").Skip(1).FirstOrDefault();
Application application = Application.Create(screenshot is null ? PlatformKind.Native : PlatformKind.Headless);

application.Run(cx =>
{
    var bounds = Bounds<Pixels>.CenteredAt(cx.PrimaryDisplay?.VisibleBounds.Center ?? default, Size(Px(500), Px(500)));
    Task<WindowHandle<HelloWorld>> open = cx.OpenWindow(
        new WindowOptions { WindowBounds = WindowBounds.Windowed(bounds), Titlebar = new TitlebarOptions("Hello, World!") },
        (_, app) => app.New(() => new HelloWorld { Text = "World" }));
    cx.Activate(true);

    if (screenshot is not null && application.Platform is HeadlessPlatform headless)
    {
        HeadlessWindow window = headless.Windows[^1];
        window.WhenPresented(presented =>
        {
            presented.SavePng(screenshot);
            Console.WriteLine($"Saved {Path.GetFullPath(screenshot)}");
            cx.Quit();
        });
    }
    _ = open;
});

sealed class HelloWorld : IRender<HelloWorld>
{
    public required string Text { get; init; }

    public IIntoElement Render(Window window, Context<HelloWorld> cx) =>
        Div()
            .Flex()
            .FlexCol()
            .Gap3()
            .Bg(Rgb(0x505050))
            .Size(Px(500))
            .JustifyCenter()
            .ItemsCenter()
            .ShadowLg()
            .Border1()
            .BorderColor(Rgb(0x0000ff))
            .TextXl()
            .TextColor(Rgb(0xffffff))
            .Child($"Hello, {Text}!")
            .Child(
                Div()
                    .Flex()
                    .Gap2()
                    .Child(Div().Bg(Red()).Styled(BlockStyles))
                    .Child(Div().Bg(Green()).Styled(BlockStyles))
                    .Child(Div().Bg(Blue()).Styled(BlockStyles))
                    .Child(Div().Bg(Yellow()).Styled(BlockStyles))
                    .Child(Div().Bg(Black()).Styled(BlockStyles))
                    .Child(Div().Bg(White()).Styled(BlockStyles).BorderColor(Black())));

    private static Div BlockStyles(Div div) =>
        div.Size8().Border1().BorderDashed().RoundedMd().BorderColor(White());
}
