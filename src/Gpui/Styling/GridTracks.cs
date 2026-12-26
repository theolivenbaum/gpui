using System.Collections.Immutable;

namespace Gpui;

// Port-only: CSS grid track lists, placement keywords and auto flow on top of the Taffy port in Gpui.Layout, which
// implements all of them. Rust GPUI exposes only `grid_cols(n)`/`grid_rows(n)` (GridTemplate), which keep working
// unchanged; these are opt-in and take precedence over GridTemplate when set. Line names are not supported (the layout
// engine resolves numeric lines and spans only).

/// <summary>Which variant a <see cref="GridTrackBreadth"/> holds.</summary>
public enum GridTrackBreadthKind : byte
{
    /// <summary><c>auto</c>.</summary>
    Auto,
    /// <summary>A length or a percentage of the grid container (<see cref="GridTrackBreadth.Length"/>).</summary>
    Definite,
    /// <summary><c>min-content</c>.</summary>
    MinContent,
    /// <summary><c>max-content</c>.</summary>
    MaxContent,
    /// <summary>A flexible share of the leftover space (<c>&lt;n&gt;fr</c>). Only valid as a track's maximum.</summary>
    Fr,
    /// <summary><c>fit-content(&lt;length-percentage&gt;)</c>. Only valid as a track's maximum.</summary>
    FitContent,
}

/// <summary>
/// Port-only: one end of a grid track's size range (an argument of CSS <c>minmax()</c>).
/// <c>default</c> is <c>auto</c>.
/// </summary>
public readonly record struct GridTrackBreadth
{
    private GridTrackBreadth(GridTrackBreadthKind kind, DefiniteLength length, float flex)
    {
        Kind = kind;
        Length = length;
        Flex = flex;
    }

    /// <summary>The variant.</summary>
    public GridTrackBreadthKind Kind { get; }

    /// <summary>The length of <see cref="GridTrackBreadthKind.Definite"/> and the limit of <see cref="GridTrackBreadthKind.FitContent"/>.</summary>
    public DefiniteLength Length { get; }

    /// <summary>The flex factor of <see cref="GridTrackBreadthKind.Fr"/>.</summary>
    public float Flex { get; }

    public static GridTrackBreadth Auto => default;

    public static GridTrackBreadth MinContent => new(GridTrackBreadthKind.MinContent, default, 0);

    public static GridTrackBreadth MaxContent => new(GridTrackBreadthKind.MaxContent, default, 0);

    /// <summary>A length or a percentage (<see cref="DefiniteLength.Fraction"/>) of the container's size.</summary>
    public static GridTrackBreadth Definite(DefiniteLength length) => new(GridTrackBreadthKind.Definite, length, 0);

    /// <summary><c>&lt;flex&gt;fr</c>.</summary>
    public static GridTrackBreadth Fr(float flex) => new(GridTrackBreadthKind.Fr, default, flex);

    /// <summary><c>fit-content(limit)</c>.</summary>
    public static GridTrackBreadth FitContent(DefiniteLength limit) => new(GridTrackBreadthKind.FitContent, limit, 0);

    public static implicit operator GridTrackBreadth(Pixels px) => Definite(px);

    public static implicit operator GridTrackBreadth(Rems rems) => Definite(rems);

    public static implicit operator GridTrackBreadth(DefiniteLength length) => Definite(length);

    public override string ToString() => Kind switch
    {
        GridTrackBreadthKind.Auto => "auto",
        GridTrackBreadthKind.Definite => Length.ToString(),
        GridTrackBreadthKind.MinContent => "min-content",
        GridTrackBreadthKind.MaxContent => "max-content",
        GridTrackBreadthKind.Fr => $"{Flex}fr",
        GridTrackBreadthKind.FitContent => $"fit-content({Length})",
    };
}

