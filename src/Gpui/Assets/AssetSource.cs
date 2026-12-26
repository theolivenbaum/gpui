using System.Reflection;

namespace Gpui;

/// <summary>
/// A source of assets (icons, images, fonts) by path, like Rust's <c>AssetSource</c>. Loads run
/// on the background executor, so implementations may block on I/O. Must be thread-safe.
/// </summary>
public interface IAssetSource
{
    /// <summary>The asset's bytes, or null when there is no asset at <paramref name="path"/>.</summary>
    byte[]? Load(string path);

    /// <summary>Asset paths under <paramref name="path"/>.</summary>
    IReadOnlyList<string> List(string path);
}

/// <summary>An asset source with no assets: the default.</summary>
public sealed class EmptyAssetSource : IAssetSource
{
    public static EmptyAssetSource Instance { get; } = new();

    public byte[]? Load(string path) => null;

    public IReadOnlyList<string> List(string path) => [];
}

/// <summary>Assets in a directory. Paths are relative to <see cref="Root"/> and may not escape it.</summary>
public sealed class FileSystemAssetSource(string root) : IAssetSource
{
    public string Root { get; } = Path.GetFullPath(root);

    private string? Resolve(string path)
    {
        string full = Path.GetFullPath(Path.Combine(Root, path.TrimStart('/', '\\')));
        string rootWithSeparator = Root.EndsWith(Path.DirectorySeparatorChar) ? Root : Root + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSeparator, StringComparison.Ordinal) || full == Root ? full : null;
    }

    public byte[]? Load(string path) => Resolve(path) is { } full && File.Exists(full) ? File.ReadAllBytes(full) : null;

    public IReadOnlyList<string> List(string path)
    {
        if (Resolve(path) is not { } full || !Directory.Exists(full))
        {
            return [];
        }
        return [.. Directory.EnumerateFileSystemEntries(full).Select(p => Path.GetRelativePath(Root, p).Replace('\\', '/')).Order(StringComparer.Ordinal)];
    }
}

/// <summary>
/// Assets embedded in an assembly as manifest resources. An asset path such as
/// <c>icons/check.svg</c> matches a resource whose logical name is <c>{prefix}icons/check.svg</c>
/// (set <c>LogicalName</c> in the project) or the default MSBuild name
/// <c>{RootNamespace}.icons.check.svg</c>.
/// </summary>
public sealed class EmbeddedResourceAssetSource : IAssetSource
{
    private readonly Assembly _assembly;
    private readonly Dictionary<string, string> _byPath = new(StringComparer.Ordinal);

    public EmbeddedResourceAssetSource(Assembly assembly, string prefix = "")
    {
        _assembly = assembly;
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }
            string path = name[prefix.Length..].Replace('\\', '/');
            _byPath.TryAdd(path, name);
        }
    }

    private string? ResourceName(string path)
    {
        path = path.Replace('\\', '/').TrimStart('/');
        if (_byPath.TryGetValue(path, out string? name))
        {
            return name;
        }
        // Default MSBuild names replace directory separators with dots.
        string dotted = path.Replace('/', '.');
        foreach ((string key, string value) in _byPath)
        {
            if (key == dotted || key.EndsWith("." + dotted, StringComparison.Ordinal))
            {
                return value;
            }
        }
        return null;
    }

    public byte[]? Load(string path)
    {
        if (ResourceName(path) is not { } name)
        {
            return null;
        }
        using Stream? stream = _assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return null;
        }
        var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public IReadOnlyList<string> List(string path)
    {
        string prefix = path.Replace('\\', '/').Trim('/');
        prefix = prefix.Length == 0 ? "" : prefix + "/";
        return [.. _byPath.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }
}

/// <summary>Tries several sources in order.</summary>
public sealed class CompositeAssetSource(params IAssetSource[] sources) : IAssetSource
{
    public byte[]? Load(string path)
    {
        foreach (IAssetSource source in sources)
        {
            if (source.Load(path) is { } bytes)
            {
                return bytes;
            }
        }
        return null;
    }

    public IReadOnlyList<string> List(string path) => [.. sources.SelectMany(s => s.List(path)).Distinct().Order(StringComparer.Ordinal)];
}

internal sealed class AssetSourceGlobal(IAssetSource source) : IGlobal
{
    public IAssetSource Source { get; } = source;
}

public static class AssetSourceExtensions
{
    /// <summary>Sets the app's asset source, used by <see cref="SvgElement"/> paths and embedded image sources.</summary>
    public static void SetAssetSource(this AppContextBase cx, IAssetSource source) => cx.SetGlobal(new AssetSourceGlobal(source));

    /// <summary>The app's asset source (<see cref="EmptyAssetSource"/> if none was set).</summary>
    public static IAssetSource AssetSource(this AppContextBase cx) => cx.TryGlobal<AssetSourceGlobal>()?.Source ?? EmptyAssetSource.Instance;
}
