using Gpui.Platform;
using Gpui.Text;

namespace Gpui.Platform.Linux.Tests;

/// <summary><c>GPUI_TEXT_SYSTEM</c> and the text system <see cref="Application.CreateTextSystem()"/> picks.</summary>
public sealed class TextSystemSelectionTests
{
    [Theory]
    [InlineData(null, TextSystemKind.Native)]
    [InlineData("", TextSystemKind.Native)]
    [InlineData("native", TextSystemKind.Native)]
    [InlineData(" Native ", TextSystemKind.Native)]
    [InlineData("harfbuzz", TextSystemKind.HarfBuzz)]
    [InlineData("HarfBuzz.Net", TextSystemKind.HarfBuzz)]
    [InlineData("opentype", TextSystemKind.HarfBuzz)]
    [InlineData("directwrite", TextSystemKind.Native)]
    public void TheVariableChoosesTheTextSystem(string? value, TextSystemKind expected) =>
        Assert.Equal(expected, Application.ChooseTextSystem(value));

    [Fact]
    public void LinuxAlwaysUsesHarfBuzzNet()
    {
        Assert.IsType<OpenTypeTextSystem>(Application.CreateTextSystem(TextSystemKind.Native));
        Assert.IsType<OpenTypeTextSystem>(Application.CreateTextSystem(TextSystemKind.HarfBuzz));
    }
}
