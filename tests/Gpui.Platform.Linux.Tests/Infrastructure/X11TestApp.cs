using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.X11;
using Gpui.Scheduler;

namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// A real <see cref="X11Platform"/> and <see cref="App"/> running their event loop on a dedicated
/// thread, which creates both (so it is GPUI's main thread). Tests talk to the app only by posting
/// work to that thread and waiting for the result.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class X11TestApp : IDisposable
{
    // Bounds a hung test only: waits end as soon as their condition holds. Full-suite runs load the
    // machine enough that Openbox and the AT-SPI daemons sometimes needed more than 10 s.
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly Thread _thread;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private X11Platform? _platform;
    private App? _app;
    private ExceptionDispatchInfo? _loopError;

    private X11TestApp(XvfbServer server, X11PlatformOptions options)
    {
        Server = server;
        _thread = new Thread(() => RunLoop(options with { DisplayName = server.Display }))
        {
            IsBackground = true,
            Name = "GPUI X11 main thread",
        };
        _thread.Start();
        if (!_ready.Task.Wait(DefaultTimeout))
        {
            throw new TimeoutException("The X11 platform did not start.");
        }
    }

    public XvfbServer Server { get; }

    public X11Platform Platform => _platform!;

    /// <summary>Starts an app on the server, skipping the test if Xvfb isn't available.</summary>
    public static X11TestApp Start(XvfbServer server, X11PlatformOptions? options = null)
    {
        server.RequireDisplay();
        return new X11TestApp(server, options ?? new X11PlatformOptions { ScaleFactor = 1 });
    }

    private void RunLoop(X11PlatformOptions options)
    {
        try
        {
            _platform = new X11Platform(new Gpui.Text.OpenTypeTextSystem(), options);
            _app = new App(_platform);
            _platform.Run(() => _ready.TrySetResult());
        }
        catch (Exception e)
        {
            _loopError = ExceptionDispatchInfo.Capture(e);
            _ready.TrySetException(e);
        }
        finally
        {
            try
            {
                _platform?.Dispose();
            }
            catch (Exception e)
            {
                _loopError ??= ExceptionDispatchInfo.Capture(e);
            }
            _exited.TrySetResult();
        }
    }

    /// <summary>True once the event loop has returned (e.g. the app quit).</summary>
    public bool HasExited => _exited.Task.IsCompleted;

    public bool WaitForExit(TimeSpan timeout) => _exited.Task.Wait(timeout);

    /// <summary>Runs <paramref name="work"/> on the main thread inside an app update and returns its result.</summary>
    public T Invoke<T>(Func<App, T> work, TimeSpan? timeout = null)
    {
        _loopError?.Throw();
        if (HasExited)
        {
            throw new InvalidOperationException("The app's event loop has exited.");
        }
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _platform!.Dispatcher.DispatchOnMainThread(new Runnable(_ =>
        {
            try
            {
                result.SetResult(_app!.Updating(() => work(_app!)));
            }
            catch (Exception e)
            {
                result.SetException(e);
            }
        }, null), Priority.High);
        Task completed = Task.WhenAny(result.Task, _exited.Task).Wait(timeout ?? DefaultTimeout) ? result.Task : Task.CompletedTask;
        if (!result.Task.IsCompleted)
        {
            _loopError?.Throw();
            throw new TimeoutException("The main thread did not run the work in time.");
        }
        _ = completed;
        return result.Task.GetAwaiter().GetResult();
    }

    public void Invoke(Action<App> work, TimeSpan? timeout = null) => Invoke(app =>
    {
        work(app);
        return 0;
    }, timeout);

    /// <summary>Polls <paramref name="condition"/> on the main thread until it holds or the deadline passes.</summary>
    public void WaitUntil(Func<App, bool> condition, string description, TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);
        while (!Invoke(condition))
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting until {description}.");
            }
            Thread.Sleep(5);
        }
    }

    /// <summary>Polls a test-side condition (e.g. X server state seen from another client) until it holds.</summary>
    public static void Poll(Func<bool> condition, string description, TimeSpan? timeout = null)
    {
        DateTime deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting until {description}.");
            }
            Thread.Sleep(5);
        }
    }

    /// <summary>Opens a window and waits until it is mapped and has presented a frame.</summary>
    public TestWindow<TView> OpenWindow<TView>(Func<TView> view, WindowOptions? options = null) where TView : class, IRender<TView>
    {
        options ??= new WindowOptions { WindowBounds = WindowBounds.Windowed(new Bounds<Pixels>(new Point<Pixels>(0, 0), new Size<Pixels>(400, 300))) };
        WindowHandle<TView> handle = Invoke(app => app.OpenWindow(options, (_, a) => a.New(view)).GetAwaiter().GetResult());
        var window = new TestWindow<TView>(this, handle);
        if (options.Show)
        {
            try
            {
                WaitUntil(a => window.X11(a).FrameCount > 0 && window.X11(a).IsMapped, "the window presented its first frame");
            }
            catch (TimeoutException e)
            {
                (int frames, bool mapped) = Invoke(a => (window.X11(a).FrameCount, window.X11(a).IsMapped));
                throw new TimeoutException($"{e.Message} Frames presented: {frames}; mapped: {mapped}.", e);
            }
        }
        return window;
    }

    public void Dispose()
    {
        if (!HasExited)
        {
            try
            {
                _platform?.Dispatcher.DispatchOnMainThread(new Runnable(_ => _app!.Quit(), null), Priority.High);
            }
            catch (ObjectDisposedException)
            {
            }
            _exited.Task.Wait(DefaultTimeout);
        }
        _thread.Join(DefaultTimeout);
    }
}

/// <summary>A window opened by <see cref="X11TestApp"/>.</summary>
[SupportedOSPlatform("linux")]
public sealed class TestWindow<TView>(X11TestApp app, WindowHandle<TView> handle) where TView : class, IRender<TView>
{
    private nuint? _xWindow;

    public WindowHandle<TView> Handle { get; } = handle;

    public WindowId Id => Handle.Id;

    /// <summary>The core window. Call on the main thread (inside <see cref="X11TestApp.Invoke{T}"/>).</summary>
    public Window Window(App a) => a.GetWindow(Id) ?? throw new InvalidOperationException("Window closed.");

    /// <summary>The platform window. Call on the main thread.</summary>
    internal X11Window X11(App a) => (X11Window)Window(a).PlatformWindow;

    public nuint XWindow => _xWindow ??= app.Invoke(a => X11(a).XWindow);

    public T Read<T>(Func<TView, T> read) => app.Invoke(a => read(Handle.RootView(a).Read(a)));

    public int FrameCount => app.Invoke(a => X11(a).FrameCount);

    /// <summary>
    /// Moves the pointer onto a pointing-hand element (the probe's button) and waits until the hover
    /// frame is drawn. Clicking before that frame can lose the click: the core's Div keeps its
    /// pending mouse-down in a per-frame closure, so a frame drawn between down and up drops it.
    /// </summary>
    public void HoverButton(XClient x, int rootX, int rootY)
    {
        x.MoveTo(rootX, rootY);
        app.WaitUntil(a => X11(a).CursorStyle == CursorStyle.PointingHand && !Window(a).IsDirty, "the hover frame was drawn");
    }

    /// <summary>Waits until a frame newer than <paramref name="frame"/> has been presented.</summary>
    public void WaitForFrameAfter(int frame) => app.WaitUntil(a => X11(a).FrameCount > frame, $"a frame after {frame} was presented");
}
