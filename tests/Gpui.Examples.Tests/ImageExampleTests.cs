using System.Net;
using System.Net.Sockets;
using Gpui.Examples.ImageGallery;
using Gpui.Examples.ImageLoading;
using Gpui.Platform;
using static Gpui.Elements;

namespace Gpui.Examples.Tests;

/// <summary>image_gallery and image_loading.</summary>
public class ImageExampleTests
{
    /// <summary>A test atlas that records which keys were removed.</summary>
    private sealed class RecordingAtlas : IPlatformAtlas
    {
        private readonly TestAtlas _inner = new();

        public List<AtlasKey> Removed { get; } = [];

        public HashSet<AtlasKey> Inserted { get; } = [];

        public AtlasTile? GetOrInsertWith(in AtlasKey key, Func<AtlasKey, RasterizedTile?> build)
        {
            if (key.Kind == AtlasKeyKind.Image)
            {
                Inserted.Add(key);
            }
            return _inner.GetOrInsertWith(key, build);
        }

        public void Remove(in AtlasKey key)
        {
            Removed.Add(key);
            _inner.Remove(key);
        }
    }

    private static (TestAppContext Cx, TestWindowHandle<ImageGalleryExample> Window, RecordingAtlas Atlas) OpenGallery()
    {
        var cx = new TestAppContext(0);
        cx.Update(ImageGalleryExample.Init);
        var window = cx.OpenWindow(ImageGalleryExample.Build, new Size<Pixels>(1100, 860));
        var atlas = new RecordingAtlas();
        window.PlatformWindow.SpriteAtlas = atlas;
        LoadAll(cx, window);
        return (cx, window, atlas);
    }

    private static void LoadAll(TestAppContext cx, TestWindowHandle<ImageGalleryExample> window)
    {
        for (int i = 0; i < 10; i++)
        {
            cx.RunUntilParked();
            window.DrawIfDirty();
        }
    }

