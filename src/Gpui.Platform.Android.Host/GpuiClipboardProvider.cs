using Android.Content;
using Android.Database;
using Android.OS;
using Android.Provider;

namespace Gpui.Platform.Android.Host;

/// <summary>
/// Serves images GPUI puts on the clipboard: Android clips carry images as <c>content://</c> URIs, so the image is kept
/// as a file in the app's cache (<c>cache/gpui-clipboard</c>) and this read-only provider opens it for whichever app
/// pastes (the clipboard grants it the read permission, <c>grantUriPermissions</c>). The manifest entry comes from the
/// attribute, with the app's id in the authority.
/// </summary>
[ContentProvider(["${applicationId}.gpui.clipboard"], Name = "dev.gpui.GpuiClipboardProvider", Exported = false, GrantUriPermissions = true)]
public sealed class GpuiClipboardProvider : ContentProvider
{
    /// <summary>The provider's authority for an app.</summary>
    public static string Authority(Context context) => $"{context.PackageName}.gpui.clipboard";

    /// <summary>Where clipboard images are kept.</summary>
    public static string Directory(Context context) => Path.Combine(context.CacheDir!.AbsolutePath, "gpui-clipboard");

    // Image types and the extensions their files get, both ways.
    private static readonly (string Mime, string Extension)[] s_types =
    [
        ("image/png", "png"), ("image/jpeg", "jpg"), ("image/gif", "gif"), ("image/webp", "webp"), ("image/svg+xml", "svg"),
        ("image/bmp", "bmp"), ("image/tiff", "tiff"), ("image/ico", "ico"), ("image/x-portable-anymap", "pnm"),
    ];

    public static string ExtensionFor(string mime) => s_types.FirstOrDefault(t => t.Mime == mime).Extension ?? "img";

    private static string? MimeFor(string name)
    {
        string extension = Path.GetExtension(name).TrimStart('.');
        return s_types.FirstOrDefault(t => t.Extension == extension).Mime;
    }

    public override bool OnCreate() => true;

    /// <summary>The file behind a URI: only names directly in the clipboard directory.</summary>
    private string? FileFor(global::Android.Net.Uri uri)
    {
        string? name = uri.LastPathSegment;
        if (Context is null || name is null || name != Path.GetFileName(name) || name.StartsWith('.'))
        {
            return null;
        }
        string path = Path.Combine(Directory(Context), name);
        return File.Exists(path) ? path : null;
    }

    public override string? GetType(global::Android.Net.Uri uri) => FileFor(uri) is { } path ? MimeFor(path) : null;

    public override string[]? GetStreamTypes(global::Android.Net.Uri uri, string mimeTypeFilter) =>
        GetType(uri) is { } mime && ClipDescription.CompareMimeTypes(mime, mimeTypeFilter) ? [mime] : null;

    public override ParcelFileDescriptor? OpenFile(global::Android.Net.Uri uri, string mode)
    {
        if (mode != "r" || FileFor(uri) is not { } path)
        {
            throw new Java.IO.FileNotFoundException(uri.ToString());
        }
        return ParcelFileDescriptor.Open(new Java.IO.File(path), ParcelFileMode.ReadOnly);
    }

    public override ICursor? Query(global::Android.Net.Uri uri, string[]? projection, string? selection, string[]? selectionArgs, string? sortOrder)
    {
        if (FileFor(uri) is not { } path)
        {
            return null;
        }
        string[] columns = projection ?? [IOpenableColumns.DisplayName, IOpenableColumns.Size];
        var cursor = new MatrixCursor(columns, 1);
        var row = new Java.Lang.Object?[columns.Length];
        for (int i = 0; i < columns.Length; i++)
        {
            row[i] = columns[i] switch
            {
                IOpenableColumns.DisplayName => new Java.Lang.String(Path.GetFileName(path)),
                IOpenableColumns.Size => Java.Lang.Long.ValueOf(new FileInfo(path).Length),
                _ => null,
            };
        }
        cursor.AddRow(row!);
        return cursor;
    }

    public override global::Android.Net.Uri? Insert(global::Android.Net.Uri uri, ContentValues? values) => null;

    public override int Update(global::Android.Net.Uri uri, ContentValues? values, string? selection, string[]? selectionArgs) => 0;

    public override int Delete(global::Android.Net.Uri uri, string? selection, string[]? selectionArgs) => 0;
}
