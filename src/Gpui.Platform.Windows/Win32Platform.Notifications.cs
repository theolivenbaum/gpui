using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Platform.Windows.Notifications;

namespace Gpui.Platform.Windows;

// System notifications (Rust's `set_app_identity`, `show_system_notification`, `dismiss_system_notification`,
// `on_system_notification_response`): toasts under the process's AppUserModelID. UNTESTED on Windows.
public sealed partial class Win32Platform
{
    private ToastNotifications? _toasts;
    private (string Identifier, string Name)? _appIdentity;
    private bool? _hasPackageIdentity;

    private ToastNotifications Toasts => _toasts ??= new ToastNotifications(_dispatcher);

    /// <summary>Whether the process runs from an MSIX package, which gives it an AUMID of its own (Rust's <c>has_package_identity</c>).</summary>
    private bool HasPackageIdentity => _hasPackageIdentity ??= QueryPackageIdentity();

    private static unsafe bool QueryPackageIdentity()
    {
        uint length = 0;
        int result = Appx.GetCurrentPackageFullName(&length, null);
        switch (result)
        {
            case Appx.ERROR_INSUFFICIENT_BUFFER:
                return true;
            case Appx.APPMODEL_ERROR_NO_PACKAGE:
                return false;
            default:
                Console.Error.WriteLine($"failed to determine whether the process has package identity: {result}");
                return false;
        }
    }

    public void SetAppIdentity(string identifier, string name)
    {
        // A packaged process is given its AUMID by the system.
        if (HasPackageIdentity)
        {
            return;
        }
        int hr = Appx.SetCurrentProcessExplicitAppUserModelID(identifier);
        if (hr < 0)
        {
            Console.Error.WriteLine($"failed to set the process AppUserModelID (HRESULT 0x{hr:X8})");
        }
        _appIdentity = (identifier, name);
    }

    public void ShowSystemNotification(SystemNotification notification) => Toasts.Show(HasPackageIdentity, _appIdentity, notification);

    public Task DismissSystemNotification(string tag) => Toasts.Dismiss(tag);

    public void OnSystemNotificationResponse(Action<SystemNotificationResponse> callback) => Toasts.OnResponse(callback);
}

[SupportedOSPlatform("windows")]
internal static unsafe partial class Appx
{
    public const int ERROR_INSUFFICIENT_BUFFER = 122;
    public const int APPMODEL_ERROR_NO_PACKAGE = 15700;

    [LibraryImport("kernel32.dll")] public static partial int GetCurrentPackageFullName(uint* length, char* name);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SetCurrentProcessExplicitAppUserModelID(string appId);
}
