using System.Runtime.Versioning;

namespace Gpui.Platform.Apple;

/// <summary>
/// An <c>NSProcessInfo</c> activity held until its guard is disposed (Rust's <c>gpui_platform_apple::AppleActivity</c>),
/// behind <see cref="IPlatform.PreventAppNap"/> on macOS and iOS.
/// </summary>
public static class AppleActivity
{
    /// <summary><c>NSActivityIdleSystemSleepDisabled</c>.</summary>
    public const ulong IdleSystemSleepDisabled = 1UL << 20;

    /// <summary><c>NSActivityUserInitiated</c>: <c>0x00FFFFFF | NSActivityIdleSystemSleepDisabled</c>.</summary>
    public const ulong UserInitiated = 0x00FF_FFFFUL | IdleSystemSleepDisabled;

    /// <summary><c>NSActivityUserInitiatedAllowingIdleSystemSleep</c>: user-initiated work that still lets the system sleep when idle.</summary>
    public const ulong UserInitiatedAllowingIdleSystemSleep = UserInitiated & ~IdleSystemSleepDisabled;

    /// <summary>Begins user-initiated work that still lets the system sleep when idle (Rust's <c>prevent_app_nap</c>).</summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static ActivityGuard PreventAppNap(string reason) => Begin(reason, UserInitiatedAllowingIdleSystemSleep);

    /// <summary>
    /// Begins an activity with <c>NSActivityOptions</c> <paramref name="options"/> (Rust's <c>AppleActivity::begin</c>); the
    /// guard ends it. The token is retained until then, as <c>beginActivityWithOptions:reason:</c> asks.
    /// </summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static ActivityGuard Begin(string reason, ulong options)
    {
        nint processInfo = ObjC.Send(ObjC.Class("NSProcessInfo"), "processInfo");
        nint token = ObjC.SendWithULong(processInfo, "beginActivityWithOptions:reason:", options, ObjC.NSString(reason));
        if (token == 0)
        {
            return ActivityGuard.Noop();
        }
        ObjC.Send(token, "retain");
        return new ActivityGuard(() =>
        {
            ObjC.Send(ObjC.Send(ObjC.Class("NSProcessInfo"), "processInfo"), "endActivity:", token);
            ObjC.Send(token, "release");
        });
    }
}