    [Fact]
    public async Task FixtureClientServesTheBundledImagesAndNothingElse()
    {
        for (int id = 0; id < ImageHttp.Images.Length; id++)
        {
            string url = ImageHttp.FixtureUrl(id);
            Assert.NotEqual(url, ImageHttp.FixtureUrl(id + ImageHttp.Images.Length));
            using HttpResponseMessage response = ImageHttp.Respond(new Uri(url));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(ImageHttp.Images[id].ContentType, response.Content.Headers.ContentType!.MediaType);
            Assert.Equal(ImageHttp.Bytes(ImageHttp.Images[id].Name), await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }
        Assert.Equal(HttpStatusCode.NotFound, ImageHttp.Respond(new Uri("https://images.example/missing")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, ImageHttp.Respond(new Uri("https://other.example/icon.png")).StatusCode);
    }

    [Fact]
    public void BothGalleriesShowThirtyImages()
    {
        (TestAppContext cx, var window, _) = OpenGallery();
        Assert.Equal(2 * ImageGalleryExample.ImagesInGallery, window.Scene.PolychromeSprites.AsSpan().Length);
        Assert.Equal(ImageGalleryExample.ImagesInGallery, cx.Update(app => window.RootView.Read(app).ImageCache.Read(app).Count));
    }

    [Fact]
    public void NextPhotosClearsTheManualCacheAndTheLruEvictsTheOldest()
    {
        (TestAppContext cx, var window, RecordingAtlas atlas) = OpenGallery();
        Assert.Empty(atlas.Removed);
        AtlasKey[] imagesBefore = [.. atlas.Inserted];
        Assert.Equal(2 * ImageGalleryExample.ImagesInGallery, imagesBefore.Length);

        // "Next Photos" sits at the top right of the first gallery.
        window.SimulateClick(new Point<Pixels>(1000, 58));
        LoadAll(cx, window);
        Assert.Equal(ImageGalleryExample.ImagesInGallery, cx.Update(app => window.RootView.Read(app).TotalCount));
        // The manual cache dropped its thirty images; the LRU evicted its thirty to make room for the new ones.
        Assert.Equal(imagesBefore.OrderBy(k => k.Id), atlas.Removed.OrderBy(k => k.Id));
        Assert.Equal(4 * ImageGalleryExample.ImagesInGallery, atlas.Inserted.Count);
        Assert.Equal(2 * ImageGalleryExample.ImagesInGallery, window.Scene.PolychromeSprites.AsSpan().Length);
        Assert.Equal(ImageGalleryExample.ImagesInGallery, cx.Update(app => window.RootView.Read(app).ImageCache.Read(app).Count));
    }

    [Fact]
    public void TheLruCacheKeepsItsMostRecentlyUsedImages()
    {
        var cx = new TestAppContext(0);
        cx.Update(ImageGalleryExample.Init);
        Entity<SimpleLruCache>? cache = null;
        int first = 0;
        var window = cx.OpenWindow((w, app) =>
        {
            cache = SimpleLruCache.New(2, app);
            return app.New(() => new FuncView(() =>
                Div().ImageCache(cache!.Value).Child(Img(ImageHttp.FixtureUrl(first)).Size20()).Child(Img(ImageHttp.FixtureUrl(first + 1)).Size20())));
        });
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(2, cx.Update(app => cache!.Value.Read(app).Count));
        first = 1;
        window.Refresh();
        Resource[] usages = cx.Update(app => cache!.Value.Read(app).Usages.ToArray());
        Assert.Equal([new Resource.Uri(ImageHttp.FixtureUrl(2)), new Resource.Uri(ImageHttp.FixtureUrl(1))], usages);
    }

    private sealed class FuncView(Func<IIntoElement> render) : IRender<FuncView>
    {
        public IIntoElement Render(Window window, Context<FuncView> cx) => render();
    }

    /// <summary>
    /// The gallery on the real-time headless platform with the default <see cref="HttpClient"/>, its images served
    /// over HTTP by a loopback <see cref="HttpListener"/>: every image arrives through the real network stack.
    /// </summary>
    [Fact]
    public async Task TheGalleryLoadsItsImagesFromAnHttpServer()
    {
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        string baseUrl = $"http://127.0.0.1:{port}";
        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl + "/");
        listener.Start();
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        CancellationToken token = TestContext.Current.CancellationToken;
        Task server = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
                requests.Enqueue(context.Request.RawUrl!);
                string name = context.Request.Url!.AbsolutePath.TrimStart('/');
                int index = Array.FindIndex(ImageHttp.Images, i => i.Name == name);
                if (index < 0)
                {
                    context.Response.StatusCode = 404;
                }
                else
                {
                    byte[] bytes = ImageHttp.Bytes(name);
                    context.Response.ContentType = ImageHttp.Images[index].ContentType;
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes, token);
                }
                context.Response.Close();
            }
        }, token);

        var shown = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        // The headless platform's main thread is the one that creates it.
        Task app = Task.Factory.StartNew(() =>
        {
            var platform = new HeadlessPlatform(Application.CreateTextSystem());
            Application.Create(platform).Run(cx =>
        {
            // The default client, as an app that doesn't install a fake one gets.
            cx.HttpClient = new HttpClient();
            _ = cx.OpenWindow(new WindowOptions(), (_, app) => ImageGalleryExample.Build(app, id => ImageHttp.FixtureUrl(baseUrl, id)));
            Window window = cx.Windows.Single();
            platform.Windows[0].Presented += _ =>
            {
                int sprites = window.RenderedScene.PolychromeSprites.AsSpan().Length;
                if (sprites == 2 * ImageGalleryExample.ImagesInGallery && shown.TrySetResult(sprites))
                {
                    cx.Quit();
                }
            };
            _ = cx.Spawn(async acx =>
            {
                await acx.BackgroundExecutor.Timer(TimeSpan.FromSeconds(60));
                shown.TrySetResult(-1);
                acx.Update(a => a.Quit());
            });
        });
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Task finished = await Task.WhenAny(shown.Task, app).WaitAsync(TimeSpan.FromMinutes(2), token);
        await finished;
        Assert.True(shown.Task.IsCompleted, "the app quit before showing every image");
        Assert.Equal(2 * ImageGalleryExample.ImagesInGallery, await shown.Task);
        await app;
        listener.Stop();
        await server;
        // Each gallery requested ids 0..29 itself: two caches, so two requests per URL.
        Assert.Equal(2 * ImageGalleryExample.ImagesInGallery, requests.Count);
        Assert.Contains("/icon.png?id=0", requests);
        Assert.Contains("/colors.svg?id=29", requests);
    }
}

/// <summary>image_loading on the deterministic clock.</summary>
public class ImageLoadingExampleTests
{
    private enum Cell
    {
        Empty,
        Loading,
        Image,
        Fallback,
    }

