using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;

namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// A stand-in notification daemon on a test bus: owns <c>org.freedesktop.Notifications</c>, answers <c>Notify</c>
/// with increasing ids, records the calls, and emits <c>ActionInvoked</c>/<c>NotificationClosed</c> on request.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class FakeNotificationServer : IAsyncDisposable
{
    private readonly DBusConnection _bus;
    private uint _nextId;

    private FakeNotificationServer(DBusConnection bus) => _bus = bus;

    public static async Task<FakeNotificationServer> StartAsync(string address)
    {
        DBusConnection bus = await DBusConnection.ConnectAsync(address);
        var server = new FakeNotificationServer(bus);
        bus.MethodCallHandler = server.HandleAsync;
        Assert.Equal(1u, await bus.RequestNameAsync(FreedesktopNotifications.ServiceName));
        return server;
    }

    /// <summary>The Notify calls received, with the id each got.</summary>
    public BlockingCollection<(DBusMessage Call, uint Id)> Notifications { get; } = [];

    /// <summary>When set, ActionInvoked for this action is sent before Notify's reply (a fast server).</summary>
    public string? InvokeBeforeReply { get; set; }

    private async Task HandleAsync(DBusMessage call)
    {
        if (call.Interface == FreedesktopNotifications.Interface && call.Member == "Notify")
        {
            uint id = Interlocked.Increment(ref _nextId);
            if (InvokeBeforeReply is { } action)
            {
                await InvokeAsync(id, action);
            }
            await _bus.SendAsync(call.CreateReply("u", id));
            Notifications.Add((call, id));
            return;
        }
        await _bus.SendAsync(call.CreateError(DBusException.UnknownMethod, call.Member));
    }

    /// <summary>The next Notify call (waits up to 10 s).</summary>
    public (DBusMessage Call, uint Id) NextNotification()
    {
        Assert.True(Notifications.TryTake(out var next, TimeSpan.FromSeconds(10)), "no Notify call arrived");
        return next;
    }

    public Task InvokeAsync(uint id, string action) =>
        _bus.SendAsync(DBusMessage.Signal(FreedesktopNotifications.ObjectPath, FreedesktopNotifications.Interface, "ActionInvoked", "us", id, action));

    /// <summary>Closes notification <paramref name="id"/>; reason 2 is "dismissed by the user".</summary>
    public Task CloseAsync(uint id, uint reason = 2) =>
        _bus.SendAsync(DBusMessage.Signal(FreedesktopNotifications.ObjectPath, FreedesktopNotifications.Interface, "NotificationClosed", "uu", id, reason));

    public ValueTask DisposeAsync() => _bus.DisposeAsync();
}
