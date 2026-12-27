using System.Runtime.Versioning;

namespace Gpui.Platform.iOS;

/// <summary>
/// A <c>UIScreen</c> (Rust's <c>IosDisplay</c>): the device's screen and any external display over AirPlay or USB-C.
/// iOS has no display ids, so the screen's address serves as one.
/// </summary>
[SupportedOSPlatform("ios")]
internal sealed class IosDisplay(nint screen) : IPlatformDisplay
{
    public nint Screen { get; } = screen;

    /// <summary>The main screen; display queries can come before a scene connects.</summary>
    public static IosDisplay Main() => new(ObjC.Send(ObjC.Class("UIScreen"), "mainScreen"));

    /// <summary>Every connected screen, including external ones without a GPUI scene.</summary>
    public static List<IosDisplay> All()
    {
        nint screens = ObjC.Send(ObjC.Class("UIScreen"), "screens");
        int count = (int)UIKit.SendReturnUInt(screens, "count");
        var displays = new List<IosDisplay>(count);
        for (int i = 0; i < count; i++)
        {
            displays.Add(new IosDisplay(UIKit.SendReturnObject(screens, "objectAtIndex:", (nuint)i)));
        }
        return displays;
    }

    public DisplayId Id => IdOf(Screen);

    /// <summary>The display id of a screen: its address's low 32 bits (GPUI's ids are 32-bit; screens are long-lived objects).</summary>
    public static DisplayId IdOf(nint screen) => new(unchecked((uint)(ulong)screen ^ (uint)((ulong)screen >> 32)));

    public Bounds<Pixels> Bounds
    {
        get
        {
            CGRect bounds = ObjC.SendReturnRect(Screen, "bounds");
            return new Bounds<Pixels>(default, new Size<Pixels>((float)bounds.Size.Width, (float)bounds.Size.Height));
        }
    }

    public Bounds<Pixels> VisibleBounds => Bounds;

    /// <summary>The current scale (it may differ from <c>nativeScale</c> when zoomed).</summary>
    public float ScaleFactor => (float)ObjC.SendReturnDouble(Screen, "scale");

    public float NativeScale => (float)ObjC.SendReturnDouble(Screen, "nativeScale");

    public TimeSpan? RefreshInterval
    {
        get
        {
            long hz = ObjC.SendReturnLong(Screen, "maximumFramesPerSecond");
            return hz > 0 ? TimeSpan.FromSeconds(1.0 / hz) : null;
        }
    }
}
