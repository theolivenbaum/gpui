using System.Collections.Immutable;

namespace Gpui.Layout;

// Port of the style types in taffy/src/style/grid.rs (Taffy 0.16.1), without named lines, areas and calc().

/// <summary>
/// Whether auto-placed grid items fill rows or columns, and whether the dense packing algorithm is used.
/// Port of <c>taffy::style::GridAutoFlow</c>.
/// </summary>
public enum GridAutoFlow : byte
{
    /// <summary>Fill each row in turn, adding rows as needed (the default).</summary>
    Row,
    /// <summary>Fill each column in turn, adding columns as needed.</summary>
    Column,
    /// <summary><see cref="Row"/> with dense packing: later small items fill earlier holes.</summary>
    RowDense,
    /// <summary><see cref="Column"/> with dense packing.</summary>
    ColumnDense,
}

/// <summary>Which variant a <see cref="GridPlacement"/> holds.</summary>
public enum GridPlacementKind : byte
{
    /// <summary>Placed by the auto-placement algorithm (the default).</summary>
    Auto,
    /// <summary>At a grid line: 1-based from the start, negative counts from the end of the explicit grid.</summary>
    Line,
    /// <summary>Spans a number of tracks.</summary>
    Span,
}

/// <summary>
/// One end of a grid item's placement in an axis (<c>grid-row-start</c> and so on). Port of
/// <c>taffy::style::GridPlacement</c> without named lines. <c>default</c> is <see cref="Auto"/>.
/// </summary>
public readonly record struct GridPlacement
{
    private GridPlacement(GridPlacementKind kind, short value)
    {
        Kind = kind;
        Value = value;
    }

    /// <summary>The variant.</summary>
    public GridPlacementKind Kind { get; }

    /// <summary>The line index for <see cref="GridPlacementKind.Line"/>, the track count for a span, else zero.</summary>
    public short Value { get; }

    /// <summary>Auto placement.</summary>
    public static GridPlacement Auto => default;

    /// <summary>
    /// At grid line <paramref name="index"/>: 1 is the first line, -1 the last line of the explicit grid. Line 0 is
    /// invalid and treated as auto.
    /// </summary>
    public static GridPlacement Line(short index) => new(GridPlacementKind.Line, index);

    /// <summary>Spans <paramref name="tracks"/> tracks.</summary>
    public static GridPlacement Span(ushort tracks) => new(GridPlacementKind.Span, checked((short)tracks));

    public override string ToString() => Kind switch
    {
        GridPlacementKind.Auto => "auto",
        GridPlacementKind.Line => $"{Value}",
        GridPlacementKind.Span => $"span {Value}",
        _ => "?",
    };
}

/// <summary>Which variant a <see cref="MinTrackSizingFunction"/> holds.</summary>
public enum MinTrackSizingKind : byte
{
    Auto,
    Length,
    Percent,
    MinContent,
    MaxContent,
}

