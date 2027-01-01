using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.iOS;

/// <summary><c>UIEdgeInsets</c>: top, left, bottom, right in points (the field order UIKit uses).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct UIEdgeInsets(double top, double left, double bottom, double right)
{
    public double Top = top;
    public double Left = left;
    public double Bottom = bottom;
    public double Right = right;
}

/// <summary><c>NSRange</c>: a location and length in UTF-16 code units.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct NSRange(nuint location, nuint length)
{
    public nuint Location = location;
    public nuint Length = length;
}

/// <summary>
/// UIKit's constants and the <c>objc_msgSend</c> shapes the iOS backend needs beyond the ones it shares with AppKit
/// (<see cref="ObjC"/>). Struct returns over 16 bytes (<c>CGRect</c>, <c>UIEdgeInsets</c>) use
/// <c>objc_msgSend_stret</c> on x86-64, which the iOS simulator on Intel Macs runs.
/// </summary>
[SupportedOSPlatform("ios")]
internal static unsafe partial class UIKit
{
    // UITouchPhase
    public const long UITouchPhaseBegan = 0;
    public const long UITouchPhaseMoved = 1;
    public const long UITouchPhaseStationary = 2;
    public const long UITouchPhaseEnded = 3;
    public const long UITouchPhaseCancelled = 4;

    // UIGestureRecognizerState
    public const long UIGestureRecognizerStatePossible = 0;
    public const long UIGestureRecognizerStateBegan = 1;
    public const long UIGestureRecognizerStateChanged = 2;
    public const long UIGestureRecognizerStateEnded = 3;
    public const long UIGestureRecognizerStateCancelled = 4;
    public const long UIGestureRecognizerStateFailed = 5;

    // UIKeyModifierFlags
    public const long UIKeyModifierAlphaShift = 1 << 16;
    public const long UIKeyModifierShift = 1 << 17;
    public const long UIKeyModifierControl = 1 << 18;
    public const long UIKeyModifierAlternate = 1 << 19;
    public const long UIKeyModifierCommand = 1 << 20;

    // UIRectEdge
    public const ulong UIRectEdgeLeft = 1 << 1;
    public const ulong UIRectEdgeRight = 1 << 3;

    // UIRectCorner
    public const ulong UIRectCornerTopLeft = 1 << 0;
    public const ulong UIRectCornerTopRight = 1 << 1;
    public const ulong UIRectCornerBottomLeft = 1 << 2;
    public const ulong UIRectCornerBottomRight = 1 << 3;

    // UIUserInterfaceStyle, UIUserInterfaceLayoutDirection, UIStatusBarStyle
    public const long UIUserInterfaceStyleDark = 2;
    public const long UIUserInterfaceLayoutDirectionRightToLeft = 1;
    public const long UIStatusBarStyleLightContent = 1;
    public const long UIStatusBarStyleDarkContent = 3;

    // UIViewAutoresizing, UIScrollTypeMask
    public const ulong UIViewAutoresizingFlexibleWidth = 1 << 1;
    public const ulong UIViewAutoresizingFlexibleHeight = 1 << 4;
    public const long UIScrollTypeMaskAll = 3;

    // UITextInputTraits
    public const long UIKeyboardTypeDefault = 0;
    public const long UITextAutocorrectionTypeNo = 1;
    public const long UITextAutocorrectionTypeYes = 2;
    public const long UITextSpellCheckingTypeNo = 1;
    public const long UITextSpellCheckingTypeYes = 2;
    public const long UITextInlinePredictionTypeNo = 1;
    public const long UITextInlinePredictionTypeYes = 2;
    public const long UITextAutocapitalizationTypeNone = 0;
    public const long UITextAutocapitalizationTypeWords = 1;
    public const long UITextAutocapitalizationTypeSentences = 2;
    public const long UITextAutocapitalizationTypeAllCharacters = 3;
    public const long UIReturnKeyDefault = 0;
    public const long UIReturnKeyGo = 1;
    public const long UIReturnKeyNext = 4;
    public const long UIReturnKeySearch = 6;
    public const long UIReturnKeySend = 7;
    public const long UIReturnKeyDone = 9;

