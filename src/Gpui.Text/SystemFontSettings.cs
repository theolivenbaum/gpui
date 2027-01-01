namespace Gpui.Text;

/// <summary>
/// Port-only: the OS's generic font families and fallback order, for an <see cref="OpenTypeTextSystem"/> on an OS whose
/// conventions HarfBuzz.Net's collection doesn't know (Android, configured by <c>/system/etc/fonts.xml</c>). Names are
/// font family names as the fonts' <c>name</c> tables give them. A family that isn't installed is skipped.
/// </summary>
public sealed record SystemFontSettings
{
    private readonly IReadOnlyList<string> _fallbacks = [];

    /// <summary>The family for <c>system-ui</c>; defaults to <see cref="SansSerif"/>.</summary>
    public string? SystemUi { get; init; }

    public string? SansSerif { get; init; }

    public string? Serif { get; init; }

    public string? Monospace { get; init; }

    /// <summary>Families tried in order for characters the font (and its own fallbacks) lack, before any other installed font.</summary>
    public IReadOnlyList<string> Fallbacks
    {
        get => _fallbacks;
        init
        {
            _fallbacks = value;
            FallbackArray = [.. value];
        }
    }

    internal string[] FallbackArray { get; private init; } = [];
}