    // The four 48px images sit in a row in the middle of the 300×300 window.
    private static Bounds<Pixels> CellBounds(int index) => new(new Point<Pixels>(54 + (48 * index), 126), new Size<Pixels>(48, 48));

    private static bool Inside(Bounds<ScaledPixels> bounds, int index)
    {
        Bounds<Pixels> cell = CellBounds(index);
        float cx = bounds.Origin.X.Value + (bounds.Size.Width.Value / 2), cy = bounds.Origin.Y.Value + (bounds.Size.Height.Value / 2);
        return cx > cell.Left.Value && cx < cell.Right.Value && cy > cell.Top.Value && cy < cell.Bottom.Value;
    }

    private static Cell State(Scene scene, int index)
    {
        foreach (PolychromeSprite sprite in scene.PolychromeSprites.AsSpan())
        {
            if (Inside(sprite.Bounds, index))
            {
                return Cell.Image;
            }
        }
        foreach (MonochromeSprite glyph in scene.MonochromeSprites.AsSpan())
        {
            if (Inside(glyph.Bounds, index))
            {
                return Cell.Fallback;
            }
        }
        foreach (Quad quad in scene.Quads.AsSpan())
        {
            if (Inside(quad.Bounds, index) && quad.BorderWidths.Left.Value == 0 && quad.Background.AsSolid is { A: > 0 and < 0.5f })
            {
                return Cell.Loading;
            }
        }
        return Cell.Empty;
    }

    private static Cell[] States(TestWindowHandle<ImageLoadingExample> window) =>
        [.. Enumerable.Range(0, 4).Select(i => State(window.Scene, i))];

    private static void Advance(TestAppContext cx, TestWindowHandle<ImageLoadingExample> window, TimeSpan duration)
    {
        cx.AdvanceClock(duration);
        cx.RunUntilParked();
        window.DrawIfDirty();
    }

    [Fact]
    public void ImagesShowLoadingAndFallbackElementsAsTheyLoad()
    {
        (TestAppContext cx, var window) = ExampleHarness.Open(ImageLoadingExample.Build, 300, 300, ImageLoadingExample.Init);
        // The missing file fails at once; the rest are loading, too briefly for the loading element.
        Assert.Equal([Cell.Empty, Cell.Empty, Cell.Empty, Cell.Fallback], States(window));

        Advance(cx, window, ImageLoadingExample.Fast.Timeout);
        Assert.Equal([Cell.Image, Cell.Empty, Cell.Empty, Cell.Fallback], States(window));

        Advance(cx, window, TimeSpan.FromMilliseconds(50));
        Assert.Equal([Cell.Image, Cell.Loading, Cell.Loading, Cell.Fallback], States(window));

        Advance(cx, window, TimeSpan.FromSeconds(5));
        Assert.Equal([Cell.Image, Cell.Image, Cell.Fallback, Cell.Fallback], States(window));
    }

    [Fact]
    public void ClickingAnImageLoadsItAgain()
    {
        (TestAppContext cx, var window) = ExampleHarness.Open(ImageLoadingExample.Build, 300, 300, ImageLoadingExample.Init);
        Advance(cx, window, TimeSpan.FromSeconds(6));
        Assert.Equal([Cell.Image, Cell.Image, Cell.Fallback, Cell.Fallback], States(window));

        window.SimulateClick(CellBounds(1).Center);
        window.SimulateClick(CellBounds(0).Center);
        Assert.Equal([Cell.Empty, Cell.Empty, Cell.Fallback, Cell.Fallback], States(window));
        Advance(cx, window, TimeSpan.FromMilliseconds(250));
        // The fast image is back before its loading element would show; the slow one shows its loading element.
        Assert.Equal([Cell.Image, Cell.Loading, Cell.Fallback, Cell.Fallback], States(window));
        Advance(cx, window, TimeSpan.FromSeconds(5));
        Assert.Equal([Cell.Image, Cell.Image, Cell.Fallback, Cell.Fallback], States(window));

        window.SimulateClick(CellBounds(2).Center);
        Assert.Equal(Cell.Empty, State(window.Scene, 2));
        Advance(cx, window, TimeSpan.FromSeconds(1));
        Assert.Equal(Cell.Loading, State(window.Scene, 2));
    }
}
