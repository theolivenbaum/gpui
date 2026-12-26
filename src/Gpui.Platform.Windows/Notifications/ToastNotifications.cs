using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Scheduler;

namespace Gpui.Platform.Windows.Notifications;

/// <summary>
/// System notifications as Windows toast notifications (Rust's <c>system_notifications.rs</c>). Toast calls are
/// cross-process COM calls that can wait on the notification platform, so one dedicated session in the multithreaded
/// apartment owns the notifier and runs the commands in order: a dismissal never overtakes the toast it dismisses, and
/// COM never dispatches window messages while the app is being updated. The session starts with the first command.
/// </summary>
/// <remarks>UNTESTED on Windows (written on Linux); the XML and the handler IID are tested everywhere.</remarks>
[SupportedOSPlatform("windows")]
internal sealed unsafe class ToastNotifications(IDispatcher dispatcher) : IDisposable
{
    private DedicatedExecutor? _worker;
    private Action<SystemNotificationResponse>? _callback;
    private readonly List<SystemNotificationResponse> _undelivered = [];

    // Owned by the worker session.
    private bool _apartmentTried;
    private bool _apartmentReady;
    private nint _notifier;
    private readonly Dictionary<string, nint> _activeToasts = [];

    /// <summary>Posts a toast (Rust's <c>show</c>); errors are logged, as Rust's <c>log_err</c>.</summary>
    public void Show(bool hasPackageIdentity, (string Identifier, string Name)? appIdentity, SystemNotification notification) =>
        _ = Send(() => ShowOnWorker(hasPackageIdentity, appIdentity, notification));

