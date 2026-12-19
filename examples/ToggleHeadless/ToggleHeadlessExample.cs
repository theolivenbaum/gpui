using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Gpui.Examples.ToggleHeadless;

public sealed class Todo(string message)
{
    public string Message { get; } = message;
}

public sealed class Todos
{
    public List<Entity<Todo>> Items { get; } = [];

    public WindowId? Window { get; set; }
}

/// <summary>The window listing the todos; it re-renders when they change.</summary>
public sealed class TodoWindow : IRender<TodoWindow>
{
    private readonly Entity<Todos> _todos;

    public TodoWindow(Entity<Todos> todos, Context<TodoWindow> cx)
    {
        _todos = todos;
        cx.Observe(todos, (_, _, c) => c.Notify()).Detach();
    }

    public IIntoElement Render(Window window, Context<TodoWindow> cx)
    {
        List<Entity<Todo>> items = _todos.Read(cx.App).Items;
        return Div()
            .SizeFull()
            .Bg(Rgb(0xffffff))
            .TextColor(Rgb(0x202020))
            .Flex()
            .FlexCol()
            .Gap2()
            .P4()
            .Child("Switchable display todos")
            .Child("Use the terminal: create [message], ls, close, open, quit")
            .When(items.Count == 0, d => d.Child("No todos yet. Type `create` in the terminal."))
            .Children(items.Select((todo, index) => (IIntoElement)Div().Child(ToggleHeadlessExample.DescribeTodo(index, todo, cx.App))));
    }
}

/// <summary>
/// A todo list driven from the terminal that starts headless and opens and closes its window by switching between
/// headless and windowed modes (<see cref="App.RequestWindowing"/>). On Linux, <c>open</c> takes the display variables
/// to connect with (<c>DISPLAY=… WAYLAND_DISPLAY=… XDG_RUNTIME_DIR=… XDG_ACTIVATION_TOKEN=…</c>), defaulting to this
/// process's own.
/// </summary>
public static class ToggleHeadlessExample
{
    /// <summary>English, Chinese, Japanese and Korean for a word, then an emoji for it.</summary>
    public static readonly string[] SampleTodos =
    [
        "milk / 牛奶 / 牛乳 / 우유 🥛",
        "apple / 苹果 / りんご / 사과 🍎",
        "cat / 猫 / ねこ / 고양이 🐱",
        "book / 书 / 本 / 책 📚",
        "rain / 雨 / あめ / 비 🌧️",
    ];

    public static string Usage =>
        OperatingSystem.IsLinux()
            ? "commands: ls | create [message] | open [DISPLAY=… WAYLAND_DISPLAY=… XDG_RUNTIME_DIR=… XDG_ACTIVATION_TOKEN=…] | close | quit"
            : OperatingSystem.IsWindows()
                ? "commands: ls | create [message] | open [SESSION=…] | close | quit"
                : "commands: ls | create [message] | open | close | quit";

    public static string DescribeTodo(int index, Entity<Todo> todo, App cx)
    {
        Todo reference = todo.Read(cx);
        return $"{index} - {reference.Message} - {todo.EntityId} @{RuntimeHelpers.GetHashCode(reference):x}";
    }

    private static void PrintTodos(Entity<Todos> todos, App cx, TextWriter output)
    {
        List<Entity<Todo>> items = todos.Read(cx).Items;
        if (items.Count == 0)
        {
            output.WriteLine("no todos");
        }
        for (int i = 0; i < items.Count; i++)
        {
            output.WriteLine(DescribeTodo(i, items[i], cx));
        }
    }

    private static WindowOptions Options => new() { Titlebar = new TitlebarOptions("Switchable display todos") };

    /// <summary>Opens the todo window unless it's open.</summary>
    public static void OpenWindow(Entity<Todos> todos, App cx)
    {
        if (todos.Read(cx).Window is not null)
        {
            return;
        }
        WindowId id = default;
        _ = cx.OpenWindow(Options, (window, app) =>
        {
            id = window.Id;
            return app.New<TodoWindow>(c => new TodoWindow(todos, c));
        });
        // On macOS, making the window key does not activate the app over the terminal.
        cx.Activate(true);
        cx.GetWindow(id)?.Activate();
        cx.Update(todos, (t, _) => t.Window = id);
    }