/// <summary>
/// Port-only: the size of one grid track, <c>minmax(Min, Max)</c>. A plain CSS track size maps as CSS does:
/// <c>100px</c> is <c>minmax(100px, 100px)</c>, <c>1fr</c> is <c>minmax(auto, 1fr)</c>, <c>fit-content(x)</c> is
/// <c>minmax(auto, fit-content(x))</c>. <c>default</c> is <c>auto</c>.
/// </summary>
public readonly record struct GridTrack
{
    private GridTrack(GridTrackBreadth min, GridTrackBreadth max)
    {
        Min = min;
        Max = max;
    }

    public GridTrackBreadth Min { get; }

    public GridTrackBreadth Max { get; }

    public static GridTrack Auto => default;

    public static GridTrack MinContent => new(GridTrackBreadth.MinContent, GridTrackBreadth.MinContent);

    public static GridTrack MaxContent => new(GridTrackBreadth.MaxContent, GridTrackBreadth.MaxContent);

    /// <summary>A fixed length or percentage track (<c>100px</c>, <c>25%</c>).</summary>
    public static GridTrack Definite(DefiniteLength length) => new(GridTrackBreadth.Definite(length), GridTrackBreadth.Definite(length));

    /// <summary>A percentage of the container (<c>Percent(25)</c> is <c>25%</c>).</summary>
    public static GridTrack Percent(float percent) => Definite(DefiniteLength.Fraction(percent / 100f));

    /// <summary><c>&lt;flex&gt;fr</c> (<c>minmax(auto, &lt;flex&gt;fr)</c>).</summary>
    public static GridTrack Fr(float flex) => new(GridTrackBreadth.Auto, GridTrackBreadth.Fr(flex));

    /// <summary><c>fit-content(limit)</c>.</summary>
    public static GridTrack FitContent(DefiniteLength limit) => new(GridTrackBreadth.Auto, GridTrackBreadth.FitContent(limit));

    /// <summary><c>minmax(min, max)</c>. The minimum can't be <c>fr</c> or <c>fit-content()</c> (invalid CSS).</summary>
    public static GridTrack MinMax(GridTrackBreadth min, GridTrackBreadth max)
    {
        if (min.Kind is GridTrackBreadthKind.Fr or GridTrackBreadthKind.FitContent)
        {
            throw new ArgumentException("A track's minimum can't be fr or fit-content()", nameof(min));
        }
        return new GridTrack(min, max);
    }

    public static implicit operator GridTrack(Pixels px) => Definite(px);

    public static implicit operator GridTrack(Rems rems) => Definite(rems);

    public static implicit operator GridTrack(DefiniteLength length) => Definite(length);

    public override string ToString() => Min == Max ? Min.ToString()
        : Min.Kind == GridTrackBreadthKind.Auto && Max.Kind is GridTrackBreadthKind.Fr or GridTrackBreadthKind.FitContent ? Max.ToString()
        : $"minmax({Min}, {Max})";
}

/// <summary>Which variant a <see cref="GridRepetition"/> holds.</summary>
public enum GridRepetitionKind : byte
{
    /// <summary>A fixed number of repetitions.</summary>
    Count,
    /// <summary><c>auto-fill</c>: as many repetitions as fit; empty tracks are kept.</summary>
    AutoFill,
    /// <summary><c>auto-fit</c>: as many repetitions as fit; empty tracks collapse.</summary>
    AutoFit,
}

/// <summary>Port-only: the first argument of CSS <c>repeat()</c>.</summary>
public readonly record struct GridRepetition(GridRepetitionKind Kind, ushort Count = 0)
{
    public static GridRepetition Times(ushort count) => new(GridRepetitionKind.Count, count);

    public static GridRepetition AutoFill => new(GridRepetitionKind.AutoFill);

    public static GridRepetition AutoFit => new(GridRepetitionKind.AutoFit);

    public static implicit operator GridRepetition(ushort count) => Times(count);

    public override string ToString() => Kind switch
    {
        GridRepetitionKind.Count => $"{Count}",
        GridRepetitionKind.AutoFill => "auto-fill",
        GridRepetitionKind.AutoFit => "auto-fit",
    };
}

