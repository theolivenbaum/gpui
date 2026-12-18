namespace Gpui.Platform.Wayland.Tests;

public sealed class WaylandBackendSelectionTests
{
    [Theory]
    [InlineData(null, "wayland-0", ":0", LinuxBackend.Wayland)]
    [InlineData(null, "wayland-0", null, LinuxBackend.Wayland)]
    [InlineData(null, null, ":0", LinuxBackend.X11)]
    [InlineData(null, "", ":0", LinuxBackend.X11)]
    [InlineData(null, null, null, LinuxBackend.Headless)]
    [InlineData("x11", "wayland-0", ":0", LinuxBackend.X11)]
    [InlineData("wayland", null, ":0", LinuxBackend.Wayland)]
    [InlineData("headless", "wayland-0", ":0", LinuxBackend.Headless)]
    [InlineData("bogus", null, ":0", LinuxBackend.X11)]
    public void PicksWaylandThenX11ThenHeadless(string? forced, string? wayland, string? x11, LinuxBackend expected) =>
        Assert.Equal(expected, Application.ChooseLinuxBackend(forced, wayland, x11));
}
