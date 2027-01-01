using Gpui.Platform.Android.Rendering;
using Gpui.Platform.Android.Storage;

namespace Gpui.Platform.Android.Tests;

/// <summary>File prompts through the Storage Access Framework: an activity-result round trip and cache copies.</summary>
public sealed class DocumentTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gpui-android-docs").FullName;
    private readonly FakeHost _host;
    private readonly AndroidPlatform _platform;

    public DocumentTests()
    {
        _host = new FakeHost { CacheDirectory = Path.Combine(_root, "cache") };
        _platform = new AndroidPlatform(new Gpui.Testing.TestTextSystem(), _host, new FakeSurfaces(), AndroidRendererKind.Software);
        // Copies run inline so the test needs no threads.
        _platform.Documents.RunInBackground = work => work();
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static T Completed<T>(Task<T> task)
    {
        Assert.True(task.IsCompletedSuccessfully);
        return task.Result;
    }

    private string Document(string uri, string name, string text)
    {
        string file = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        File.WriteAllText(file, text);
        _host.Documents[uri] = (name, file);
        return file;
    }

    [Fact]
    public void PickedDocumentsAreCopiedIntoTheCache()
    {
        Document("content://docs/1", "notes.txt", "hello");
        Document("content://docs/2", "notes.txt", "again");
        Task<IReadOnlyList<string>?> prompt = _platform.PromptForPaths(new PathPromptOptions(Multiple: true));
        AndroidDocumentRequest request = Assert.Single(_host.DocumentRequests);
        Assert.Equal((false, true, "*/*"), (request.Create, request.Multiple, request.MimeType));
        Assert.False(prompt.IsCompleted);

        Assert.True(_platform.OnActivityResult(request.RequestCode, ok: true, ["content://docs/1", "content://docs/2"]));
        // Answered from a looper message, not inside onActivityResult.
        Assert.False(prompt.IsCompleted);
        _host.Pump();
        IReadOnlyList<string> paths = Completed(prompt)!;
        Assert.Equal(2, paths.Count);
        Assert.Equal("notes.txt", Path.GetFileName(paths[0]));
        Assert.Equal("notes (2).txt", Path.GetFileName(paths[1]));
        Assert.StartsWith(_host.CacheDirectory, paths[0], StringComparison.Ordinal);
        Assert.Equal("hello", File.ReadAllText(paths[0]));
        Assert.Equal("again", File.ReadAllText(paths[1]));
    }

    [Fact]
    public void CancellingAnswersNullAndOtherResultsAreNotOurs()
    {
        Task<IReadOnlyList<string>?> prompt = _platform.PromptForPaths(new PathPromptOptions());
        int code = _host.DocumentRequests[0].RequestCode;
        Assert.False(_platform.OnActivityResult(code + 1, ok: true, ["content://x"]));
        Assert.True(_platform.OnActivityResult(code, ok: false, []));
        Assert.True(prompt.IsCompletedSuccessfully);
        Assert.Null(Completed(prompt));
        // Answered once.
        Assert.False(_platform.OnActivityResult(code, ok: true, ["content://x"]));
    }

    [Fact]
    public void WithoutAPickerThePromptAnswersNullAndDirectoriesAreRefused()
    {
        _host.PickerAvailable = false;
        Assert.Null(Completed(_platform.PromptForPaths(new PathPromptOptions())));
        Task<IReadOnlyList<string>?> directories = _platform.PromptForPaths(new PathPromptOptions(Files: false, Directories: true));
        Assert.IsType<NotSupportedException>(directories.Exception?.InnerException);
    }

    [Fact]
    public void SavedFilesAreCopiedBackIntoTheDocument()
    {
        string file = Document("content://docs/new", "Report.md", "");
        Task<string?> prompt = _platform.PromptForNewPath("/ignored", "Report.md");
        AndroidDocumentRequest request = Assert.Single(_host.DocumentRequests);
        Assert.Equal((true, "Report.md", "text/markdown"), (request.Create, request.SuggestedName, request.MimeType));
        _platform.OnActivityResult(request.RequestCode, ok: true, ["content://docs/new"]);
        // The answer first: the app writes the file in its continuation...
        _host.Pump();
        string path = Completed(prompt)!;
        Assert.Equal("Report.md", Path.GetFileName(path));
        File.WriteAllText(path, "# Done");
        // ...and pausing (or the check queued after the answer) copies it into the document.
        _platform.OnResumed(false);
        Assert.Equal("# Done", File.ReadAllText(file));

        // Written again later: the next stop copies it again; unchanged files aren't copied.
        File.WriteAllText(file, "changed elsewhere");
        _platform.OnVisibilityChanged(false);
        Assert.Equal("changed elsewhere", File.ReadAllText(file));
        File.WriteAllText(path, "# Done, twice");
        _platform.FlushSavedDocuments();
        Assert.Equal("# Done, twice", File.ReadAllText(file));
    }

    [Fact]
    public void DisplayNamesBecomeSafeFileNames()
    {
        Assert.Equal("a_b.txt", AndroidDocuments.SafeName("a:b.txt", "x"));
        Assert.Equal("passwd", AndroidDocuments.SafeName("../../etc/passwd", "x"));
        Assert.Equal("x", AndroidDocuments.SafeName("..", "x"));
        Assert.Equal("x", AndroidDocuments.SafeName(null, "x"));
        Assert.Equal("application/octet-stream", AndroidDocuments.MimeTypeFor("data.bin"));
    }
}

