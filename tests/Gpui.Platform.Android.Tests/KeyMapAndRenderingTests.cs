using Gpui.Platform.Android.Input;
using Gpui.Platform.Android.Rendering;

namespace Gpui.Platform.Android.Tests;

public sealed class AndroidKeyMapTests
{
    [Fact]
    public void PrintableKeysAreNamedByTheirUnmodifiedCharacter()
    {
        Assert.Equal(new Keystroke(Modifiers.None, "a", "a"), AndroidKeyMap.Keystroke(AndroidKeyCode.A, AndroidMetaState.None, 'a', 'a'));
        Assert.Equal(new Keystroke(Modifiers.Shift, "a", "A"), AndroidKeyMap.Keystroke(AndroidKeyCode.A, AndroidMetaState.Shift, 'A', 'a'));
        Assert.Equal(new Keystroke(Modifiers.Shift, "1", "!"), AndroidKeyMap.Keystroke(AndroidKeyCode.Digit0 + 1, AndroidMetaState.Shift, '!', '1'));
        // Control makes a shortcut: no text.
        Assert.Equal(new Keystroke(Modifiers.Control, "c"), AndroidKeyMap.Keystroke(AndroidKeyCode.A + 2, AndroidMetaState.Ctrl, 0, 'c'));
        Assert.Equal(new Keystroke(Modifiers.Platform, "v"), AndroidKeyMap.Keystroke(AndroidKeyCode.A + 21, AndroidMetaState.Meta, 'v', 'v'));
        // Alt chooses characters.
        Assert.Equal(new Keystroke(Modifiers.Alt, "e", "é"), AndroidKeyMap.Keystroke(AndroidKeyCode.A + 4, AndroidMetaState.Alt, 'é', 'e'));
    }

    [Fact]
    public void NamedKeysMatchTheOtherBackends()
    {
        Assert.Equal(new Keystroke(Modifiers.None, "enter"), AndroidKeyMap.Keystroke(AndroidKeyCode.Enter, 0, '\n', '\n'));
        Assert.Equal(new Keystroke(Modifiers.None, "backspace"), AndroidKeyMap.Keystroke(AndroidKeyCode.Del, 0, 0, 0));
        Assert.Equal(new Keystroke(Modifiers.None, "delete"), AndroidKeyMap.Keystroke(AndroidKeyCode.ForwardDel, 0, 0, 0));
        Assert.Equal(new Keystroke(Modifiers.None, "space", " "), AndroidKeyMap.Keystroke(AndroidKeyCode.Space, 0, ' ', ' '));
        Assert.Equal(new Keystroke(Modifiers.Shift, "left"), AndroidKeyMap.Keystroke(AndroidKeyCode.DpadLeft, AndroidMetaState.Shift, 0, 0));
        Assert.Equal(new Keystroke(Modifiers.None, "f5"), AndroidKeyMap.Keystroke(AndroidKeyCode.F1 + 4, 0, 0, 0));
        Assert.Equal(new Keystroke(Modifiers.None, "escape"), AndroidKeyMap.Keystroke(AndroidKeyCode.Escape, 0, 0x1b, 0x1b));
        Assert.Equal(new Keystroke(Modifiers.None, "tab"), AndroidKeyMap.Keystroke(AndroidKeyCode.Tab, 0, '\t', '\t'));
    }

    [Fact]
    public void DeadKeysAndUnknownKeysHaveNoKeystroke()
    {
        Assert.Null(AndroidKeyMap.Keystroke(AndroidKeyCode.Grave, AndroidMetaState.Alt, AndroidKeyMap.CombiningAccent | '`', AndroidKeyMap.CombiningAccent | '`'));
        Assert.Null(AndroidKeyMap.Keystroke(250, 0, 0, 0));
    }

    [Fact]
    public void SystemAndModifierKeysAreClassified()
    {
        Assert.Equal(AndroidKeyKind.System, AndroidKeyMap.Classify(AndroidKeyCode.Back));
        Assert.Equal(AndroidKeyKind.System, AndroidKeyMap.Classify(AndroidKeyCode.VolumeUp));
        Assert.Equal(AndroidKeyKind.Modifier, AndroidKeyMap.Classify(AndroidKeyCode.ShiftLeft));
        Assert.Equal(AndroidKeyKind.Key, AndroidKeyMap.Classify(AndroidKeyCode.A));
        Assert.Equal(Modifiers.Control | Modifiers.Shift | Modifiers.Alt | Modifiers.Platform | Modifiers.Function,
            AndroidKeyMap.Modifiers(AndroidMetaState.Ctrl | AndroidMetaState.Shift | AndroidMetaState.Alt | AndroidMetaState.Meta | AndroidMetaState.Function | AndroidMetaState.CapsLock));
    }
}

public sealed class RenderingTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(17)]
    [InlineData(1080)]
    public void SwizzleSwapsRedAndBlueForEveryLength(int length)
    {
        uint[] bgra = [.. Enumerable.Range(0, length).Select(i => 0x80000000u | ((uint)i << 16) | (((uint)i * 7) & 0xFF) << 8 | (((uint)i * 13) & 0xFF))];
        uint[] rgba = new uint[length + 2];
        rgba[^1] = 0xDEADBEEF;
        PixelSwizzle.BgraToRgba(bgra, rgba);
        for (int i = 0; i < length; i++)
        {
            uint p = bgra[i];
            uint expected = (p & 0xFF00FF00) | ((p >> 16) & 0xFF) | ((p & 0xFF) << 16);
            Assert.Equal(expected, rgba[i]);
        }
        Assert.Equal(0xDEADBEEF, rgba[^1]);
    }

    [Fact]
    public void SwizzleRejectsAShortDestination() =>
        Assert.Throws<ArgumentException>(() => PixelSwizzle.BgraToRgba(new uint[4], new uint[3]));

    [Theory]
    [InlineData(null, 28, AndroidRendererKind.Software)]
    [InlineData(null, 29, AndroidRendererKind.Vulkan)]
    [InlineData("", 34, AndroidRendererKind.Vulkan)]
    [InlineData("software", 34, AndroidRendererKind.Software)]
    [InlineData(" CPU ", 34, AndroidRendererKind.Software)]
    [InlineData("vulkan", 24, AndroidRendererKind.Vulkan)]
    [InlineData("metal", 24, AndroidRendererKind.Software)]
    public void RendererDefaultsToVulkanFromAndroid10(string? requested, int apiLevel, AndroidRendererKind expected) =>
        Assert.Equal(expected, AndroidRendererChoice.Choose(requested, apiLevel));

    [Fact]
    public void InsetsConvertToLogicalPixels() =>
        Assert.Equal(new Edges<Pixels>(20, 4, 40, 2), new AndroidInsets(Left: 5, Top: 50, Right: 10, Bottom: 100).ToLogical(2.5f));
}