/// <summary>
/// The minimum of a track's size range (the first argument of <c>minmax()</c>). Port of
/// <c>taffy::style::MinTrackSizingFunction</c>. <c>default</c> is <see cref="Auto"/>.
/// </summary>
public readonly record struct MinTrackSizingFunction
{
    private MinTrackSizingFunction(MinTrackSizingKind kind, float value)
    {
        Kind = kind;
        Value = value;
    }

    /// <summary>The variant.</summary>
    public MinTrackSizingKind Kind { get; }

    /// <summary>The length, or the fraction for a percentage; zero otherwise.</summary>
    public float Value { get; }

    public static MinTrackSizingFunction Auto => default;
    public static MinTrackSizingFunction Zero => Length(0f);
    public static MinTrackSizingFunction MinContent => new(MinTrackSizingKind.MinContent, 0f);
    public static MinTrackSizingFunction MaxContent => new(MinTrackSizingKind.MaxContent, 0f);
    public static MinTrackSizingFunction Length(float value) => new(MinTrackSizingKind.Length, value);
    public static MinTrackSizingFunction Percent(float fraction) => new(MinTrackSizingKind.Percent, fraction);

    public static implicit operator MinTrackSizingFunction(LengthPercentage value) => value.Kind switch
    {
        DimensionKind.Length => Length(value.Value),
        DimensionKind.Percent => Percent(value.Value),
        DimensionKind.Calc => throw new NotSupportedException("calc() track sizes aren't supported"),
        DimensionKind.Auto => Auto,
        _ => throw new InvalidOperationException("invalid LengthPercentage"),
    };

    internal bool IsAuto => Kind == MinTrackSizingKind.Auto;

    internal bool IsMinContent => Kind == MinTrackSizingKind.MinContent;

    internal bool IsMaxContent => Kind == MinTrackSizingKind.MaxContent;

    internal bool IsMinOrMaxContent => Kind is MinTrackSizingKind.MinContent or MinTrackSizingKind.MaxContent;

    /// <summary>Auto, or a percentage that cannot be resolved because the parent size is indefinite.</summary>
    internal bool BehavesAsAuto(float? parentSize) => Kind == MinTrackSizingKind.Auto || (parentSize is null && UsesPercentage);

    internal bool IsLengthOrPercentage => Kind is MinTrackSizingKind.Length or MinTrackSizingKind.Percent;

    internal bool IsIntrinsic => Kind switch
    {
        MinTrackSizingKind.Auto or MinTrackSizingKind.MinContent or MinTrackSizingKind.MaxContent => true,
        MinTrackSizingKind.Length or MinTrackSizingKind.Percent => false,
        _ => throw new InvalidOperationException("invalid MinTrackSizingFunction"),
    };

    internal bool UsesPercentage => Kind == MinTrackSizingKind.Percent;

    internal float? DefiniteValue(float? parentSize) => Kind switch
    {
        MinTrackSizingKind.Length => Value,
        MinTrackSizingKind.Percent => parentSize * Value,
        MinTrackSizingKind.Auto or MinTrackSizingKind.MinContent or MinTrackSizingKind.MaxContent => null,
        _ => throw new InvalidOperationException("invalid MinTrackSizingFunction"),
    };

    internal float? ResolvedPercentageSize(float parentSize) => Kind == MinTrackSizingKind.Percent ? Value * parentSize : null;

    public override string ToString() => Kind switch
    {
        MinTrackSizingKind.Auto => "auto",
        MinTrackSizingKind.Length => $"{Value}",
        MinTrackSizingKind.Percent => $"{Value * 100}%",
        MinTrackSizingKind.MinContent => "min-content",
        MinTrackSizingKind.MaxContent => "max-content",
        _ => "?",
    };
}

/// <summary>Which variant a <see cref="MaxTrackSizingFunction"/> holds.</summary>
public enum MaxTrackSizingKind : byte
{
    Auto,
    Length,
    Percent,
    MinContent,
    MaxContent,
    /// <summary><c>fit-content(&lt;length&gt;)</c>.</summary>
    FitContentLength,
    /// <summary><c>fit-content(&lt;percentage&gt;)</c>.</summary>
    FitContentPercent,
    /// <summary>A flexible <c>fr</c> share of the leftover space.</summary>
    Fr,
}