/// <summary>Clipboard images: a content URI with an image type, read through the resolver; written through the host's provider.</summary>
public sealed class ClipboardImageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gpui-android-clip").FullName;
    private readonly FakeHost _host;
    private readonly AndroidPlatform _platform;

    public ClipboardImageTests()
    {
        _host = new FakeHost { CacheDirectory = _root };
        _platform = new AndroidPlatform(new Gpui.Testing.TestTextSystem(), _host, new FakeSurfaces(), AndroidRendererKind.Software);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3];

    [Fact]
    public void AnImageUriOnTheClipboardIsReadAsAnImage()
    {
        string file = Path.Combine(_root, "shot");
        File.WriteAllBytes(file, Png);
        _host.Documents["content://media/1"] = ("shot.png", file);
        // Another app copied a screenshot.
        _host.Clip = new AndroidClip(null, "content://media/1", ["image/png"]);
        ClipboardItem item = _platform.ReadClipboard(ClipboardKind.Standard)!;
        Assert.Equal(ImageFormat.Png, item.Image?.Format);
        Assert.Equal(Png, item.Image!.Bytes);
        Assert.Equal("", item.Text);

        // A URI that isn't an image is text (its own, if the item has some).
        _host.Clip = new AndroidClip("a link", "content://media/1", ["text/uri-list"]);
        Assert.Null(_platform.ReadClipboard(ClipboardKind.Standard)!.Image);
        Assert.Equal("a link", _platform.ReadClipboard(ClipboardKind.Standard)!.Text);

        // An unreadable URI falls back to the text.
        _host.Clip = new AndroidClip("caption", "content://gone", ["image/png"]);
        Assert.Equal(new ClipboardItem("caption"), _platform.ReadClipboard(ClipboardKind.Standard));
    }

    [Fact]
    public void WrittenImagesRoundTrip()
    {
        _platform.WriteClipboard(ClipboardKind.Standard, ClipboardItem.FromImage(new Image(ImageFormat.Png, Png)));
        Assert.Equal("image/png", _host.ClipboardImage?.MimeType);
        Assert.Null(_host.ClipboardImage?.Text);
        ClipboardItem read = _platform.ReadClipboard(ClipboardKind.Standard)!;
        Assert.Equal(new Image(ImageFormat.Png, Png), read.Image);

        _platform.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("alt") { Image = new Image(ImageFormat.Jpeg, Png) });
        Assert.Equal(("image/jpeg", "alt"), (_host.ClipboardImage?.MimeType, _host.ClipboardImage?.Text));
        Assert.Equal(("alt", ImageFormat.Jpeg), (_platform.ReadClipboard(ClipboardKind.Standard)!.Text, _platform.ReadClipboard(ClipboardKind.Standard)!.Image?.Format));

        // Text replaces the image.
        _platform.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("plain"));
        Assert.Null(_platform.ReadClipboard(ClipboardKind.Standard)!.Image);
    }
}
