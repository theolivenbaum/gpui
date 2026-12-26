namespace Gpui.Tests;

/// <summary>A view that renders whatever its function returns (shared by the port-only extension tests).</summary>
internal sealed class RenderFn(Func<IIntoElement> render) : IRender<RenderFn>
{
    public IIntoElement Render(Window window, Context<RenderFn> cx) => render();
}
