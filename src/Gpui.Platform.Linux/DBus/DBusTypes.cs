namespace Gpui.Platform.Linux.DBus;

/// <summary>A D-Bus object path (<c>o</c>), e.g. <c>/org/freedesktop/portal/desktop</c>.</summary>
public readonly record struct DBusObjectPath(string Value)
{
    public override string ToString() => Value;

    /// <summary>True when <paramref name="value"/> is a valid object path: <c>/</c>, or <c>/</c>-separated non-empty <c>[A-Za-z0-9_]</c> elements.</summary>
    public static bool IsValid(string value)
    {
        if (value.Length == 0 || value[0] != '/')
        {
            return false;
        }
        if (value.Length == 1)
        {
            return true;
        }
        if (value[^1] == '/')
        {
            return false;
        }
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '/')
            {
                if (value[i - 1] == '/')
                {
                    return false;
                }
            }
            else if (!char.IsAsciiLetterOrDigit(c) && c != '_')
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>A D-Bus type signature (<c>g</c>), e.g. <c>a{sv}</c>.</summary>
public readonly record struct DBusSignature(string Value)
{
    public override string ToString() => Value;
}

/// <summary>An index into the message's unix file descriptors (<c>h</c>). File descriptor passing isn't implemented, so these are only read.</summary>
public readonly record struct DBusUnixFd(uint Index);

/// <summary>A variant (<c>v</c>): a value with its own single complete type signature.</summary>
public readonly record struct DBusVariant(string Signature, object Value)
{
    public static DBusVariant String(string value) => new("s", value);

    public static DBusVariant Bool(bool value) => new("b", value);

    public static DBusVariant UInt32(uint value) => new("u", value);

    public static DBusVariant Int32(int value) => new("i", value);

    public static DBusVariant ObjectPath(string value) => new("o", new DBusObjectPath(value));

    /// <summary>A NUL-terminated byte string (<c>ay</c>), how portals pass file system paths.</summary>
    public static DBusVariant ByteString(string value) => new("ay", System.Text.Encoding.UTF8.GetBytes(value + "\0"));

    /// <summary>Unwraps nested variants (<c>Settings.Read</c> returns a variant inside a variant).</summary>
    public object Innermost
    {
        get
        {
            object value = Value;
            while (value is DBusVariant inner)
            {
                value = inner.Value;
            }
            return value;
        }
    }
}

public enum DBusMessageType : byte
{
    Invalid = 0,
    MethodCall = 1,
    MethodReturn = 2,
    Error = 3,
    Signal = 4,
}

[Flags]
public enum DBusMessageFlags : byte
{
    None = 0,
    NoReplyExpected = 0x1,
    NoAutoStart = 0x2,
    AllowInteractiveAuthorization = 0x4,
}

/// <summary>An error reply to a method call (or a connection failure, with <see cref="ErrorName"/> <c>org.freedesktop.DBus.Error.Disconnected</c>).</summary>
public sealed class DBusException(string errorName, string? message) : Exception(message is null ? errorName : $"{errorName}: {message}")
{
    public string ErrorName { get; } = errorName;

    public string? ErrorMessage { get; } = message;

    public const string ServiceUnknown = "org.freedesktop.DBus.Error.ServiceUnknown";
    public const string UnknownMethod = "org.freedesktop.DBus.Error.UnknownMethod";
    public const string UnknownInterface = "org.freedesktop.DBus.Error.UnknownInterface";
    public const string UnknownObject = "org.freedesktop.DBus.Error.UnknownObject";
    public const string Disconnected = "org.freedesktop.DBus.Error.Disconnected";
    public const string Failed = "org.freedesktop.DBus.Error.Failed";
    public const string NoReply = "org.freedesktop.DBus.Error.NoReply";
}

/// <summary>A malformed message or signature.</summary>
public sealed class DBusProtocolException(string message) : Exception(message);
