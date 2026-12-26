using System.Globalization;
using System.Runtime.Versioning;
using Gpui.Text;

namespace Gpui.Platform.Wayland.Tests;

[SupportedOSPlatform("linux")]
internal static class WaylandTestSupport
{
    private static readonly Lazy<OpenTypeTextSystem> s_textSystem = new(() => new OpenTypeTextSystem());

    public static IPlatformTextSystem TestTextSystem => s_textSystem.Value;

    public static WaylandPlatform Connect(CompositorFixture fixture)
    {
        fixture.SkipIfUnavailable();
        fixture.PrepareForTest();
        return new WaylandPlatform(TestTextSystem, fixture.SocketPath);
    }

    /// <summary>
    /// Runs the platform's real event loop until <paramref name="done"/> holds after a loop pass.
    /// The timeout only bounds a hung test; nothing waits on wall-clock time to order work.
    /// </summary>
    public static void RunUntil(WaylandPlatform platform, Func<bool> done, Action? start = null, double timeoutSeconds = 20, Func<string>? describe = null)
    {
        bool timedOut = false;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using CancellationTokenRegistration registration = cts.Token.Register(() =>
        {
            timedOut = true;
            platform.Quit();
        });
        void Check()
        {
            if (done())
            {
                platform.Quit();
            }
        }
        platform.LoopIteration += Check;
        try
        {
            platform.Run(() => start?.Invoke());
        }
        finally
        {
            platform.LoopIteration -= Check;
        }
        Assert.False(timedOut && !done(), "The condition did not hold before the timeout. " + describe?.Invoke());
    }

    /// <summary>Starts <paramref name="work"/> from the loop and runs until it completes (its completion wakes the loop).</summary>
    public static T RunUntilCompleted<T>(WaylandPlatform platform, Func<Task<T>> work, double timeoutSeconds = 20)
    {
        Task<T>? task = null;
        RunUntil(platform, () => task is { IsCompleted: true }, () =>
        {
            task = Task.Run(work);
            task.ContinueWith(_ => platform.Dispatcher.DispatchOnMainThread(new Gpui.Scheduler.Runnable(static _ => { }, null), Gpui.Scheduler.Priority.High),
                TaskScheduler.Default);
        }, timeoutSeconds);
        return task!.GetAwaiter().GetResult();
    }

    public static WaylandWindow OpenRawWindow(WaylandPlatform platform, float width = 200, float height = 100, WindowOptions? options = null) =>
        (WaylandWindow)platform.OpenWindow(new WindowId(1), new WindowParams(
            new Bounds<Pixels>(default, new Size<Pixels>(width, height)), options ?? new WindowOptions()));

    /// <summary>Reads one pixel of a PNG as 0xRRGGBB with ImageMagick, or null when it isn't installed.</summary>
    public static async Task<uint?> PngPixelAsync(CompositorFixture fixture, string png, int x, int y)
    {
        if (WestonFixture.FindOnPath("convert") is null)
        {
            return null;
        }
        var (exit, output) = await fixture.RunToolAsync("convert", [png, "-crop", $"1x1+{x}+{y}", "-depth", "8", "txt:-"]);
        if (exit != 0)
        {
            return null;
        }
        // "# ImageMagick pixel enumeration: ...\n0,0: (255,0,0)  #FF0000  red"
        string line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Last(l => !l.StartsWith('#'));
        int hash = line.IndexOf('#', StringComparison.Ordinal);
        return hash < 0 ? null : uint.Parse(line.AsSpan(hash + 1, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }
}

/// <summary>A red window with a blue 20×20 square at (10, 10) that records the input it receives.</summary>
internal sealed class ProbeView : IRender<ProbeView>
{
    public readonly List<MouseDownEvent> MouseDowns = [];
    public readonly List<KeyDownEvent> KeyDowns = [];
    public readonly List<ScrollWheelEvent> Scrolls = [];
    public readonly FocusHandle Focus = new();
    public int Renders;

    public IIntoElement Render(Window window, Context<ProbeView> cx)
    {
        Renders++;
        return Div()
            .SizeFull()
            .TrackFocus(Focus)
            .Bg(Rgb(0xff0000))
            .OnMouseDown(MouseButton.Left, (e, _, _) => MouseDowns.Add(e))
            .OnKeyDown((e, _, _) => KeyDowns.Add(e))
            .OnScrollWheel((e, _, _) => Scrolls.Add(e))
            .Child(Div().Absolute().Left(Px(10)).Top(Px(10)).Size(Px(20)).Bg(Rgb(0x0000ff)));
    }
}
