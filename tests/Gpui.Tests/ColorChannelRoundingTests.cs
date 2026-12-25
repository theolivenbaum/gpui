namespace Gpui.Tests;

/// <summary>Upstream 174d02e (#924): colour channels round to the nearest byte and saturate.</summary>
public sealed class ColorChannelRoundingTests
{
    [Theory]
    [InlineData(0x3b82f6ffu)]
    [InlineData(0x000001ffu)]
    [InlineData(0xf5f5f5ffu)]
    [InlineData(0x12345678u)]
    public void HexRoundTripsThroughHsla(uint hex) => Assert.Equal(hex, Hsla.FromRgba(Rgba.FromRgba(hex)).ToRgba().ToRgbaHex());

    [Fact]
    public void HexSaturatesOutOfRangeChannels() => Assert.Equal(0xff0000ffu, new Rgba(1.5f, -0.5f, 0, 1).ToRgbaHex());
}