    // UITextLayoutDirection, NSWritingDirection, NSComparisonResult
    public const long UITextLayoutDirectionRight = 2;
    public const long UITextLayoutDirectionLeft = 3;
    public const long UITextLayoutDirectionUp = 4;
    public const long UITextLayoutDirectionDown = 5;
    public const long NSWritingDirectionNatural = -1;
    public const long NSOrderedAscending = -1;
    public const long NSOrderedSame = 0;
    public const long NSOrderedDescending = 1;

    /// <summary>The Objective-C type encoding of <c>BOOL</c>: <c>bool</c> on arm64, <c>signed char</c> on x86-64.</summary>
    public static string BoolEncoding => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "B" : "c";

    public const string CGRectEncoding = "{CGRect={CGPoint=dd}{CGSize=dd}}";
    public const string CGPointEncoding = "{CGPoint=dd}";
    public const string NSRangeEncoding = "{_NSRange=QQ}";

    private const string UIKitPath = "/System/Library/Frameworks/UIKit.framework/UIKit";
    private const string QuartzCorePath = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";
    private const string SafariServicesPath = "/System/Library/Frameworks/SafariServices.framework/SafariServices";
    private const string FoundationPath = "/System/Library/Frameworks/Foundation.framework/Foundation";

    [SupportedOSPlatform("ios")]
    [LibraryImport(UIKitPath)] private static partial int UIApplicationMain(int argc, byte** argv, nint principalClassName, nint delegateClassName);

    [SupportedOSPlatform("ios")]
    [LibraryImport("/usr/lib/libobjc.A.dylib")] public static partial nint class_createInstance(nint cls, nuint extraBytes);

    [SupportedOSPlatform("ios")]
    [LibraryImport("/usr/lib/libobjc.A.dylib")] public static partial void* object_getIndexedIvars(nint obj);

    private static bool s_loaded;

    /// <summary>Loads UIKit, QuartzCore and SafariServices, so their classes exist for <see cref="ObjC.Class"/>.</summary>
    [SupportedOSPlatform("ios")]
    public static void Load()
    {
        if (s_loaded)
        {
            return;
        }
        NativeLibrary.Load(UIKitPath);
        NativeLibrary.Load(QuartzCorePath);
        // SFSafariViewController opens web links in the app; optional.
        NativeLibrary.TryLoad(SafariServicesPath, out _);
        s_loaded = true;
    }

    /// <summary>Runs <c>UIApplicationMain</c> with <paramref name="delegateClassName"/> as the app delegate; never returns.</summary>
    [SupportedOSPlatform("ios")]
    public static void ApplicationMain(string delegateClassName)
    {
        byte[] name = Encoding.UTF8.GetBytes((Environment.ProcessPath ?? "gpui") + "\0");
        fixed (byte* p = name)
        {
            byte** argv = stackalloc byte*[2];
            argv[0] = p;
            argv[1] = null;
            // SAFETY: argv outlives the call, which never returns; UIKit copies the strings it keeps.
            UIApplicationMain(1, argv, 0, ObjC.NSString(delegateClassName));
        }
    }

    /// <summary>The value of a UIKit <c>NSString *const</c> such as <c>UIKeyboardFrameEndUserInfoKey</c>, or 0.</summary>
    [SupportedOSPlatform("ios")]
    public static nint StringConstant(string symbol) => NotificationObserver.StringConstant(UIKitPath, symbol);

    /// <summary>The value of a Foundation <c>NSString *const</c>, or 0.</summary>
    [SupportedOSPlatform("ios")]
    public static nint FoundationString(string symbol) => NotificationObserver.StringConstant(FoundationPath, symbol);

    private static nint MsgSend => ObjC.MsgSend;

    private static nint MsgSendStret => ObjC.MsgSendStret;

    public static UIEdgeInsets SendReturnEdgeInsets(nint receiver, string selector)
    {
        if (MsgSendStret != 0)
        {
            UIEdgeInsets insets;
            // SAFETY: objc_msgSend_stret writes the 32-byte struct through the pointer before returning.
            ((delegate* unmanaged<UIEdgeInsets*, nint, nint, void>)MsgSendStret)(&insets, receiver, ObjC.Sel(selector));
            return insets;
        }
        return ((delegate* unmanaged<nint, nint, UIEdgeInsets>)MsgSend)(receiver, ObjC.Sel(selector));
    }

