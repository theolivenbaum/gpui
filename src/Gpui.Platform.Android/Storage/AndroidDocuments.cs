namespace Gpui.Platform.Android.Storage;

/// <summary>What the Storage Access Framework is asked for (an <c>ACTION_OPEN_DOCUMENT</c> or <c>ACTION_CREATE_DOCUMENT</c> intent).</summary>
/// <param name="RequestCode">The activity-result request code the answer comes back with.</param>
/// <param name="Create">Create a document (<c>ACTION_CREATE_DOCUMENT</c>) instead of opening existing ones.</param>
/// <param name="Multiple">Let the user pick several documents (<c>EXTRA_ALLOW_MULTIPLE</c>).</param>
/// <param name="SuggestedName">The new document's name (<c>EXTRA_TITLE</c>).</param>
/// <param name="MimeType">The new document's type, from its name's extension; <c>*/*</c> to open any type.</param>
public readonly record struct AndroidDocumentRequest(int RequestCode, bool Create, bool Multiple, string? SuggestedName, string MimeType);

/// <summary>
/// GPUI's file prompts on Android through the Storage Access Framework. GPUI's API hands apps file system paths, but
/// the system picker answers with <c>content://</c> URIs that only <c>ContentResolver</c> can open, so:
/// <list type="bullet">
/// <item><description><see cref="IPlatform.PromptForPaths"/> copies each picked document into the app's cache
/// (<c>cache/gpui-documents/&lt;n&gt;/&lt;display name&gt;</c>) off the UI thread and answers with those paths. They are
/// read-only snapshots: writing to one doesn't change the document.</description></item>
/// <item><description><see cref="IPlatform.PromptForNewPath"/> creates the document, answers with an empty cache file
/// of its name, and copies that file back into the document whenever it changed: right after the code awaiting the
/// prompt runs (a synchronous write is done by then), when the activity pauses or stops, when the app quits, and on
/// <see cref="AndroidPlatform.FlushSavedDocuments"/>. An app that writes later, asynchronously, reaches the document at
/// the next of those.</description></item>
/// <item><description>Directory prompts (<c>ACTION_OPEN_DOCUMENT_TREE</c>) are refused with
/// <see cref="NotSupportedException"/>, as Rust's iOS and web platforms refuse file prompts: a document tree is no
/// path, and copying one could be arbitrarily large.</description></item>
/// </list>
/// Rust GPUI has no Android backend, and its iOS and web backends fail both prompts, so this is the port's choice:
/// paths the app can use with ordinary file APIs, at the cost of a copy.
/// </summary>
internal sealed class AndroidDocuments(AndroidPlatform platform)
{
    /// <summary>The first request code; the activity hands back results with codes it doesn't know to the app.</summary>
    public const int FirstRequestCode = 0x6770;

    private readonly Dictionary<int, Pending> _pending = [];
    private readonly List<SavedDocument> _saved = [];
    private readonly Lock _savedLock = new();
    private int _nextRequest = FirstRequestCode;
    private int _nextDirectory;
    private bool _cleaned;

    private sealed record Pending(AndroidDocumentRequest Request, TaskCompletionSource<IReadOnlyList<string>?>? Open, TaskCompletionSource<string?>? Save);

    private sealed class SavedDocument(string path, string uri)
    {
        public string Path { get; } = path;

        public string Uri { get; } = uri;

        /// <summary>The file's length and last write when it was last copied (or created).</summary>
        public (long Length, DateTime Written) Copied { get; set; }
    }

    /// <summary>Runs copies off the UI thread; tests run them inline.</summary>
    internal Action<Action> RunInBackground { get; set; } = work => Task.Run(work);

    private IAndroidHost Host => platform.Host;

