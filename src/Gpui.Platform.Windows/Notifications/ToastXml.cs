using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Gpui.Platform.Windows.Notifications;

/// <summary>
/// The parts of Rust's toast notifications that need no Windows: the toast's XML (Rust's <c>toast_document</c>), the
/// fixed-width toast tag, and the IIDs of parameterized WinRT interfaces.
/// </summary>
internal static class ToastXml
{
    /// <summary>
    /// The toast document for <paramref name="notification"/>, as Rust's <c>toast_document</c> builds it with the XML DOM:
    /// a <c>ToastGeneric</c> binding with the title and body texts, one <c>action</c> per button (its label as
    /// <c>content</c>, its id as <c>arguments</c>, which <c>ToastActivatedEventArgs.Arguments</c> returns), and silent
    /// audio. Text is escaped as the DOM serializes it; characters XML 1.0 can't hold at all are dropped (the DOM
    /// would refuse the whole toast).
    /// </summary>
    public static string Build(SystemNotification notification)
    {
        var xml = new StringBuilder(256);
        xml.Append("<toast><visual><binding template=\"ToastGeneric\">");
        foreach (string text in (ReadOnlySpan<string>)[notification.Title, notification.Body])
        {
            xml.Append("<text>");
            AppendEscaped(xml, text, attribute: false);
            xml.Append("</text>");
        }
        xml.Append("</binding></visual>");
        if (notification.Actions.Count > 0)
        {
            xml.Append("<actions>");
            foreach (SystemNotificationAction action in notification.Actions)
            {
                xml.Append("<action content=\"");
                AppendEscaped(xml, action.Label, attribute: true);
                xml.Append("\" arguments=\"");
                AppendEscaped(xml, action.Id, attribute: true);
                xml.Append("\"/>");
            }
            xml.Append("</actions>");
        }
        xml.Append("<audio silent=\"true\"/></toast>");
        return xml.ToString();
    }

    private static void AppendEscaped(StringBuilder xml, string text, bool attribute)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            switch (c)
            {
                case '&': xml.Append("&amp;"); break;
                case '<': xml.Append("&lt;"); break;
                case '>': xml.Append("&gt;"); break;
                case '"' when attribute: xml.Append("&quot;"); break;
                // Attribute values normalize whitespace, so line breaks and tabs are kept as references there.
                case '\n' when attribute: xml.Append("&#xA;"); break;
                case '\r': xml.Append("&#xD;"); break;
                case '\t' when attribute: xml.Append("&#x9;"); break;
                default:
                    if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        xml.Append(c).Append(text[++i]);
                    }
                    else if (IsXmlChar(c))
                    {
                        xml.Append(c);
                    }
                    break;
            }
        }
    }

    /// <summary>Whether XML 1.0 allows <paramref name="c"/> on its own (an unpaired surrogate isn't allowed).</summary>
    private static bool IsXmlChar(char c) =>
        c is '\t' or '\n' or '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD);

    /// <summary>
    /// The toast's tag. Windows caps tags at 64 characters, so Rust hashes the GPUI tag down to 16 hex digits (with its
    /// <c>DefaultHasher</c>); this uses 64-bit FNV-1a over the UTF-16 code units, which is as stable within a process.
    /// The tag only groups the toast in the Action Center: dismissing goes through the toast GPUI kept.
    /// </summary>
    public static string Tag(string tag)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char c in tag)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }

    /// <summary>The HKCU key Rust's <c>register_app_user_model_id</c> gives the AUMID's <c>DisplayName</c> under.</summary>
    public static string AppUserModelIdKey(string identifier) => @"Software\Classes\AppUserModelId\" + identifier;

    /// <summary>The WinRT namespace parameterized interface IIDs are derived in (<c>11f47ad5-7b73-42c0-abae-878b1e16adee</c>).</summary>
    private static ReadOnlySpan<byte> PinterfaceNamespace =>
        [0x11, 0xf4, 0x7a, 0xd5, 0x7b, 0x73, 0x42, 0xc0, 0xab, 0xae, 0x87, 0x8b, 0x1e, 0x16, 0xad, 0xee];

    /// <summary>
    /// The IID of a parameterized WinRT interface from its type signature, as the WinRT type system defines it: a
    /// version 5 (SHA-1) UUID of the signature in the pinterface namespace. CsWinRT and windows-rs compute it the same way.
    /// </summary>
    public static Guid ParameterizedInterfaceId(string signature)
    {
        byte[] data = new byte[16 + Encoding.UTF8.GetByteCount(signature)];
        PinterfaceNamespace.CopyTo(data);
        Encoding.UTF8.GetBytes(signature, data.AsSpan(16));
        Span<byte> hash = stackalloc byte[20];
        // WinRT fixes the algorithm (RFC 4122 name-based UUIDs); nothing secret is hashed.
#pragma warning disable CA5350
        SHA1.HashData(data, hash);
#pragma warning restore CA5350
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash[..16], bigEndian: true);
    }

    /// <summary>The signature of <c>TypedEventHandler&lt;ToastNotification, Object&gt;</c>, the type of <c>ToastNotification.Activated</c>.</summary>
    public const string ActivatedHandlerSignature =
        "pinterface({9de1c534-6ae1-11e0-84e1-18a905bcc53f};rc(Windows.UI.Notifications.ToastNotification;{997e2675-059e-4e60-8b06-1760917c8b80});cinterface(IInspectable))";
}
