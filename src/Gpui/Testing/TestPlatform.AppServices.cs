namespace Gpui.Testing;

// App-level platform services on the test platform, as Rust's TestPlatform does them: restarts are recorded,
// credentials are kept in memory, URL schemes succeed without storing anything, the primary selection is kept in memory and the
// cursor hides until the next simulated mouse move.
public sealed partial class TestPlatform
{
    private ClipboardItem? _primary;
    private Action<IReadOnlyList<string>>? _openUrls;

    /// <summary>Every <see cref="IPlatform.Restart"/> call: the binary path and arguments (Rust's <c>expect_restart</c>).</summary>
    public List<(string? BinaryPath, IReadOnlyList<string> Arguments)> Restarts { get; } = [];

    public void Restart(string? binaryPath, IReadOnlyList<string> arguments) => Restarts.Add((binaryPath, arguments));

    public int HideCalls { get; private set; }

    public void Hide() => HideCalls++;

    private readonly Dictionary<string, Credentials> _credentials = [];

    /// <summary>Kept in memory per key, so a later read returns it (upstream 4292f0c).</summary>
    public Task WriteCredentials(string key, string username, byte[] password)
    {
        _credentials[key] = new Credentials(username, [.. password]);
        return Task.CompletedTask;
    }

    public Task<Credentials?> ReadCredentials(string key) => Task.FromResult(_credentials.GetValueOrDefault(key));

    public Task DeleteCredentials(string key)
    {
        _credentials.Remove(key);
        return Task.CompletedTask;
    }

    public Task RegisterUrlScheme(string scheme) => Task.CompletedTask;

    public void OnOpenUrls(Action<IReadOnlyList<string>> callback) => _openUrls = callback;

    /// <summary>Asks the app to open <paramref name="urls"/>, as the OS would.</summary>
    public void SimulateOpenUrls(IReadOnlyList<string> urls) => _openUrls?.Invoke(urls);

    public ClipboardItem? ReadFromPrimary() => _primary;

    public void WriteToPrimary(ClipboardItem item) => _primary = item;

    public bool IsCursorVisible { get; private set; } = true;

    public void HideCursorUntilMouseMoves() => IsCursorVisible = false;

    /// <summary>Shows the cursor again; <see cref="TestWindow.SimulateInput"/> calls it for mouse moves.</summary>
    internal void RestoreCursorVisibility() => IsCursorVisible = true;

    /// <summary>The window stack the test set, front to back; null like platforms that can't tell.</summary>
    public IReadOnlyList<WindowId>? WindowStack { get; set; }

    /// <summary>The appearance <see cref="App.SetWindowAppearance"/> last forced (null: follow the system).</summary>
    public WindowAppearance? ForcedWindowAppearance { get; private set; }

    public void SetWindowAppearance(WindowAppearance? appearance) => ForcedWindowAppearance = appearance;
}
