using System.Runtime.CompilerServices;

namespace Gpui.Layout;

/// <summary>Which variant a <see cref="Dimension"/>-like value holds.</summary>
public enum DimensionKind : byte
{
    /// <summary>An absolute length in layout units (GPUI passes device pixels).</summary>
    Length,
    /// <summary>A fraction (0.0 to 1.0, not 0 to 100) of the containing block's size.</summary>
    Percent,
    /// <summary>
    /// Port-only: a CSS <c>calc()</c> sum of a fraction of the containing block's size and a length
    /// (<c>Value × basis + Offset</c>). Like a percentage, it doesn't resolve against an indefinite basis. Rust GPUI
    /// doesn't enable Taffy's <c>calc</c> feature; this is the subset CSS lengths such as <c>calc(100% - 12px)</c> need.
    /// </summary>
    Calc,
    /// <summary>Decided by the layout algorithm.</summary>
    Auto,
}

/// <summary>
/// Port-only: the offset of a <see cref="DimensionKind.Calc"/> value, kept beside the kind in the eight-byte dimension
/// types (whose fraction sits where a percentage keeps its own) as a 24-bit two's-complement fixed-point number with 8
/// fractional bits: steps of 1/256 layout unit, saturating at ±32,768. GPUI's offsets are whole device pixels. A plain
/// percentage has a zero offset, so percentages and calc values resolve alike, without another branch.
/// </summary>
internal static class CalcOffset
{
    private const float Scale = 1 << 8;
    private const int Max = (1 << 23) - 1;

    /// <summary>The offset in the upper 24 bits (the low byte is left for the kind).</summary>
    public static int Encode(float offset) => (int)Math.Clamp(MathF.Round(offset * Scale), -Max - 1, Max) << 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Decode(int tag) => (tag >> 8) * (1f / Scale);
}

/// <summary>A length or a percentage. Port of <c>taffy::style::LengthPercentage</c>.</summary>
public readonly record struct LengthPercentage
{
    // Two fields and eight bytes like Taffy's values, calc included: the kind is the low byte of _tag, and a calc value
    // keeps its offset in the rest of _tag (CalcOffset) and its fraction in _value, so styles don't grow and the JIT
    // still keeps these in registers.
    private readonly int _tag;
    private readonly float _value;

    private LengthPercentage(DimensionKind kind, float value)
    {
        _tag = (int)kind;
        _value = value;
    }

    private LengthPercentage(float fraction, float offset)
    {
        _tag = CalcOffset.Encode(offset) | (int)DimensionKind.Calc;
        _value = fraction;
    }

    /// <summary>Port-only: the length added to the fraction of a <see cref="DimensionKind.Calc"/> value (zero otherwise).</summary>
    public float Offset => CalcOffset.Decode(_tag);

    /// <summary>
    /// Port-only: <c>calc(fraction × 100% + offset)</c>. The offset is kept to 1/256 within ±32,768, which
    /// <see cref="CalcOffset"/> documents.
    /// </summary>
    public static LengthPercentage Calc(float fraction, float offset) => new(fraction, offset);

    /// <summary>Whether this is a length or a percentage. Never <see cref="DimensionKind.Auto"/>.</summary>
    public DimensionKind Kind => (DimensionKind)(byte)_tag;

    /// <summary>The length, or the fraction for a percentage or a calc value.</summary>
    public float Value => _value;

    /// <summary>Zero length.</summary>
    public static LengthPercentage Zero => default;

    /// <summary>An absolute length.</summary>
    public static LengthPercentage Length(float value) => new(DimensionKind.Length, value);

    /// <summary>A fraction of the containing block's width (for padding, border and margin) or of the matching axis.</summary>
    public static LengthPercentage Percent(float fraction) => new(DimensionKind.Percent, fraction);

    /// <summary>Resolves against <paramref name="basis"/>, or returns null for a percentage of an indefinite basis.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float? MaybeResolve(float? basis) => Kind switch
    {
        DimensionKind.Length => _value,
        DimensionKind.Percent or DimensionKind.Calc => basis is { } b ? (b * _value) + CalcOffset.Decode(_tag) : null,
        DimensionKind.Auto => null,
        _ => throw new InvalidOperationException("invalid LengthPercentage"),
    };

    /// <summary>Resolves against <paramref name="basis"/>, treating an unresolvable value as zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float ResolveOrZero(float? basis) => MaybeResolve(basis) ?? 0f;

    public static implicit operator LengthPercentageAuto(LengthPercentage value) => value.Kind switch
    {
        DimensionKind.Length => LengthPercentageAuto.Length(value.Value),
        DimensionKind.Percent => LengthPercentageAuto.Percent(value.Value),
        DimensionKind.Calc => LengthPercentageAuto.Calc(value.Value, value.Offset),
        DimensionKind.Auto => LengthPercentageAuto.Auto,
        _ => throw new InvalidOperationException("invalid LengthPercentage"),
    };

    public static implicit operator Dimension(LengthPercentage value) => value.Kind switch
    {
        DimensionKind.Length => Dimension.Length(value.Value),
        DimensionKind.Percent => Dimension.Percent(value.Value),
        DimensionKind.Calc => Dimension.Calc(value.Value, value.Offset),
        DimensionKind.Auto => Dimension.Auto,
        _ => throw new InvalidOperationException("invalid LengthPercentage"),
    };

    public override string ToString() => Kind switch
    {
        DimensionKind.Percent => $"{Value * 100}%",
        DimensionKind.Calc => $"calc({Value * 100}% + {Offset})",
        _ => $"{Value}",
    };
}

