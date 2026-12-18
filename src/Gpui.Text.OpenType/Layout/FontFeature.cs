namespace Gpui.Text.OpenType;

/// <summary>
/// An OpenType feature setting. <see cref="Value"/> 0 disables the feature, 1 enables it, and
/// larger values select an alternate for alternate-substitution features (as in CSS
/// <c>font-feature-settings</c>).
/// </summary>
public readonly record struct FontFeature(Tag Tag, uint Value)
{
    public static FontFeature On(Tag tag) => new(tag, 1);

    public static FontFeature Off(Tag tag) => new(tag, 0);

    public bool IsEnabled => Value != 0;
}
