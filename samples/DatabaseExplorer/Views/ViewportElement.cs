namespace Gpui.Samples.DatabaseExplorer;

/// <summary>
/// Fills its parent and builds its content during prepaint, once its own size is known, so content virtualized
/// against the viewport (the results grid's visible rows and columns) is right on the first frame and on every
/// resize, without waiting for a second frame.
/// </summary>
internal sealed class ViewportElement(Action<Size<Pixels>, App> onSize, Func<Window, App, IIntoElement> build) : Element
{
    private Element? _content;

    protected override LayoutId RequestLayout(GlobalElementId? id, Window window, App cx)
    {
        Style style = Style.Default;
        style.Size = new SizeOf<Length>(Relative(1), Relative(1));
        style.FlexGrow = 1;
        style.MinSize = new SizeOf<Length>(Px(0), Px(0));
        return window.RequestLayout(style, []);
    }

    protected override void Prepaint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        onSize(bounds.Size, cx);
        Element content = build(window, cx).IntoElement();
        content.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.Definite(bounds.Size.Width), AvailableSpace.Definite(bounds.Size.Height)), window, cx);
        bool pushed = window.PushContentMask(new ContentMask<Pixels>(bounds));
        try
        {
            content.PrepaintAt(bounds.Origin, window, cx);
        }
        finally
        {
            if (pushed)
            {
                window.PopContentMask();
            }
        }
        _content = content;
    }

    protected override void Paint(GlobalElementId? id, Bounds<Pixels> bounds, Window window, App cx)
    {
        bool pushed = window.PushContentMask(new ContentMask<Pixels>(bounds));
        try
        {
            _content?.PaintInternal(window, cx);
        }
        finally
        {
            if (pushed)
            {
                window.PopContentMask();
            }
        }
    }
}
