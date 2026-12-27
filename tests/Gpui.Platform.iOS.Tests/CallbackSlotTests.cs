namespace Gpui.Platform.iOS.Tests;

/// <summary>Ports of Rust's <c>window.rs</c> CallbackSlot tests.</summary>
public sealed class CallbackSlotTests
{
    private sealed class Box(int value)
    {
        public int Value = value;
    }

    [Fact]
    public void ACallbackIsUnavailableDuringDispatchAndRestoredAfterward()
    {
        var slot = new CallbackSlot<Box>();
        slot.Set(new Box(1));
        int? seen = slot.With(box =>
        {
            box.Value++;
            Assert.False(slot.With(_ => throw new InvalidOperationException("reentered the same handler")));
            return box.Value;
        });
        Assert.Equal(2, seen);
        Assert.Equal(2, slot.With(box => box.Value));
    }

    [Fact]
    public void AReplacementDuringDispatchIsPreserved()
    {
        var slot = new CallbackSlot<Box>();
        slot.Set(new Box(1));
        slot.With(_ =>
        {
            slot.Set(new Box(2));
            slot.With(box => box.Value++);
        });
        Assert.Equal(3, slot.Take()!.Value);
    }

    [Fact]
    public void WithdrawingAnInFlightHandlerDoesNotRestoreIt()
    {
        var slot = new CallbackSlot<Box>();
        slot.Set(new Box(1));
        slot.With(_ => Assert.Null(slot.Take()));
        Assert.False(slot.With(_ => throw new InvalidOperationException("restored a withdrawn handler")));
    }

    [Fact]
    public void RemovingAReplacementDoesNotResurrectThePreviousHandler()
    {
        var slot = new CallbackSlot<Box>();
        slot.Set(new Box(1));
        slot.With(_ =>
        {
            slot.Set(new Box(2));
            Assert.Equal(2, slot.Take()!.Value);
        });
        Assert.Null(slot.Take());
    }
}
