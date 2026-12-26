// D-Bus calls here are bounded by their own timeouts; the test token adds nothing.
#pragma warning disable xUnit1051
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;

namespace Gpui.Platform.Linux.Tests;

/// <summary>The D-Bus wire format, checked against hand-assembled bytes from the specification.</summary>
public sealed class DBusMarshallingTests
{
    private static readonly string[] TwoUris = ["file:///a", "file:///b"];

    private static byte[] Write(string signature, params object[] values)
    {
        var writer = new DBusWriter();
        writer.WriteValues(signature, values);
        return writer.ToArray();
    }

    private static object[] Read(string signature, byte[] data, bool bigEndian = false)
    {
        var reader = new DBusReader(data, bigEndian);
        object[] values = reader.ReadValues(signature);
        Assert.True(reader.AtEnd);
        return values;
    }

    [Fact]
    public void BasicTypesAreAlignedToTheirSize()
    {
        byte[] bytes = Write("yus", (byte)1, 2u, "ab");
        Assert.Equal(Convert.FromHexString("01000000" + "02000000" + "02000000" + "616200"), bytes);
        Assert.Equal([(byte)1, 2u, "ab"], Read("yus", bytes));
    }

    [Fact]
    public void EightByteValuesAndStructsAlignToEight()
    {
        byte[] bytes = Write("y(xb)nd", (byte)7, new object[] { -2L, true }, (short)-3, 0.5);
        Assert.Equal(Convert.FromHexString(
            "07" + "00000000000000" + "FEFFFFFFFFFFFFFF" + "01000000" + "FDFF" + "0000" + "000000000000E03F"), bytes);
        object[] values = Read("y(xb)nd", bytes);
        Assert.Equal((byte)7, values[0]);
        Assert.Equal([-2L, true], (object[])values[1]);
        Assert.Equal((short)-3, values[2]);
        Assert.Equal(0.5, values[3]);
    }

    [Fact]
    public void ArrayLengthExcludesThePaddingBeforeTheFirstElement()
    {
        // ax: length 8 at offset 0, then 4 bytes of padding to the 8-aligned element.
        Assert.Equal(Convert.FromHexString("08000000" + "00000000" + "0100000000000000"), Write("ax", (object)new object[] { 1L }));
        // An empty array of structs is still padded to its element alignment.
        Assert.Equal(Convert.FromHexString("00000000" + "00000000"), Write("a(i)", (object)Array.Empty<object>()));
        Assert.Empty((object[])Read("a(i)", Convert.FromHexString("0000000000000000"))[0]);
    }

    [Fact]
    public void DictionariesOfVariants()
    {
        var dict = new Dictionary<string, DBusVariant>
        {
            ["modal"] = DBusVariant.Bool(true),
            ["current_folder"] = DBusVariant.ByteString("/tmp"),
            ["uris"] = new DBusVariant("as", TwoUris),
        };
        byte[] bytes = Write("a{sv}", dict);
        var read = (Dictionary<object, object>)Read("a{sv}", bytes)[0];
        Assert.Equal(new DBusVariant("b", true), read["modal"]);
        Assert.Equal("/tmp\0"u8.ToArray(), (byte[])((DBusVariant)read["current_folder"]).Value);
        Assert.Equal(["file:///a", "file:///b"], (object[])((DBusVariant)read["uris"]).Value);
        // a{sv} with one entry {"a": <uint32 5>}: length, pad to 8, key, signature "u", value.
        Assert.Equal(Convert.FromHexString("10000000" + "00000000" + "01000000" + "6100" + "01" + "7500" + "000000" + "05000000"),
            Write("a{sv}", new Dictionary<string, DBusVariant> { ["a"] = DBusVariant.UInt32(5) }));
    }

