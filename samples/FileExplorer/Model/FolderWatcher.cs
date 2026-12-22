using System.Threading.Channels;

namespace Gpui.Samples.FileExplorer.Model;

/// <summary>
/// Watches one folder for changes (rustyfiles' folder watch). <see cref="FileSystemWatcher"/> raises its events on thread
/// pool threads; they only post a signal into <see cref="Changes"/>, which the view drains on the foreground executor
/// (debounced), so no platform callback touches UI state.
/// </summary>
public sealed class FolderWatcher : IDisposable
{
    private readonly FileSystemWatcher? _watcher;
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public FolderWatcher(string path)
    {
        Path = path;
        try
        {
            _watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            _watcher.Created += OnChanged;
            _watcher.Deleted += OnChanged;
            _watcher.Changed += OnChanged;
            _watcher.Renamed += OnChanged;
            _watcher.Error += (_, _) => Signal();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Unwatchable folder (gone, no permission, inotify limit): the view still refreshes after its own operations.
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    public string Path { get; }

    /// <summary>Whether the folder is actually being watched.</summary>
    public bool IsWatching => _watcher is not null;

    /// <summary>Holds a value when something changed since the reader last drained it; completes on dispose.</summary>
    public ChannelReader<bool> Changes => _changes.Reader;

    private void OnChanged(object sender, FileSystemEventArgs e) => Signal();

    private void Signal() => _changes.Writer.TryWrite(true);

    public void Dispose()
    {
        _watcher?.Dispose();
        _changes.Writer.TryComplete();
    }
}
