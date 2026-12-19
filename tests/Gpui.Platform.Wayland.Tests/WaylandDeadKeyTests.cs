using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// Dead keys through Weston's real wl_keyboard: its keymap is US international, xdotool types into
/// the Xvfb window Weston's X11 backend reads, and the xkb Compose table turns ' + e into é.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandDeadKeyTests(DeadKeySeatWeston weston) : IClassFixture<DeadKeySeatWeston>
{
    [Fact]
    public void DeadKeyThenLetterTypesTheComposedCharacter()
    {
        if (CompositorFixture.FindOnPath("xdotool") is null)
        {
            Assert.Skip("xdotool is not installed.");
        }
        using WaylandPlatform platform = Connect(weston);
        WaylandWindow window = OpenRawWindow(platform);
        var scene = new Scene();
        scene.Finish();
        var keys = new List<KeyDownEvent>();
        window.Callbacks.RequestFrame = () => window.Draw(scene);
        window.Callbacks.Input = input =>
        {
            if (input is KeyDownEvent key)
            {
                keys.Add(key);
            }
            return new DispatchEventResult(true, false);
        };
        var handler = new RecordingInputHandler();
        window.SetInputHandler(handler);
        window.RequestFrame();
        RunUntil(platform, () => window.CommittedFrames > 0 && window.IsActive && platform.Keyboard.HasKeymap);
        if (!platform.Keyboard.HasCompose)
        {
            Assert.Skip("No Compose table for this locale.");
        }
        Assert.Equal(new KeyboardLayout("English (US, intl., with dead keys)", "English (US, intl., with dead keys)"), platform.KeyboardLayout);

        var (exit, output) = RunUntilCompleted(platform, () => weston.RunToolAsync("xdotool", ["key", "dead_acute", "key", "e", "key", "dead_acute", "key", "x"]));
        Assert.True(exit == 0, output);
        RunUntil(platform, () => handler.Text == "é´x", describe: () => string.Join("; ", handler.Calls));

        // The dead key itself types nothing but shows "´" as marked text; the letter carries "é".
        Assert.Equal(
            ["mark \"´\" sel none", "replace none \"é\"", "mark \"´\" sel none", "replace none \"´\"", "replace none \"x\""],
            handler.Calls);
        Assert.Null(keys[0].Keystroke.KeyChar);
        Assert.Equal(new Keystroke(Modifiers.None, "eacute", "é"), keys[1].Keystroke);
    }
}
