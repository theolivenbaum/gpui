using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Windows.Notifications;

/// <summary>
/// The few WinRT calls toasts need, through <c>RoGetActivationFactory</c>/<c>RoActivateInstance</c> and hand-written
/// vtable slots (no projection, so it stays AOT and trim safe). Slots count from IInspectable's six methods.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class WinRT
{
    [LibraryImport("combase.dll")] private static partial int WindowsCreateString(char* source, uint length, nint* hstring);
    [LibraryImport("combase.dll")] public static partial int WindowsDeleteString(nint hstring);
    [LibraryImport("combase.dll")] private static partial char* WindowsGetStringRawBuffer(nint hstring, uint* length);
    [LibraryImport("combase.dll")] private static partial int RoGetActivationFactory(nint activatableClassId, Guid* iid, nint* factory);
    [LibraryImport("combase.dll")] private static partial int RoActivateInstance(nint activatableClassId, nint* instance);
    [LibraryImport("ole32.dll")] public static partial int CoInitializeEx(nint reserved, uint coInit);
    [LibraryImport("ole32.dll")] public static partial void CoUninitialize();

    public const uint COINIT_MULTITHREADED = 0;
    public const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);

    // IIDs, from the Windows SDK metadata (as windows-rs declares them).
    public static readonly Guid IID_IUnknown = new("00000000-0000-0000-c000-000000000046");
    public static readonly Guid IID_IAgileObject = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
    public static readonly Guid IID_IToastNotificationManagerStatics = new("50ac103f-d235-4598-bbef-98fe4d1a3ad4");
    public static readonly Guid IID_IToastNotifier = new("75927b93-03f3-41ec-91d3-6e5bac1b38e7");
    public static readonly Guid IID_IToastNotificationFactory = new("04124b20-82c6-4229-b109-fd9ed4662b53");
    public static readonly Guid IID_IToastNotification = new("997e2675-059e-4e60-8b06-1760917c8b80");
    public static readonly Guid IID_IToastNotification2 = new("9dfb9fd1-143a-490e-90bf-b9fba7132de7");
    public static readonly Guid IID_IToastActivatedEventArgs = new("e3bf92f3-c197-436f-8265-0625824f8dac");
    public static readonly Guid IID_IXmlDocument = new("f7f3a506-1e87-42d6-bcfb-b8c809fa5494");
    public static readonly Guid IID_IXmlDocumentIO = new("6cd0e74e-ee65-4489-9ebf-ca43e87ba637");

    /// <summary><c>TypedEventHandler&lt;ToastNotification, IInspectable&gt;</c>, derived from its signature.</summary>
    public static readonly Guid IID_ActivatedHandler = ToastXml.ParameterizedInterfaceId(ToastXml.ActivatedHandlerSignature);

    /// <summary>Thrown for a failed HRESULT; the caller logs it, as Rust's <c>log_err</c> does.</summary>
    public sealed class WinRTException(string call, int hr) : Exception($"{call} failed (HRESULT 0x{hr:X8})");

    public static void Check(int hr, string call)
    {
        if (hr < 0)
        {
            throw new WinRTException(call, hr);
        }
    }

    /// <summary>A new HSTRING with <paramref name="value"/>; delete it with <see cref="WindowsDeleteString"/>.</summary>
    public static nint CreateHString(string value)
    {
        nint hstring;
        fixed (char* p = value)
        {
            // SAFETY: WindowsCreateString copies `value.Length` characters from the pinned string.
            Check(WindowsCreateString(p, (uint)value.Length, &hstring), "WindowsCreateString");
        }
        return hstring;
    }

    public static string ReadHString(nint hstring)
    {
        if (hstring == 0)
        {
            return "";
        }
        uint length;
        // SAFETY: the buffer belongs to the live HSTRING and holds `length` characters.
        char* buffer = WindowsGetStringRawBuffer(hstring, &length);
        return buffer == null ? "" : new string(buffer, 0, (int)length);
    }

    public static nint GetActivationFactory(string runtimeClass, Guid iid)
    {
        nint name = CreateHString(runtimeClass);
        try
        {
            nint factory;
            Check(RoGetActivationFactory(name, &iid, &factory), "RoGetActivationFactory " + runtimeClass);
            return factory;
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    public static nint ActivateInstance(string runtimeClass)
    {
        nint name = CreateHString(runtimeClass);
        try
        {
            nint instance;
            Check(RoActivateInstance(name, &instance), "RoActivateInstance " + runtimeClass);
            return instance;
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    private static void* Slot(nint obj, int slot) => (*(void***)obj)[slot];

    public static nint QueryInterface(nint obj, Guid iid)
    {
        nint result;
        // SAFETY: slot 0 of every COM vtable is QueryInterface.
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, &iid, &result), "QueryInterface");
        return result;
    }

    public static bool TryQueryInterface(nint obj, Guid iid, out nint result)
    {
        nint value;
        // SAFETY: as in QueryInterface.
        int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, &iid, &value);
        result = hr >= 0 ? value : 0;
        return hr >= 0 && value != 0;
    }

    public static void Release(nint obj)
    {
        if (obj != 0)
        {
            // SAFETY: slot 2 of every COM vtable is Release.
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj);
        }
    }

    /// <summary>A method taking nothing and returning an interface pointer, such as <c>CreateToastNotifier</c>.</summary>
    public static nint CallOut(nint obj, int slot, string call)
    {
        nint result;
        // SAFETY: the caller names a slot with the signature HRESULT(this, void**).
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(obj, slot))(obj, &result), call);
        return result;
    }

    /// <summary>A method taking one pointer (an interface or an HSTRING) and returning nothing, such as <c>Show</c>.</summary>
    public static void CallIn(nint obj, int slot, nint arg, string call) =>
        // SAFETY: the caller names a slot with the signature HRESULT(this, void*).
        Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(obj, slot))(obj, arg), call);

    /// <summary>A method taking one pointer and returning an interface pointer, such as <c>CreateToastNotification</c>.</summary>
    public static nint CallInOut(nint obj, int slot, nint arg, string call)
    {
        nint result;
        // SAFETY: the caller names a slot with the signature HRESULT(this, void*, void**).
        Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(obj, slot))(obj, arg, &result), call);
        return result;
    }

    /// <summary>An event's <c>add_</c> method: takes the handler and returns the registration token.</summary>
    public static long AddHandler(nint obj, int slot, nint handler, string call)
    {
        long token;
        // SAFETY: the caller names a slot with the signature HRESULT(this, handler*, EventRegistrationToken*).
        Check(((delegate* unmanaged[Stdcall]<nint, nint, long*, int>)Slot(obj, slot))(obj, handler, &token), call);
        return token;
    }

    // Vtable slots (IInspectable takes 0-5).
    public const int ToastNotificationManagerStatics_CreateToastNotifier = 6;
    public const int ToastNotificationManagerStatics_CreateToastNotifierWithId = 7;
    public const int ToastNotifier_Show = 6;
    public const int ToastNotifier_Hide = 7;
    public const int ToastNotificationFactory_CreateToastNotification = 6;
    public const int ToastNotification_add_Activated = 11;
    public const int ToastNotification2_put_Tag = 6;
    public const int ToastActivatedEventArgs_get_Arguments = 6;
    public const int XmlDocumentIO_LoadXml = 6;
}
