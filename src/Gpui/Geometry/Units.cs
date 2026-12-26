using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Gpui;

/// <summary>Arithmetic shared by every unit type, so geometry can be generic over units.</summary>
public interface IUnit<T> :
    IAdditionOperators<T, T, T>,
    ISubtractionOperators<T, T, T>,
    IUnaryNegationOperators<T, T>,
    IMultiplyOperators<T, float, T>,
    IDivisionOperators<T, float, T>,
    IComparisonOperators<T, T, bool>,
    IEquatable<T>
    where T : struct, IUnit<T>
{
    static abstract T Zero { get; }

    static abstract T FromFloat(float value);

    float ToFloat();

    static virtual T Min(T a, T b) => a < b ? a : b;

    static virtual T Max(T a, T b) => a > b ? a : b;

    static virtual T Half(T value) => value / 2f;
}

/// <summary>Logical pixels: device-independent, scaled by the window's scale factor when painted.</summary>
public readonly record struct Pixels(float Value) : IUnit<Pixels>, IComparable<Pixels>
{
    public static Pixels Zero => default;
    public static Pixels MaxValue => new(float.MaxValue);
    public static Pixels MinValue => new(float.MinValue);

    public static Pixels FromFloat(float value) => new(value);

    public float ToFloat() => Value;

    public static Pixels operator +(Pixels a, Pixels b) => new(a.Value + b.Value);
    public static Pixels operator -(Pixels a, Pixels b) => new(a.Value - b.Value);
    public static Pixels operator -(Pixels a) => new(-a.Value);
    public static Pixels operator *(Pixels a, float b) => new(a.Value * b);
    public static Pixels operator *(float a, Pixels b) => new(a * b.Value);
    public static Pixels operator /(Pixels a, float b) => new(a.Value / b);
    public static float operator /(Pixels a, Pixels b) => a.Value / b.Value;
    public static Pixels operator %(Pixels a, Pixels b) => new(a.Value % b.Value);
    public static bool operator <(Pixels a, Pixels b) => a.Value < b.Value;
    public static bool operator >(Pixels a, Pixels b) => a.Value > b.Value;
    public static bool operator <=(Pixels a, Pixels b) => a.Value <= b.Value;
    public static bool operator >=(Pixels a, Pixels b) => a.Value >= b.Value;

    public static implicit operator Pixels(float value) => new(value);

    public static Pixels Min(Pixels a, Pixels b) => a < b ? a : b;
    public static Pixels Max(Pixels a, Pixels b) => a > b ? a : b;
    public static Pixels Half(Pixels value) => value / 2f;

    public int CompareTo(Pixels other) => Value.CompareTo(other.Value);

    public Pixels Floor() => new(MathF.Floor(Value));
    public Pixels Round() => new(MathF.Round(Value));
    public Pixels Ceil() => new(MathF.Ceiling(Value));
    public Pixels Abs() => new(MathF.Abs(Value));
    public float Signum() => MathF.Sign(Value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ScaledPixels Scale(float factor) => new(Value * factor);

    public override string ToString() => Value.ToString("0.###", CultureInfo.InvariantCulture) + "px";
}

/// <summary>Physical pixels after applying the scale factor, as floats. The unit of <see cref="Scene"/>.</summary>
public readonly record struct ScaledPixels(float Value) : IUnit<ScaledPixels>, IComparable<ScaledPixels>
{
    public static ScaledPixels Zero => default;

    public static ScaledPixels FromFloat(float value) => new(value);

    public float ToFloat() => Value;

    public static ScaledPixels operator +(ScaledPixels a, ScaledPixels b) => new(a.Value + b.Value);
    public static ScaledPixels operator -(ScaledPixels a, ScaledPixels b) => new(a.Value - b.Value);
    public static ScaledPixels operator -(ScaledPixels a) => new(-a.Value);
    public static ScaledPixels operator *(ScaledPixels a, float b) => new(a.Value * b);
    public static ScaledPixels operator /(ScaledPixels a, float b) => new(a.Value / b);
    public static bool operator <(ScaledPixels a, ScaledPixels b) => a.Value < b.Value;
    public static bool operator >(ScaledPixels a, ScaledPixels b) => a.Value > b.Value;
    public static bool operator <=(ScaledPixels a, ScaledPixels b) => a.Value <= b.Value;
    public static bool operator >=(ScaledPixels a, ScaledPixels b) => a.Value >= b.Value;

    public static ScaledPixels Min(ScaledPixels a, ScaledPixels b) => a < b ? a : b;
    public static ScaledPixels Max(ScaledPixels a, ScaledPixels b) => a > b ? a : b;
    public static ScaledPixels Half(ScaledPixels value) => value / 2f;

    public int CompareTo(ScaledPixels other) => Value.CompareTo(other.Value);

    public ScaledPixels Floor() => new(MathF.Floor(Value));
    public ScaledPixels Round() => new(MathF.Round(Value));
    public ScaledPixels Ceil() => new(MathF.Ceiling(Value));

    public override string ToString() => Value.ToString("0.###", CultureInfo.InvariantCulture) + "spx";
}

/// <summary>Whole physical pixels, used for textures, atlases and window surfaces.</summary>
public readonly record struct DevicePixels(int Value) : IUnit<DevicePixels>, IComparable<DevicePixels>
{
    public static DevicePixels Zero => default;

    public static DevicePixels FromFloat(float value) => new((int)value);

    public float ToFloat() => Value;

    public static DevicePixels operator +(DevicePixels a, DevicePixels b) => new(a.Value + b.Value);
    public static DevicePixels operator -(DevicePixels a, DevicePixels b) => new(a.Value - b.Value);
    public static DevicePixels operator -(DevicePixels a) => new(-a.Value);
    public static DevicePixels operator *(DevicePixels a, float b) => new((int)(a.Value * b));
    public static DevicePixels operator *(DevicePixels a, int b) => new(a.Value * b);
    public static DevicePixels operator /(DevicePixels a, float b) => new((int)(a.Value / b));
    public static bool operator <(DevicePixels a, DevicePixels b) => a.Value < b.Value;
    public static bool operator >(DevicePixels a, DevicePixels b) => a.Value > b.Value;
    public static bool operator <=(DevicePixels a, DevicePixels b) => a.Value <= b.Value;
    public static bool operator >=(DevicePixels a, DevicePixels b) => a.Value >= b.Value;

    public static implicit operator DevicePixels(int value) => new(value);

    public static DevicePixels Min(DevicePixels a, DevicePixels b) => a < b ? a : b;
    public static DevicePixels Max(DevicePixels a, DevicePixels b) => a > b ? a : b;
    public static DevicePixels Half(DevicePixels value) => value / 2f;

    public int CompareTo(DevicePixels other) => Value.CompareTo(other.Value);

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture) + "dpx";
}

