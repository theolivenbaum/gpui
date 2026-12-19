using System.Runtime.Versioning;
using static Gpui.Platform.Wayland.Tests.WaylandTestSupport;

namespace Gpui.Platform.Wayland.Tests;

/// <summary>
/// Outputs coming and going and changing mode reach <see cref="App.ObserveDisplays"/> (Rust's
/// <c>report_displays_changed</c> after an output's <c>done</c> or a removed global). Sway of its own, since the test
/// adds and removes outputs.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WaylandDisplayEventTests(SwayFixture sway) : IClassFixture<SwayFixture>
{
    private (int Exit, string Output) SwayMsg(WaylandPlatform platform, string command) =>
        RunUntilCompleted(platform, () => sway.RunToolAsync("sh", ["-c", "SWAYSOCK=$(ls \"$XDG_RUNTIME_DIR\"/sway-ipc.*.sock | head -n1) swaymsg \"$0\"", command]));

    [Fact]
    public void OutputsAddedChangedAndRemovedAreReported()
    {
        Assert.SkipWhen(FindOnPath("swaymsg") is null, "swaymsg is not installed");
        using WaylandPlatform platform = Connect(sway);
        var app = new App(platform);
        var events = new List<DisplayEvent>();
        app.Updating(() => _ = app.ObserveDisplays((e, _) => events.Add(e)));
        IPlatformDisplay first = Assert.Single(platform.Displays);

        var (exit, output) = SwayMsg(platform, "create_output");
        Assert.True(exit == 0, output);
        RunUntil(platform, () => events.Count >= 1, describe: sway.ReadLog);
        DisplayEvent.Added added = Assert.IsType<DisplayEvent.Added>(Assert.Single(events));
        Assert.NotEqual(first.Id, added.Id);
        string name = ((WaylandOutput)platform.Displays.Single(d => d.Id == added.Id)).Name ?? "HEADLESS-2";

        events.Clear();
        (exit, output) = SwayMsg(platform, $"output {name} mode 800x600@30Hz");
        Assert.True(exit == 0, output);
        RunUntil(platform, () => events.Count >= 1, describe: sway.ReadLog);
        DisplayEvent.Changed changed = Assert.IsType<DisplayEvent.Changed>(Assert.Single(events));
        Assert.Equal(added.Id, changed.Id);
        Assert.True(changed.Changes.HasFlag(DisplayChanges.Bounds), changed.Changes.ToString());
        Assert.InRange(platform.Displays.Single(d => d.Id == added.Id).RefreshInterval!.Value.TotalMilliseconds, 33.2, 33.5);

        events.Clear();
        (exit, output) = SwayMsg(platform, $"output {name} unplug");
        Assert.True(exit == 0, output);
        RunUntil(platform, () => events.Count >= 1, describe: sway.ReadLog);
        Assert.Equal([new DisplayEvent.Removed(added.Id)], events);
    }

    private static string? FindOnPath(string tool) => CompositorFixture.FindOnPath(tool);
}
