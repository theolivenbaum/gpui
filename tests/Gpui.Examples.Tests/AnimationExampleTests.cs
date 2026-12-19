using Gpui.Examples.ActiveStateBug;
using Gpui.Examples.Animation;
using Gpui.Examples.GifViewer;
using Gpui.Examples.SvgAnimation;

namespace Gpui.Examples.Tests;

/// <summary>The examples added with spring animations and timed SVG transformations, driven by the test clock.</summary>
public class AnimationExampleTests
{
    private static readonly Hsla s_springBlue = Hsla.FromRgba(Rgba.FromRgba(0x3b82f6ff));

    /// <summary>The 24 px round spring-position knob.</summary>
    private static Quad SpringKnob(Scene scene) => Assert.Single(
        scene.Quads.AsReadOnlySpan().ToArray(),
        q => q.Background.Tag == BackgroundTag.Solid && q.Background.SolidColor == s_springBlue && q.Bounds.Size.Width.Value == 24);

    [Fact]
    public void ClickingTheSpringDemoChangesTheTargetAndTheKnobSpringsThere()
    {
        (TestAppContext cx, TestWindowHandle<AnimationExample> window) = ExampleHarness.Open(AnimationExample.Build, 300, 300, AnimationExample.Init);
        AnimationExample view = window.RootView.Read(cx.App);
        Quad knob = SpringKnob(window.Scene);
        float start = knob.Bounds.Origin.X.Value;
        var center = new Point<Pixels>(Px(knob.Bounds.Center.X.Value), Px(knob.Bounds.Center.Y.Value));
        window.SimulateClick(center);
        Assert.Equal(1, view.SpringPhase);

        // The knob heads for 98 px to the right, overshooting a little with damping ratio 0.54.
        float max = start;
        for (int frame = 0; frame < 200 && window.Window.IsDirty; frame++)
        {
            cx.AdvanceClock(TimeSpan.FromMilliseconds(16));
            window.DrawIfDirty();
            max = Math.Max(max, SpringKnob(window.Scene).Bounds.Origin.X.Value);
        }
        Assert.True(max > start + 98, $"the spring should overshoot its target: max {max}, start {start}");
        Assert.Equal(start + 98, SpringKnob(window.Scene).Bounds.Origin.X.Value, 0.5f);
    }

