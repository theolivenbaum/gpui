using System.Net;
using Gpui.Renderer.Software;

namespace Gpui.Tests;

/// <summary>
/// <c>http(s)://</c> images through <see cref="App.HttpClient"/> (Rust's <c>fetch_remote_image</c>), against an
/// in-memory handler so the deterministic scheduler orders everything.
/// </summary>
public class HttpImageTests
{
    private sealed class FuncView(Func<IIntoElement> render) : IRender<FuncView>
    {
        public IIntoElement Render(Window window, Context<FuncView> cx) => render();
    }

    /// <summary>Answers each request with <see cref="Respond"/> and records it.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        public readonly List<Uri> Requests = [];

        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request.RequestUri!);
            }
            return Respond(request, cancellationToken);
        }
    }

    private static byte[] Png(int width, int height, uint argb)
    {
        var fb = new Framebuffer();
        fb.Resize(width, height);
        fb.Clear(argb);
        using var stream = new MemoryStream();
        PngWriter.Write(stream, fb);
        return stream.ToArray();
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static (TestAppContext Cx, TestWindowHandle<FuncView> Window, FakeHandler Handler) Open(Func<IIntoElement> render)
    {
        var cx = new TestAppContext(0);
        var handler = new FakeHandler();
        cx.Update(app => app.HttpClient = new HttpClient(handler));
        var renderer = new SoftwareRenderer();
        TestWindowHandle<FuncView> window = cx.OpenWindow((_, app) => app.New(() => new FuncView(render)), new Size<Pixels>(100, 100));
        window.PlatformWindow.SpriteAtlas = renderer.Atlas;
        return (cx, window, handler);
    }

    private static ImageResult? Fetch(TestAppContext cx, string uri) =>
        cx.Update(app => app.AssetCache().Fetch<ImageResourceLoader, Resource, ImageResult>(new Resource.Uri(uri), app));

    [Fact]
    public void RemoteImagesLoadOnceAndPaint()
    {
        const string url = "https://images.example/a.png";
        byte[] png = Png(4, 3, 0xFF336699);
        (TestAppContext cx, TestWindowHandle<FuncView> window, FakeHandler handler) = Open(() =>
            Div().Child(Img(url).Size(Px(20))).Child(Img(url).Size(Px(30))));
        handler.Respond = (_, _) => Task.FromResult(Ok(png));
        window.Refresh();
        cx.RunUntilParked();
        window.DrawIfDirty();
        Assert.Equal(2, window.Scene.PolychromeSprites.AsSpan().Length);
        // Both elements share one cached load: one request.
        Assert.Equal([new Uri(url)], handler.Requests);
        ImageResult result = Fetch(cx, url)!.Value;
        Assert.True(result.IsOk);
        Assert.Equal(new Size<DevicePixels>(4, 3), result.Image!.Size(0));
    }

    [Fact]
    public void NonSuccessStatusesFailWithTheFirstLineOfTheBody()
    {
        (TestAppContext cx, _, FakeHandler handler) = Open(() => Div());
        handler.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("no such image\nsecond line") });
        Assert.True(Fetch(cx, "http://images.example/missing.png") is null or { IsOk: false, Error: null }, "still loading");
        cx.RunUntilParked();
        ImageCacheException error = Fetch(cx, "http://images.example/missing.png")!.Value.Error!;
        Assert.Equal(ImageCacheErrorKind.BadStatus, error.Kind);
        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        Assert.Equal("no such image", error.Body);
    }

    [Fact]
    public void OversizedImagesFailFromTheirContentLengthOrTheirBody()
    {
        (TestAppContext cx, _, FakeHandler handler) = Open(() => Div());
        handler.Respond = (request, _) =>
        {
            HttpResponseMessage response = Ok([1, 2, 3]);
            if (request.RequestUri!.AbsolutePath == "/claims-large.png")
            {
                response.Content.Headers.ContentLength = ImageResourceLoader.MaxRemoteImageBytes + 1;
            }
            else
            {
                response.Content = new ByteArrayContent(new byte[ImageResourceLoader.MaxRemoteImageBytes + 1]);
            }
            return Task.FromResult(response);
        };
        Fetch(cx, "http://images.example/claims-large.png");
        Fetch(cx, "http://images.example/is-large.png");
        cx.RunUntilParked();
        Assert.Equal(ImageCacheErrorKind.Network, Fetch(cx, "http://images.example/claims-large.png")!.Value.Error!.Kind);
        Assert.Equal(ImageCacheErrorKind.Network, Fetch(cx, "http://images.example/is-large.png")!.Value.Error!.Kind);
    }

    [Fact]
    public void NetworkErrorsAndUndecodableBodiesFail()
    {
        (TestAppContext cx, _, FakeHandler handler) = Open(() => Div());
        handler.Respond = (request, _) => request.RequestUri!.Host == "down.example"
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused"))
            : Task.FromResult(Ok("not an image"u8.ToArray()));
        Fetch(cx, "http://down.example/a.png");
        Fetch(cx, "http://images.example/text.png");
        Fetch(cx, "ftp://images.example/a.png");
        cx.RunUntilParked();
        Assert.Equal(ImageCacheErrorKind.Network, Fetch(cx, "http://down.example/a.png")!.Value.Error!.Kind);
        Assert.Equal(ImageCacheErrorKind.Decode, Fetch(cx, "http://images.example/text.png")!.Value.Error!.Kind);
        Assert.Equal(ImageCacheErrorKind.Unsupported, Fetch(cx, "ftp://images.example/a.png")!.Value.Error!.Kind);
    }

    [Fact]
    public void DroppingTheCachedLoadCancelsTheRequest()
    {
        (TestAppContext cx, _, FakeHandler handler) = Open(() => Div());
        var cancelled = new TaskCompletionSource();
        handler.Respond = async (_, token) =>
        {
            using CancellationTokenRegistration registration = token.Register(() => cancelled.TrySetResult());
            await Task.Delay(Timeout.Infinite, token);
            throw new System.Diagnostics.UnreachableException();
        };
        const string url = "https://slow.example/a.png";
        Assert.True(Fetch(cx, url) is null or { IsOk: false, Error: null }, "still loading");
        cx.RunUntilParked();
        Assert.Single(handler.Requests);
        Assert.False(cancelled.Task.IsCompleted);
        cx.Update(app => ((ImageSource)url).RemoveAsset(app));
        Assert.True(cancelled.Task.IsCompleted);
    }

    [Fact]
    public void ARetainAllImageCacheCancelsWhatItForgets()
    {
        (TestAppContext cx, _, FakeHandler handler) = Open(() => Div());
        var cancelled = new TaskCompletionSource();
        handler.Respond = async (_, token) =>
        {
            using CancellationTokenRegistration registration = token.Register(() => cancelled.TrySetResult());
            await Task.Delay(Timeout.Infinite, token);
            throw new System.Diagnostics.UnreachableException();
        };
        Entity<RetainAllImageCache> cache = cx.New(() => new RetainAllImageCache());
        var window = cx.OpenWindow((_, app) => app.New(() => new FuncView(() => Div().Child(Img("https://slow.example/b.png").ImageCache(cache)))));
        cx.RunUntilParked();
        Assert.Single(handler.Requests);
        cx.Update(app => app.Update(cache, (c, _) => c.Clear(app)));
        Assert.True(cancelled.Task.IsCompleted);
        _ = window;
    }
}
