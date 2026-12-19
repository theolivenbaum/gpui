namespace Gpui;

public sealed partial class App
{
    private static readonly Lazy<System.Net.Http.HttpClient> s_defaultHttpClient = new(() => new System.Net.Http.HttpClient(
        new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = true, AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        // Rust's REMOTE_IMAGE_TIMEOUT.
        Timeout = TimeSpan.FromSeconds(60),
    });

    private System.Net.Http.HttpClient? _httpClient;

    /// <summary>
    /// The client remote resources (<c>http(s)://</c> images) load through (Rust's <c>http_client</c>/<c>set_http_client</c>).
    /// Defaults to a shared client that follows redirects; tests set one with a fake handler.
    /// </summary>
    public System.Net.Http.HttpClient HttpClient
    {
        get => _httpClient ?? s_defaultHttpClient.Value;
        set => _httpClient = value;
    }
}