    [Fact]
    public void ObjectPathsSignaturesAndNestedVariants()
    {
        byte[] bytes = Write("ogv", new DBusObjectPath("/a/b_1"), new DBusSignature("a{sv}"), new DBusVariant("v", DBusVariant.String("x")));
        object[] values = Read("ogv", bytes);
        Assert.Equal(new DBusObjectPath("/a/b_1"), values[0]);
        Assert.Equal(new DBusSignature("a{sv}"), values[1]);
        Assert.Equal("x", ((DBusVariant)values[2]).Innermost);
        Assert.Throws<ArgumentException>(() => Write("o", new DBusObjectPath("/a//b")));
        Assert.Throws<ArgumentException>(() => Write("o", new DBusObjectPath("a")));
        Assert.True(DBusObjectPath.IsValid("/"));
        Assert.False(DBusObjectPath.IsValid("/a/"));
        Assert.False(DBusObjectPath.IsValid("/a-b"));
    }

    [Fact]
    public void BigEndianValues()
    {
        object[] values = Read("qux", Convert.FromHexString("0102" + "0000" + "00000003" + "0000000000000004"), bigEndian: true);
        Assert.Equal([(ushort)0x0102, 3u, 4L], values);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("(")]
    [InlineData("()")]
    [InlineData("{sv}")]
    [InlineData("a{vs}")]
    [InlineData("a{sss}")]
    [InlineData("z")]
    public void InvalidSignaturesAreRejected(string signature) =>
        Assert.Throws<DBusProtocolException>(() => DBusSignatures.Split(signature));

    [Fact]
    public void SignaturesSplitIntoCompleteTypes() =>
        Assert.Equal(["s", "a{sv}", "(ia(yv))", "v", "aai"], DBusSignatures.Split("sa{sv}(ia(yv))vaai"));

    [Fact]
    public void TruncatedAndMalformedDataThrows()
    {
        Assert.Throws<DBusProtocolException>(() => Read("u", [1, 0]));
        Assert.Throws<DBusProtocolException>(() => Read("s", Convert.FromHexString("05000000616263")));
        Assert.Throws<DBusProtocolException>(() => Read("b", Convert.FromHexString("02000000")));
        // Non-zero padding.
        Assert.Throws<DBusProtocolException>(() => Read("yu", Convert.FromHexString("01FF000002000000")));
    }

    [Fact]
    public void MessagesRoundTrip()
    {
        DBusMessage call = DBusMessage.MethodCall("org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop",
            "org.freedesktop.portal.FileChooser", "OpenFile", "ssa{sv}", "x11:1a", "Open File",
            new Dictionary<string, DBusVariant> { ["multiple"] = DBusVariant.Bool(true) });
        byte[] bytes = call.Serialize(7);
        Assert.Equal(bytes.Length, DBusMessage.MessageLength(bytes));
        DBusMessage parsed = DBusMessage.Parse(bytes);
        Assert.Equal(DBusMessageType.MethodCall, parsed.Type);
        Assert.Equal(7u, parsed.Serial);
        Assert.Equal("org.freedesktop.portal.Desktop", parsed.Destination);
        Assert.Equal("/org/freedesktop/portal/desktop", parsed.Path);
        Assert.Equal("org.freedesktop.portal.FileChooser", parsed.Interface);
        Assert.Equal("OpenFile", parsed.Member);
        Assert.Equal("ssa{sv}", parsed.Signature);
        Assert.Equal("x11:1a", parsed.Body[0]);
        Assert.Equal(new DBusVariant("b", true), ((Dictionary<object, object>)parsed.Body[2])["multiple"]);

        DBusMessage error = parsed.CreateError("org.example.Error", "nope");
        DBusMessage parsedError = DBusMessage.Parse(error.Serialize(8));
        Assert.Equal((DBusMessageType.Error, 7u, "org.example.Error", "nope"), (parsedError.Type, parsedError.ReplySerial, parsedError.ErrorName, parsedError.FirstString));
    }

