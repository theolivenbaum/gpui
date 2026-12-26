using System.Buffers.Binary;

namespace Gpui.Platform.Linux.DBus;

/// <summary>A D-Bus message: a header (type, serial, routing fields) and a body of values described by <see cref="Signature"/>.</summary>
public sealed class DBusMessage
{
    /// <summary>The largest message the specification allows (128 MiB).</summary>
    public const int MaxMessageLength = 128 * 1024 * 1024;

    private const byte FieldPath = 1;
    private const byte FieldInterface = 2;
    private const byte FieldMember = 3;
    private const byte FieldErrorName = 4;
    private const byte FieldReplySerial = 5;
    private const byte FieldDestination = 6;
    private const byte FieldSender = 7;
    private const byte FieldSignature = 8;
    private const byte FieldUnixFds = 9;

    public DBusMessageType Type { get; init; }

    public DBusMessageFlags Flags { get; init; }

    /// <summary>Assigned by <see cref="DBusConnection"/> when the message is sent.</summary>
    public uint Serial { get; internal set; }

    public uint? ReplySerial { get; init; }

    public string? Path { get; init; }

    public string? Interface { get; init; }

    public string? Member { get; init; }

    public string? ErrorName { get; init; }

    public string? Destination { get; init; }

    public string? Sender { get; init; }

    public string Signature { get; init; } = "";

    public uint UnixFds { get; init; }

    /// <summary>
    /// The file descriptors that travel with the message (<c>h</c> values index into them). Sent ones
    /// stay owned by the caller; received ones belong to the message's reader, who disposes them.
    /// </summary>
    public IReadOnlyList<Microsoft.Win32.SafeHandles.SafeFileHandle> UnixFdHandles { get; init; } = [];

    public IReadOnlyList<object> Body { get; init; } = [];

    public static DBusMessage MethodCall(string? destination, string path, string? iface, string member, string signature = "", params object[] body) => new()
    {
        Type = DBusMessageType.MethodCall,
        Destination = destination,
        Path = path,
        Interface = iface,
        Member = member,
        Signature = signature,
        Body = body,
    };

    public static DBusMessage Signal(string path, string iface, string member, string signature = "", params object[] body) => new()
    {
        Type = DBusMessageType.Signal,
        Path = path,
        Interface = iface,
        Member = member,
        Signature = signature,
        Body = body,
    };

    /// <summary>A method return answering this call.</summary>
    public DBusMessage CreateReply(string signature = "", params object[] body) => new()
    {
        Type = DBusMessageType.MethodReturn,
        Flags = DBusMessageFlags.NoReplyExpected,
        ReplySerial = Serial,
        Destination = Sender,
        Signature = signature,
        Body = body,
    };

    /// <summary>An error answering this call.</summary>
    public DBusMessage CreateError(string errorName, string? message = null) => new()
    {
        Type = DBusMessageType.Error,
        Flags = DBusMessageFlags.NoReplyExpected,
        ReplySerial = Serial,
        Destination = Sender,
        ErrorName = errorName,
        Signature = message is null ? "" : "s",
        Body = message is null ? [] : [message],
    };

    /// <summary>The first body value as a string, as error replies carry their message.</summary>
    public string? FirstString => Body.Count > 0 && Signature.Length > 0 && Signature[0] == 's' ? (string)Body[0] : null;

    public override string ToString() =>
        $"{Type} serial={Serial} reply={ReplySerial} path={Path} {Interface}.{Member} error={ErrorName} dest={Destination} sender={Sender} sig={Signature}";

    /// <summary>Serializes the message (little-endian) with <paramref name="serial"/>.</summary>
    public byte[] Serialize(uint serial)
    {
        Validate();
        var body = new DBusWriter();
        body.WriteValues(Signature, Body);

        var header = new DBusWriter(128 + body.Length);
        header.WriteByte((byte)'l');
        header.WriteByte((byte)Type);
        header.WriteByte((byte)Flags);
        header.WriteByte(1);
        header.WriteUInt32((uint)body.Length);
        header.WriteUInt32(serial);
        var fields = new List<object>();
        void Add(byte code, string signature, object? value)
        {
            if (value is not null)
            {
                fields.Add(new object[] { code, new DBusVariant(signature, value) });
            }
        }
        Add(FieldPath, "o", Path is null ? null : new DBusObjectPath(Path));
        Add(FieldInterface, "s", Interface);
        Add(FieldMember, "s", Member);
        Add(FieldErrorName, "s", ErrorName);
        Add(FieldReplySerial, "u", ReplySerial);
        Add(FieldDestination, "s", Destination);
        Add(FieldSender, "s", Sender);
        Add(FieldSignature, "g", Signature.Length > 0 ? new DBusSignature(Signature) : null);
        uint fds = Math.Max(UnixFds, (uint)UnixFdHandles.Count);
        Add(FieldUnixFds, "u", fds > 0 ? fds : null);
        header.WriteValue("a(yv)", fields);
        header.Align(8);
        int length = header.Length + body.Length;
        if (length > MaxMessageLength)
        {
            throw new DBusProtocolException("Message is larger than 128 MiB.");
        }
        byte[] result = new byte[length];
        header.Written.CopyTo(result);
        body.Written.CopyTo(result.AsSpan(header.Length));
        return result;
    }

