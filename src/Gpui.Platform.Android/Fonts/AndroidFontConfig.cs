using System.Xml;

namespace Gpui.Platform.Android.Fonts;

/// <summary>A font file of an Android font family (a <c>&lt;font&gt;</c> element of <c>fonts.xml</c>).</summary>
public sealed record AndroidFontFile(string FileName, int Weight, bool Italic, int Index);

/// <summary>
/// A <c>&lt;family&gt;</c> of <c>fonts.xml</c>: a named family (<c>sans-serif</c>, <c>serif</c>, …), or, without a name,
/// a fallback family for a language or script (<c>lang="und-Arab"</c>).
/// </summary>
public sealed record AndroidFontFamily(string? Name, string? Lang, string? Variant, IReadOnlyList<AndroidFontFile> Fonts);

/// <summary>An <c>&lt;alias&gt;</c>: another name for a family, optionally at one weight (<c>sans-serif-thin</c>).</summary>
public sealed record AndroidFontAlias(string Name, string To, int? Weight);

/// <summary>
/// Android's system font configuration, from <c>/system/etc/fonts.xml</c> (or <c>font_fallback.xml</c> on Android 15
/// and later, same schema): the named families, their aliases, and the fallback families in the order the system tries
/// them for characters a font lacks. GPUI's HarfBuzz.Net text system uses it to resolve <c>system-ui</c> and the
/// generic families and to order fallback (see <see cref="AndroidFonts"/>).
/// </summary>
public sealed class AndroidFontConfig
{
    /// <summary>Where Android keeps its configuration, newest first.</summary>
    public static readonly string[] ConfigPaths = ["/system/etc/font_fallback.xml", "/system/etc/fonts.xml"];

    /// <summary>Where Android keeps its fonts.</summary>
    public static readonly string[] FontDirectories = ["/system/fonts", "/product/fonts", "/system/product/fonts"];

    public AndroidFontConfig(IReadOnlyList<AndroidFontFamily> families, IReadOnlyList<AndroidFontAlias> aliases)
    {
        Families = families;
        Aliases = aliases;
    }

    public IReadOnlyList<AndroidFontFamily> Families { get; }

    public IReadOnlyList<AndroidFontAlias> Aliases { get; }

    /// <summary>The unnamed families, in the order Android tries them (its fallback chain after the default family).</summary>
    public IEnumerable<AndroidFontFamily> FallbackFamilies => Families.Where(f => f.Name is null);

    /// <summary>The family for <paramref name="name"/>, following aliases; null if none.</summary>
    public AndroidFontFamily? Resolve(string name)
    {
        for (int depth = 0; depth < 8; depth++)
        {
            foreach (AndroidFontFamily family in Families)
            {
                if (string.Equals(family.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return family;
                }
            }
            AndroidFontAlias? alias = Aliases.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            if (alias is null)
            {
                return null;
            }
            name = alias.To;
        }
        return null;
    }

    /// <summary>Loads the first configuration file of <see cref="ConfigPaths"/> that exists; null if none parses.</summary>
    public static AndroidFontConfig? LoadSystem()
    {
        foreach (string path in ConfigPaths)
        {
            if (!File.Exists(path))
            {
                continue;
            }
            try
            {
                using FileStream stream = File.OpenRead(path);
                return Parse(stream);
            }
            catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"gpui: can't read {path}: {e.Message}");
            }
        }
        return null;
    }

    public static AndroidFontConfig Parse(string xml)
    {
        using var reader = new StringReader(xml);
        using var xmlReader = XmlReader.Create(reader, Settings);
        return Parse(xmlReader);
    }

    public static AndroidFontConfig Parse(Stream stream)
    {
        using var xmlReader = XmlReader.Create(stream, Settings);
        return Parse(xmlReader);
    }

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        IgnoreComments = true,
        IgnoreWhitespace = true,
        XmlResolver = null,
    };

    private static AndroidFontConfig Parse(XmlReader reader)
    {
        var families = new List<AndroidFontFamily>();
        var aliases = new List<AndroidFontAlias>();
        // A <family-list name="…"> (Android 15) names the families inside it.
        string? listName = null;
        int listDepth = -1;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == listDepth && reader.LocalName == "family-list")
            {
                listName = null;
                listDepth = -1;
                continue;
            }
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }
            switch (reader.LocalName)
            {
                case "family-list":
                    if (!reader.IsEmptyElement)
                    {
                        listName = reader.GetAttribute("name");
                        listDepth = reader.Depth;
                    }
                    break;
                case "family":
                    families.Add(ReadFamily(reader, listName));
                    break;
                case "alias":
                    if (reader.GetAttribute("name") is { Length: > 0 } name && reader.GetAttribute("to") is { Length: > 0 } to)
                    {
                        aliases.Add(new AndroidFontAlias(name, to, int.TryParse(reader.GetAttribute("weight"), out int weight) ? weight : null));
                    }
                    break;
                default:
                    break;
            }
        }
        return new AndroidFontConfig(families, aliases);
    }

    private static AndroidFontFamily ReadFamily(XmlReader reader, string? listName)
    {
        string? name = reader.GetAttribute("name") ?? listName;
        string? lang = reader.GetAttribute("lang");
        string? variant = reader.GetAttribute("variant");
        var fonts = new List<AndroidFontFile>();
        if (reader.IsEmptyElement)
        {
            return new AndroidFontFamily(name, lang, variant, fonts);
        }
        int depth = reader.Depth;
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "font")
            {
                continue;
            }
            int weight = int.TryParse(reader.GetAttribute("weight"), out int w) ? w : 400;
            bool italic = string.Equals(reader.GetAttribute("style"), "italic", StringComparison.OrdinalIgnoreCase);
            int index = int.TryParse(reader.GetAttribute("index"), out int i) ? i : 0;
            string file = ReadFontFileName(reader);
            if (file.Length > 0)
            {
                fonts.Add(new AndroidFontFile(file, weight, italic, index));
            }
        }
        return new AndroidFontFamily(name, lang, variant, fonts);
    }

    /// <summary>The file name: the <c>&lt;font&gt;</c>'s text, before any <c>&lt;axis&gt;</c> children.</summary>
    private static string ReadFontFileName(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            return "";
        }
        int depth = reader.Depth;
        string file = "";
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA && file.Length == 0)
            {
                file = reader.Value.Trim();
            }
        }
        return file;
    }
}