    [Fact]
    public void HelloMatchesTheReferenceEncoding()
    {
        // Hello (serial 1) laid out by hand from the specification: the fixed header, then the
        // a(yv) header fields (each struct 8-aligned, path 21 bytes + NUL), then padding to 8.
        byte[] expected = Convert.FromHexString(
            "6C010001" + "00000000" + "01000000" + "6D000000" +
            "01016F00" + "15000000" + "2F6F72672F667265656465736B746F702F4442757300" + "0000" +
            "02017300" + "14000000" + "6F72672E667265656465736B746F702E4442757300" + "000000" +
            "03017300" + "05000000" + "48656C6C6F00" + "0000" +
            "06017300" + "14000000" + "6F72672E667265656465736B746F702E4442757300");
        byte[] padded = new byte[(expected.Length + 7) & ~7];
        expected.CopyTo(padded, 0);
        DBusMessage hello = DBusMessage.MethodCall("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "Hello");
        Assert.Equal(Convert.ToHexString(padded), Convert.ToHexString(hello.Serialize(1)));
    }

    [Fact]
    public void MatchRules()
    {
        var match = new DBusSignalMatch("org.freedesktop.portal.Desktop", "/p", "org.freedesktop.portal.Request", "Response");
        Assert.Equal("type='signal',sender='org.freedesktop.portal.Desktop',path='/p',interface='org.freedesktop.portal.Request',member='Response'", match.Rule);
        DBusMessage signal = DBusMessage.Signal("/p", "org.freedesktop.portal.Request", "Response", "u", 0u);
        Assert.True(match.Matches(signal));
        Assert.False(match.Matches(DBusMessage.Signal("/q", "org.freedesktop.portal.Request", "Response")));
        Assert.False(new DBusSignalMatch(Arg0: "x").Matches(DBusMessage.Signal("/p", "a.b", "C", "s", "y")));
        Assert.True(new DBusSignalMatch(Arg0: "x").Matches(DBusMessage.Signal("/p", "a.b", "C", "s", "x")));
    }

    [Fact]
    public void AddressesParse()
    {
        Assert.Equal(["/run/user/1000/bus"], DBusConnection.ParseAddress("unix:path=/run/user/1000/bus").Select(e => e.ToString()));
        Assert.Equal(["/tmp/a b", "/x"], DBusConnection.ParseAddress("tcp:host=h,port=1;unix:path=/tmp/a%20b,guid=00;unix:path=/x").Select(e => e.ToString()));
        Assert.Single(DBusConnection.ParseAddress("unix:abstract=/tmp/dbus-XYZ,guid=1"));
    }

    [Fact]
    public void PortalHelpers()
    {
        Assert.Equal("/org/freedesktop/portal/desktop/request/1_42/gpui3", XdgDesktopPortal.RequestPath(":1.42", "gpui3"));
        Assert.Equal(WindowAppearance.Dark, XdgDesktopPortal.AppearanceFromColorScheme(1));
        Assert.Equal(WindowAppearance.Light, XdgDesktopPortal.AppearanceFromColorScheme(2));
        Assert.Equal(WindowAppearance.Light, XdgDesktopPortal.AppearanceFromColorScheme(0));
        var results = new Dictionary<object, object> { ["uris"] = new DBusVariant("as", new object[] { "file:///tmp/a%20b", "https://example.com/x", "file:///c" }) };
        Assert.Equal(["/tmp/a b", "/c"], XdgDesktopPortal.UriPaths(results));
    }
}

/// <summary>The connection against a real dbus-daemon.</summary>
[SupportedOSPlatform("linux")]
public sealed class DBusConnectionTests(DBusDaemonFixture fixture) : IClassFixture<DBusDaemonFixture>
{
    private string Bus => fixture.Daemon.RequireBus();

    [Fact]
    public async Task HelloAssignsUniqueNames()
    {
        await using DBusConnection a = await DBusConnection.ConnectAsync(Bus);
        await using DBusConnection b = await DBusConnection.ConnectAsync(Bus);
        Assert.StartsWith(":", a.UniqueName);
        Assert.NotEqual(a.UniqueName, b.UniqueName);
        Assert.NotEmpty(a.ServerGuid);
        DBusMessage id = await a.CallAsync(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "GetId");
        Assert.Equal(32, ((string)id.Body[0]).Length);
    }

