using System.Runtime.Versioning;

namespace Gpui.Platform.Linux.DBus;

/// <summary>
/// Credentials in the desktop keyring over the Secret Service D-Bus API (<c>org.freedesktop.secrets</c>: GNOME Keyring,
/// KWallet, KeePassXC), as Rust's Linux platform stores them through <c>oo7</c>: items of the default collection
/// labelled with the key and carrying the attributes <c>credential-key</c> = key and <c>username</c>. Each call opens
/// its own connection and a <c>plain</c> session, unlocks the collection (answering the keyring's prompt if it shows
/// one), and runs on the thread pool, as Rust runs them on the background executor.
/// </summary>
/// <remarks>
/// Deviation: oo7 uses the portal's file-backed keyring inside a Flatpak sandbox and encrypts secrets in transit
/// (Diffie-Hellman session); the port always talks to the Secret Service and uses the <c>plain</c> algorithm, which
/// the specification allows over the private session bus.
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed class SecretService(string? sessionBusAddress = null)
{
    public const string ServiceName = "org.freedesktop.secrets";
    public const string ServicePath = "/org/freedesktop/secrets";
    public const string ServiceInterface = "org.freedesktop.Secret.Service";
    public const string CollectionInterface = "org.freedesktop.Secret.Collection";
    public const string ItemInterface = "org.freedesktop.Secret.Item";
    public const string PromptInterface = "org.freedesktop.Secret.Prompt";
    public const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    /// <summary>The attribute that holds the caller's key (Rust's <c>CREDENTIAL_KEY_ATTRIBUTE</c>).</summary>
    public const string CredentialKeyAttribute = "credential-key";

    private const string NoPrompt = "/";

    private static readonly TimeSpan s_promptTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Creates or replaces the item for <paramref name="key"/> (Rust's <c>write_credentials</c>).</summary>
    public Task WriteAsync(string key, string username, byte[] password) => Task.Run(async () =>
    {
        await using Session session = await OpenAsync().ConfigureAwait(false);
        var attributes = new Dictionary<string, string> { [CredentialKeyAttribute] = key, ["username"] = username };
        var properties = new Dictionary<string, DBusVariant>
        {
            [ItemInterface + ".Label"] = DBusVariant.String(key),
            [ItemInterface + ".Attributes"] = new DBusVariant("a{ss}", attributes),
        };
        DBusMessage reply = await session.Bus.CallAsync(ServiceName, session.Collection, CollectionInterface, "CreateItem", "a{sv}(oayays)b",
            properties, session.Secret(password), true).ConfigureAwait(false);
        await session.CompletePromptAsync((DBusObjectPath)reply.Body[1]).ConfigureAwait(false);
    });

    /// <summary>The username and secret of the first item for <paramref name="key"/>, or null (Rust's <c>read_credentials</c>).</summary>
    public Task<Credentials?> ReadAsync(string key) => Task.Run(async () =>
    {
        await using Session session = await OpenAsync().ConfigureAwait(false);
        if (await session.FindAsync(key).ConfigureAwait(false) is not { } item)
        {
            return null;
        }
        DBusMessage attributesReply = await session.Bus.CallAsync(ServiceName, item, PropertiesInterface, "Get", "ss", ItemInterface, "Attributes").ConfigureAwait(false);
        var attributes = (Dictionary<object, object>)((DBusVariant)attributesReply.Body[0]).Innermost;
        if (!attributes.TryGetValue("username", out object? username))
        {
            throw new InvalidOperationException("Cannot find username in stored credentials");
        }
        await session.UnlockAsync(item).ConfigureAwait(false);
        DBusMessage secretReply = await session.Bus.CallAsync(ServiceName, item, ItemInterface, "GetSecret", "o", session.Path).ConfigureAwait(false);
        var secret = (object[])secretReply.Body[0];
        return (Credentials?)new Credentials((string)username, (byte[])secret[2]);
    });

    /// <summary>Deletes the first item for <paramref name="key"/>, if any (Rust's <c>delete_credentials</c>).</summary>
    public Task DeleteAsync(string key) => Task.Run(async () =>
    {
        await using Session session = await OpenAsync().ConfigureAwait(false);
        if (await session.FindAsync(key).ConfigureAwait(false) is { } item)
        {
            DBusMessage reply = await session.Bus.CallAsync(ServiceName, item, ItemInterface, "Delete").ConfigureAwait(false);
            await session.CompletePromptAsync((DBusObjectPath)reply.Body[0]).ConfigureAwait(false);
        }
    });

    private async Task<Session> OpenAsync()
    {
        string address = sessionBusAddress ?? DBusConnection.SessionBusAddress
            ?? throw new InvalidOperationException("no D-Bus session bus to reach the Secret Service on");
        DBusConnection bus = await DBusConnection.ConnectAsync(address).ConfigureAwait(false);
        try
        {
            DBusMessage opened = await bus.CallAsync(ServiceName, ServicePath, ServiceInterface, "OpenSession", "sv", "plain", DBusVariant.String("")).ConfigureAwait(false);
            string path = ((DBusObjectPath)opened.Body[1]).Value;
            DBusMessage alias = await bus.CallAsync(ServiceName, ServicePath, ServiceInterface, "ReadAlias", "s", "default").ConfigureAwait(false);
            string collection = ((DBusObjectPath)alias.Body[0]).Value;
            if (collection == NoPrompt)
            {
                throw new InvalidOperationException("the Secret Service has no default collection");
            }
            var session = new Session(bus, path, collection);
            await session.UnlockAsync(collection).ConfigureAwait(false);
            return session;
        }
        catch
        {
            await bus.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class Session(DBusConnection bus, string path, string collection) : IAsyncDisposable
    {
        public DBusConnection Bus { get; } = bus;

        public string Path { get; } = path;

        public string Collection { get; } = collection;

        /// <summary>A <c>Secret</c> struct (<c>(oayays)</c>): session, no parameters (plain), the value, its content type.</summary>
        public object[] Secret(byte[] value) => [new DBusObjectPath(Path), Array.Empty<byte>(), value, "text/plain"];

        public async Task<string?> FindAsync(string key)
        {
            var attributes = new Dictionary<string, string> { [CredentialKeyAttribute] = key };
            DBusMessage reply = await Bus.CallAsync(ServiceName, Collection, CollectionInterface, "SearchItems", "a{ss}", attributes).ConfigureAwait(false);
            var items = (object[])reply.Body[0];
            return items.Length == 0 ? null : ((DBusObjectPath)items[0]).Value;
        }

        public async Task UnlockAsync(string objectPath)
        {
            DBusMessage reply = await Bus.CallAsync(ServiceName, ServicePath, ServiceInterface, "Unlock", "ao", (object)new object[] { new DBusObjectPath(objectPath) }).ConfigureAwait(false);
            await CompletePromptAsync((DBusObjectPath)reply.Body[1]).ConfigureAwait(false);
        }

        /// <summary>Shows the keyring's prompt (e.g. for the keyring password) and waits for the user; throws if dismissed.</summary>
        public async Task CompletePromptAsync(DBusObjectPath prompt)
        {
            if (prompt.Value == NoPrompt)
            {
                return;
            }
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using IDisposable subscription = await Bus.SubscribeAsync(new DBusSignalMatch(Path: prompt.Value, Interface: PromptInterface, Member: "Completed"),
                signal => completed.TrySetResult((bool)signal.Body[0])).ConfigureAwait(false);
            await Bus.CallAsync(ServiceName, prompt.Value, PromptInterface, "Prompt", "s", "").ConfigureAwait(false);
            bool dismissed = await completed.Task.WaitAsync(s_promptTimeout).ConfigureAwait(false);
            if (dismissed)
            {
                throw new OperationCanceledException("the keyring prompt was dismissed");
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                await Bus.CallAsync(ServiceName, Path, "org.freedesktop.Secret.Session", "Close").ConfigureAwait(false);
            }
            catch (DBusException)
            {
            }
            await Bus.DisposeAsync().ConfigureAwait(false);
        }
    }
}
