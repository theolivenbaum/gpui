namespace Gpui.Examples.UniformList;

public sealed class UniformListExample : IRender<UniformListExample>
{
    public IIntoElement Render(Window window, Context<UniformListExample> cx) =>
        Div().SizeFull().Bg(Rgb(0xffffff)).Child(
            Elements.UniformList("entries", 50, (range, _, _) =>
            {
                var items = new List<IIntoElement>();
                for (int ix = range.Start.Value; ix < range.End.Value; ix++)
                {
                    int item = ix + 1;
                    items.Add(
                        Div()
                            .WithId(ix)
                            .Px2()
                            .CursorPointer()
                            .OnClick((_, _, _) => Console.WriteLine($"clicked Item {item}"))
                            .Child($"Item {item}"));
                }
                return items;
            })
            .HFull());

    public static Entity<UniformListExample> Build(Window window, App cx) => cx.New(() => new UniformListExample());

    public static void Launch(App cx) => _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 300, 300), Build);
}
