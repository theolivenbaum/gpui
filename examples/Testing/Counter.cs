// Port of crates/gpui/examples/testing.rs (the app; its tests are in tests/Gpui.Examples.Tests/TestingExampleTests.cs).
//
// Example demonstrating GPUI's testing infrastructure. When run normally, this displays an interactive counter
// window. The tests demonstrate various GPUI testing patterns.
namespace Gpui.Examples.Testing;

public sealed record Increment : IAction;
public sealed record Decrement : IAction;

/// <summary>Event emitted by <see cref="Counter"/>.</summary>
public sealed record CounterEvent;

public sealed class Counter : IRender<Counter>, IEventEmitter<CounterEvent>
{
    private readonly Subscription _subscription;

    public Counter(Context<Counter> cx)
    {
        // Rust's `subscribe_self`.
        _subscription = cx.Subscribe<Counter, CounterEvent>(cx.Entity, (self, _, _, _) => self.Count = 999);
        FocusHandle = cx.FocusHandle();
    }

    public int Count { get; set; }

    public FocusHandle FocusHandle { get; }

    public void OnIncrement(Increment _, Window window, Context<Counter> cx)
    {
        Count += 1;
        cx.Notify();
    }

    public void OnDecrement(Decrement _, Window window, Context<Counter> cx)
    {
        Count -= 1;
        cx.Notify();
    }

    public Task Load(Context<Counter> cx) =>
        cx.Spawn((self, acx) =>
        {
            // Simulate loading data (e.g., from disk or network)
            acx.Update(self, (counter, ccx) =>
            {
                counter.Count = 100;
                ccx.Notify();
            });
            return Task.CompletedTask;
        });

    public void Reload(Context<Counter> cx) =>
        _ = cx.Spawn((self, acx) =>
        {
            // Simulate reloading data in the background
            acx.Update(self, (counter, ccx) =>
            {
                counter.Count += 50;
                ccx.Notify();
            });
            return Task.CompletedTask;
        });

    private static Div Button(ElementId id, string label, Action<ClickEvent, Window, App> onClick) =>
        Div()
            .WithId(id)
            .Px4()
            .Py2()
            .Bg(Rgb(0x313244))
            .Hover(s => s.Bg(Rgb(0x45475a)))
            .RoundedMd()
            .CursorPointer()
            .TextColor(Rgb(0xcdd6f4))
            .OnClick(onClick)
            .Child(label);

    public IIntoElement Render(Window window, Context<Counter> cx) =>
        Div()
            .WithId("counter")
            .KeyContext("Counter")
            .OnAction(cx.Listener<Increment>((v, a, w, c) => v.OnIncrement(a, w, c)))
            .OnAction(cx.Listener<Decrement>((v, a, w, c) => v.OnDecrement(a, w, c)))
            .TrackFocus(FocusHandle)
            .Flex()
            .FlexCol()
            .Gap4()
            .Bg(Rgb(0x1e1e2e))
            .SizeFull()
            .JustifyCenter()
            .ItemsCenter()
            .Child(
                Div()
                    .Text3xl()
                    .TextColor(Rgb(0xcdd6f4))
                    .Child($"{Count}"))
            .Child(
                Div()
                    .Flex()
                    .Gap2()
                    .Child(Button("decrement", "−", cx.Listener<ClickEvent>((v, _, w, c) => v.OnDecrement(new Decrement(), w, c))))
                    .Child(Button("increment", "+", cx.Listener<ClickEvent>((v, _, w, c) => v.OnIncrement(new Increment(), w, c)))))
            .Child(
                Div()
                    .Flex()
                    .Gap2()
                    .Child(Button("load", "Load", cx.Listener<ClickEvent>((v, _, _, c) => _ = v.Load(c))))
                    .Child(Button("reload", "Reload", cx.Listener<ClickEvent>((v, _, _, c) => v.Reload(c)))))
            .Child(
                Div()
                    .TextSm()
                    .TextColor(Rgb(0x6c7086))
                    .Child("Press ↑/↓ or click buttons"));

    public static void BindKeys(App cx) =>
        cx.BindKeys(
            KeyBinding.Create("up", new Increment(), "Counter"),
            KeyBinding.Create("down", new Decrement(), "Counter"));

    public static Entity<Counter> Build(Window window, App cx)
    {
        Entity<Counter> counter = cx.New<Counter>(ccx => new Counter(ccx));
        counter.Read(cx).FocusHandle.Focus(window);
        return counter;
    }

    public static void Launch(App cx)
    {
        BindKeys(cx);
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 300, 200), Build);
    }
}
