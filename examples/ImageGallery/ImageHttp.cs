using System.Net;

namespace Gpui.Examples.ImageGallery;

/// <summary>
/// The images the gallery shows, served over a fake HTTP client (port of <c>example_support/image_http.rs</c>):
/// requests to <c>https://images.example/&lt;name&gt;</c> answer with a bundled image, anything else with 404.
/// </summary>
public static class ImageHttp
{
    public const string Host = "images.example";

    /// <summary>(name, content type); the bytes are embedded resources of the same name.</summary>
    public static readonly (string Name, string ContentType)[] Images =
    [
        ("icon.png", "image/png"),
        ("colors.svg", "image/svg+xml"),
        ("arrow.svg", "image/svg+xml"),
        ("oriented.jpg", "image/jpeg"),
    ];

    /// <summary>The bundled bytes of the image named <paramref name="name"/>.</summary>
    public static byte[] Bytes(string name)
    {
        using Stream stream = typeof(ImageHttp).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded image {name}.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>The URL of gallery image <paramref name="id"/>: the fixtures repeat, the <c>id</c> query keeps cache entries distinct.</summary>
    public static string FixtureUrl(int id) => FixtureUrl($"https://{Host}", id);

    /// <summary>Like <see cref="FixtureUrl(int)"/> on another server, e.g. a loopback one serving the same paths.</summary>
    public static string FixtureUrl(string baseUrl, int id) => $"{baseUrl}/{Images[id % Images.Length].Name}?id={id}";

    /// <summary>A client whose requests never leave the process (Rust's <c>FakeHttpClient</c>).</summary>
    public static HttpClient CreateClient() => new(new FixtureHandler());

    /// <summary>The response for <paramref name="uri"/>: the fixture it names on <see cref="Host"/>, else 404.</summary>
    public static HttpResponseMessage Respond(Uri uri)
    {
        string path = uri.AbsolutePath.TrimStart('/');
        foreach ((string name, string contentType) in Images)
        {
            if (uri.Host == Host && path == name)
            {
                var content = new ByteArrayContent(Bytes(name));
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) };
    }

    private sealed class FixtureHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Respond(request.RequestUri!));
    }
}
