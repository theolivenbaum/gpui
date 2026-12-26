namespace Gpui.Testing;

/// <summary>Input construction shared by the simulated test contexts (Rust's <c>app/test_input.rs</c>).</summary>
internal static class TestInput
{
    /// <summary>
    /// One keystroke per character of <paramref name="input"/>, carrying the character literally as both key and typed
    /// text, without modifiers (Rust's <c>test_input::text</c>): <c>"A -é"</c> is four keystrokes.
    /// </summary>
    public static IEnumerable<Keystroke> Text(string input)
    {
        foreach (System.Text.Rune rune in input.EnumerateRunes())
        {
            string key = rune.ToString();
            yield return new Keystroke(Modifiers.None, key, key);
        }
    }
}

/// <summary>
/// A headless renderer for one simulated window (Rust's <c>PlatformHeadlessRenderer</c>, made per window by the factory
/// given to <see cref="TestAppBuilder.WithRendererFactory"/>): the atlas the window rasterizes sprites into, and the
/// function that renders a scene at a device size, e.g. the software renderer's.
/// </summary>
public sealed record TestWindowRenderer(IPlatformAtlas Atlas, Func<Scene, Size<DevicePixels>, BgraImage> Render);
