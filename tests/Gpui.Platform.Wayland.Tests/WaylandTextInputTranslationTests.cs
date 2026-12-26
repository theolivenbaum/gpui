using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// text-input-v3, Compose and data-device events → the input handler and GPUI input, through the
/// handlers the listeners call (Weston's headless backend has no seat). The real protocol paths are in
/// <see cref="WaylandSwayTests"/>, <see cref="WaylandDeadKeyTests"/> and <see cref="WaylandSeatTests"/>.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandTextInputTranslationTests(HeadlessWeston weston) : IClassFixture<HeadlessWeston>
{
    private const uint KeyApostrophe = 40, KeyE = 18, BtnLeft = 0x110;

    private (WaylandPlatform Platform, WaylandWindow Window, RecordingInputHandler Handler, List<PlatformInput> Inputs) Focused(string layout = "us", string? variant = null)
    {
        WaylandPlatform platform = Connect(weston);
        if (!platform.Keyboard.LoadKeymapFromNames(layout, variant))
        {
            platform.Dispose();
            Assert.Skip("xkeyboard-config data is not installed.");
        }
        WaylandWindow window = OpenRawWindow(platform);
        var inputs = new List<PlatformInput>();
        window.Callbacks.Input = input =>
        {
            inputs.Add(input);
            return new DispatchEventResult(true, false);
        };
        var handler = new RecordingInputHandler();
        window.SetInputHandler(handler);
        platform.OnKeyboardEnter(1, window.Surface);
        platform.ProcessPendingEvents();
        return (platform, window, handler, inputs);
    }

    [Fact]
    public void PreeditIsMarkedOnDoneAndAnEmptyDoneClearsIt()
    {
        var (platform, _, handler, _) = Focused();
        using WaylandPlatform _ = platform;
        platform.OnTextInputPreedit("nǐ", 1, 3);
        Assert.Empty(handler.Calls); // applied on done
        platform.OnTextInputDone(1);
        platform.ProcessPendingEvents();
        Assert.Equal(["mark \"nǐ\" sel 1..2"], handler.Calls);

        platform.OnTextInputDone(2);
        platform.ProcessPendingEvents();
        Assert.Equal("replace 0..2 \"\"", handler.Calls[^1]);
        Assert.Equal("", handler.Text);
    }

    [Fact]
    public void CommitsInsertTextButSingleAsciiCharactersArriveAsKeys()
    {
        var (platform, _, handler, inputs) = Focused();
        using WaylandPlatform _ = platform;
        platform.OnTextInputCommit("你好");
        platform.OnTextInputCommit("a");
        platform.OnTextInputCommit(null);
        platform.ProcessPendingEvents();
        Assert.Equal(["replace none \"你好\"", "replace none \"a\""], handler.Calls);
        var key = Assert.IsType<KeyDownEvent>(Assert.Single(inputs, i => i is KeyDownEvent));
        Assert.Equal(new Keystroke(Modifiers.None, "a", "a"), key.Keystroke);
    }

    [Fact]
    public void KeyboardLeaveDropsAPendingDeadKey()
    {
        var (platform, window, handler, _) = Focused("us", "intl");
        using WaylandPlatform _ = platform;
        if (!platform.Keyboard.HasCompose)
        {
            Assert.Skip("No Compose table for this locale.");
        }
        platform.OnKey(2, 0, KeyApostrophe, 1);
        platform.OnKeyboardLeave(3, window.Surface);
        platform.ProcessPendingEvents();
        Assert.Equal(["mark \"´\" sel none", "replace 0..1 \"\""], handler.Calls);

        // The compose state was reset: a fresh e is just e.
        platform.OnKeyboardEnter(4, window.Surface);
        platform.OnKey(5, 0, KeyE, 1);
        platform.ProcessPendingEvents();
        Assert.Equal("e", handler.Text);
    }

    [Fact]
    public void APointerPressCommitsAPendingDeadKey()
    {
        var (platform, window, handler, _) = Focused("us", "intl");
        using WaylandPlatform _ = platform;
        if (!platform.Keyboard.HasCompose)
        {
            Assert.Skip("No Compose table for this locale.");
        }
        platform.OnKey(2, 0, KeyApostrophe, 1);
        platform.OnPointerEnter(3, window.Surface, 5, 5);
        platform.OnPointerButton(4, 0, BtnLeft, 1);
        platform.ProcessPendingEvents();
        Assert.Equal(["mark \"´\" sel none", "replace none \"´\""], handler.Calls);
        Assert.Equal("´", handler.Text);
        Assert.Null(handler.Marked);
    }

    [Fact]
    public void KeyboardLayoutFollowsTheEffectiveGroup()
    {
        using WaylandPlatform platform = Connect(weston);
        Assert.Equal(KeyboardLayout.Unknown, platform.KeyboardLayout);
        if (!platform.Keyboard.LoadKeymapFromNames("us,de"))
        {
            Assert.Skip("xkeyboard-config data is not installed.");
        }
        Assert.Equal("English (US)", platform.Keyboard.LayoutName);
        platform.OnModifiers(1, 0, 0, 0, 1);
        Assert.Equal(new KeyboardLayout("German", "German"), platform.KeyboardLayout);
        platform.OnModifiers(2, 0, 0, 0, 0);
        Assert.Equal("English (US)", platform.KeyboardLayout.Name);
    }

    [Theory]
    [InlineData("hello", 1, 3, 1, 3)]
    [InlineData("hello", 2, 2, 2, 2)]
    [InlineData("añb", 1, 3, 1, 2)]       // ñ is 2 bytes, 1 UTF-16 unit
    [InlineData("a相b", 0, 4, 0, 2)]      // 相 is 3 bytes
    [InlineData("a😀b", 1, 5, 1, 3)]      // 😀 is 4 bytes, a surrogate pair
    [InlineData("a😀b", 6, 6, 4, 4)]      // the end
    public void Utf8OffsetsBecomeUtf16Ranges(string text, int begin, int end, int start, int finish) =>
        Assert.Equal(new Range(start, finish), WaylandPlatform.Utf8ByteRangeToUtf16(text, begin, end));

    [Theory]
    [InlineData("añb", 2, 3)]   // inside ñ
    [InlineData("hello", -1, 2)]
    [InlineData("hello", 3, 1)]
    [InlineData("hello", 2, 9)]
    public void Utf8OffsetsOffCharactersAreRejected(string text, int begin, int end) =>
        Assert.Null(WaylandPlatform.Utf8ByteRangeToUtf16(text, begin, end));

    [Fact]
    public void UriListsRoundTripLocalFiles()
    {
        string[] paths = ["/tmp/a b/c#d.txt", "/home/ünï/ç.rs"];
        string list = WaylandClipboard.FormatUriList(paths);
        Assert.Equal("file:///tmp/a%20b/c%23d.txt\r\nfile:///home/%C3%BCn%C3%AF/%C3%A7.rs\r\n", list);
        Assert.Equal(paths, WaylandClipboard.ParseUriList(list));
        Assert.Equal(["/x"], WaylandClipboard.ParseUriList("# comment\r\nhttps://example.com/y\r\nfile:///x\n\n"));
    }
}