/// <summary>
/// Port-only: one entry of a <see cref="GridTrackList"/>: a single <see cref="GridTrack"/> or a
/// <c>repeat(count, tracks...)</c>.
/// </summary>
public readonly struct GridTrackEntry : IEquatable<GridTrackEntry>
{
    private GridTrackEntry(GridTrack track, GridRepetition? repetition, ImmutableArray<GridTrack> tracks)
    {
        Track = track;
        Repetition = repetition;
        RepeatedTracks = tracks;
    }

    /// <summary>The track of a single-track entry.</summary>
    public GridTrack Track { get; }

    /// <summary>The repetition of a <c>repeat()</c>, or null for a single track.</summary>
    public GridRepetition? Repetition { get; }

    /// <summary>The tracks a <c>repeat()</c> repeats (empty for a single track).</summary>
    public ImmutableArray<GridTrack> RepeatedTracks { get; }

    public static GridTrackEntry Single(GridTrack track) => new(track, null, []);

    /// <summary><c>repeat(repetition, tracks...)</c>; needs at least one track.</summary>
    public static GridTrackEntry Repeat(GridRepetition repetition, params ReadOnlySpan<GridTrack> tracks)
    {
        if (tracks.IsEmpty)
        {
            throw new ArgumentException("repeat() needs at least one track", nameof(tracks));
        }
        return new GridTrackEntry(default, repetition, [.. tracks]);
    }

    public static implicit operator GridTrackEntry(GridTrack track) => Single(track);

    public static implicit operator GridTrackEntry(Pixels px) => Single(px);

    public static implicit operator GridTrackEntry(Rems rems) => Single(rems);

    public static implicit operator GridTrackEntry(DefiniteLength length) => Single(length);

    public bool Equals(GridTrackEntry other) =>
        Track == other.Track && Repetition == other.Repetition && RepeatedTracks.AsSpan().SequenceEqual(other.RepeatedTracks.AsSpan());

    public override bool Equals(object? obj) => obj is GridTrackEntry other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Track);
        hash.Add(Repetition);
        foreach (GridTrack track in RepeatedTracks.AsSpan())
        {
            hash.Add(track);
        }
        return hash.ToHashCode();
    }

    public static bool operator ==(GridTrackEntry left, GridTrackEntry right) => left.Equals(right);

    public static bool operator !=(GridTrackEntry left, GridTrackEntry right) => !left.Equals(right);

    public override string ToString() => Repetition is { } r ? $"repeat({r}, {string.Join(" ", RepeatedTracks)})" : Track.ToString();
}

/// <summary>
/// Port-only: an immutable CSS track list (<c>grid-template-columns</c>, <c>grid-auto-rows</c>, ...). Build it once and
/// keep it (a static field, or a field of the view): the layout engine converts it to device pixels once per rem size
/// and scale factor and caches the result on the instance. Equal lists compare equal.
/// </summary>
public sealed class GridTrackList : IEquatable<GridTrackList>
{
    private readonly int _hash;
    private Converted? _converted;

    private GridTrackList(ImmutableArray<GridTrackEntry> entries)
    {
        Entries = entries;
        var hash = new HashCode();
        foreach (GridTrackEntry entry in entries.AsSpan())
        {
            hash.Add(entry);
        }
        _hash = hash.ToHashCode();
    }

    /// <summary>The entries, in order.</summary>
    public ImmutableArray<GridTrackEntry> Entries { get; }

    /// <summary>A list of <paramref name="entries"/> (tracks convert implicitly: <c>GridTrackList.Of(Px(200), GridTrack.Fr(1))</c>).</summary>
    public static GridTrackList Of(params ReadOnlySpan<GridTrackEntry> entries) => new([.. entries]);

    /// <summary>A list of a single <c>repeat(repetition, tracks...)</c>.</summary>
    public static GridTrackList Repeat(GridRepetition repetition, params ReadOnlySpan<GridTrack> tracks) =>
        new([GridTrackEntry.Repeat(repetition, tracks)]);

    public bool Equals(GridTrackList? other) =>
        other is not null && (ReferenceEquals(this, other) || (_hash == other._hash && Entries.AsSpan().SequenceEqual(other.Entries.AsSpan())));

    public override bool Equals(object? obj) => Equals(obj as GridTrackList);

    public override int GetHashCode() => _hash;

    public override string ToString() => string.Join(" ", Entries);

    /// <summary>The layout engine's form of this list for <paramref name="key"/>, built once per key.</summary>
    internal T GetConverted<T>(ConversionKey key, Func<GridTrackList, ConversionKey, T> convert) where T : notnull
    {
        if (_converted is { } c && c.Key == key && c.Value is T value)
        {
            return value;
        }
        value = convert(this, key);
        _converted = new Converted(key, value);
        return value;
    }

    internal readonly record struct ConversionKey(float RemSize, float ScaleFactor, bool AutoTracks);

    private sealed record Converted(ConversionKey Key, object Value);
}

/// <summary>
/// Port-only: how auto-placed grid items flow (CSS <c>grid-auto-flow</c>). Without one, a grid flows by rows as in
/// Rust GPUI.
/// </summary>
public enum GridAutoFlow : byte
{
    /// <summary><c>row</c>: fill each row in turn.</summary>
    Row,
    /// <summary><c>column</c>: fill each column in turn.</summary>
    Column,
    /// <summary><c>row dense</c>.</summary>
    RowDense,
    /// <summary><c>column dense</c>.</summary>
    ColumnDense,
}
