namespace Gpui.Text.OpenType.Tests;

/// <summary>Fonts bundled with the tests (all SIL OFL 1.1; licenses next to the files).</summary>
internal static class TestFonts
{
    private static readonly Lazy<FontFace> s_plexRegular = new(() => Load("ibm-plex-sans/IBMPlexSans-Regular.ttf"));
    private static readonly Lazy<FontFace> s_plexItalic = new(() => Load("ibm-plex-sans/IBMPlexSans-Italic.ttf"));
    private static readonly Lazy<FontFace> s_lilexRegular = new(() => Load("lilex/Lilex-Regular.ttf"));
    private static readonly Lazy<FontFace> s_lilexBold = new(() => Load("lilex/Lilex-Bold.ttf"));
    private static readonly Lazy<FontFace> s_inter = new(() => Load("inter/Inter-Regular-subset.otf"));

    public static string Directory => Path.Combine(AppContext.BaseDirectory, "Fonts");

    public static string PathOf(string relative) => Path.Combine(Directory, relative);

    public static FontFace PlexRegular => s_plexRegular.Value;

    public static FontFace PlexItalic => s_plexItalic.Value;

    public static FontFace LilexRegular => s_lilexRegular.Value;

    public static FontFace LilexBold => s_lilexBold.Value;

    /// <summary>A CFF-flavored OpenType font.</summary>
    public static FontFace InterCff => s_inter.Value;

    public static FontFace Load(string relative) => FontFace.Load(File.ReadAllBytes(PathOf(relative)));

    /// <summary>Loads a system font if it is installed; tests using it skip otherwise.</summary>
    public static FontFace? TryLoadSystem(string path, int faceIndex = 0) =>
        File.Exists(path) ? FontFace.Load(File.ReadAllBytes(path), faceIndex) : null;

    public static GlyphId Glyph(this FontFace face, char c) => face.GetGlyphIndex(c);
}
