namespace Gpui.Examples.OwnershipPost;

public sealed class Counter : IEventEmitter<Change>
{
    public int Count;
}

public sealed record Change(int Increment);

/// <summary>
/// Entities, subscriptions and events from the "ownership and data flow" post. The Rust example only
/// asserts and exits; this one also opens a window showing the result, so it has a screenshot.
/// </summary>
public sealed class OwnershipPostExample(Entity<Counter> counter, Entity<Counter> subscriber) : IRender<OwnershipPostExample>
{
    /// <summary>Runs the post's code: a counter, a subscriber that doubles every increment.</summary>
    public static (Entity<Counter> Counter, Entity<Counter> Subscriber) Run(App cx)
    {
        Entity<Counter> counter = cx.New(() => new Counter());
        Entity<Counter> subscriber = cx.New<Counter>(scx =>
        {
            scx.Subscribe<Counter, Change>(counter, (s, _, e, _) => s.Count += e.Increment * 2).Detach();
            return new Counter { Count = counter.Read(scx).Count * 2 };
        });
        counter.Update(cx, (c, ccx) =>
        {
            c.Count += 2;
            ccx.Notify();
            ccx.Emit(new Change(2));
        });
        // Rust asserts right after the update; here the launch callback is itself an update, so the
        // event is delivered when it ends: check after it.
        cx.Defer(app =>
        {
            if (subscriber.Read(app).Count != 4)
            {
                throw new InvalidOperationException("the subscriber should have counted 4");
            }
        });
        return (counter, subscriber);
    }

    public IIntoElement Render(Window window, Context<OwnershipPostExample> cx) =>
        Div().Flex().FlexCol().Gap2().Size(Px(300)).JustifyCenter().ItemsCenter()
            .Bg(Rgb(0xffffff)).TextColor(Rgb(0x000000))
            .Child($"counter: {counter.Read(cx).Count}")
            .Child($"subscriber: {subscriber.Read(cx).Count}");

    public static Entity<OwnershipPostExample> Build(Window window, App cx)
    {
        (Entity<Counter> c, Entity<Counter> s) = Run(cx);
        return cx.New(() => new OwnershipPostExample(c, s));
    }

    public static void Launch(App cx) => _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 300, 300), Build);
}
