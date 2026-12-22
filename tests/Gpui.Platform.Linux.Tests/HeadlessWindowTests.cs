using Gpui.Platform;

namespace Gpui.Platform.Linux.Tests;

/// <summary>Window lifecycle on the headless platform, with the real main-thread dispatcher.</summary>
public sealed class HeadlessWindowTests
{
    [Fact]
    public async Task ShouldCloseKeepsTheWindowOpenUntilTheAppClosesIt()
    {
        HeadlessPlatform? platform = null;
        int asked = 0;
        bool closedAtFirst = true, openAfterRefusal = false;
        HeadlessWindow? headless = null;
        // The headless platform's main thread is the one that runs it.
        Task app = Task.Factory.StartNew(() =>
        {
            platform = new HeadlessPlatform(new Gpui.Text.OpenTypeTextSystem());
            Application.Create(platform).Run(cx =>
            {
                _ = cx.OpenWindow(new WindowOptions(), (_, a) => a.New(() => new FillView(0x112233)));
                Window window = cx.Windows.Single();
                headless = platform.Windows.Single();
                window.OnWindowShouldClose((_, _) =>
                {
                    asked++;
                    return false;
                });
                _ = cx.Spawn(async acx =>
                {
                    closedAtFirst = headless.SimulateCloseRequest();
                    await acx.BackgroundExecutor.Timer(TimeSpan.FromMilliseconds(20));
                    openAfterRefusal = acx.Update(a => a.Windows.Count == 1) && platform.Windows.Count == 1 && !headless.IsClosed;
                    // The app closes it itself, e.g. after an async confirmation; closing the last window quits.
                    acx.Update(_ => window.Close());
                });
            });
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await app.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.False(closedAtFirst);
        Assert.True(openAfterRefusal);
        Assert.Equal(1, asked);
        Assert.True(headless!.IsClosed);
        Assert.Empty(platform!.Windows);
    }
}
