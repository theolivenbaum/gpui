namespace Gpui.Platform.iOS.Tests;

/// <summary>The keyboard's insets and swipe-to-dismiss (Rust's <c>set_keyboard_height</c>, <c>handle_keyboard_dismiss_touch</c>).</summary>
public sealed class KeyboardInsetsTests
{
    private static TouchEvent Touch(ulong id, TouchPhase phase, float x, float y) => new(new TouchId(id), phase, new Point<Pixels>(x, y));

    [Fact]
    public void KeyboardHeightChangesUnderHalfAPointAreIgnored()
    {
        var keyboard = new KeyboardInsets();
        Assert.False(keyboard.SetKeyboardHeight(0.4f));
        Assert.True(keyboard.SetKeyboardHeight(300));
        Assert.False(keyboard.SetKeyboardHeight(300.5f));
        Assert.True(keyboard.SetKeyboardHeight(301));
        Assert.True(keyboard.SetKeyboardHeight(-5));
        Assert.Equal(0, keyboard.KeyboardHeight);
    }

    [Fact]
    public void ASwipeDownWhileTheKeyboardShowsDismissesIt()
    {
        var keyboard = new KeyboardInsets();
        // Without a keyboard nothing is tracked.
        Assert.False(keyboard.HandleDismissTouch(Touch(1, TouchPhase.Started, 100, 100)));
        Assert.False(keyboard.HandleDismissTouch(Touch(1, TouchPhase.Moved, 100, 200)));
        keyboard.SetKeyboardHeight(300);
        Assert.False(keyboard.HandleDismissTouch(Touch(2, TouchPhase.Started, 100, 100)));
        Assert.False(keyboard.HandleDismissTouch(Touch(2, TouchPhase.Moved, 100, 123)));
        // Another touch can't finish it.
        Assert.False(keyboard.HandleDismissTouch(Touch(3, TouchPhase.Moved, 100, 200)));
        Assert.True(keyboard.HandleDismissTouch(Touch(2, TouchPhase.Moved, 100, 124)));
        // Once dismissed, the same touch doesn't dismiss again.
        Assert.False(keyboard.HandleDismissTouch(Touch(2, TouchPhase.Moved, 100, 200)));
    }

    [Fact]
    public void ADiagonalOrUpwardSwipeDoesNotDismiss()
    {
        var keyboard = new KeyboardInsets();
        keyboard.SetKeyboardHeight(300);
        keyboard.HandleDismissTouch(Touch(1, TouchPhase.Started, 100, 100));
        // 30 down but 30 sideways: not mostly vertical (needs |dy| > 1.25 |dx|).
        Assert.False(keyboard.HandleDismissTouch(Touch(1, TouchPhase.Moved, 130, 130)));
        Assert.False(keyboard.HandleDismissTouch(Touch(1, TouchPhase.Moved, 100, 50)));
        Assert.False(keyboard.HandleDismissTouch(Touch(1, TouchPhase.Ended, 100, 50)));
        // A new touch starts fresh after the end.
        keyboard.HandleDismissTouch(Touch(4, TouchPhase.Started, 0, 0));
        Assert.True(keyboard.HandleDismissTouch(Touch(4, TouchPhase.Moved, 10, 40)));
    }

    [Fact]
    public void HidingTheKeyboardForgetsTheTrackedTouch()
    {
        var keyboard = new KeyboardInsets();
        keyboard.SetKeyboardHeight(300);
        keyboard.HandleDismissTouch(Touch(1, TouchPhase.Started, 0, 0));
        keyboard.SetKeyboardHeight(0);
        keyboard.SetKeyboardHeight(300);
        Assert.False(keyboard.HandleDismissTouch(Touch(1, TouchPhase.Moved, 0, 100)));
    }

    [Fact]
    public void InsetsCombineTheSafeAreaKeyboardAndCorners()
    {
        var corners = new Corners<Pixels>(55, 55, 55, 55);
        WindowInsets insets = KeyboardInsets.Compose(new UIEdgeInsets(top: 59, left: 0, bottom: 34, right: 0), 336, corners);
        Assert.Equal(new Edges<Pixels>(59, 0, 34, 0), insets.SafeArea);
        Assert.Equal(new Edges<Pixels>(0, 0, 336, 0), insets.Ime);
        Assert.Equal(corners, insets.CornerRadii);
        Assert.Equal(new Edges<Pixels>(59, 0, 336, 0), insets.Effective);
        // Landscape: the notch is on a side.
        Assert.Equal(new Edges<Pixels>(0, 47, 21, 47), KeyboardInsets.Compose(new UIEdgeInsets(0, 47, 21, 47), 0, default).SafeArea);
    }

    [Fact]
    public void LayoutChangesNeedANewSizeOrAVisiblyNewScale()
    {
        var portrait = new Size<Pixels>(393, 852);
        Assert.False(KeyboardInsets.LayoutChanged(portrait, 3, portrait, 3.005f));
        Assert.True(KeyboardInsets.LayoutChanged(portrait, 3, portrait, 2));
        Assert.True(KeyboardInsets.LayoutChanged(portrait, 3, new Size<Pixels>(852, 393), 3));
    }
}