/// <summary>
/// The maximum of a track's size range (the second argument of <c>minmax()</c>). Port of
/// <c>taffy::style::MaxTrackSizingFunction</c>. <c>default</c> is <see cref="Auto"/>.
/// </summary>
public readonly record struct MaxTrackSizingFunction
{
    private MaxTrackSizingFunction(MaxTrackSizingKind kind, float value)
    {
        Kind = kind;
        Value = value;
    }

    /// <summary>The variant.</summary>
    public MaxTrackSizingKind Kind { get; }

    /// <summary>The length, fraction, fit-content limit or flex factor; zero otherwise.</summary>
    public float Value { get; }

    public static MaxTrackSizingFunction Auto => default;
    public static MaxTrackSizingFunction Zero => Length(0f);
    public static MaxTrackSizingFunction MinContent => new(MaxTrackSizingKind.MinContent, 0f);
    public static MaxTrackSizingFunction MaxContent => new(MaxTrackSizingKind.MaxContent, 0f);
    public static MaxTrackSizingFunction Length(float value) => new(MaxTrackSizingKind.Length, value);
    public static MaxTrackSizingFunction Percent(float fraction) => new(MaxTrackSizingKind.Percent, fraction);
    public static MaxTrackSizingFunction Fr(float flex) => new(MaxTrackSizingKind.Fr, flex);

    /// <summary><c>fit-content(limit)</c>.</summary>
    public static MaxTrackSizingFunction FitContent(LengthPercentage limit) => limit.Kind switch
    {
        DimensionKind.Length => new(MaxTrackSizingKind.FitContentLength, limit.Value),
        DimensionKind.Percent => new(MaxTrackSizingKind.FitContentPercent, limit.Value),
        DimensionKind.Calc => throw new NotSupportedException("calc() track sizes aren't supported"),
        DimensionKind.Auto => throw new ArgumentException("fit-content() needs a length or a percentage", nameof(limit)),
        _ => throw new InvalidOperationException("invalid LengthPercentage"),
    };

    public static implicit operator MaxTrackSizingFunction(LengthPercentage value) => value.Kind switch
    {
        DimensionKind.Length => Length(value.Value),
        DimensionKind.Percent => Percent(value.Value),
        DimensionKind.Calc => throw new NotSupportedException("calc() track sizes aren't supported"),
        DimensionKind.Auto => Auto,
        _ => throw new InvalidOperationException("invalid LengthPercentage"),
    };

    internal bool IsAuto => Kind == MaxTrackSizingKind.Auto;

    internal bool IsMinContent => Kind == MaxTrackSizingKind.MinContent;

    internal bool IsMaxContent => Kind == MaxTrackSizingKind.MaxContent;

    internal bool IsFr => Kind == MaxTrackSizingKind.Fr;

    internal bool IsFitContent => Kind is MaxTrackSizingKind.FitContentLength or MaxTrackSizingKind.FitContentPercent;

    internal bool IsMaxOrFitContent => Kind is MaxTrackSizingKind.MaxContent or MaxTrackSizingKind.FitContentLength or MaxTrackSizingKind.FitContentPercent;

    internal bool IsLengthOrPercentage => Kind is MaxTrackSizingKind.Length or MaxTrackSizingKind.Percent;

    /// <summary>Auto, max-content and fit-content(), which the spec treats as max-content.</summary>
    internal bool IsMaxContentAlike => Kind switch
    {
        MaxTrackSizingKind.Auto or MaxTrackSizingKind.MaxContent
            or MaxTrackSizingKind.FitContentLength or MaxTrackSizingKind.FitContentPercent => true,
        MaxTrackSizingKind.Length or MaxTrackSizingKind.Percent or MaxTrackSizingKind.MinContent or MaxTrackSizingKind.Fr => false,
        _ => throw new InvalidOperationException("invalid MaxTrackSizingFunction"),
    };

    internal bool IsIntrinsic => Kind switch
    {
        MaxTrackSizingKind.Auto or MaxTrackSizingKind.MinContent or MaxTrackSizingKind.MaxContent
            or MaxTrackSizingKind.FitContentLength or MaxTrackSizingKind.FitContentPercent => true,
        MaxTrackSizingKind.Length or MaxTrackSizingKind.Percent or MaxTrackSizingKind.Fr => false,
        _ => throw new InvalidOperationException("invalid MaxTrackSizingFunction"),
    };

    internal bool UsesPercentage => Kind is MaxTrackSizingKind.Percent or MaxTrackSizingKind.FitContentPercent;

    internal bool HasDefiniteValue(float? parentSize) => Kind switch
    {
        MaxTrackSizingKind.Length => true,
        MaxTrackSizingKind.Percent => parentSize.HasValue,
        MaxTrackSizingKind.Auto or MaxTrackSizingKind.MinContent or MaxTrackSizingKind.MaxContent
            or MaxTrackSizingKind.FitContentLength or MaxTrackSizingKind.FitContentPercent or MaxTrackSizingKind.Fr => false,
        _ => throw new InvalidOperationException("invalid MaxTrackSizingFunction"),
    };

    internal float? DefiniteValue(float? parentSize) => Kind switch
    {
        MaxTrackSizingKind.Length => Value,
        MaxTrackSizingKind.Percent => parentSize * Value,
        MaxTrackSizingKind.Auto or MaxTrackSizingKind.MinContent or MaxTrackSizingKind.MaxContent
            or MaxTrackSizingKind.FitContentLength or MaxTrackSizingKind.FitContentPercent or MaxTrackSizingKind.Fr => null,
        _ => throw new InvalidOperationException("invalid MaxTrackSizingFunction"),
    };

    /// <summary>The resolved fit-content() argument, or null for other functions (or an unresolvable percentage).</summary>
    internal float? FitContentLimit(float? parentSize) => Kind switch
    {
        MaxTrackSizingKind.FitContentLength => Value,
        MaxTrackSizingKind.FitContentPercent => parentSize * Value,
        _ => null,
    };

    /// <summary>The definite value, or the resolved fit-content() limit.</summary>
    internal float? DefiniteLimit(float? parentSize) => Kind switch
    {
        MaxTrackSizingKind.FitContentLength => Value,
        MaxTrackSizingKind.FitContentPercent => parentSize * Value,
        _ => DefiniteValue(parentSize),
    };

    internal float? ResolvedPercentageSize(float parentSize) => Kind == MaxTrackSizingKind.Percent ? Value * parentSize : null;

    public override string ToString() => Kind switch
    {
        MaxTrackSizingKind.Auto => "auto",
        MaxTrackSizingKind.Length => $"{Value}",
        MaxTrackSizingKind.Percent => $"{Value * 100}%",
        MaxTrackSizingKind.MinContent => "min-content",
        MaxTrackSizingKind.MaxContent => "max-content",
        MaxTrackSizingKind.FitContentLength => $"fit-content({Value})",
        MaxTrackSizingKind.FitContentPercent => $"fit-content({Value * 100}%)",
        MaxTrackSizingKind.Fr => $"{Value}fr",
        _ => "?",
    };
}