    [Fact]
    public void DraggingTheDampingSliderChangesTheDamping()
    {
        (TestAppContext cx, TestWindowHandle<AnimationExample> window) = ExampleHarness.Open(AnimationExample.Build, 300, 300, AnimationExample.Init);
        AnimationExample view = window.RootView.Read(cx.App);
        Hsla thumbColor = Hsla.FromRgba(Rgba.FromRgba(0x2563ebff));
        Quad thumb = Assert.Single(window.Scene.Quads.AsReadOnlySpan().ToArray(), q => q.Background.SolidColor == thumbColor);
        var from = new Point<Pixels>(Px(thumb.Bounds.Center.X.Value), Px(thumb.Bounds.Center.Y.Value));
        var to = from + new Point<Pixels>(Px(56), Px(0)); // a quarter of the 224 px slider: +7.5 damping
        window.SimulateMouseMove(from);
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, from, Modifiers.None));
        window.SimulateInput(new MouseMoveEvent(to, MouseButton.Left, Modifiers.None));
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, to, Modifiers.None));
        Assert.Equal(21.5f, view.SpringDamping, 0.01f);
        Assert.Equal(0, view.SpringPhase); // the slider stops the click reaching the demo
    }

    [Fact]
    public void SvgAnimationSpinsEverySpinnerInStep()
    {
        (TestAppContext cx, TestWindowHandle<SvgAnimationExample> window) = ExampleHarness.Open(SvgAnimationExample.Build, 720, 480, SvgAnimationExample.Init);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(500)); // a quarter of the 2 s spin
        window.DrawIfDirty();
        MonochromeSprite[] sprites = window.Scene.MonochromeSprites.AsReadOnlySpan().ToArray();
        MonochromeSprite[] spinners = [.. sprites.Where(s => MathF.Abs(s.Transformation.M00) < 1e-3f)];
        Assert.Equal(SvgAnimationExample.SpinnerCount, spinners.Length);
        Assert.All(spinners, s => Assert.Equal(1f, s.Transformation.M10, 1e-3f));
        Assert.True(window.Window.IsDirty, "the animation keeps asking for frames");
    }

    [Fact]
    public void SvgAnimationRerenderModeMatchesTheTimedMode()
    {
        (TestAppContext cx, TestWindowHandle<SvgAnimationExample> window) = ExampleHarness.Open(SvgAnimationExample.Build, 720, 480, SvgAnimationExample.Init);
        SvgAnimationExample view = window.RootView.Read(cx.App);
        cx.AdvanceClock(TimeSpan.FromMilliseconds(875)); // half a pulse
        window.DrawIfDirty();
        TransformationMatrix[] timed = AnimatedTransforms(window.Scene);
        Assert.Equal(SvgAnimationExample.SpinnerCount + SvgAnimationExample.PulseCount, timed.Length);
        Quad toggle = Assert.Single(window.Scene.Quads.AsReadOnlySpan().ToArray(), q => q.Background.SolidColor == (Hsla)Rgba.FromRgb(0xe5e7eb));
        window.SimulateClick(new Point<Pixels>(Px(toggle.Bounds.Center.X.Value), Px(toggle.Bounds.Center.Y.Value)));
        Assert.Equal(SvgAnimationMode.Rerender, view.Mode);
        TransformationMatrix[] rerendered = AnimatedTransforms(window.Scene);
        Assert.Equal(timed.Length, rerendered.Length);
        for (int i = 0; i < timed.Length; i++)
        {
            Assert.Equal(timed[i].M00, rerendered[i].M00, 1e-3f);
            Assert.Equal(timed[i].M10, rerendered[i].M10, 1e-3f);
        }
    }

    /// <summary>The matrices of the SVG sprites (text glyphs are untransformed).</summary>
    private static TransformationMatrix[] AnimatedTransforms(Scene scene) =>
        [.. scene.MonochromeSprites.AsReadOnlySpan().ToArray().Select(s => s.Transformation).Where(m => !m.IsUnit)];

    [Fact]
    public void GifViewerPlaysTheGif()
    {
        (TestAppContext cx, TestWindowHandle<GifViewerExample> window) = ExampleHarness.Open(GifViewerExample.Build, 640, 480);
        for (int i = 0; i < 20 && window.Scene.PolychromeSprites.Count == 0; i++)
        {
            cx.AdvanceClock(TimeSpan.FromMilliseconds(50));
            window.Refresh();
        }
        PolychromeSprite frame = Assert.Single(window.Scene.PolychromeSprites.AsSpan().ToArray());
        Assert.Equal(480, frame.Bounds.Size.Height.Value); // contained: full height, centered
        Assert.True(window.Window.IsDirty || cx.Dispatcher.HasPendingTimers, "an animated GIF schedules its next frame");
    }

    [Fact]
    public void ActiveStateShowsWhileTheButtonIsPressed()
    {
        (_, TestWindowHandle<ActiveStateBugExample> window) = ExampleHarness.Open(ActiveStateBugExample.Build, 200, 60);
        var center = new Point<Pixels>(Px(16), Px(12)); // inside the button at the top left
        window.SimulateMouseMove(center);
        Assert.Contains(window.Scene.Quads.AsReadOnlySpan().ToArray(), q => q.Background.SolidColor == ActiveStateBugExample.HoverBackground);
        window.SimulateInput(new MouseDownEvent(MouseButton.Left, center, Modifiers.None));
        Assert.Contains(window.Scene.Quads.AsReadOnlySpan().ToArray(), q => q.Background.SolidColor == ActiveStateBugExample.ActiveBackground);
        window.SimulateInput(new MouseUpEvent(MouseButton.Left, center, Modifiers.None));
        Assert.DoesNotContain(window.Scene.Quads.AsReadOnlySpan().ToArray(), q => q.Background.SolidColor == ActiveStateBugExample.ActiveBackground);
    }
}
