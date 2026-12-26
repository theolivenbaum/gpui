namespace Gpui.Examples.DataTable;

/// <summary>A randomly generated stock quote.</summary>
public sealed class Quote
{
    public required string Name { get; init; }
    public required string Symbol { get; init; }
    public double LastDone { get; init; }
    public double PrevClose { get; init; }
    public double Open { get; init; }
    public double High { get; init; }
    public double Low { get; init; }
    public TimeSpan Timestamp { get; init; }
    public long Volume { get; init; }
    public double Turnover { get; init; }
    public double Ttm { get; init; }
    public double MarketCap { get; init; }
    public double FloatCap { get; init; }
    public double Shares { get; init; }
    public double Pb { get; init; }
    public double Pe { get; init; }
    public double Eps { get; init; }
    public double Dividend { get; init; }
    public double DividendYield { get; init; }
    public double DividendPerShare { get; init; }
    public required string DividendDate { get; init; }
    public double DividendPayment { get; init; }

    private static double Range(Random rng, double min, double max) => min + (rng.NextDouble() * (max - min));

    private static char Letter(Random rng) => (char)rng.Next('A', 'Z' + 1);

    public static Quote Random(Random rng)
    {
        // simulate a base price in a realistic range
        double prevClose = Range(rng, 100, 200);
        double change = Range(rng, -5, 5);
        double lastDone = prevClose + change;
        double open = prevClose + Range(rng, -3, 3);
        double high = Math.Max(prevClose + Range(rng, 0, 10), open);
        double low = Math.Min(prevClose - Range(rng, 0, 10), open);
        var timestamp = TimeSpan.FromSeconds(rng.Next(0, 86400));
        long volume = rng.NextInt64(1_000_000, 100_000_000);
        double turnover = lastDone * volume;
        string symbol = (rng.Next(2) == 0
            ? FormattableString.Invariant($"{rng.Next(100, 1000):D3}.{rng.Next(0, 10)}")
            : $"{Letter(rng)}{Letter(rng)}") + $".{Letter(rng)}";
        string name = FormattableString.Invariant($"{symbol} {rng.Next(1, 100)} - #{rng.Next(10000, 100000)}");
        double ttm = Range(rng, 0, 10);
        double marketCap = Range(rng, 1_000_000, 10_000_000);
        double floatCap = marketCap + Range(rng, 1_000, 10_000);
        double shares = Range(rng, 100, 1000);
        double pb = marketCap / shares;
        double pe = marketCap / shares;
        double eps = marketCap / shares;
        return new Quote
        {
            Name = name,
            Symbol = symbol,
            LastDone = lastDone,
            PrevClose = prevClose,
            Open = open,
            High = high,
            Low = low,
            Timestamp = timestamp,
            Volume = volume,
            Turnover = turnover,
            Pb = pb,
            Pe = pe,
            Eps = eps,
            Ttm = ttm,
            MarketCap = marketCap,
            FloatCap = floatCap,
            Shares = shares,
            Dividend = Range(rng, 0, 10),
            DividendYield = Range(rng, 0, 10),
            DividendPerShare = Range(rng, 0, 10),
            DividendDate = FormattableString.Invariant($"{rng.Next(2000, 2023)}-{rng.Next(1, 12)}-{rng.Next(1, 28)}"),
            DividendPayment = Range(rng, 0, 10),
        };
    }

    public double Change => (LastDone - PrevClose) / PrevClose * 100.0;

    public Hsla ChangeColor => Change > 0 ? Green() : Red();

    public double TurnoverRatio => Volume / Turnover * 100.0;
}
