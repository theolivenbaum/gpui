namespace Gpui.Examples.ImageGallery;

public sealed record Quit : IAction;

/// <summary>
/// Thirty remote images, twice: once through a manually managed <see cref="RetainAllImageCache"/> ("Next Photos"
/// clears it and shows the next thirty), once through an automatically managed LRU cache of thirty. The images come
/// from <see cref="ImageHttp"/>'s fake HTTP client.
/// </summary>
public sealed class ImageGalleryExample(Entity<RetainAllImageCache> imageCache, Func<int, string> imageUrl) : IRender<ImageGalleryExample>
{
    public const int ImagesInGallery = 30;

    public int ItemsCount { get; } = ImagesInGallery;

    public int TotalCount { get; private set; }

    public Entity<RetainAllImageCache> ImageCache { get; } = imageCache;

    private void OnNextImage(Window window, Context<ImageGalleryExample> cx)
    {
        ImageCache.Update(cx, (cache, c) => cache.Clear(window, c.App));
        TotalCount += ItemsCount;
        cx.Notify();
    }

    private IIntoElement GalleryImage(int index) => Img(imageUrl(TotalCount + index)).Size20();

    private IEnumerable<IIntoElement> GalleryImages() => Enumerable.Range(0, ItemsCount).Select(GalleryImage);

    public IIntoElement Render(Window window, Context<ImageGalleryExample> cx) =>
        Div()
            .Flex()
            .FlexCol()
            .TextColor(White())
            .Child("Manually managed image cache:")
            .Child(
                Div()
                    .ImageCache(ImageCache)
                    .WithId("main")
                    .TextColor(Black())
                    .Bg(Rgb(0xE9E9E9))
                    .OverflowYScroll()
                    .P4()
                    .SizeFull()
                    .Flex()
                    .FlexCol()
                    .ItemsCenter()
                    .Gap2()
                    .Child(
                        Div()
                            .WFull()
                            .Flex()
                            .FlexRow()
                            .JustifyBetween()
                            .Child($"Example to show images and test memory usage (Rendered: {TotalCount} images).")
                            .Child(
                                Div()
                                    .WithId("btn")
                                    .Py1()
                                    .Px4()
                                    .Bg(Black())
                                    .Hover(s => s.Opacity(0.8f))
                                    .TextColor(White())
                                    .TextCenter()
                                    .W40()
                                    .Child("Next Photos")
                                    .OnClick(cx.Listener<ClickEvent>((v, _, w, c) => v.OnNextImage(w, c)))))
                    .Child(
                        Div()
                            .WithId("image-gallery")
                            .Flex()
                            .FlexRow()
                            .FlexWrap()
                            .GapX4()
                            .GapY2()
                            .JustifyAround()
                            .Children(GalleryImages())))
            .Child("Automatically managed image cache:")
            .Child(
                ImageCache(new SimpleLruCacheProvider("lru-cache", ImagesInGallery)).Child(
                    Div()
                        .WithId("main")
                        .Bg(Rgb(0xE9E9E9))
                        .TextColor(Black())
                        .OverflowYScroll()
                        .P4()
                        .SizeFull()
                        .Flex()
                        .FlexCol()
                        .ItemsCenter()
                        .Gap2()
                        .Child(
                            Div()
                                .WithId("image-gallery")
                                .Flex()
                                .FlexRow()
                                .FlexWrap()
                                .GapX4()
                                .GapY2()
                                .JustifyAround()
                                .Children(GalleryImages()))));

    public static Entity<ImageGalleryExample> Build(Window window, App cx) => Build(cx, ImageHttp.FixtureUrl);

    public static Entity<ImageGalleryExample> Build(App cx, Func<int, string> imageUrl)
    {
        Entity<RetainAllImageCache> cache = RetainAllImageCache.New(cx);
        return cx.New(() => new ImageGalleryExample(cache, imageUrl));
    }

    /// <summary>The app setup before the window opens: the fake HTTP client, Quit, cmd-q and the menu.</summary>
    public static void Init(App cx)
    {
        cx.HttpClient = ImageHttp.CreateClient();
        cx.Activate(true);
        cx.OnAction<Quit>((_, app) => app.Quit());
        cx.BindKeys(KeyBinding.Create("cmd-q", new Quit()));
        cx.SetMenus(new Menu("Image Gallery").WithItems(MenuItem.ForAction("Quit", new Quit())));
    }

    public static void Launch(App cx)
    {
        Init(cx);
        _ = cx.OpenWindow(
            new WindowOptions
            {
                Titlebar = new TitlebarOptions("Image Gallery", AppearsTransparent: false),
                WindowBounds = WindowBounds.Windowed(ExampleApp.Centered(cx, new Size<Pixels>(Px(1100), Px(860)))),
            },
            Build);
    }
}