/// <summary>A length, a percentage or <c>auto</c>. Port of <c>taffy::style::LengthPercentageAuto</c>.</summary>
public readonly record struct LengthPercentageAuto
{
    // Two fields and eight bytes like Taffy's values, calc included: the kind is the low byte of _tag, and a calc value
    // keeps its offset in the rest of _tag (CalcOffset) and its fraction in _value, so styles don't grow and the JIT
    // still keeps these in registers.
    private readonly int _tag;
    private readonly float _value;

    private LengthPercentageAuto(DimensionKind kind, float value)
    {
        _tag = (int)kind;
        _value = value;
    }

    private LengthPercentageAuto(float fraction, float offset)
    {
        _tag = CalcOffset.Encode(offset) | (int)DimensionKind.Calc;
        _value = fraction;
    }

    /// <summary>Port-only: the length added to the fraction of a <see cref="DimensionKind.Calc"/> value (zero otherwise).</summary>
    public float Offset => CalcOffset.Decode(_tag);

    /// <summary>
    /// Port-only: <c>calc(fraction × 100% + offset)</c>. The offset is kept to 1/256 within ±32,768, which
    /// <see cref="CalcOffset"/> documents.
    /// </summary>
    public static LengthPercentageAuto Calc(float fraction, float offset) => new(fraction, offset);

    /// <summary>The variant.</summary>
    public DimensionKind Kind => (DimensionKind)(byte)_tag;

    /// <summary>The length, or the fraction for a percentage or a calc value. Zero for auto.</summary>
    public float Value => _value;

    /// <summary>Zero length (the default).</summary>
    public static LengthPercentageAuto Zero => default;

    /// <summary>Auto.</summary>
    public static LengthPercentageAuto Auto => new(DimensionKind.Auto, 0f);

    /// <summary>An absolute length.</summary>
    public static LengthPercentageAuto Length(float value) => new(DimensionKind.Length, value);

    /// <summary>A fraction of the containing block's size.</summary>
    public static LengthPercentageAuto Percent(float fraction) => new(DimensionKind.Percent, fraction);

    /// <summary>Whether this is <see cref="Auto"/>.</summary>
    public bool IsAuto => Kind == DimensionKind.Auto;

    /// <summary>Resolves against <paramref name="basis"/>; null for auto or a percentage of an indefinite basis.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float? MaybeResolve(float? basis) => Kind switch
    {
        DimensionKind.Length => _value,
        DimensionKind.Percent or DimensionKind.Calc => basis is { } b ? (b * _value) + CalcOffset.Decode(_tag) : null,
        DimensionKind.Auto => null,
        _ => throw new InvalidOperationException("invalid LengthPercentageAuto"),
    };

    /// <summary>Resolves against <paramref name="basis"/>, treating an unresolvable value as zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float ResolveOrZero(float? basis) => MaybeResolve(basis) ?? 0f;

    /// <summary>
    /// Like <see cref="MaybeResolve"/>, but a percentage of an indefinite basis resolves to zero, and only
    /// auto is null. Port of Taffy's <c>resolve_to_option</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float? ResolveToOption(float basis) => Kind switch
    {
        DimensionKind.Length => _value,
        DimensionKind.Percent or DimensionKind.Calc => (basis * _value) + CalcOffset.Decode(_tag),
        DimensionKind.Auto => null,
        _ => throw new InvalidOperationException("invalid LengthPercentageAuto"),
    };

    public static implicit operator Dimension(LengthPercentageAuto value) => value.Kind switch
    {
        DimensionKind.Length => Dimension.Length(value.Value),
        DimensionKind.Percent => Dimension.Percent(value.Value),
        DimensionKind.Calc => Dimension.Calc(value.Value, value.Offset),
        DimensionKind.Auto => Dimension.Auto,
        _ => throw new InvalidOperationException("invalid LengthPercentageAuto"),
    };

    public override string ToString() => Kind switch
    {
        DimensionKind.Length => $"{Value}",
        DimensionKind.Percent => $"{Value * 100}%",
        DimensionKind.Calc => $"calc({Value * 100}% + {Offset})",
        DimensionKind.Auto => "auto",
        _ => "?",
    };
}

