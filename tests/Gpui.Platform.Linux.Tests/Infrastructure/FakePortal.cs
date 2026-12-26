using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;

namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// A stand-in for xdg-desktop-portal on a test bus: owns <c>org.freedesktop.portal.Desktop</c> and
/// implements FileChooser (OpenFile/SaveFile), OpenURI and Settings the way the real portal does
/// (a <c>Request</c> handle at the path derived from <c>handle_token</c>, then a <c>Response</c>
/// signal). It records every call it receives.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class FakePortal : IAsyncDisposable
{
    private readonly DBusConnection _bus;

    private static readonly string[] PickedUris = ["file:///tmp/picked%20file.txt"];

    private FakePortal(DBusConnection bus) => _bus = bus;

    public static async Task<FakePortal> StartAsync(string address, bool settingsReadOne = true)
    {
        DBusConnection bus = await DBusConnection.ConnectAsync(address);
        var portal = new FakePortal(bus) { SettingsReadOne = settingsReadOne };
        bus.MethodCallHandler = portal.HandleAsync;
        uint result = await bus.RequestNameAsync(XdgDesktopPortal.ServiceName);
        Assert.Equal(1u, result);
        return portal;
    }

    /// <summary>Whether Settings has <c>ReadOne</c> (version 2) or only <c>Read</c>.</summary>
    public bool SettingsReadOne { get; init; }

    public ConcurrentQueue<DBusMessage> Calls { get; } = new();

    /// <summary>For OpenFile/OpenDirectory: what the passed descriptor refers to (<c>/proc/self/fd</c>), per call.</summary>
    public ConcurrentQueue<(string Member, string Path)> OpenedDescriptors { get; } = new();

    /// <summary>The Response code (0 success, 1 cancelled, 2 other) and results each request gets.</summary>
    public Func<DBusMessage, (uint Code, Dictionary<string, DBusVariant> Results)> Respond { get; set; } =
        _ => (0, new Dictionary<string, DBusVariant> { ["uris"] = new DBusVariant("as", PickedUris) });

    /// <summary>Send the Response signal before the method reply (what a fast portal can do).</summary>
    public bool RespondBeforeReply { get; set; }

    /// <summary>Ignore handle_token and use a path of our own, as portals before version 0.9 did.</summary>
    public bool IgnoreHandleToken { get; set; }

    public uint ColorScheme { get; set; }

    /// <summary>Other settings, by namespace and key (color-scheme comes from <see cref="ColorScheme"/>).</summary>
    public ConcurrentDictionary<(string Namespace, string Key), DBusVariant> Settings { get; } = new();

    private bool TryReadSetting(DBusMessage call, out DBusVariant value)
    {
        var key = ((string)call.Body[0], (string)call.Body[1]);
        if (key == (XdgDesktopPortal.AppearanceNamespace, XdgDesktopPortal.ColorSchemeKey))
        {
            value = DBusVariant.UInt32(ColorScheme);
            return true;
        }
        return Settings.TryGetValue(key, out value);
    }

    /// <summary>Changes a setting and emits SettingChanged.</summary>
    public Task ChangeSettingAsync(string ns, string key, DBusVariant value)
    {
        Settings[(ns, key)] = value;
        return _bus.SendAsync(DBusMessage.Signal(XdgDesktopPortal.ObjectPath, XdgDesktopPortal.SettingsInterface, "SettingChanged", "ssv", ns, key, value));
    }

    /// <summary>The interfaces this portal has; calls to others get UnknownMethod (no backend).</summary>
    public HashSet<string> Interfaces { get; } = [XdgDesktopPortal.FileChooserInterface, XdgDesktopPortal.OpenUriInterface, XdgDesktopPortal.SettingsInterface,
        XdgDesktopPortal.InhibitInterface];

    public string UniqueName => _bus.UniqueName;

    private int _requests;

    private async Task HandleAsync(DBusMessage call)
    {
        Calls.Enqueue(call);
        if (call.Interface == XdgDesktopPortal.RequestInterface && call.Member == "Close")
        {
            // Closing a request (ending an inhibition).
            await _bus.SendAsync(call.CreateReply(""));
            return;
        }
        if (call.Path != XdgDesktopPortal.ObjectPath || call.Interface is null || !Interfaces.Contains(call.Interface))
        {
            await _bus.SendAsync(call.CreateError(DBusException.UnknownMethod, "No such interface"));
            return;
        }
        if (call.Interface == XdgDesktopPortal.OpenUriInterface && call.Member is "OpenFile" or "OpenDirectory")
        {
            if (call.Signature != "sha{sv}" || call.UnixFdHandles.Count != 1)
            {
                await _bus.SendAsync(call.CreateError("org.freedesktop.DBus.Error.InvalidArgs", "expected a descriptor"));
                return;
            }
            using (Microsoft.Win32.SafeHandles.SafeFileHandle fd = call.UnixFdHandles[(int)((DBusUnixFd)call.Body[1]).Index])
            {
                OpenedDescriptors.Enqueue((call.Member!, new FileInfo("/proc/self/fd/" + fd.DangerousGetHandle()).LinkTarget ?? ""));
            }
        }
        switch (call.Interface, call.Member)
        {
            case (XdgDesktopPortal.SettingsInterface, "ReadOne" or "Read") when !TryReadSetting(call, out _):
                await _bus.SendAsync(call.CreateError("org.freedesktop.portal.Error.NotFound", "Requested setting not found"));
                return;
            case (XdgDesktopPortal.SettingsInterface, "ReadOne") when SettingsReadOne:
                TryReadSetting(call, out DBusVariant one);
                await _bus.SendAsync(call.CreateReply("v", one));
                return;
            case (XdgDesktopPortal.SettingsInterface, "Read"):
                // The deprecated Read wraps the value in a second variant.
                TryReadSetting(call, out DBusVariant read);
                await _bus.SendAsync(call.CreateReply("v", new DBusVariant("v", read)));
                return;
            case (XdgDesktopPortal.FileChooserInterface, "OpenFile" or "SaveFile"):
            case (XdgDesktopPortal.OpenUriInterface, "OpenURI" or "OpenFile" or "OpenDirectory"):
            case (XdgDesktopPortal.InhibitInterface, "Inhibit"):
            {
                var options = (Dictionary<object, object>)call.Body[2];
                string token = options.TryGetValue("handle_token", out object? t) && !IgnoreHandleToken
                    ? (string)((DBusVariant)t).Value
                    : "fake" + Interlocked.Increment(ref _requests);
                string handle = "/org/freedesktop/portal/desktop/request/" + call.Sender!.TrimStart(':').Replace('.', '_') + "/" + token;
                (uint code, Dictionary<string, DBusVariant> results) = Respond(call);
                var response = DBusMessage.Signal(handle, XdgDesktopPortal.RequestInterface, "Response", "ua{sv}", code, results);
                if (RespondBeforeReply)
                {
                    await _bus.SendAsync(response);
                    await _bus.SendAsync(call.CreateReply("o", new DBusObjectPath(handle)));
                }
                else
                {
                    await _bus.SendAsync(call.CreateReply("o", new DBusObjectPath(handle)));
                    await _bus.SendAsync(response);
                }
                return;
            }
            default:
                await _bus.SendAsync(call.CreateError(DBusException.UnknownMethod, call.Member));
                return;
        }
    }

    /// <summary>Changes color-scheme and emits SettingChanged like the portal does.</summary>
    public Task ChangeColorSchemeAsync(uint scheme)
    {
        ColorScheme = scheme;
        return _bus.SendAsync(DBusMessage.Signal(XdgDesktopPortal.ObjectPath, XdgDesktopPortal.SettingsInterface, "SettingChanged", "ssv",
            XdgDesktopPortal.AppearanceNamespace, XdgDesktopPortal.ColorSchemeKey, DBusVariant.UInt32(scheme)));
    }

    /// <summary>Waits until a call to <paramref name="member"/> has arrived.</summary>
    public DBusMessage WaitForCall(string member, TimeSpan? timeout = null)
    {
        DBusMessage? found = null;
        X11TestApp.Poll(() => (found = Calls.FirstOrDefault(c => c.Member == member)) is not null, $"the portal received {member}", timeout);
        return found!;
    }

    public ValueTask DisposeAsync() => _bus.DisposeAsync();
}
