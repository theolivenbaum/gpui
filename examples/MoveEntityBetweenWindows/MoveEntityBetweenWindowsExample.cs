namespace Gpui.Examples.MoveEntityBetweenWindows;

public sealed record MoveToNewWindow;

/// <summary>
/// An entity registers callbacks with the <c>In</c> family (<c>SpawnIn</c>, <c>SubscribeIn</c>,
/// <c>UpdateIn</c>) and is then re-hosted in a new window by a click; the callbacks follow it to its
/// current window. Named HelloWorld in Rust.
/// </summary>
public sealed class MoveEntityBetweenWindowsExample : IRender<MoveEntityBetweenWindowsExample>, IEventEmitter<MoveToNewWindow>
{
    private readonly string _text = "World";

    public int TickCount { get; private set; }

    public int MoveCount { get; private set; }

    /// <summary>The window ids the callbacks ran in, most recent last.</summary>
    public List<WindowId> Log { get; } = [];

    public MoveEntityBetweenWindowsExample(Window window, Context<MoveEntityBetweenWindowsExample> cx)
    {
        _ = cx.SpawnIn(window, async (self, acx) =>
        {
            while (true)
            {
                await acx.Timer(TimeSpan.FromSeconds(1));
                bool ok = acx.Update(app => self.UpdateIn(app, (view, w, _) =>
                {
                    view.TickCount++;
                    view.Log.Add(w.Id);
                    Console.WriteLine($"tick #{view.TickCount} fired in entity's current window {w.Id.Value}");
                }));
                if (!ok)
                {
                    Console.WriteLine("tick task giving up");
                    return;
                }
            }
        });

        cx.SubscribeIn<MoveEntityBetweenWindowsExample, MoveToNewWindow>(cx.Entity, window, (view, _, _, w, vcx) =>
        {
            Console.WriteLine($"MoveToNewWindow handler fired in entity's current window {w.Id.Value}");
            view.MoveCount++;
            view.Log.Add(w.Id);
            vcx.Notify();
            Entity<MoveEntityBetweenWindowsExample> entity = vcx.Entity;
            Window old = w;
            vcx.Defer(app =>
            {
                _ = app.OpenWindow(ExampleApp.CenteredOptions(app, 500, 500), (_, _) => entity);
                old.Close();
            });
        }).Detach();
    }

    public IIntoElement Render(Window window, Context<MoveEntityBetweenWindowsExample> cx) =>
        Div()
            .Flex().FlexCol().Gap3()
            .Bg(Rgb(0x505050))
            .Size(Px(500))
            .JustifyCenter().ItemsCenter()
            .TextXl().TextColor(Rgb(0xffffff))
            .Child($"Hello, {_text}!")
            .Child($"Rendering in window: {window.Id.Value}")
            .Child($"Ticks observed by entity: {TickCount}")
            .Child($"Moves observed by entity: {MoveCount}")
            .Child(Div().WithId("move")
                .Px4().Py2()
                .Bg(Rgb(0x4040ff))
                .RoundedMd()
                .Child("Move me to a new window")
                .OnMouseDown(MouseButton.Left, cx.Listener<MouseDownEvent>((_, _, _, vcx) => vcx.Emit(new MoveToNewWindow()))));

    public static Entity<MoveEntityBetweenWindowsExample> Build(Window window, App cx) =>
        cx.New<MoveEntityBetweenWindowsExample>(vcx => new MoveEntityBetweenWindowsExample(window, vcx));

    public static void Launch(App cx)
    {
        cx.QuitMode = QuitMode.Explicit;
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 500, 500), Build);
        cx.Activate(true);
    }
}