    /// <summary>
    /// The environment for <c>open</c> (Rust's <c>display_environment</c>): on Linux the given <c>NAME=value</c> pairs,
    /// on Windows <c>SESSION=id</c>, else nothing; this process's environment for what isn't given.
    /// </summary>
    public static GraphicalEnvironment DisplayEnvironment(string arguments)
    {
        string[] assignments = arguments.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (OperatingSystem.IsWindows())
        {
            GraphicalEnvironment detected = GraphicalEnvironment.Detect();
            foreach (string assignment in assignments)
            {
                if (!assignment.StartsWith("SESSION=", StringComparison.Ordinal))
                {
                    throw new FormatException($"expected SESSION=id, got \"{assignment}\"");
                }
                detected = detected with { SessionId = uint.Parse(assignment["SESSION=".Length..], System.Globalization.CultureInfo.InvariantCulture) };
            }
            return detected;
        }
        if (!OperatingSystem.IsLinux() || assignments.Length == 0)
        {
            return GraphicalEnvironment.Detect();
        }
        var environment = new GraphicalEnvironment();
        foreach (string assignment in assignments)
        {
            int equals = assignment.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                throw new FormatException($"expected NAME=value, got \"{assignment}\"");
            }
            string name = assignment[..equals], value = assignment[(equals + 1)..];
            environment = name switch
            {
                "WAYLAND_DISPLAY" => environment with { WaylandDisplay = value },
                "DISPLAY" => environment with { X11Display = value },
                "XDG_RUNTIME_DIR" => environment with { XdgRuntimeDir = value },
                "XDG_ACTIVATION_TOKEN" => environment with { ActivationToken = value },
                _ => throw new FormatException($"unknown display variable {name}"),
            };
        }
        return environment;
    }

    /// <summary>Runs one command; returns the windowing switch it asks for, if any (Rust's <c>handle_command</c>).</summary>
    public static WindowingRequest? HandleCommand(string command, Entity<Todos> todos, App cx, TextWriter output)
    {
        int space = command.IndexOf(' ', StringComparison.Ordinal);
        (string name, string arguments) = space < 0 ? (command, "") : (command[..space], command[(space + 1)..]);
        switch (name)
        {
            case "ls":
                PrintTodos(todos, cx, output);
                break;
            case "create":
            {
                // A sample with CJK text and an emoji, so drawing todos exercises color glyph rasterization.
                int count = todos.Read(cx).Items.Count;
                string sample = SampleTodos[count % SampleTodos.Length];
                string message = string.IsNullOrWhiteSpace(arguments) ? sample : $"{arguments} · {sample}";
                Entity<Todo> todo = cx.New(() => new Todo(message));
                cx.Update(todos, (t, c) =>
                {
                    t.Items.Add(todo);
                    output.WriteLine($"todo added, total {t.Items.Count}");
                    c.Notify();
                });
                break;
            }
            case "open":
                return new WindowingRequest.Windowed(DisplayEnvironment(arguments));
            case "close":
            {
                WindowId? window = todos.Read(cx).Window;
                cx.Update(todos, (t, _) => t.Window = null);
                if (window is { } id)
                {
                    cx.GetWindow(id)?.Close();
                }
                return new WindowingRequest.Headless();
            }
            case "quit":
                cx.Quit();
                break;
            case "":
                break;
            default:
                output.WriteLine(Usage);
                break;
        }
        return null;
    }

    /// <summary>Runs a command and applies the switch it asks for, then prints the mode (Rust's <c>run_command</c>).</summary>
    public static async Task RunCommand(string command, Entity<Todos> todos, AsyncApp cx, TextWriter output)
    {
        switch (cx.Update(app => HandleCommand(command, todos, app, output)))
        {
            case null:
                return;
            case WindowingRequest.Headless request:
                if (cx.Update(app => app.GraphicalEnvironment) is not null)
                {
                    await cx.Update(app => app.RequestWindowing(request));
                }
                break;
            case WindowingRequest.Windowed request:
                // Switching fails while windowed, so `open` then just opens the window.
                if (cx.Update(app => app.GraphicalEnvironment) is null)
                {
                    await cx.Update(app => app.RequestWindowing(request));
                }
                cx.Update(app => OpenWindow(todos, app));
                break;
        }
        string mode = cx.Update(app => app.GraphicalEnvironment is null
            ? "headless"
            : app.CompositorName is "" ? "windowed" : app.CompositorName);
        output.WriteLine($"mode: {mode}");
    }

    /// <summary>Creates the todos, follows window closes, and runs the commands as they arrive (polled every 25 ms, as in Rust).</summary>
    public static Entity<Todos> Launch(App cx, ChannelReader<string> commands, TextWriter output)
    {
        Entity<Todos> todos = cx.New(() => new Todos());
        Subscription windowClosed = cx.OnWindowClosed((app, windowId) => app.Update(todos, (t, _) =>
        {
            if (t.Window == windowId)
            {
                t.Window = null;
            }
        }));
        output.WriteLine(Usage);
        _ = cx.Spawn(async acx =>
        {
            using Subscription keep = windowClosed;
            while (true)
            {
                await acx.BackgroundExecutor.Timer(TimeSpan.FromMilliseconds(25));
                while (commands.TryRead(out string? command))
                {
                    try
                    {
                        await RunCommand(command, todos, acx, output);
                    }
                    catch (Exception e) when (e is InvalidOperationException or NotSupportedException or FormatException or OverflowException)
                    {
                        output.WriteLine($"error: {e.Message}");
                    }
                }
            }
        });
        return todos;
    }

    /// <summary>For <c>--screenshot</c>: two todos and the window, without switching modes.</summary>
    public static void LaunchForScreenshot(App cx)
    {
        Entity<Todos> todos = Launch(cx, Channel.CreateUnbounded<string>().Reader, TextWriter.Null);
        HandleCommand("create", todos, cx, TextWriter.Null);
        HandleCommand("create groceries", todos, cx, TextWriter.Null);
        OpenWindow(todos, cx);
    }
}