/// <summary>
/// The size range of a grid track: <c>minmax(Min, Max)</c>. Port of <c>taffy::style::TrackSizingFunction</c>.
/// <c>default</c> is <see cref="Auto"/>.
/// </summary>
public readonly record struct TrackSizingFunction(MinTrackSizingFunction Min, MaxTrackSizingFunction Max)
{
    public static TrackSizingFunction Auto => default;
    public static TrackSizingFunction Zero => Length(0f);
    public static TrackSizingFunction MinContent => new(MinTrackSizingFunction.MinContent, MaxTrackSizingFunction.MinContent);
    public static TrackSizingFunction MaxContent => new(MinTrackSizingFunction.MaxContent, MaxTrackSizingFunction.MaxContent);
    public static TrackSizingFunction Length(float value) => new(MinTrackSizingFunction.Length(value), MaxTrackSizingFunction.Length(value));
    public static TrackSizingFunction Percent(float fraction) => new(MinTrackSizingFunction.Percent(fraction), MaxTrackSizingFunction.Percent(fraction));

    /// <summary><c>&lt;flex&gt;fr</c>, which is <c>minmax(auto, &lt;flex&gt;fr)</c>.</summary>
    public static TrackSizingFunction Fr(float flex) => new(MinTrackSizingFunction.Auto, MaxTrackSizingFunction.Fr(flex));

    /// <summary><c>fit-content(limit)</c>, which is <c>minmax(auto, fit-content(limit))</c>.</summary>
    public static TrackSizingFunction FitContent(LengthPercentage limit) => new(MinTrackSizingFunction.Auto, MaxTrackSizingFunction.FitContent(limit));

    /// <summary><c>minmax(min, max)</c>.</summary>
    public static TrackSizingFunction MinMax(MinTrackSizingFunction min, MaxTrackSizingFunction max) => new(min, max);

    internal bool HasFixedComponent => Min.IsLengthOrPercentage || Max.IsLengthOrPercentage;

    public override string ToString() => $"minmax({Min}, {Max})";
}

/// <summary>Which variant a <see cref="RepetitionCount"/> holds.</summary>
public enum RepetitionKind : byte
{
    /// <summary>A fixed number of repetitions.</summary>
    Count,
    /// <summary>As many repetitions as fit the container; empty tracks are kept.</summary>
    AutoFill,
    /// <summary>As many repetitions as fit the container; empty tracks collapse.</summary>
    AutoFit,
}