/// <summary>A size: a length, a percentage or <c>auto</c>. Port of <c>taffy::style::Dimension</c>.</summary>
public readonly record struct Dimension
{
    // Two fields and eight bytes like Taffy's values, calc included: the kind is the low byte of _tag, and a calc value
    // keeps its offset in the rest of _tag (CalcOffset) and its fraction in _value, so styles don't grow and the JIT
    // still keeps these in registers.
    private readonly int _tag;
    private readonly float _value;

    private Dimension(DimensionKind kind, float value)
    {
        _tag = (int)kind;
        _value = value;
    }

    private Dimension(float fraction, float offset)
    {
        _tag = CalcOffset.Encode(offset) | (int)DimensionKind.Calc;
        _value = fraction;
    }

    /// <summary>Port-only: the length added to the fraction of a <see cref="DimensionKind.Calc"/> value (zero otherwise).</summary>
    public float Offset => CalcOffset.Decode(_tag);

    /// <summary>
    /// Port-only: <c>calc(fraction × 100% + offset)</c>. The offset is kept to 1/256 within ±32,768, which
    /// <see cref="CalcOffset"/> documents.
    /// </summary>
    public static Dimension Calc(float fraction, float offset) => new(fraction, offset);

    /// <summary>The variant.</summary>
    public DimensionKind Kind => (DimensionKind)(byte)_tag;

    /// <summary>The length, or the fraction for a percentage or a calc value. Zero for auto.</summary>
    public float Value => _value;

    /// <summary>Auto (the default for sizes).</summary>
    public static Dimension Auto => new(DimensionKind.Auto, 0f);

    /// <summary>Zero length.</summary>
    public static Dimension Zero => default;

    /// <summary>An absolute length.</summary>
    public static Dimension Length(float value) => new(DimensionKind.Length, value);

    /// <summary>A fraction of the containing block's size in the same axis.</summary>
    public static Dimension Percent(float fraction) => new(DimensionKind.Percent, fraction);

    /// <summary>Whether this is <see cref="Auto"/>.</summary>
    public bool IsAuto => Kind == DimensionKind.Auto;

    /// <summary>Resolves against <paramref name="basis"/>; null for auto or a percentage of an indefinite basis.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float? MaybeResolve(float? basis) => Kind switch
    {
        DimensionKind.Length => _value,
        DimensionKind.Percent or DimensionKind.Calc => basis is { } b ? (b * _value) + CalcOffset.Decode(_tag) : null,
        DimensionKind.Auto => null,
        _ => throw new InvalidOperationException("invalid Dimension"),
    };

    public override string ToString() => Kind switch
    {
        DimensionKind.Length => $"{Value}",
        DimensionKind.Percent => $"{Value * 100}%",
        DimensionKind.Calc => $"calc({Value * 100}% + {Offset})",
        DimensionKind.Auto => "auto",
        _ => "?",
    };
}

