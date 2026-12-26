using System.Globalization;

namespace Gpui.Examples.DataTable;

/// <summary>One row of the table, rendered once per frame for visible rows.</summary>
public sealed class TableRow(int ix, Quote quote) : IRenderOnce
{
    public static readonly (string Key, float Width)[] Fields =
    [
        ("id", 64), ("symbol", 64), ("name", 180), ("last_done", 80), ("prev_close", 80), ("open", 80),
        ("low", 80), ("high", 80), ("ttm", 50), ("market_cap", 96), ("float_cap", 96), ("turnover", 120),
        ("volume", 100), ("turnover_ratio", 96), ("pe", 64), ("pb", 64), ("eps", 64), ("shares", 96),
        ("dividend", 64), ("yield", 64), ("dividend_per_share", 64), ("dividend_date", 96),
        ("dividend_payment", 64), ("timestamp", 120),
    ];

    private static string F(double value, int decimals) => value.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private IIntoElement RenderCell(string key, Pixels width, Hsla color) =>
        Div()
            .WhitespaceNowrap()
            .Truncate()
            .W(width)
            .Px1()
            .Child(key switch
            {
                "id" => Div().Child(ix.ToString(CultureInfo.InvariantCulture)),
                "symbol" => Div().Child(quote.Symbol),
                "name" => Div().Child(quote.Name),
                "last_done" => Div().TextColor(color).Child(F(quote.LastDone, 3)),
                "prev_close" => Div().TextColor(color).Child(F(quote.PrevClose, 3)),
                "change" => Div().TextColor(color).Child(F(quote.Change, 2) + "%"),
                "timestamp" => Div().TextColor(color).Child(((long)quote.Timestamp.TotalSeconds).ToString(CultureInfo.InvariantCulture)),
                "open" => Div().TextColor(color).Child(F(quote.Open, 2)),
                "low" => Div().TextColor(color).Child(F(quote.Low, 2)),
                "high" => Div().TextColor(color).Child(F(quote.High, 2)),
                "ttm" => Div().TextColor(color).Child(F(quote.Ttm, 2)),
                "eps" => Div().TextColor(color).Child(F(quote.Eps, 2)),
                "market_cap" => Div().Child(F(quote.MarketCap / 1_000_000.0, 2) + " M"),
                "float_cap" => Div().Child(F(quote.FloatCap / 1_000_000.0, 2) + " M"),
                "turnover" => Div().Child(F(quote.Turnover / 1_000_000.0, 2) + " M"),
                "volume" => Div().Child(F(quote.Volume / 1_000_000.0, 2) + " M"),
                "turnover_ratio" => Div().Child(F(quote.TurnoverRatio, 2) + "%"),
                "pe" => Div().Child(F(quote.Pe, 2)),
                "pb" => Div().Child(F(quote.Pb, 2)),
                "shares" => Div().Child(F(quote.Shares, 2)),
                "dividend" => Div().Child(F(quote.Dividend, 2)),
                "yield" => Div().Child(F(quote.DividendYield, 2) + "%"),
                "dividend_per_share" => Div().Child(F(quote.DividendPerShare, 2)),
                "dividend_date" => Div().Child(quote.DividendDate),
                "dividend_payment" => Div().Child(F(quote.DividendPayment, 2)),
                _ => Div().Child("--"),
            });

    public IIntoElement Render(Window window, App cx)
    {
        Hsla color = quote.ChangeColor;
        return Div()
            .Flex()
            .FlexRow()
            .BorderB1()
            .BorderColor(Rgb(0xE0E0E0))
            .Bg(ix % 2 == 0 ? Rgb(0xFFFFFF) : Rgb(0xFAFAFA))
            .Py0p5()
            .Px2()
            .Children(Fields.Select(f => RenderCell(f.Key, Px(f.Width), color)));
    }
}

/// <summary>A 10,000-row virtualized table with a draggable scrollbar thumb. (Named DataTable in Rust.)</summary>
public sealed class DataTableExample : IRender<DataTableExample>
{
    private const int TotalItems = 10000;
    private static readonly Pixels s_scrollbarThumbWidth = Px(8);
    private static readonly Pixels s_scrollbarThumbHeight = Px(100);

    /// <summary>Shared quotes; rows reference them instead of copying.</summary>
    public List<Quote> Quotes { get; private set; } = [];

    public Range VisibleRange { get; private set; } = new(0, 0);

    public UniformListScrollHandle ScrollHandle { get; } = new();

    /// <summary>The position in thumb bounds when dragging start mouse down.</summary>
    public Point<Pixels>? DragPosition { get; private set; }

    public void Generate(Random rng) => Quotes = [.. Enumerable.Range(0, TotalItems).Select(_ => Quote.Random(rng))];

    private Bounds<Pixels> TableBounds => ScrollHandle.Bounds;

    private Pixels ScrollTop => ScrollHandle.Offset.Y;

    private Pixels ScrollHeight => ScrollHandle.ContentHeight;

