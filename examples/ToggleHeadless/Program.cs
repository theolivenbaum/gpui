// Port of crates/gpui/examples/toggle_headless.rs.
using System.Threading.Channels;
using Gpui.Examples.ToggleHeadless;
using Gpui.Platform;

if (args.Contains("--screenshot"))
{
    // Headless screenshots can't switch display servers: show the todo window with two todos.
    ExampleApp.Run(args, ToggleHeadlessExample.LaunchForScreenshot);
    return;
}

Application application = OperatingSystem.IsLinux() ? Application.Linux(WindowingModes.All) : Application.Create();
Channel<string> commands = Channel.CreateUnbounded<string>();
application
    .WithWindowing(new WindowingRequest.Headless())
    .WithQuitMode(QuitMode.Explicit)
    .Run(cx =>
    {
        // Lines from the terminal, read off the main thread.
        _ = cx.BackgroundExecutor.Spawn(async () =>
        {
            while (await Console.In.ReadLineAsync() is { } line)
            {
                commands.Writer.TryWrite(line);
            }
            commands.Writer.TryComplete();
        });
        ToggleHeadlessExample.Launch(cx, commands.Reader, Console.Out);
    });