    public Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options)
    {
        if (!options.Files)
        {
            return Task.FromException<IReadOnlyList<string>?>(new NotSupportedException(
                "Android's document picker returns content URIs, not directories: directory prompts are not supported."));
        }
        var completion = new TaskCompletionSource<IReadOnlyList<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new AndroidDocumentRequest(_nextRequest++, Create: false, options.Multiple, null, "*/*");
        _pending[request.RequestCode] = new Pending(request, completion, null);
        if (!Host.StartDocumentRequest(request))
        {
            _pending.Remove(request.RequestCode);
            completion.SetResult(null);
        }
        return completion.Task;
    }

    public Task<string?> PromptForNewPath(string? suggestedName)
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        string name = SafeName(suggestedName, "untitled");
        var request = new AndroidDocumentRequest(_nextRequest++, Create: true, Multiple: false, name, MimeTypeFor(name));
        _pending[request.RequestCode] = new Pending(request, null, completion);
        if (!Host.StartDocumentRequest(request))
        {
            _pending.Remove(request.RequestCode);
            completion.SetResult(null);
        }
        return completion.Task;
    }

    /// <summary>
    /// <c>onActivityResult</c> for one of this class's requests (false for any other request code): the picked documents'
    /// URIs, empty when the user cancelled.
    /// </summary>
    public bool OnActivityResult(int requestCode, bool ok, IReadOnlyList<string> uris)
    {
        if (!_pending.Remove(requestCode, out Pending? pending))
        {
            return false;
        }
        if (!ok || uris.Count == 0)
        {
            pending.Open?.TrySetResult(null);
            pending.Save?.TrySetResult(null);
            return true;
        }
        string directory = NewDirectory();
        string[] picked = [.. uris];
        RunInBackground(() =>
        {
            try
            {
                if (pending.Open is { } open)
                {
                    var paths = new List<string>(picked.Length);
                    foreach (string uri in picked)
                    {
                        paths.Add(CopyIn(uri, directory, paths));
                    }
                    Complete(() => open.TrySetResult(paths));
                }
                else if (pending.Save is { } save)
                {
                    string name = SafeName(Host.DocumentName(picked[0]) ?? pending.Request.SuggestedName, "untitled");
                    string path = Path.Combine(directory, name);
                    File.WriteAllBytes(path, []);
                    var document = new SavedDocument(path, picked[0]) { Copied = Stamp(path) };
                    lock (_savedLock)
                    {
                        _saved.Add(document);
                    }
                    Complete(() =>
                    {
                        save.TrySetResult(path);
                        // After the code awaiting the prompt ran its synchronous part (its continuation is queued first).
                        Host.Post(FlushSavedDocuments);
                    });
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                Complete(() =>
                {
                    pending.Open?.TrySetException(e);
                    pending.Save?.TrySetException(e);
                });
            }
        });
        return true;
    }

    private void Complete(Action action) => Host.Post(action);

    private string CopyIn(string uri, string directory, List<string> taken)
    {
        string name = SafeName(Host.DocumentName(uri), "document");
        string path = Path.Combine(directory, name);
        for (int n = 2; taken.Contains(path); n++)
        {
            path = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        }
        using Stream source = Host.OpenDocument(uri, write: false) ?? throw new IOException($"The document {uri} can't be opened.");
        using FileStream target = File.Create(path);
        source.CopyTo(target);
        return path;
    }

    /// <summary>Copies saved documents whose cache file changed since their last copy back into them (off the UI thread).</summary>
    public void FlushSavedDocuments()
    {
        SavedDocument[] changed;
        lock (_savedLock)
        {
            changed = [.. _saved.Where(d => File.Exists(d.Path) && Stamp(d.Path) != d.Copied)];
        }
        if (changed.Length == 0)
        {
            return;
        }
        RunInBackground(() =>
        {
            foreach (SavedDocument document in changed)
            {
                try
                {
                    (long, DateTime) stamp = Stamp(document.Path);
                    using (Stream target = Host.OpenDocument(document.Uri, write: true) ?? throw new IOException($"The document {document.Uri} can't be written."))
                    using (FileStream source = File.OpenRead(document.Path))
                    {
                        source.CopyTo(target);
                    }
                    lock (_savedLock)
                    {
                        document.Copied = stamp;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Console.Error.WriteLine($"gpui: saving {document.Path} to {document.Uri} failed: {e.Message}");
                }
            }
        });
    }

    private static (long Length, DateTime Written) Stamp(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? (info.Length, info.LastWriteTimeUtc) : (-1, default);
    }

    private string NewDirectory()
    {
        string root = Path.Combine(Host.CacheDirectory, "gpui-documents");
        if (!_cleaned)
        {
            // Copies from earlier runs: nothing refers to them any more.
            _cleaned = true;
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
        string directory = Path.Combine(root, (++_nextDirectory).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>A document's display name as a file name: no directories, no characters file systems refuse.</summary>
    internal static string SafeName(string? name, string fallback)
    {
        string file = Path.GetFileName((name ?? "").Replace('\\', '/'));
        Span<char> chars = file.Length <= 256 ? stackalloc char[file.Length] : new char[file.Length];
        file.AsSpan().CopyTo(chars);
        foreach (ref char c in chars)
        {
            if (c < ' ' || c is ':' or '*' or '?' or '"' or '<' or '>' or '|' or '/')
            {
                c = '_';
            }
        }
        string safe = new string(chars).Trim();
        return safe.Length == 0 || safe is "." or ".." ? fallback : safe;
    }

    /// <summary>The MIME type of a new document, from its extension (<c>application/octet-stream</c> when unknown).</summary>
    internal static string MimeTypeFor(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".txt" or ".text" or ".log" => "text/plain",
        ".md" or ".markdown" => "text/markdown",
        ".csv" => "text/csv",
        ".html" or ".htm" => "text/html",
        ".json" => "application/json",
        ".xml" => "text/xml",
        ".pdf" => "application/pdf",
        ".zip" => "application/zip",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        _ => "application/octet-stream",
    };
}
