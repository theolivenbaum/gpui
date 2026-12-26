namespace Gpui.Platform.Windows.Tests;

public sealed class RendererSelectionTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("d3d11", false)]
    [InlineData("vulkan", false)]
    [InlineData("software", true)]
    [InlineData("Software", true)]
    public void Direct3D11IsTheDefaultAndSoftwareIsOptIn(string? value, bool software) =>
        // GPUI_RENDERER: Direct3D 11 unless the software renderer is asked for, as Rust's Windows backend draws with D3D11.
        Assert.Equal(software ? Win32RendererKind.Software : Win32RendererKind.D3D11, Win32D3D11Presenter.Requested(value));

    [Fact]
    public void ALostDeviceIsRetriedForAboutTwoSecondsBeforeFallingBack() =>
        Assert.Equal(120, Win32D3D11Presenter.MaxLostFrames);

    [Fact]
    public void TheSoftwareRendererReportsItselfAsSoftwareEmulated()
    {
        Assert.True(Win32Window.SoftwareRendererSpecs.IsSoftwareEmulated);
        Assert.Equal(0x00200000u, Win32D3D11Presenter.WsExNoRedirectionBitmap);
    }
}
