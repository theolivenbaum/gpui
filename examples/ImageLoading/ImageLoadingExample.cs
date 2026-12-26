namespace Gpui.Examples.ImageLoading;

/// <summary>Reads assets straight from the file system, paths as given (the example's <c>Assets</c>).</summary>
public sealed class Assets : IAssetSource
{
    public byte[]? Load(string path) => File.ReadAllBytes(path);

    public IReadOnlyList<string> List(string path) => [.. Directory.EnumerateFileSystemEntries(path)];
}

/// <summary>How long <see cref="LoadImageWithParameters"/> waits before finishing, and whether it then fails.</summary>
public readonly record struct LoadImageParameters(TimeSpan Timeout, bool Fail);

/// <summary>Loads <see cref="ImageLoadingExample.ImagePath"/> after <see cref="LoadImageParameters.Timeout"/>, or fails then.</summary>
public sealed class LoadImageWithParameters : IAsset<LoadImageParameters, ImageResult>
{
    public static Task<ImageResult> Load(LoadImageParameters parameters, App cx)
    {
        ValueTask timer = cx.BackgroundExecutor.Timer(parameters.Timeout);
        Task<ImageResult> data = ImageResourceLoader.Load(new Resource.FilePath(ImageLoadingExample.ImagePath), cx);
        return cx.BackgroundExecutor.Spawn(async () =>
        {
            await timer;
            if (parameters.Fail)
            {
                Console.Error.WriteLine("Intentionally failed to load image");
                return ImageResult.Fail(new ImageCacheException(ImageCacheErrorKind.Other, "Failed to load image"));
            }
            return await data;
        });
    }
}

/// <summary>
/// Four 48px images with loading and fallback elements: one that loads within <see cref="Img.LoadingDelay"/> (no
/// loading element), one that takes 5 s, one that fails after 5 s, and a path that doesn't exist. Clicking an image
/// forgets its cached result, so it loads again.
/// </summary>
public sealed class ImageLoadingExample : IRender<ImageLoadingExample>
{
    public static string ImagePath => Path.Combine(AppContext.BaseDirectory, "Assets", "image", "app-icon.png");

    public const string MissingPath = "this/file/really/shouldn't/exist/or/won't/be/an/image/I/hope";

    /// <summary>The first image's parameters: done 25 ms inside the loading delay.</summary>
    public static readonly LoadImageParameters Fast = new(Img.LoadingDelay - TimeSpan.FromMilliseconds(25), false);

    public static readonly LoadImageParameters Slow = new(TimeSpan.FromSeconds(5), false);

    public static readonly LoadImageParameters SlowFailing = new(TimeSpan.FromSeconds(5), true);

    public static IIntoElement LoadingElement() =>
        Div().SizeFull().FlexNone().P0p5().RoundedXs().Child(
            Div().SizeFull().WithAnimation(
                "loading-bg",
                new Animation(TimeSpan.FromSeconds(3)).Repeat().WithEasing(Easing.PulsatingBetween(0.04f, 0.24f)),
                (div, delta) => div.Bg(Black().Opacity(delta))));

    public static IIntoElement FallbackElement()
    {
        Hsla fallbackColor = Black().Opacity(0.5f);
        return Div().SizeFull().FlexNone().P0p5().Child(
            Div()
                .SizeFull()
                .Flex()
                .ItemsCenter()
                .JustifyCenter()
                .RoundedXs()
                .TextSm()
                .TextColor(fallbackColor)
                .Border1()
                .BorderColor(fallbackColor)
                .Child("?"));
    }

    private static IIntoElement ParameterizedImage(string id, LoadImageParameters source) =>
        Img(new ImageSource.Custom((window, _) => window.UseAsset<LoadImageWithParameters, LoadImageParameters, ImageResult>(source) is { } result ? result : null))
            .WithId(id)
            .WithFallback(FallbackElement)
            .WithLoading(LoadingElement)
            .Size12()
            .Border1()
            .BorderColor(Red())
            .OnClick((_, _, cx) => cx.AssetCache().Remove<LoadImageWithParameters, LoadImageParameters>(source, cx));

    public IIntoElement Render(Window window, Context<ImageLoadingExample> cx) =>
        Div().Flex().FlexCol().SizeFull().JustifyAround().Child(
            Div().Flex().FlexRow().WFull().JustifyAround().Child(
                Div()
                    .Flex()
                    .Bg(White())
                    .Size(Px(300))
                    .JustifyCenter()
                    .ItemsCenter()
                    // Load within the 'loading delay', should not show loading fallback
                    .Child(ParameterizedImage("image-1", Fast))
                    // Load after a long delay
                    .Child(ParameterizedImage("image-2", Slow))
                    // Fail to load after a long delay
                    .Child(ParameterizedImage("image-3", SlowFailing))
                    // Ensure that the normal image loader doesn't spam logs
                    .Child(
                        Img(ImageSource.File(MissingPath))
                            .WithId("image-4")
                            .WithFallback(FallbackElement)
                            .WithLoading(LoadingElement)
                            .Border1()
                            .Size12()
                            .BorderColor(Red())
                            .OnClick((_, _, cx) => ImageSource.File(MissingPath).RemoveAsset(cx)))));

    public static Entity<ImageLoadingExample> Build(Window window, App cx) => cx.New(() => new ImageLoadingExample());

    public static void Init(App cx) => cx.SetAssetSource(new Assets());

    public static void Launch(App cx)
    {
        Init(cx);
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 300, 300), (window, app) =>
        {
            app.Activate(false);
            return Build(window, app);
        });
    }
}
