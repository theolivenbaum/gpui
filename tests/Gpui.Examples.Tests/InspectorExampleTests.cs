using Gpui.Examples.InspectorDemo;
using static Gpui.ColorFunctions;

namespace Gpui.Examples.Tests;

/// <summary>The inspector example: toggling, picking, the state renderer's style edits and the profiler readout.</summary>
public class InspectorExampleTests
{
    private static Quad QuadOf(Scene scene, uint color) => scene.Quads.AsSpan().ToArray().First(q => q.Background.SolidColor == Rgb(color));

    // The test window's scale factor is 1, so scene bounds are logical pixels.
    private static Bounds<Pixels> Logical(Bounds<ScaledPixels> b) =>
        new(new Point<Pixels>(b.Origin.X.Value, b.Origin.Y.Value), new Size<Pixels>(b.Size.Width.Value, b.Size.Height.Value));

    [Fact]
    public void PicksAnElementAndEditsItsStyle()
    {
        var (cx, window) = ExampleHarness.Open(InspectorExample.Build, 1000, 420, InspectorExample.Init);
        Entity<InspectorExample> example = window.Handle.RootView(cx.App);
        Window w = window.Window;
        Bounds<Pixels> card = Logical(QuadOf(window.Scene, 0x2f6f9f).Bounds);
        Bounds<Pixels> button = window.Scene.Quads.AsSpan().ToArray()
            .Select(q => (q.Background, Bounds: Logical(q.Bounds))).First(q => q.Background.SolidColor == Rgb(0xffffff) && card.Contains(q.Bounds.Origin)).Bounds;
        Assert.Equal(150, card.Size.Width.Value);

        window.SimulateClick(button.Center);
        Assert.Equal(1, example.Read(cx).Clicks[0]);

        window.SimulateKeystrokes("ctrl-i");
        Assert.True(w.IsInspectorOpen);
        Assert.True(w.IsInspectorPicking);
        // The panel takes the right 30 rem.
        Bounds<Pixels> panel = Logical(QuadOf(window.Scene, 0x18181b).Bounds);
        Assert.Equal(1000 - w.RemSize.Value * 30, panel.Origin.X.Value);

        // The app is laid out narrower now, so its cards moved.
        card = Logical(QuadOf(window.Scene, 0x2f6f9f).Bounds);
        button = window.Scene.Quads.AsSpan().ToArray()
            .Select(q => (q.Background, Bounds: Logical(q.Bounds))).First(q => q.Background.SolidColor == Rgb(0xffffff) && card.Contains(q.Bounds.Origin)).Bounds;

        // Picking: hovering highlights, clicking selects the card instead of clicking its button.
        Point<Pixels> inCard = new(card.Origin.X + 4, card.Origin.Y + 4);
        window.SimulateMouseMove(inCard);
        window.SimulateClick(inCard);
        Assert.Equal(1, example.Read(cx).Clicks[0]);
        Assert.False(w.IsInspectorPicking);
        InspectorElementId selected = w.Inspector!.Value.Read(cx).ActiveElementId!;
        Assert.EndsWith("InspectorExample.cs", selected.Path.SourceLocation.File);
        Assert.Equal(0, selected.InstanceId);
        window.Refresh();
        DivInspectorState state = w.Inspector!.Value.Read(cx).ActiveElementState<DivInspectorState>()!;
        Assert.Equal(card, state.Bounds);

        // The state renderer's "width 200" button edits the selected card's style.
        Bounds<Pixels> widthButton = FindButton(window, panel, "width 200");
        window.SimulateClick(widthButton.Center);
        window.DrawIfDirty();
        // 200 px asked for; the row is narrower than the cards now, so flex shrinks them all in proportion.
        float first = QuadOf(window.Scene, 0x2f6f9f).Bounds.Size.Width.Value;
        float second = QuadOf(window.Scene, 0x6f2f9f).Bounds.Size.Width.Value;
        Assert.True(first > card.Size.Width.Value && first > second, $"first card {first}, second {second}");

        // Not picking any more: the app gets clicks again.
        window.SimulateClick(button.Center);
        Assert.Equal(2, example.Read(cx).Clicks[0]);

        window.SimulateKeystrokes("ctrl-i");
        Assert.False(w.IsInspectorOpen);
        // Closing drops the inspector's edits.
        window.Refresh();
        Assert.Equal(150, QuadOf(window.Scene, 0x2f6f9f).Bounds.Size.Width.Value);
        Assert.True(w.Profiler.FrameDurationSnapshot().DrawDuration.Len > 3);
    }

    /// <summary>The edit buttons are the dark quads in the panel's state row, in order: padding, width, highlight.</summary>
    private static Bounds<Pixels> FindButton<TView>(TestWindowHandle<TView> window, Bounds<Pixels> panel, string label) where TView : class
    {
        Bounds<Pixels>[] buttons = [.. window.Scene.Quads.AsSpan().ToArray()
            .Select(q => (q.Background, Bounds: Logical(q.Bounds)))
            .Where(q => q.Background.SolidColor == Rgb(0x3f3f46) && panel.Contains(q.Bounds.Origin) && q.Bounds.Size.Height.Value < 30)
            .Select(q => q.Bounds)
            .OrderBy(b => b.Origin.Y.Value).ThenBy(b => b.Origin.X.Value)];
        string[] labels = ["padding +4", "width 200", "highlight"];
        return buttons[^labels.Length..][Array.IndexOf(labels, label)];
    }

    [Fact]
    public void LaunchOpensTheInspector()
    {
        var (cx, window) = ExampleHarness.Open((w, app) =>
        {
            Entity<InspectorExample> view = InspectorExample.Build(w, app);
            w.ToggleInspector();
            return view;
        }, 1000, 420, InspectorExample.Init);
        Assert.True(window.Window.IsInspectorOpen);
        ExampleHarness.AssertPainted(window.Scene);
        Assert.NotNull(cx);
    }
}