/// <summary>How many times a <c>repeat()</c> repeats. Port of <c>taffy::style::RepetitionCount</c>.</summary>
public readonly record struct RepetitionCount
{
    private RepetitionCount(RepetitionKind kind, ushort count)
    {
        Kind = kind;
        Value = count;
    }

    /// <summary>The variant.</summary>
    public RepetitionKind Kind { get; }

    /// <summary>The count for <see cref="RepetitionKind.Count"/>; zero otherwise.</summary>
    public ushort Value { get; }

    public static RepetitionCount Count(ushort count) => new(RepetitionKind.Count, count);

    public static RepetitionCount AutoFill => new(RepetitionKind.AutoFill, 0);

    public static RepetitionCount AutoFit => new(RepetitionKind.AutoFit, 0);

    internal bool IsAuto => Kind is RepetitionKind.AutoFill or RepetitionKind.AutoFit;

    public override string ToString() => Kind switch
    {
        RepetitionKind.Count => $"{Value}",
        RepetitionKind.AutoFill => "auto-fill",
        RepetitionKind.AutoFit => "auto-fit",
        _ => "?",
    };
}

/// <summary>
/// One entry of <c>grid-template-rows</c>/<c>grid-template-columns</c>: a single track or a <c>repeat()</c>.
/// Port of <c>taffy::style::GridTemplateComponent</c> without line names.
/// </summary>
public readonly struct GridTemplateComponent : IEquatable<GridTemplateComponent>
{
    private GridTemplateComponent(TrackSizingFunction single, RepetitionCount? repetition, ImmutableArray<TrackSizingFunction> tracks)
    {
        Single = single;
        Repetition = repetition;
        RepeatedTracks = tracks;
    }

    /// <summary>The track of a single-track component.</summary>
    public TrackSizingFunction Single { get; }

    /// <summary>The repetition count of a <c>repeat()</c>, or null for a single track.</summary>
    public RepetitionCount? Repetition { get; }

    /// <summary>The tracks a <c>repeat()</c> repeats; empty for a single track.</summary>
    public ImmutableArray<TrackSizingFunction> RepeatedTracks { get; }

    /// <summary>Whether this is a <c>repeat()</c>.</summary>
    public bool IsRepeat => Repetition.HasValue;

    /// <summary>A single track.</summary>
    public static GridTemplateComponent Track(TrackSizingFunction track) => new(track, null, []);

    /// <summary><c>repeat(count, tracks...)</c>.</summary>
    public static GridTemplateComponent Repeat(RepetitionCount count, ImmutableArray<TrackSizingFunction> tracks) =>
        new(default, count, tracks.IsDefault ? [] : tracks);

    /// <summary><c>repeat(count, tracks...)</c>.</summary>
    public static GridTemplateComponent Repeat(RepetitionCount count, params ReadOnlySpan<TrackSizingFunction> tracks) =>
        new(default, count, [.. tracks]);

    public static implicit operator GridTemplateComponent(TrackSizingFunction track) => Track(track);

    internal bool IsAutoRepetition => Repetition is { IsAuto: true };

    internal int RepeatedTrackCount => RepeatedTracks.IsDefault ? 0 : RepeatedTracks.Length;

    internal ReadOnlySpan<TrackSizingFunction> RepeatedTrackSpan => RepeatedTracks.AsSpan();

    public bool Equals(GridTemplateComponent other) =>
        Single == other.Single
        && Repetition == other.Repetition
        && RepeatedTrackSpan.SequenceEqual(other.RepeatedTrackSpan);

    public override bool Equals(object? obj) => obj is GridTemplateComponent other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Single);
        hash.Add(Repetition);
        foreach (var track in RepeatedTrackSpan)
        {
            hash.Add(track);
        }

        return hash.ToHashCode();
    }

    public static bool operator ==(GridTemplateComponent left, GridTemplateComponent right) => left.Equals(right);

    public static bool operator !=(GridTemplateComponent left, GridTemplateComponent right) => !left.Equals(right);

    public override string ToString() => Repetition is { } count
        ? $"repeat({count}, {string.Join(", ", RepeatedTracks)})"
        : Single.ToString();
}
