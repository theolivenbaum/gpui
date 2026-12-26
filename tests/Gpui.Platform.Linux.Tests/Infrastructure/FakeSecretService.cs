using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;

namespace Gpui.Platform.Linux.Tests.Infrastructure;

/// <summary>
/// A stand-in keyring on a test bus: owns <c>org.freedesktop.secrets</c> with one default collection, answers the
/// Service/Collection/Item calls <see cref="SecretService"/> makes, and can require a prompt for unlocking.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class FakeSecretService : IAsyncDisposable
{
    private const string CollectionPath = "/org/freedesktop/secrets/collection/login";

    private readonly DBusConnection _bus;
    private int _nextItem;
    private int _nextSession;

    private FakeSecretService(DBusConnection bus) => _bus = bus;

    public static async Task<FakeSecretService> StartAsync(string address)
    {
        DBusConnection bus = await DBusConnection.ConnectAsync(address);
        var service = new FakeSecretService(bus);
        bus.MethodCallHandler = service.HandleAsync;
        Assert.Equal(1u, await bus.RequestNameAsync(SecretService.ServiceName));
        return service;
    }

    public sealed class Item(string path, string label, Dictionary<string, string> attributes, byte[] secret, string contentType)
    {
        public string Path { get; } = path;
        public string Label { get; set; } = label;
        public Dictionary<string, string> Attributes { get; set; } = attributes;
        public byte[] Secret { get; set; } = secret;
        public string ContentType { get; set; } = contentType;
    }

    /// <summary>The items in the default collection.</summary>
    public List<Item> Items { get; } = [];

    /// <summary>When true, the collection is locked and unlocking it needs a prompt.</summary>
    public bool Locked { get; set; }

    /// <summary>When true, the unlock prompt is dismissed instead of completed.</summary>
    public bool DismissPrompt { get; set; }

    /// <summary>The algorithms sessions were opened with.</summary>
    public List<string> SessionAlgorithms { get; } = [];

    public int PromptsShown { get; private set; }

    private async Task HandleAsync(DBusMessage call)
    {
        DBusMessage reply;
        try
        {
            reply = Handle(call);
        }
        catch (DBusException e)
        {
            reply = call.CreateError(e.ErrorName, e.ErrorMessage);
        }
        await _bus.SendAsync(reply);
        if (call.Interface == SecretService.PromptInterface && call.Member == "Prompt")
        {
            if (!DismissPrompt)
            {
                Locked = false;
            }
            await _bus.SendAsync(DBusMessage.Signal(call.Path!, SecretService.PromptInterface, "Completed", "bv",
                DismissPrompt, new DBusVariant("ao", new object[] { new DBusObjectPath(CollectionPath) })));
        }
    }

    private DBusMessage Handle(DBusMessage call)
    {
        switch (call.Interface, call.Member)
        {
            case (SecretService.ServiceInterface, "OpenSession"):
                SessionAlgorithms.Add((string)call.Body[0]);
                return call.CreateReply("vo", DBusVariant.String(""), new DBusObjectPath("/org/freedesktop/secrets/session/s" + ++_nextSession));
            case (SecretService.ServiceInterface, "ReadAlias"):
                return call.CreateReply("o", new DBusObjectPath((string)call.Body[0] == "default" ? CollectionPath : "/"));
            case (SecretService.ServiceInterface, "Unlock"):
                if (Locked)
                {
                    PromptsShown++;
                    return call.CreateReply("aoo", Array.Empty<object>(), new DBusObjectPath("/org/freedesktop/secrets/prompt/p" + PromptsShown));
                }
                return call.CreateReply("aoo", (object[])call.Body[0], new DBusObjectPath("/"));
            case ("org.freedesktop.Secret.Session", "Close"):
                return call.CreateReply();
            case (SecretService.PromptInterface, "Prompt"):
                return call.CreateReply();
            case (SecretService.CollectionInterface, "CreateItem"):
            {
                RequireUnlocked();
                var properties = (Dictionary<object, object>)call.Body[0];
                var secret = (object[])call.Body[1];
                bool replace = (bool)call.Body[2];
                string label = (string)((DBusVariant)properties[SecretService.ItemInterface + ".Label"]).Value;
                Dictionary<string, string> attributes = ((Dictionary<object, object>)((DBusVariant)properties[SecretService.ItemInterface + ".Attributes"]).Value)
                    .ToDictionary(p => (string)p.Key, p => (string)p.Value);
                Item? existing = replace ? Items.Find(i => SameAttributes(i.Attributes, attributes)) : null;
                if (existing is null)
                {
                    existing = new Item(CollectionPath + "/" + ++_nextItem, label, attributes, (byte[])secret[2], (string)secret[3]);
                    Items.Add(existing);
                }
                else
                {
                    existing.Label = label;
                    existing.Secret = (byte[])secret[2];
                    existing.ContentType = (string)secret[3];
                }
                return call.CreateReply("oo", new DBusObjectPath(existing.Path), new DBusObjectPath("/"));
            }
            case (SecretService.CollectionInterface, "SearchItems"):
            {
                var wanted = (Dictionary<object, object>)call.Body[0];
                object[] found = [.. Items.Where(i => wanted.All(w => i.Attributes.TryGetValue((string)w.Key, out string? v) && v == (string)w.Value))
                    .Select(i => (object)new DBusObjectPath(i.Path))];
                return call.CreateReply("ao", (object)found);
            }
            case (SecretService.PropertiesInterface, "Get") when (string)call.Body[1] == "Attributes":
                return call.CreateReply("v", new DBusVariant("a{ss}", ItemAt(call.Path!).Attributes));
            case (SecretService.ItemInterface, "GetSecret"):
            {
                RequireUnlocked();
                Item item = ItemAt(call.Path!);
                return call.CreateReply("(oayays)", (object)new object[] { call.Body[0], Array.Empty<byte>(), item.Secret, item.ContentType });
            }
            case (SecretService.ItemInterface, "Delete"):
                RequireUnlocked();
                Items.Remove(ItemAt(call.Path!));
                return call.CreateReply("o", new DBusObjectPath("/"));
            default:
                return call.CreateError(DBusException.UnknownMethod, call.Member);
        }
    }

    private void RequireUnlocked()
    {
        if (Locked)
        {
            throw new DBusException("org.freedesktop.Secret.Error.IsLocked", "the collection is locked");
        }
    }

    private Item ItemAt(string path) => Items.Find(i => i.Path == path) ?? throw new DBusException(DBusException.UnknownObject, path);

    private static bool SameAttributes(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out string? v) && v == p.Value);

    public ValueTask DisposeAsync() => _bus.DisposeAsync();
}
