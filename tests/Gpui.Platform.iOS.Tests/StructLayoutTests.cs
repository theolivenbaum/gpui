using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Gpui.Platform.iOS.Tests;

/// <summary>Structs passed to and from Objective-C must match UIKit's and Foundation's layouts exactly.</summary>
public sealed class StructLayoutTests
{
    [Fact]
    public void GeometryStructsMatchCoreGraphics()
    {
        Assert.Equal(16, Unsafe.SizeOf<CGPoint>());
        Assert.Equal(16, Unsafe.SizeOf<CGSize>());
        Assert.Equal(32, Unsafe.SizeOf<CGRect>());
        Assert.Equal(16, (int)Marshal.OffsetOf<CGRect>(nameof(CGRect.Size)));
    }

    [Fact]
    public void EdgeInsetsAreTopLeftBottomRight()
    {
        Assert.Equal(32, Unsafe.SizeOf<UIEdgeInsets>());
        Assert.Equal([0, 8, 16, 24], new[] { nameof(UIEdgeInsets.Top), nameof(UIEdgeInsets.Left), nameof(UIEdgeInsets.Bottom), nameof(UIEdgeInsets.Right) }
            .Select(field => (int)Marshal.OffsetOf<UIEdgeInsets>(field)));
        var insets = new UIEdgeInsets(1, 2, 3, 4);
        Span<double> raw = MemoryMarshal.Cast<UIEdgeInsets, double>(new Span<UIEdgeInsets>(ref insets));
        Assert.Equal([1d, 2, 3, 4], raw.ToArray());
    }

    [Fact]
    public void NSRangeIsTwoWords()
    {
        Assert.Equal(2 * IntPtr.Size, Unsafe.SizeOf<NSRange>());
        Assert.Equal(IntPtr.Size, (int)Marshal.OffsetOf<NSRange>(nameof(NSRange.Length)));
    }

    [Fact]
    public void TextObjectIvarsHaveFixedLayouts()
    {
        Assert.Equal(16, Unsafe.SizeOf<IosTextInputView.PositionIvars>());
        Assert.Equal(24, Unsafe.SizeOf<IosTextInputView.RangeIvars>());
        Assert.Equal(40, Unsafe.SizeOf<IosTextInputView.SelectionRectIvars>());
        Assert.Equal(32, (int)Marshal.OffsetOf<IosTextInputView.SelectionRectIvars>(nameof(IosTextInputView.SelectionRectIvars.ContainsStart)));
    }

    [Fact]
    public void ObjectiveCTypeEncodingsDescribeTheStructs()
    {
        Assert.Equal("{CGRect={CGPoint=dd}{CGSize=dd}}", UIKit.CGRectEncoding);
        Assert.Equal("{CGPoint=dd}", UIKit.CGPointEncoding);
        Assert.Equal("{_NSRange=QQ}", UIKit.NSRangeEncoding);
    }

    [Fact]
    public void UIKitConstantsMatchTheSdkHeaders()
    {
        // UIKit's enums, as UITouch.h, UIGestureRecognizer.h, UICommand.h, UIGeometry.h and UITextInputTraits.h define them.
        Assert.Equal((0, 1, 2, 3, 4), (UIKit.UITouchPhaseBegan, UIKit.UITouchPhaseMoved, UIKit.UITouchPhaseStationary, UIKit.UITouchPhaseEnded, UIKit.UITouchPhaseCancelled));
        Assert.Equal((1, 2, 3, 4, 5), (UIKit.UIGestureRecognizerStateBegan, UIKit.UIGestureRecognizerStateChanged, UIKit.UIGestureRecognizerStateEnded, UIKit.UIGestureRecognizerStateCancelled, UIKit.UIGestureRecognizerStateFailed));
        Assert.Equal((0x20000L, 0x40000L, 0x80000L, 0x100000L), (UIKit.UIKeyModifierShift, UIKit.UIKeyModifierControl, UIKit.UIKeyModifierAlternate, UIKit.UIKeyModifierCommand));
        Assert.Equal((2UL, 8UL), (UIKit.UIRectEdgeLeft, UIKit.UIRectEdgeRight));
        Assert.Equal((1UL, 2UL, 4UL, 8UL), (UIKit.UIRectCornerTopLeft, UIKit.UIRectCornerTopRight, UIKit.UIRectCornerBottomLeft, UIKit.UIRectCornerBottomRight));
        Assert.Equal((2UL, 16UL), (UIKit.UIViewAutoresizingFlexibleWidth, UIKit.UIViewAutoresizingFlexibleHeight));
        Assert.Equal((0, 1, 4, 6, 7, 9), (UIKit.UIReturnKeyDefault, UIKit.UIReturnKeyGo, UIKit.UIReturnKeyNext, UIKit.UIReturnKeySearch, UIKit.UIReturnKeySend, UIKit.UIReturnKeyDone));
        Assert.Equal((2, 3, 4, 5), (UIKit.UITextLayoutDirectionRight, UIKit.UITextLayoutDirectionLeft, UIKit.UITextLayoutDirectionUp, UIKit.UITextLayoutDirectionDown));
        Assert.Equal((1, 3), (UIKit.UIStatusBarStyleLightContent, UIKit.UIStatusBarStyleDarkContent));
    }
}