/// <summary>Lengths relative to the window's root font size (<c>rem</c>).</summary>
public readonly record struct Rems(float Value)
{
    public Pixels ToPixels(Pixels remSize) => new(Value * remSize.Value);

    public static Rems operator *(Rems a, float b) => new(a.Value * b);
    public static Rems operator -(Rems a) => new(-a.Value);

    public override string ToString() => Value.ToString("0.###", CultureInfo.InvariantCulture) + "rem";
}

/// <summary>
/// An angle in radians. See <see cref="Units.Radians"/>, <see cref="Units.Degrees"/>, <see cref="Units.Gradians"/> and
/// <see cref="Units.Turns"/>.
/// </summary>
public readonly record struct Radians(float Value)
{
#pragma warning disable CS0618 // the deprecated Percentage keeps converting, as Rust's legacy_angles does
    /// <summary>A fraction of a full turn (Rust's <c>From&lt;Percentage&gt; for Radians</c>).</summary>
    public static implicit operator Radians(Percentage turn) => Units.Turns(turn.Value);
#pragma warning restore CS0618

    public static Radians operator +(Radians a, Radians b) => new(a.Value + b.Value);
    public static Radians operator -(Radians a, Radians b) => new(a.Value - b.Value);
    public static Radians operator -(Radians a) => new(-a.Value);
    public static Radians operator *(Radians a, float b) => new(a.Value * b);
    public static Radians operator /(Radians a, float b) => new(a.Value / b);
}

/// <summary>A fraction of a full turn.</summary>
[Obsolete("Use Radians and Turns(value) instead.")]
public readonly record struct Percentage(float Value);

/// <summary>Short constructors mirroring GPUI's free functions. Use with <c>using static Gpui.Units;</c>.</summary>
public static class Units
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Pixels Px(float value) => new(value);

    public static Rems Rems(float value) => new(value);

    /// <summary>An angle in radians. One turn is 2π radians.</summary>
    public static Radians Radians(float value) => new(value);

    /// <summary>An angle in degrees. One turn is 360 degrees.</summary>
    public static Radians Degrees(float value) => new(value * (MathF.PI / 180f));

    /// <summary>An angle in gradians. One turn is 400 gradians.</summary>
    public static Radians Gradians(float value) => Turns(value / 400f);

    /// <summary>An angle in turns, preserving negative and multiple revolutions.</summary>
    public static Radians Turns(float value) => new(value * MathF.Tau);

    /// <summary>A fraction of a full turn between zero and one.</summary>
#pragma warning disable CS0618
    [Obsolete("Use Turns(value) instead.")]
    public static Percentage Percentage(float value) => new(Math.Clamp(value, 0f, 1f));
#pragma warning restore CS0618

    public static DefiniteLength Relative(float fraction) => DefiniteLength.Fraction(fraction);

    public static Length Auto => Length.Auto;

    public static Point<Pixels> Point(Pixels x, Pixels y) => new(x, y);

    public static Size<Pixels> Size(Pixels width, Pixels height) => new(width, height);

    public static Bounds<Pixels> Bounds(Point<Pixels> origin, Size<Pixels> size) => new(origin, size);
}
