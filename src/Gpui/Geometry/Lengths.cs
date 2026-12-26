namespace Gpui;

public enum AbsoluteLengthKind : byte
{
    Pixels,
    Rems,
}

/// <summary>A length that does not depend on the parent's size: pixels or rems.</summary>
public readonly record struct AbsoluteLength(AbsoluteLengthKind Kind, float Value)
{
    public static AbsoluteLength Zero => default;

    public static implicit operator AbsoluteLength(Pixels px) => new(AbsoluteLengthKind.Pixels, px.Value);

    public static implicit operator AbsoluteLength(Rems rems) => new(AbsoluteLengthKind.Rems, rems.Value);

    public bool IsZero => Value == 0;

    public Pixels ToPixels(Pixels remSize) => Kind switch
    {
        AbsoluteLengthKind.Pixels => new Pixels(Value),
        AbsoluteLengthKind.Rems => new Pixels(Value * remSize.Value),
    };

    public override string ToString() => Kind switch
    {
        AbsoluteLengthKind.Pixels => new Pixels(Value).ToString(),
        AbsoluteLengthKind.Rems => new Rems(Value).ToString(),
    };
}

public enum DefiniteLengthKind : byte
{
    Absolute,
    Fraction,
    /// <summary>
    /// Port-only: CSS <c>calc(p% + length)</c>, a fraction of the parent's size plus an absolute length (both
    /// <see cref="DefiniteLength.FractionValue"/> and <see cref="DefiniteLength.Absolute"/>). Like a fraction, it
    /// doesn't resolve against an indefinite size.
    /// </summary>
    Calc,
}

/// <summary>An absolute length or a fraction of the parent's size (or, port-only, their sum).</summary>
public readonly record struct DefiniteLength(DefiniteLengthKind Kind, AbsoluteLength Absolute, float FractionValue)
{
    public static DefiniteLength Zero => default;

    public static DefiniteLength Fraction(float fraction) => new(DefiniteLengthKind.Fraction, default, fraction);

    /// <summary>
    /// Port-only: CSS <c>calc()</c> of a fraction of the parent's size and an absolute length, e.g.
    /// <c>DefiniteLength.Calc(1f, Px(-12))</c> for <c>calc(100% - 12px)</c>.
    /// </summary>
    public static DefiniteLength Calc(float fraction, AbsoluteLength offset) => new(DefiniteLengthKind.Calc, offset, fraction);

    public static implicit operator DefiniteLength(Pixels px) => new(DefiniteLengthKind.Absolute, px, 0);

    public static implicit operator DefiniteLength(Rems rems) => new(DefiniteLengthKind.Absolute, rems, 0);

    public static implicit operator DefiniteLength(AbsoluteLength abs) => new(DefiniteLengthKind.Absolute, abs, 0);

    public bool IsZero => Kind switch
    {
        DefiniteLengthKind.Absolute => Absolute.IsZero,
        DefiniteLengthKind.Fraction => FractionValue == 0,
        DefiniteLengthKind.Calc => FractionValue == 0 && Absolute.IsZero,
    };

    public Pixels ToPixels(AbsoluteLength baseSize, Pixels remSize) => Kind switch
    {
        DefiniteLengthKind.Absolute => Absolute.ToPixels(remSize),
        DefiniteLengthKind.Fraction => baseSize.ToPixels(remSize) * FractionValue,
        DefiniteLengthKind.Calc => (baseSize.ToPixels(remSize) * FractionValue) + Absolute.ToPixels(remSize),
    };

    public override string ToString() => Kind switch
    {
        DefiniteLengthKind.Absolute => Absolute.ToString(),
        DefiniteLengthKind.Fraction => $"{FractionValue * 100}%",
        DefiniteLengthKind.Calc => $"calc({FractionValue * 100}% + {Absolute})",
    };
}

public enum LengthKind : byte
{
    Definite,
    Auto,
}

/// <summary>A definite length or <c>auto</c>.</summary>
public readonly record struct Length(LengthKind Kind, DefiniteLength Definite)
{
    public static Length Auto => new(LengthKind.Auto, default);

    public static Length Zero => new(LengthKind.Definite, default);

    public static implicit operator Length(Pixels px) => new(LengthKind.Definite, px);

    public static implicit operator Length(Rems rems) => new(LengthKind.Definite, rems);

    public static implicit operator Length(DefiniteLength d) => new(LengthKind.Definite, d);

    public static implicit operator Length(AbsoluteLength a) => new(LengthKind.Definite, a);

    public static Length Relative(float fraction) => DefiniteLength.Fraction(fraction);

    public static Length Full => DefiniteLength.Fraction(1f);

    /// <summary>Port-only: CSS <c>calc(fraction × 100% + offset)</c>, e.g. <c>Length.Calc(1f, Px(-12))</c> for <c>calc(100% - 12px)</c>.</summary>
    public static Length Calc(float fraction, AbsoluteLength offset) => DefiniteLength.Calc(fraction, offset);

    public override string ToString() => Kind switch
    {
        LengthKind.Definite => Definite.ToString(),
        LengthKind.Auto => "auto",
    };
}
