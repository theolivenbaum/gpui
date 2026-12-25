namespace Gpui.Tests;

/// <summary>Port of upstream 660c7d3 (#846): angle constructors that keep direction and revolutions.</summary>
public sealed class AngleTests
{
    [Fact]
    public void AngleUnitsPreserveDirectionAndRevolutions()
    {
        Radians quarter = Radians(MathF.PI / 2);
        Assert.Equal([quarter, quarter, quarter], [Degrees(90), Gradians(100), Turns(0.25f)]);
        Assert.Equal(-quarter, Degrees(-90));
        Assert.Equal(-quarter, Gradians(-100));
        Assert.Equal(-quarter, Turns(-0.25f));
        Assert.Equal(Radians(2.5f * MathF.Tau), Turns(2.5f));
    }

    [Fact]
    public void RotationAnimationAddsOneTurn()
    {
        var timed = TimedTransformation.Rotation(TimeSpan.FromSeconds(1), Transformation.Rotation(Turns(0.25f)));
        Assert.Equal(Turns(0.25f) + Turns(1), timed.To.Rotate);
    }
}
