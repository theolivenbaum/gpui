using HarfBuzz.Collection;
using Gpui.Text;

namespace Gpui.Platform.Android.Fonts;

/// <summary>
/// GPUI's text system on Android: HarfBuzz.Net over the system's fonts (<c>/system/fonts</c>), with <c>system-ui</c>, the
/// generic families and the fallback order taken from <c>fonts.xml</c>, as Android's own text stack (Minikin) uses them.
/// </summary>
public static class AndroidFonts
{
    /// <summary>The text system for this device; HarfBuzz.Net's defaults when no configuration can be read.</summary>
    public static OpenTypeTextSystem CreateTextSystem() =>
        CreateTextSystem(AndroidFontConfig.FontDirectories, AndroidFontConfig.LoadSystem());

    /// <summary>A text system over the fonts in <paramref name="fontDirectories"/>, configured by <paramref name="config"/>.</summary>
    public static OpenTypeTextSystem CreateTextSystem(IEnumerable<string> fontDirectories, AndroidFontConfig? config)
    {
        var collection = new FontCollection();
        foreach (string directory in fontDirectories)
        {
            AddFonts(collection, directory);
        }
        return new OpenTypeTextSystem(collection, config is null ? null : Settings(config, collection.Descriptors));
    }

    /// <summary>
    /// Adds the font files of <paramref name="directory"/>, except symbolic links: Android links old names to current
    /// fonts (<c>DroidSans.ttf</c> → <c>Roboto-Regular.ttf</c>), and HarfBuzz.Net indexes a link but fails to load it on
    /// Android, which made the link, matched first for "Roboto", hide the real file.
    /// </summary>
    internal static void AddFonts(FontCollection collection, string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory, "*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false });
            foreach (string file in files.Order(StringComparer.Ordinal))
            {
                string extension = Path.GetExtension(file);
                if (extension is not (".ttf" or ".otf" or ".ttc" or ".otc") || new FileInfo(file).LinkTarget is not null)
                {
                    continue;
                }
                collection.AddFile(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"gpui: can't list fonts in {directory}: {e.Message}");
        }
    }

    /// <summary>
    /// Maps the configuration's families (file names) to the family names the fonts themselves declare, which is what
    /// the text system matches: <c>sans-serif</c> → <c>Roboto-Regular.ttf</c> → "Roboto".
    /// </summary>
    public static SystemFontSettings Settings(AndroidFontConfig config, IReadOnlyList<FontDescriptor> installed)
    {
        var byFile = new Dictionary<string, List<FontDescriptor>>(StringComparer.Ordinal);
        foreach (FontDescriptor descriptor in installed)
        {
            if (descriptor.Path is { } path)
            {
                string file = Path.GetFileName(path);
                if (!byFile.TryGetValue(file, out List<FontDescriptor>? list))
                {
                    byFile[file] = list = [];
                }
                list.Add(descriptor);
            }
        }

        string? FamilyOf(AndroidFontFamily? family)
        {
            if (family is null)
            {
                return null;
            }
            // Prefer the regular face's family name: a family's bold file may declare "Roboto Bold" as its legacy name.
            foreach (AndroidFontFile font in family.Fonts.OrderBy(f => f.Italic).ThenBy(f => Math.Abs(f.Weight - 400)))
            {
                if (byFile.TryGetValue(font.FileName, out List<FontDescriptor>? faces))
                {
                    FontDescriptor face = faces.FirstOrDefault(d => d.FaceIndex == font.Index) ?? faces[0];
                    return face.FamilyName;
                }
            }
            return null;
        }

        var fallbacks = new List<string>();
        // Android tries the default family first, then the unnamed families in order.
        if (FamilyOf(config.Families.Count > 0 ? config.Families[0] : null) is { } first)
        {
            fallbacks.Add(first);
        }
        foreach (AndroidFontFamily family in config.FallbackFamilies)
        {
            // An "elegant" variant duplicates a "compact" one's coverage; either is fine, keep the first.
            if (FamilyOf(family) is { } name && !fallbacks.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                fallbacks.Add(name);
            }
        }

        string? sans = FamilyOf(config.Resolve("sans-serif"));
        return new SystemFontSettings
        {
            SystemUi = FamilyOf(config.Resolve("system-ui")) ?? sans,
            SansSerif = sans,
            Serif = FamilyOf(config.Resolve("serif")),
            Monospace = FamilyOf(config.Resolve("monospace")),
            Fallbacks = fallbacks,
        };
    }
}
