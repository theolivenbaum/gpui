namespace Gpui.Examples.Tree;

/// <summary>A deeply nested chain of padded divs (depth from <c>GPUI_TREE_DEPTH</c>, default 50). (Named Tree in Rust.)</summary>
public sealed class TreeExample : IRender<TreeExample>
{
    private static readonly int s_depth =
        int.TryParse(Environment.GetEnvironmentVariable("GPUI_TREE_DEPTH"), out int depth) ? depth : 50;

    private static readonly Hsla[] s_colors = [Red(), Blue(), Green(), Yellow()];

    public IIntoElement Render(Window window, Context<TreeExample> cx)
    {
        int depth = s_depth;
        int next = 0;
        Div NextDiv() => Div().P0p5().Bg(s_colors[next++ % s_colors.Length]);
        Div innermostNode = NextDiv();
        while (depth > 0)
        {
            innermostNode = NextDiv().Child(innermostNode);
            depth--;
        }
        return innermostNode;
    }

    public static Entity<TreeExample> Build(Window window, App cx) => cx.New(() => new TreeExample());

    public static void Launch(App cx) => _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 300, 300), Build);
}