    private void Validate()
    {
        switch (Type)
        {
            case DBusMessageType.MethodCall when Path is null || Member is null:
                throw new InvalidOperationException("Method calls need a path and a member.");
            case DBusMessageType.Signal when Path is null || Member is null || Interface is null:
                throw new InvalidOperationException("Signals need a path, an interface and a member.");
            case DBusMessageType.MethodReturn when ReplySerial is null:
                throw new InvalidOperationException("Method returns need a reply serial.");
            case DBusMessageType.Error when ReplySerial is null || ErrorName is null:
                throw new InvalidOperationException("Errors need a reply serial and an error name.");
            case DBusMessageType.Invalid:
                throw new InvalidOperationException("Message type is invalid.");
            default:
                break;
        }
    }

    /// <summary>
    /// The total length of the message whose first 16 bytes are <paramref name="prefix"/>, or throws
    /// if the prefix isn't a D-Bus message header.
    /// </summary>
    public static int MessageLength(ReadOnlySpan<byte> prefix)
    {
        if (prefix.Length < 16)
        {
            throw new ArgumentException("Need the first 16 bytes.", nameof(prefix));
        }
        bool big = prefix[0] switch
        {
            (byte)'l' => false,
            (byte)'B' => true,
            _ => throw new DBusProtocolException("Unknown byte order."),
        };
        if (prefix[3] != 1)
        {
            throw new DBusProtocolException($"Unsupported protocol version {prefix[3]}.");
        }
        uint bodyLength = big ? BinaryPrimitives.ReadUInt32BigEndian(prefix[4..]) : BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]);
        uint fieldsLength = big ? BinaryPrimitives.ReadUInt32BigEndian(prefix[12..]) : BinaryPrimitives.ReadUInt32LittleEndian(prefix[12..]);
        long headerLength = 16 + (long)fieldsLength;
        headerLength = (headerLength + 7) & ~7L;
        long total = headerLength + bodyLength;
        if (total > MaxMessageLength)
        {
            throw new DBusProtocolException("Message is larger than 128 MiB.");
        }
        return (int)total;
    }

    /// <summary>Parses one whole message.</summary>
    public static DBusMessage Parse(ReadOnlySpan<byte> data, IReadOnlyList<Microsoft.Win32.SafeHandles.SafeFileHandle>? unixFdHandles = null)
    {
        int total = MessageLength(data);
        if (data.Length != total)
        {
            throw new DBusProtocolException($"Message is {data.Length} bytes, its header says {total}.");
        }
        bool big = data[0] == (byte)'B';
        var reader = new DBusReader(data, big, position: 1);
        var type = (DBusMessageType)reader.ReadByte();
        var flags = (DBusMessageFlags)reader.ReadByte();
        reader.ReadByte();
        uint bodyLength = reader.ReadUInt32();
        uint serial = reader.ReadUInt32();
        if (serial == 0)
        {
            throw new DBusProtocolException("Serial 0 is invalid.");
        }
        var fields = (object[])reader.ReadValue("a(yv)");
        reader.Align(8);
        int bodyStart = reader.Position;
        string? path = null, iface = null, member = null, errorName = null, destination = null, sender = null, signature = null;
        uint? replySerial = null;
        uint unixFds = 0;
        foreach (object[] field in fields.Cast<object[]>())
        {
            var value = (DBusVariant)field[1];
            switch ((byte)field[0])
            {
                case FieldPath: path = Expect<DBusObjectPath>(value, "o").Value; break;
                case FieldInterface: iface = Expect<string>(value, "s"); break;
                case FieldMember: member = Expect<string>(value, "s"); break;
                case FieldErrorName: errorName = Expect<string>(value, "s"); break;
                case FieldReplySerial: replySerial = Expect<uint>(value, "u"); break;
                case FieldDestination: destination = Expect<string>(value, "s"); break;
                case FieldSender: sender = Expect<string>(value, "s"); break;
                case FieldSignature: signature = Expect<DBusSignature>(value, "g").Value; break;
                case FieldUnixFds: unixFds = Expect<uint>(value, "u"); break;
                default: break; // Unknown fields must be ignored.
            }
        }
        signature ??= "";
        var bodyReader = new DBusReader(data[..(bodyStart + (int)bodyLength)], big, bodyStart);
        object[] body = bodyReader.ReadValues(signature);
        if (!bodyReader.AtEnd)
        {
            throw new DBusProtocolException("Body is longer than its signature.");
        }
        return new DBusMessage
        {
            Type = type,
            Flags = flags,
            Serial = serial,
            ReplySerial = replySerial,
            Path = path,
            Interface = iface,
            Member = member,
            ErrorName = errorName,
            Destination = destination,
            Sender = sender,
            Signature = signature,
            UnixFds = unixFds,
            UnixFdHandles = unixFdHandles ?? [],
            Body = body,
        };
    }

    private static T Expect<T>(DBusVariant value, string signature) =>
        value.Signature == signature ? (T)value.Value : throw new DBusProtocolException($"Header field has type '{value.Signature}', expected '{signature}'.");
}