/// <summary>Which variant an <see cref="AvailableSpace"/> holds.</summary>
public enum AvailableSpaceKind : byte
{
    /// <summary>A definite amount of space.</summary>
    Definite,
    /// <summary>Size to the min-content size.</summary>
    MinContent,
    /// <summary>Size to the max-content size.</summary>
    MaxContent,
}

/// <summary>The space a node may lay out into. Port of <c>taffy::style::AvailableSpace</c>.</summary>
public readonly record struct AvailableSpace
{
    private AvailableSpace(AvailableSpaceKind kind, float value)
    {
        Kind = kind;
        Value = value;
    }

    /// <summary>The variant.</summary>
    public AvailableSpaceKind Kind { get; }

    /// <summary>The amount of space for <see cref="AvailableSpaceKind.Definite"/>; zero otherwise.</summary>
    public float Value { get; }

    // Rust's f32::EPSILON (machine epsilon), not .NET's float.Epsilon (smallest subnormal).
    private const float RustF32Epsilon = 1.1920929E-07f;

    /// <summary>A definite amount of space.</summary>
    public static AvailableSpace Definite(float value) => new(AvailableSpaceKind.Definite, value);

    /// <summary>Lay out at min-content size.</summary>
    public static AvailableSpace MinContent => new(AvailableSpaceKind.MinContent, 0f);

    /// <summary>Lay out at max-content size.</summary>
    public static AvailableSpace MaxContent => new(AvailableSpaceKind.MaxContent, 0f);

    /// <summary>Whether this is a definite amount.</summary>
    public bool IsDefinite => Kind == AvailableSpaceKind.Definite;

    /// <summary>The definite amount, or null.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float? AsOption() => Kind == AvailableSpaceKind.Definite ? Value : null;

    /// <summary>Converts <paramref name="value"/> to definite space, or returns this when it is null.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AvailableSpace MaybeSet(float? value) => value is { } v ? Definite(v) : this;

    /// <summary>Whether two available spaces are equal, comparing definite values with a tolerance.</summary>
    public bool IsRoughlyEqual(AvailableSpace other) => (Kind, other.Kind) switch
    {
        (AvailableSpaceKind.Definite, AvailableSpaceKind.Definite) => MathF.Abs(Value - other.Value) < RustF32Epsilon,
        (AvailableSpaceKind.MinContent, AvailableSpaceKind.MinContent) => true,
        (AvailableSpaceKind.MaxContent, AvailableSpaceKind.MaxContent) => true,
        _ => false,
    };

    public static implicit operator AvailableSpace(float value) => Definite(value);

    public override string ToString() => Kind switch
    {
        AvailableSpaceKind.Definite => $"Definite({Value})",
        AvailableSpaceKind.MinContent => "MinContent",
        AvailableSpaceKind.MaxContent => "MaxContent",
        _ => "?",
    };
}
