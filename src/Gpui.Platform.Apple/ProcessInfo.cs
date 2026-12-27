using System.Runtime.Versioning;
using Gpui.Scheduler;

namespace Gpui.Platform.Apple;

/// <summary>
/// The thermal state and Low Power Mode from <c>NSProcessInfo</c>, and their change notifications (Rust's
/// <c>gpui_platform_apple::process_info</c>).
/// </summary>
public static class ProcessInfo
{
    private const string Foundation = "/System/Library/Frameworks/Foundation.framework/Foundation";

    /// <summary>GPUI's thermal state for an <c>NSProcessInfoThermalState</c>; unknown values are nominal, as in Rust.</summary>
    public static ThermalState ThermalStateFromNative(long state) => state switch
    {
        1 => ThermalState.Fair,
        2 => ThermalState.Serious,
        3 => ThermalState.Critical,
        _ => ThermalState.Nominal,
    };

    /// <summary>Low Power Mode is the only power mode Apple reports; otherwise the mode is unknown (Rust's <c>power_mode</c>).</summary>
    public static PowerMode PowerModeFromNative(bool lowPowerModeEnabled) => lowPowerModeEnabled ? PowerMode.LowPower : PowerMode.Unknown;

    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    private static nint Native => ObjC.Send(ObjC.Class("NSProcessInfo"), "processInfo");

    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static ThermalState ThermalState => ThermalStateFromNative(ObjC.SendReturnLong(Native, "thermalState"));

    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static PowerMode PowerMode => PowerModeFromNative(ObjC.RespondsTo(Native, "isLowPowerModeEnabled") && ObjC.SendReturnBool(Native, "isLowPowerModeEnabled"));

    /// <summary>Calls <paramref name="callback"/> on the main thread, after the notification's poster returns, each time the thermal state changes.</summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static NotificationObserver ObserveThermalState(IDispatcher dispatcher, Action callback) =>
        Observe("NSProcessInfoThermalStateDidChangeNotification", dispatcher, callback);

    /// <summary>Like <see cref="ObserveThermalState"/>, for Low Power Mode changes.</summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static NotificationObserver ObservePowerMode(IDispatcher dispatcher, Action callback) =>
        Observe("NSProcessInfoPowerStateDidChangeNotification", dispatcher, callback);

    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    private static NotificationObserver Observe(string notification, IDispatcher dispatcher, Action callback) =>
        NotificationObserver.Observe(NotificationObserver.StringConstant(Foundation, notification), Native,
            _ => dispatcher.DispatchOnMainThread(new Runnable(static state => ((Action)state!)(), callback), Priority.Medium));
}