    /// <summary>Messages like <c>locationInView:</c> that return a <c>CGPoint</c> (16 bytes: in registers on both architectures).</summary>
    public static CGPoint SendReturnPoint(nint receiver, string selector, nint arg) =>
        ((delegate* unmanaged<nint, nint, nint, CGPoint>)MsgSend)(receiver, ObjC.Sel(selector), arg);

    public static void SendPointObject(nint receiver, string selector, CGPoint point, nint arg) =>
        ((delegate* unmanaged<nint, nint, CGPoint, nint, void>)MsgSend)(receiver, ObjC.Sel(selector), point, arg);

    public static nint SendInitWithFrame(nint receiver, CGRect frame) =>
        ((delegate* unmanaged<nint, nint, CGRect, nint>)MsgSend)(receiver, ObjC.Sel("initWithFrame:"), frame);

    public static nint SendObjectSelector(nint receiver, string selector, nint obj, nint sel) =>
        ((delegate* unmanaged<nint, nint, nint, nint, nint>)MsgSend)(receiver, ObjC.Sel(selector), obj, sel);

    /// <summary><c>performSelector:withObject:afterDelay:</c>, which runs the selector on a later turn of the run loop.</summary>
    public static void PerformSelectorAfterDelay(nint receiver, string selector, nint argument, double delay) =>
        ((delegate* unmanaged<nint, nint, nint, nint, double, void>)MsgSend)(receiver, ObjC.Sel("performSelector:withObject:afterDelay:"), ObjC.Sel(selector), argument, delay);

    public static double SendReturnDouble(nint receiver, string selector, ulong arg) =>
        ((delegate* unmanaged<nint, nint, ulong, double>)MsgSend)(receiver, ObjC.Sel(selector), arg);

    public static NSRange SendReturnRange(nint receiver, string selector, nuint arg) =>
        ((delegate* unmanaged<nint, nint, nuint, NSRange>)MsgSend)(receiver, ObjC.Sel(selector), arg);

    public static nuint SendReturnUInt(nint receiver, string selector) =>
        ((delegate* unmanaged<nint, nint, nuint>)MsgSend)(receiver, ObjC.Sel(selector));

    public static nint SendReturnObject(nint receiver, string selector, nuint index) =>
        ((delegate* unmanaged<nint, nint, nuint, nint>)MsgSend)(receiver, ObjC.Sel(selector), index);

    public static void SendDoubleVoid(nint receiver, string selector, double value) =>
        ((delegate* unmanaged<nint, nint, double, void>)MsgSend)(receiver, ObjC.Sel(selector), value);

    public static void SendAnimatedCompletion(nint receiver, string selector, nint controller, bool animated) =>
        ((delegate* unmanaged<nint, nint, nint, byte, nint, void>)MsgSend)(receiver, ObjC.Sel(selector), controller, animated ? (byte)1 : (byte)0, 0);

    public static void SendBoolCompletion(nint receiver, string selector, bool animated) =>
        ((delegate* unmanaged<nint, nint, byte, nint, void>)MsgSend)(receiver, ObjC.Sel(selector), animated ? (byte)1 : (byte)0, 0);

    /// <summary><c>NSString</c> from UTF-16 without a round trip through UTF-8 (autoreleased).</summary>
    public static nint NSStringFromUtf16(ReadOnlySpan<char> text)
    {
        fixed (char* p = text)
        {
            // SAFETY: stringWithCharacters:length: copies the characters.
            return ((delegate* unmanaged<nint, nint, char*, nuint, nint>)MsgSend)(ObjC.Class("NSString"), ObjC.Sel("stringWithCharacters:length:"), p, (nuint)text.Length);
        }
    }

    /// <summary>An <c>NSString</c>'s UTF-16 contents.</summary>
    public static string? ManagedString(nint nsString)
    {
        if (nsString == 0)
        {
            return null;
        }
        nuint length = SendReturnUInt(nsString, "length");
        if (length == 0)
        {
            return "";
        }
        var chars = new char[(int)length];
        fixed (char* p = chars)
        {
            // SAFETY: the buffer holds `length` UTF-16 units, the range getCharacters:range: writes.
            ((delegate* unmanaged<nint, nint, char*, NSRange, void>)MsgSend)(nsString, ObjC.Sel("getCharacters:range:"), p, new NSRange(0, length));
        }
        return new string(chars);
    }
}