/// <summary>Tests that change process-wide environment variables; they don't run alongside others.</summary>
[CollectionDefinition(nameof(EnvironmentCollection), DisableParallelization = true)]
public sealed class EnvironmentCollection;

[SupportedOSPlatform("linux")]
[Collection(nameof(EnvironmentCollection))]
public sealed class WaylandStartupActivationTests(SwayFixture sway) : IClassFixture<SwayFixture>
{
    [Fact]
    public void TheLaunchersActivationTokenGoesToTheFirstWindowAndIsNotInherited()
    {
        sway.SkipIfUnavailable();
        Environment.SetEnvironmentVariable("XDG_ACTIVATION_TOKEN", "launcher-token");
        WaylandPlatform platform;
        try
        {
            platform = Connect(sway);
        }
        finally
        {
            Assert.Null(Environment.GetEnvironmentVariable("XDG_ACTIVATION_TOKEN"));
            Environment.SetEnvironmentVariable("XDG_ACTIVATION_TOKEN", null);
        }
        using WaylandPlatform _ = platform;
        Assert.Equal("launcher-token", platform.StartupActivationToken);
        WaylandWindow first = OpenRawWindow(platform);
        WaylandWindow second = OpenRawWindow(platform);
        Assert.Null(platform.StartupActivationToken);
        Assert.Equal(1, first.ActivationRequests);
        Assert.Equal(0, second.ActivationRequests);
        // An unknown token is ignored by the compositor, not a protocol error.
        platform.Roundtrip();
    }
}