    /// <summary>Hides the toast GPUI posted with <paramref name="tag"/>; completes on the main thread once it's done.</summary>
    public Task Dismiss(string tag)
    {
        var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task work = Send(() => DismissOnWorker(tag));
        work.ContinueWith(_ => dispatcher.DispatchOnMainThread(new Runnable(state => ((TaskCompletionSource)state!).TrySetResult(), dismissed), Priority.High),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return dismissed.Task;
    }

    /// <summary>
    /// Sets the response handler, called on the main thread. Responses that arrived before any handler was set are
    /// delivered to it then, as Rust's channel keeps them until <c>on_response</c> starts its task.
    /// </summary>
    public void OnResponse(Action<SystemNotificationResponse> callback)
    {
        _callback = callback;
        if (_undelivered.Count > 0)
        {
            SystemNotificationResponse[] pending = [.. _undelivered];
            _undelivered.Clear();
            foreach (SystemNotificationResponse response in pending)
            {
                Deliver(response);
            }
        }
    }

    private Task Send(Action command)
    {
        _worker ??= new BackgroundExecutor(dispatcher).Dedicated().Name("system-notifications").Executor();
        return _worker.Spawn(() =>
        {
            if (EnsureApartment())
            {
                try
                {
                    command();
                }
                catch (Exception e) when (e is WinRT.WinRTException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    Console.Error.WriteLine($"system notification failed: {e.Message}");
                }
            }
            return Task.CompletedTask;
        });
    }

    private bool EnsureApartment()
    {
        if (!_apartmentTried)
        {
            _apartmentTried = true;
            int hr = WinRT.CoInitializeEx(0, WinRT.COINIT_MULTITHREADED);
            _apartmentReady = hr >= 0;
            if (!_apartmentReady)
            {
                Console.Error.WriteLine($"failed to initialize COM for system notifications (HRESULT 0x{hr:X8})");
            }
        }
        return _apartmentReady;
    }

    private void ShowOnWorker(bool hasPackageIdentity, (string Identifier, string Name)? appIdentity, SystemNotification notification)
    {
        nint notifier = Notifier(hasPackageIdentity, appIdentity);
        if (notifier == 0)
        {
            return;
        }
        nint toast = CreateToast(notification);
        try
        {
            nint toast2 = WinRT.QueryInterface(toast, WinRT.IID_IToastNotification2);
            nint tag = WinRT.CreateHString(ToastXml.Tag(notification.Tag));
            try
            {
                WinRT.CallIn(toast2, WinRT.ToastNotification2_put_Tag, tag, "IToastNotification2.put_Tag");
            }
            finally
            {
                WinRT.WindowsDeleteString(tag);
                WinRT.Release(toast2);
            }

            nint handler = ActivatedHandler.Create(this, notification.Tag);
            try
            {
                WinRT.AddHandler(toast, WinRT.ToastNotification_add_Activated, handler, "IToastNotification.add_Activated");
            }
            finally
            {
                WinRT.Release(handler);
            }

            if (_activeToasts.Remove(notification.Tag, out nint previous))
            {
                try
                {
                    WinRT.CallIn(notifier, WinRT.ToastNotifier_Hide, previous, "IToastNotifier.Hide");
                }
                finally
                {
                    WinRT.Release(previous);
                }
            }
            WinRT.CallIn(notifier, WinRT.ToastNotifier_Show, toast, "IToastNotifier.Show");
            _activeToasts[notification.Tag] = toast;
            toast = 0;
        }
        finally
        {
            WinRT.Release(toast);
        }
    }

    private static nint CreateToast(SystemNotification notification)
    {
        nint document = WinRT.ActivateInstance("Windows.Data.Xml.Dom.XmlDocument");
        nint factory = 0;
        nint xml = 0;
        nint io = 0;
        try
        {
            io = WinRT.QueryInterface(document, WinRT.IID_IXmlDocumentIO);
            xml = WinRT.CreateHString(ToastXml.Build(notification));
            WinRT.CallIn(io, WinRT.XmlDocumentIO_LoadXml, xml, "IXmlDocumentIO.LoadXml");
            nint xmlDocument = WinRT.QueryInterface(document, WinRT.IID_IXmlDocument);
            try
            {
                factory = WinRT.GetActivationFactory("Windows.UI.Notifications.ToastNotification", WinRT.IID_IToastNotificationFactory);
                return WinRT.CallInOut(factory, WinRT.ToastNotificationFactory_CreateToastNotification, xmlDocument, "IToastNotificationFactory.CreateToastNotification");
            }
            finally
            {
                WinRT.Release(xmlDocument);
            }
        }
        finally
        {
            if (xml != 0)
            {
                WinRT.WindowsDeleteString(xml);
            }
            WinRT.Release(io);
            WinRT.Release(factory);
            WinRT.Release(document);
        }
    }

    private void DismissOnWorker(string tag)
    {
        if (!_activeToasts.Remove(tag, out nint toast))
        {
            return;
        }
        try
        {
            if (_notifier != 0)
            {
                WinRT.CallIn(_notifier, WinRT.ToastNotifier_Hide, toast, "IToastNotifier.Hide");
            }
        }
        catch (WinRT.WinRTException e)
        {
            Console.Error.WriteLine($"failed to dismiss system notification: {e.Message}");
        }
        finally
        {
            WinRT.Release(toast);
        }
    }

    /// <summary>
    /// Rust's <c>notifier</c>: a packaged app's own notifier, else one for the AppUserModelID <see cref="App.SetAppIdentity"/>
    /// gave (registered under HKCU so the toast shows the app's name without a Start Menu shortcut). Without either,
    /// nothing is shown, with Rust's warning.
    /// </summary>
    private nint Notifier(bool hasPackageIdentity, (string Identifier, string Name)? appIdentity)
    {
        if (_notifier != 0)
        {
            return _notifier;
        }
        nint statics = WinRT.GetActivationFactory("Windows.UI.Notifications.ToastNotificationManager", WinRT.IID_IToastNotificationManagerStatics);
        try
        {
            if (hasPackageIdentity)
            {
                _notifier = WinRT.CallOut(statics, WinRT.ToastNotificationManagerStatics_CreateToastNotifier, "CreateToastNotifier");
            }
            else
            {
                if (appIdentity is not { } identity)
                {
                    Console.Error.WriteLine("cannot show a system notification without an app identity; call `App.SetAppIdentity` during startup");
                    return 0;
                }
                RegisterAppUserModelId(identity.Identifier, identity.Name);
                nint id = WinRT.CreateHString(identity.Identifier);
                try
                {
                    _notifier = WinRT.CallInOut(statics, WinRT.ToastNotificationManagerStatics_CreateToastNotifierWithId, id, "CreateToastNotifierWithId");
                }
                finally
                {
                    WinRT.WindowsDeleteString(id);
                }
            }
        }
        finally
        {
            WinRT.Release(statics);
        }
        return _notifier;
    }

    /// <summary>Registers the AUMID's display name, so toasts show correctly for an unpackaged app without a shortcut.</summary>
    private static void RegisterAppUserModelId(string identifier, string name)
    {
        try
        {
            using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(ToastXml.AppUserModelIdKey(identifier));
            key.SetValue("DisplayName", name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            Console.Error.WriteLine($"failed to register AppUserModelID; notifications may not display: {e.Message}");
        }
    }

    /// <summary>Called by a toast's activation handler on a COM thread; hands the response to the main thread.</summary>
    private void Respond(SystemNotificationResponse response) =>
        dispatcher.DispatchOnMainThread(new Runnable(state => Deliver((SystemNotificationResponse)state!), response), Priority.High);

    private void Deliver(SystemNotificationResponse response)
    {
        if (_callback is { } callback)
        {
            callback(response);
        }
        else
        {
            _undelivered.Add(response);
        }
    }

    public void Dispose()
    {
        DedicatedExecutor? worker = _worker;
        if (worker is null)
        {
            return;
        }
        _worker = null;
        // Releases the toasts before COM is uninitialized, on the thread that owns them.
        _ = worker.Spawn(() =>
        {
            foreach (nint toast in _activeToasts.Values)
            {
                WinRT.Release(toast);
            }
            _activeToasts.Clear();
            WinRT.Release(_notifier);
            _notifier = 0;
            if (_apartmentReady)
            {
                WinRT.CoUninitialize();
                _apartmentReady = false;
            }
            return Task.CompletedTask;
        }).ContinueWith(_ => worker.Dispose(), TaskScheduler.Default);
    }

    /// <summary>
    /// The COM object for <c>TypedEventHandler&lt;ToastNotification, IInspectable&gt;</c>: a hand-written vtable over
    /// native memory that holds a GC handle to the tag it reports. Agile (it is called on any thread).
    /// </summary>
    private static class ActivatedHandler
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Object
        {
            public void** Vtable;
            public int RefCount;
            public nint State;
        }

        private sealed record State(ToastNotifications Owner, string Tag);

        private static readonly void** s_vtable = CreateVtable();

        private static void** CreateVtable()
        {
            // SAFETY: the vtable lives for the process; COM only reads it.
            void** vtable = (void**)NativeMemory.Alloc(4, (nuint)sizeof(void*));
            vtable[0] = (delegate* unmanaged[Stdcall]<Object*, Guid*, nint*, int>)&QueryInterface;
            vtable[1] = (delegate* unmanaged[Stdcall]<Object*, uint>)&AddRef;
            vtable[2] = (delegate* unmanaged[Stdcall]<Object*, uint>)&Release;
            vtable[3] = (delegate* unmanaged[Stdcall]<Object*, nint, nint, int>)&Invoke;
            return vtable;
        }

        public static nint Create(ToastNotifications owner, string tag)
        {
            // SAFETY: the object is freed by its last Release, which also frees the GC handle.
            Object* obj = (Object*)NativeMemory.Alloc((nuint)sizeof(Object));
            obj->Vtable = s_vtable;
            obj->RefCount = 1;
            obj->State = GCHandle.ToIntPtr(GCHandle.Alloc(new State(owner, tag)));
            return (nint)obj;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        private static int QueryInterface(Object* self, Guid* iid, nint* result)
        {
            if (*iid == WinRT.IID_ActivatedHandler || *iid == WinRT.IID_IUnknown || *iid == WinRT.IID_IAgileObject)
            {
                Interlocked.Increment(ref self->RefCount);
                *result = (nint)self;
                return 0;
            }
            *result = 0;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        private static uint AddRef(Object* self) => (uint)Interlocked.Increment(ref self->RefCount);

        [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        private static uint Release(Object* self)
        {
            int count = Interlocked.Decrement(ref self->RefCount);
            if (count == 0)
            {
                GCHandle.FromIntPtr(self->State).Free();
                // SAFETY: no reference remains, so nothing reads the object again.
                NativeMemory.Free(self);
            }
            return (uint)count;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
        private static int Invoke(Object* self, nint sender, nint args)
        {
            try
            {
                var state = (State)GCHandle.FromIntPtr(self->State).Target!;
                string? actionId = null;
                if (args != 0 && WinRT.TryQueryInterface(args, WinRT.IID_IToastActivatedEventArgs, out nint activated))
                {
                    try
                    {
                        nint arguments = WinRT.CallOut(activated, WinRT.ToastActivatedEventArgs_get_Arguments, "IToastActivatedEventArgs.get_Arguments");
                        string value = WinRT.ReadHString(arguments);
                        if (arguments != 0)
                        {
                            WinRT.WindowsDeleteString(arguments);
                        }
                        actionId = value.Length == 0 ? null : value;
                    }
                    finally
                    {
                        WinRT.Release(activated);
                    }
                }
                state.Owner.Respond(new SystemNotificationResponse(state.Tag, actionId));
            }
            catch (WinRT.WinRTException e)
            {
                Console.Error.WriteLine($"failed to read a system notification response: {e.Message}");
            }
            return 0;
        }
    }
}
