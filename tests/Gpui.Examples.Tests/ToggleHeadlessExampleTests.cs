using System.Threading.Channels;
using Gpui.Examples.ToggleHeadless;

namespace Gpui.Examples.Tests;

/// <summary>
/// toggle_headless's commands on the test platform, which can't switch modes (the switching itself is tested on X11 and
/// Wayland in <c>WindowingModeTests</c>).
/// </summary>
public class ToggleHeadlessExampleTests
{
    private static (TestAppContext Cx, Entity<Todos> Todos, ChannelWriter<string> Commands, StringWriter Output) Start()
    {
        var cx = new TestAppContext(0);
        cx.App.QuitMode = QuitMode.Explicit;
        Channel<string> commands = Channel.CreateUnbounded<string>();
        var output = new StringWriter();
        Entity<Todos> todos = cx.Update(app => ToggleHeadlessExample.Launch(app, commands.Reader, output));
        return (cx, todos, commands.Writer, output);
    }

    private static string[] Send(TestAppContext cx, ChannelWriter<string> commands, StringWriter output, params string[] lines)
    {
        output.GetStringBuilder().Clear();
        foreach (string line in lines)
        {
            commands.TryWrite(line);
        }
        cx.AdvanceClock(TimeSpan.FromMilliseconds(25));
        cx.RunUntilParked();
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    [Fact]
    public void CommandsCreateAndListTodos()
    {
        (TestAppContext cx, Entity<Todos> todos, ChannelWriter<string> commands, StringWriter output) = Start();
        Assert.StartsWith("commands: ls | create [message] | open", output.ToString());
        Assert.Equal(["no todos"], Send(cx, commands, output, "ls"));
        Assert.Equal(["todo added, total 1", "todo added, total 2"], Send(cx, commands, output, "create", "create groceries"));
        string[] listed = Send(cx, commands, output, "ls");
        Assert.Equal(2, listed.Length);
        Assert.StartsWith("0 - milk / 牛奶 / 牛乳 / 우유 🥛 - EntityId(", listed[0]);
        Assert.StartsWith("1 - groceries · apple / 苹果 / りんご / 사과 🍎 - EntityId(", listed[1]);
        Assert.Equal([ToggleHeadlessExample.Usage], Send(cx, commands, output, "bogus"));
        Assert.Empty(Send(cx, commands, output, ""));
        Send(cx, commands, output, "quit");
        Assert.True(cx.Platform.QuitRequested);
        Assert.Equal(2, cx.Update(app => todos.Read(app).Items.Count));
    }

    [Fact]
    public void OpenFailsWhereThePlatformCannotSwitch()
    {
        (TestAppContext cx, _, ChannelWriter<string> commands, StringWriter output) = Start();
        Assert.Equal(["error: this platform cannot switch between headless and windowed modes"], Send(cx, commands, output, "open"));
        Assert.Empty(cx.App.Windows);
        Assert.Equal(["error: unknown display variable FOO"], Send(cx, commands, output, "open FOO=1"));
        // Closing while headless only reports the mode.
        Assert.Equal(["mode: headless"], Send(cx, commands, output, "close"));
    }

    [Fact]
    public void TheWindowListsTheTodosAndFollowsThem()
    {
        (TestAppContext cx, Entity<Todos> todos, ChannelWriter<string> commands, StringWriter output) = Start();
        cx.Update(app => ToggleHeadlessExample.OpenWindow(todos, app));
        Window window = Assert.Single(cx.App.Windows);
        Assert.Equal(window.Id, cx.Update(app => todos.Read(app).Window));
        Assert.Equal("Switchable display todos", window.Options.Titlebar!.Title);
        cx.RunUntilParked();
        window.Draw();
        int glyphs = window.RenderedScene.MonochromeSprites.Count;

        // Two todos replace the "No todos yet" line with two longer ones.
        Send(cx, commands, output, "create", "create");
        if (window.IsDirty)
        {
            window.Draw();
        }
        Assert.True(window.RenderedScene.MonochromeSprites.Count > glyphs, "the window re-renders when todos are added");

        // Opening again while open does nothing; closing closes the window and forgets it.
        cx.Update(app => ToggleHeadlessExample.OpenWindow(todos, app));
        Assert.Single(cx.App.Windows);
        Send(cx, commands, output, "close");
        Assert.Empty(cx.App.Windows);
        Assert.Null(cx.Update(app => todos.Read(app).Window));
    }

    [Fact]
    public void OpenTakesTheDisplayVariables()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the variables are Linux's");
        Assert.Equal(new GraphicalEnvironment { X11Display = ":1", WaylandDisplay = "wl", XdgRuntimeDir = "/run/u", ActivationToken = "tok" },
            ToggleHeadlessExample.DisplayEnvironment("DISPLAY=:1 WAYLAND_DISPLAY=wl  XDG_RUNTIME_DIR=/run/u XDG_ACTIVATION_TOKEN=tok"));
        Assert.Equal(GraphicalEnvironment.Detect(), ToggleHeadlessExample.DisplayEnvironment("  "));
        Assert.Equal("expected NAME=value, got \"DISPLAY\"", Assert.Throws<FormatException>(() => ToggleHeadlessExample.DisplayEnvironment("DISPLAY")).Message);
    }
}