    [Fact]
    public async Task UnixFileDescriptorsTravelBothWays()
    {
        await using DBusConnection service = await DBusConnection.ConnectAsync(Bus);
        await using DBusConnection client = await DBusConnection.ConnectAsync(Bus);
        Assert.True(client.SupportsUnixFds);
        string dir = Directory.CreateTempSubdirectory("gpui-fd").FullName;
        try
        {
            string sent = Path.Combine(dir, "sent.txt");
            File.WriteAllText(sent, "hello through SCM_RIGHTS");
            string returned = Path.Combine(dir, "returned.txt");
            File.WriteAllText(returned, "and back");
            string? seen = null;
            service.MethodCallHandler = async call =>
            {
                // Read the passed file, then answer with a descriptor of our own.
                using (Microsoft.Win32.SafeHandles.SafeFileHandle fd = call.UnixFdHandles[(int)((DBusUnixFd)call.Body[1]).Index])
                using (var stream = new FileStream(fd, FileAccess.Read))
                using (var reader = new StreamReader(stream))
                {
                    seen = (string)call.Body[0] + ":" + reader.ReadToEnd();
                }
                using Microsoft.Win32.SafeHandles.SafeFileHandle back = File.OpenHandle(returned);
                await service.SendAsync(new DBusMessage
                {
                    Type = DBusMessageType.MethodReturn,
                    Flags = DBusMessageFlags.NoReplyExpected,
                    ReplySerial = call.Serial,
                    Destination = call.Sender,
                    Signature = "h",
                    Body = [new DBusUnixFd(0)],
                    UnixFdHandles = [back],
                });
            };
            using Microsoft.Win32.SafeHandles.SafeFileHandle handle = File.OpenHandle(sent);
            DBusMessage reply = await client.CallAsync(new DBusMessage
            {
                Type = DBusMessageType.MethodCall,
                Destination = service.UniqueName,
                Path = "/test",
                Interface = "org.example.Fds",
                Member = "Take",
                Signature = "sh",
                Body = ["label", new DBusUnixFd(0)],
                UnixFdHandles = [handle],
            });
            Assert.Equal("label:hello through SCM_RIGHTS", seen);
            Assert.Equal(1u, reply.UnixFds);
            using Microsoft.Win32.SafeHandles.SafeFileHandle received = Assert.Single(reply.UnixFdHandles);
            using var back = new StreamReader(new FileStream(received, FileAccess.Read));
            Assert.Equal("and back", back.ReadToEnd());
            // The connection keeps working for plain messages afterwards.
            Assert.Equal(32, ((string)(await client.CallAsync(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "GetId")).Body[0]).Length);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task MethodCallsRepliesAndErrorsBetweenPeers()
    {
        await using DBusConnection service = await DBusConnection.ConnectAsync(Bus);
        await using DBusConnection client = await DBusConnection.ConnectAsync(Bus);
        service.MethodCallHandler = async call =>
        {
            if (call.Member == "Echo")
            {
                await service.SendAsync(call.CreateReply(call.Signature, [.. call.Body]));
            }
            else
            {
                await service.SendAsync(call.CreateError("org.example.Nope", "no " + call.Member));
            }
        };
        Assert.Equal(1u, await service.RequestNameAsync("org.example.Echo"));
        Assert.True(await client.NameHasOwnerAsync("org.example.Echo"));

        var nested = new object[] { 1, new object[] { "deep", new DBusVariant("ay", new byte[] { 1, 2, 3 }) } };
        DBusMessage reply = await client.CallAsync("org.example.Echo", "/obj", "org.example.Echo", "Echo", "sa{sv}(i(sv))t",
            "héllo", new Dictionary<string, DBusVariant> { ["k"] = DBusVariant.Int32(-5) }, nested, ulong.MaxValue);
        Assert.Equal(service.UniqueName, reply.Sender);
        Assert.Equal("héllo", reply.Body[0]);
        Assert.Equal(DBusVariant.Int32(-5), ((Dictionary<object, object>)reply.Body[1])["k"]);
        object[] echoed = (object[])reply.Body[2];
        Assert.Equal(1, echoed[0]);
        Assert.Equal([1, 2, 3], (byte[])((DBusVariant)((object[])echoed[1])[1]).Value);
        Assert.Equal(ulong.MaxValue, reply.Body[3]);

        DBusException error = await Assert.ThrowsAsync<DBusException>(() => client.CallAsync("org.example.Echo", "/obj", "org.example.Echo", "Other"));
        Assert.Equal(("org.example.Nope", "no Other"), (error.ErrorName, error.ErrorMessage));

        DBusException unknown = await Assert.ThrowsAsync<DBusException>(() => client.CallAsync("org.example.Missing", "/obj", "org.example.X", "Y"));
        Assert.Equal(DBusException.ServiceUnknown, unknown.ErrorName);

        // Peer.Ping is answered without a handler.
        service.MethodCallHandler = null;
        await client.CallAsync("org.example.Echo", "/", "org.freedesktop.DBus.Peer", "Ping");
        DBusException noHandler = await Assert.ThrowsAsync<DBusException>(() => client.CallAsync("org.example.Echo", "/obj", "org.example.Echo", "Echo"));
        Assert.Equal(DBusException.UnknownMethod, noHandler.ErrorName);
    }

    [Fact]
    public async Task SignalsReachMatchingSubscribersOnly()
    {
        await using DBusConnection emitter = await DBusConnection.ConnectAsync(Bus);
        await using DBusConnection listener = await DBusConnection.ConnectAsync(Bus);
        var received = new System.Collections.Concurrent.ConcurrentQueue<string>();
        IDisposable subscription = await listener.SubscribeAsync(new DBusSignalMatch(Path: "/a", Interface: "org.example.S", Member: "Changed"),
            signal => received.Enqueue((string)signal.Body[0]));
        await emitter.SendAsync(DBusMessage.Signal("/b", "org.example.S", "Changed", "s", "wrong path"));
        await emitter.SendAsync(DBusMessage.Signal("/a", "org.example.S", "Other", "s", "wrong member"));
        await emitter.SendAsync(DBusMessage.Signal("/a", "org.example.S", "Changed", "s", "one"));
        X11TestApp.Poll(() => received.Count == 1, "the matching signal arrived");
        // A round trip through the bus orders everything sent before it.
        await emitter.CallAsync(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "GetId");
        await listener.CallAsync(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "GetId");
        Assert.Equal(["one"], received);

        subscription.Dispose();
        await emitter.SendAsync(DBusMessage.Signal("/a", "org.example.S", "Changed", "s", "after"));
        await emitter.CallAsync(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "GetId");
        await listener.CallAsync(DBusConnection.BusName, DBusConnection.BusPath, DBusConnection.BusInterface, "GetId");
        Assert.Equal(["one"], received);
    }

    [Fact]
    public async Task PendingCallsFailWhenThePeerLeavesOrTheConnectionCloses()
    {
        await using DBusConnection service = await DBusConnection.ConnectAsync(Bus);
        DBusConnection client = await DBusConnection.ConnectAsync(Bus);
        var arrived = new TaskCompletionSource();
        service.MethodCallHandler = _ =>
        {
            arrived.TrySetResult();
            return Task.CompletedTask; // Never replies.
        };
        await service.RequestNameAsync("org.example.Silent");
        Task<DBusMessage> call = client.CallAsync(DBusMessage.MethodCall("org.example.Silent", "/", "org.example.Silent", "Wait"), TimeSpan.FromMinutes(1));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        client.Dispose();
        DBusException error = await Assert.ThrowsAsync<DBusException>(() => call.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(DBusException.Disconnected, error.ErrorName);
        Assert.False(client.IsConnected);

        // A call to a peer that never answers times out.
        await using DBusConnection other = await DBusConnection.ConnectAsync(Bus);
        DBusException timeout = await Assert.ThrowsAsync<DBusException>(() =>
            other.CallAsync(DBusMessage.MethodCall("org.example.Silent", "/", "org.example.Silent", "Wait"), TimeSpan.FromMilliseconds(200)));
        Assert.Equal(DBusException.NoReply, timeout.ErrorName);
    }

    [Fact]
    public async Task ConnectingToAMissingSocketFails() =>
        await Assert.ThrowsAnyAsync<Exception>(() => DBusConnection.ConnectAsync("unix:path=/nonexistent/gpui-bus"));
}