    private Div RenderScrollbar(Context<DataTableExample> cx)
    {
        Pixels scrollHeight = ScrollHeight;
        Bounds<Pixels> tableBounds = TableBounds;
        Pixels tableHeight = tableBounds.Size.Height;
        if (tableHeight == Px(0))
        {
            return Div().WithId("scrollbar");
        }

        float percentage = -ScrollTop / scrollHeight;
        Pixels max = Pixels.Max(tableHeight - s_scrollbarThumbHeight - Px(4), Px(4));
        Pixels offsetTop = Pixels.Min(Pixels.Max(tableHeight * percentage, Px(4)), max);
        Entity<DataTableExample> entity = cx.Entity;
        UniformListScrollHandle scrollHandle = ScrollHandle;

        return Div()
            .WithId("scrollbar")
            .Absolute()
            .Top(offsetTop)
            .Right1()
            .H(s_scrollbarThumbHeight)
            .W(s_scrollbarThumbWidth)
            .Bg(Rgb(0xC0C0C0))
            .Hover(s => s.Bg(Rgb(0xA0A0A0)))
            .RoundedLg()
            .Child(
                Canvas((thumbBounds, window, _) =>
                {
                    window.OnMouseEvent<MouseDownEvent>((ev, phase, _, app) =>
                    {
                        if (phase != DispatchPhase.Bubble || !thumbBounds.Contains(ev.Position))
                        {
                            return;
                        }
                        entity.Update(app, (view, _) => view.DragPosition = ev.Position - thumbBounds.Origin - tableBounds.Origin);
                    });
                    window.OnMouseEvent<MouseUpEvent>((_, phase, _, app) =>
                    {
                        if (phase == DispatchPhase.Bubble)
                        {
                            entity.Update(app, (view, _) => view.DragPosition = null);
                        }
                    });
                    window.OnMouseEvent<MouseMoveEvent>((ev, phase, _, app) =>
                    {
                        if (phase != DispatchPhase.Bubble || !ev.Dragging || entity.Read(app).DragPosition is not { } dragPos)
                        {
                            return;
                        }
                        Pixels insideOffset = dragPos.Y;
                        float fraction = Math.Clamp((ev.Position.Y - tableBounds.Origin.Y + insideOffset) / tableBounds.Size.Height, 0f, 1f);
                        Pixels offsetY = Pixels.Min(
                            Pixels.Max((scrollHeight - tableBounds.Size.Height) * fraction, Px(0)),
                            scrollHeight - s_scrollbarThumbHeight);
                        scrollHandle.SetOffset(new Point<Pixels>(Px(0), -offsetY));
                        app.Notify(entity.EntityId);
                    });
                })
                .SizeFull());
    }

    public IIntoElement Render(Window window, Context<DataTableExample> cx)
    {
        WeakEntity<DataTableExample> self = cx.WeakEntity;
        return Div()
            .Bg(White())
            .TextSm()
            .SizeFull()
            .P4()
            .Gap2()
            .Flex()
            .FlexCol()
            .Child($"Total {Quotes.Count} items, visible range: {VisibleRange.Start.Value}..{VisibleRange.End.Value}")
            .Child(
                Div()
                    .Flex()
                    .FlexCol()
                    .Flex1()
                    .OverflowHidden()
                    .Border1()
                    .BorderColor(Rgb(0xE0E0E0))
                    .RoundedSm()
                    .Child(
                        Div()
                            .Flex()
                            .FlexRow()
                            .WFull()
                            .OverflowHidden()
                            .BorderB1()
                            .BorderColor(Rgb(0xE0E0E0))
                            .TextColor(Rgb(0x555555))
                            .Bg(Rgb(0xF0F0F0))
                            .Py1()
                            .Px2()
                            .TextXs()
                            .Children(TableRow.Fields.Select(f => (IIntoElement)Div()
                                .WhitespaceNowrap()
                                .FlexShrink0()
                                .Truncate()
                                .Px1()
                                .W(Px(f.Width))
                                .Child(f.Key.Replace("_", " ", StringComparison.Ordinal).ToUpperInvariant()))))
                    .Child(
                        Div()
                            .Relative()
                            .SizeFull()
                            .Child(
                                Elements.UniformList("items", Quotes.Count, (range, _, app) =>
                                {
                                    var items = new List<IIntoElement>(range.End.Value - range.Start.Value);
                                    self.Update(app, (view, _) =>
                                    {
                                        view.VisibleRange = range;
                                        for (int i = range.Start.Value; i < range.End.Value && i < view.Quotes.Count; i++)
                                        {
                                            items.Add(new TableRow(i, view.Quotes[i]));
                                        }
                                    });
                                    return items;
                                })
                                .SizeFull()
                                .TrackScroll(ScrollHandle))
                            .Child(RenderScrollbar(cx))));
    }

    public static Entity<DataTableExample> Build(Window window, App cx) => cx.New(() =>
    {
        var table = new DataTableExample();
        table.Generate(new Random());
        return table;
    });

    public static void Launch(App cx)
    {
        _ = cx.OpenWindow(ExampleApp.CenteredOptions(cx, 1280, 1000) with { Focus = true }, Build);
        cx.Activate(true);
    }
}
