using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Gpui.Platform.Apple.CoreText;

namespace Gpui.Platform.Apple;

/// <summary>Which keychain call failed (Rust's <c>KeychainOperation</c>).</summary>
public enum KeychainOperation : byte
{
    Read,
    Update,
    Create,
    Delete,
}

/// <summary>A keychain call failed (Rust's <c>KeychainError</c>): cancelled by the user, or a Security framework status.</summary>
public sealed class KeychainException : Exception
{
    public KeychainException(KeychainOperation operation, int status)
        : base(status == Keychain.ErrSecUserCanceled
            ? "Keychain access was cancelled."
            : $"keychain {operation} failed with OSStatus {status}")
    {
        Operation = operation;
        Status = status;
    }

    public KeychainException(string invalidResponse)
        : base($"invalid keychain response: {invalidResponse}")
    {
        Operation = KeychainOperation.Read;
    }

    public KeychainOperation Operation { get; }

    /// <summary>The <c>OSStatus</c>; 0 for an invalid response.</summary>
    public int Status { get; }

    /// <summary>The user cancelled the keychain prompt (Rust's <c>KeychainError::UserCanceled</c>).</summary>
    public bool UserCanceled => Status == Keychain.ErrSecUserCanceled;
}

/// <summary>
/// Internet-password items in the keychain, keyed by server (Rust's <c>gpui_platform_apple::keychain</c>), for
/// <see cref="IPlatform.WriteCredentials"/> and friends. Calls block; platforms run them on the background executor.
/// </summary>
public static unsafe partial class Keychain
{
    internal const int ErrSecSuccess = 0;
    internal const int ErrSecItemNotFound = -25300;
    internal const int ErrSecDuplicateItem = -25299;
    internal const int ErrSecUserCanceled = -128;
    internal const int ErrSecAuthFailed = -25293;

    /// <summary>Whether a read found an item: absence is not an error (Rust's <c>read_status</c>).</summary>
    internal static bool ReadStatus(int status)
    {
        if (status == ErrSecItemNotFound)
        {
            return false;
        }
        CheckStatus(KeychainOperation.Read, status);
        return true;
    }

    /// <summary>Whether a create added the item: an existing one is not an error (Rust's <c>create_status</c>).</summary>
    internal static bool CreateStatus(int status)
    {
        if (status == ErrSecDuplicateItem)
        {
            return false;
        }
        CheckStatus(KeychainOperation.Create, status);
        return true;
    }

    /// <summary>Throws unless <paramref name="status"/> is success (Rust's <c>check_status</c>).</summary>
    internal static void CheckStatus(KeychainOperation operation, int status)
    {
        if (status != ErrSecSuccess)
        {
            throw new KeychainException(operation, status);
        }
    }

    /// <summary>Stores <paramref name="password"/> for <paramref name="server"/>, replacing the item if one exists.</summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static void WriteCredentials(string server, string account, ReadOnlySpan<byte> password)
    {
        nint serverString = CT.String(server);
        nint accountString = CT.String(account);
        nint data = NewData(password);
        nint query = CT.Dictionary([Security.Class, Security.AttrServer], [Security.ClassInternetPassword, serverString]);
        nint attributes = CT.Dictionary([Security.AttrAccount, Security.ValueData], [accountString, data]);
        try
        {
            KeychainOperation operation = KeychainOperation.Update;
            // SAFETY: both dictionaries map Security attribute keys to CF values.
            int status = Security.SecItemUpdate(query, attributes);
            if (status == ErrSecItemNotFound)
            {
                operation = KeychainOperation.Create;
                status = Add(serverString, accountString, data);
            }
            CheckStatus(operation, status);
        }
        finally
        {
            CT.CFRelease(attributes);
            CT.CFRelease(query);
            CT.CFRelease(data);
            CT.CFRelease(accountString);
            CT.CFRelease(serverString);
        }
    }

    /// <summary>
    /// Adds the item unless one with this server and account exists (Rust's <c>write_credentials_if_not_exists</c>);
    /// false if it exists, leaving its secret unchanged.
    /// </summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static bool WriteCredentialsIfNotExists(string server, string account, ReadOnlySpan<byte> password)
    {
        nint serverString = CT.String(server);
        nint accountString = CT.String(account);
        nint data = NewData(password);
        try
        {
            return CreateStatus(Add(serverString, accountString, data));
        }
        finally
        {
            CT.CFRelease(data);
            CT.CFRelease(accountString);
            CT.CFRelease(serverString);
        }
    }

    /// <summary>The credentials stored for <paramref name="server"/>, or null when there are none.</summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static Credentials? ReadCredentials(string server)
    {
        nint serverString = CT.String(server);
        nint query = CT.Dictionary(
            [Security.Class, Security.AttrServer, Security.ReturnAttributes, Security.ReturnData],
            [Security.ClassInternetPassword, serverString, Security.True, Security.True]);
        nint result = 0;
        try
        {
            // SAFETY: the query maps Security attribute keys to CF values and `result` is a valid out-pointer.
            int status = Security.SecItemCopyMatching(query, &result);
            if (!ReadStatus(status))
            {
                return null;
            }
            if (result == 0)
            {
                throw new KeychainException("keychain returned no item");
            }
            if (CT.CFGetTypeID(result) != Security.CFDictionaryGetTypeID())
            {
                throw new KeychainException("keychain item was not a dictionary");
            }
            nint account = CT.CFDictionaryGetValue(result, Security.AttrAccount);
            if (account == 0)
            {
                throw new KeychainException("account was missing from keychain item");
            }
            if (CT.CFGetTypeID(account) != CT.CFStringGetTypeID())
            {
                throw new KeychainException("account was not a string");
            }
            nint password = CT.CFDictionaryGetValue(result, Security.ValueData);
            if (password == 0)
            {
                throw new KeychainException("password was missing from keychain item");
            }
            if (CT.CFGetTypeID(password) != Security.CFDataGetTypeID())
            {
                throw new KeychainException("password was not data");
            }
            byte[] bytes = new ReadOnlySpan<byte>(CT.CFDataGetBytePtr(password), (int)CT.CFDataGetLength(password)).ToArray();
            return new Credentials(CT.ToManaged(account) ?? "", bytes);
        }
        finally
        {
            // SecItemCopyMatching follows the Create rule: the result is ours to release.
            CT.ReleaseIfNotNull(result);
            CT.CFRelease(query);
            CT.CFRelease(serverString);
        }
    }

    /// <summary>Deletes the item for <paramref name="server"/>; a missing item is an error, as on macOS in Rust.</summary>
    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    public static void DeleteCredentials(string server)
    {
        nint serverString = CT.String(server);
        nint query = CT.Dictionary([Security.Class, Security.AttrServer], [Security.ClassInternetPassword, serverString]);
        try
        {
            CheckStatus(KeychainOperation.Delete, Security.SecItemDelete(query));
        }
        finally
        {
            CT.CFRelease(query);
            CT.CFRelease(serverString);
        }
    }

    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    private static int Add(nint server, nint account, nint data)
    {
        nint attributes = CT.Dictionary(
            [Security.Class, Security.AttrServer, Security.AttrAccount, Security.ValueData],
            [Security.ClassInternetPassword, server, account, data]);
        try
        {
            // SAFETY: the dictionary maps Security attribute keys to CF values; a null result asks for no item back.
            return Security.SecItemAdd(attributes, null);
        }
        finally
        {
            CT.CFRelease(attributes);
        }
    }

    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    private static nint NewData(ReadOnlySpan<byte> bytes)
    {
        fixed (byte* p = bytes)
        {
            // SAFETY: CFDataCreate copies the bytes.
            return CT.CFDataCreate(0, p, bytes.Length);
        }
    }

    [SupportedOSPlatform("macos")]
    [SupportedOSPlatform("ios")]
    private static partial class Security
    {
        private const string Lib = "/System/Library/Frameworks/Security.framework/Security";
        private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

        [LibraryImport(Lib)] public static partial int SecItemAdd(nint attributes, nint* result);
        [LibraryImport(Lib)] public static partial int SecItemUpdate(nint query, nint attributesToUpdate);
        [LibraryImport(Lib)] public static partial int SecItemCopyMatching(nint query, nint* result);
        [LibraryImport(Lib)] public static partial int SecItemDelete(nint query);
        [LibraryImport(CF)] public static partial nuint CFDictionaryGetTypeID();
        [LibraryImport(CF)] public static partial nuint CFDataGetTypeID();

        private static readonly nint s_security = NativeLibrary.Load(Lib);
        private static readonly nint s_cf = NativeLibrary.Load(CF);

        // SAFETY: each export is a global `CFStringRef const` (or CFBooleanRef), valid for the life of the process.
        private static nint Constant(nint library, string name) => *(nint*)NativeLibrary.GetExport(library, name);

        public static readonly nint Class = Constant(s_security, "kSecClass");
        public static readonly nint ClassInternetPassword = Constant(s_security, "kSecClassInternetPassword");
        public static readonly nint AttrServer = Constant(s_security, "kSecAttrServer");
        public static readonly nint AttrAccount = Constant(s_security, "kSecAttrAccount");
        public static readonly nint ValueData = Constant(s_security, "kSecValueData");
        public static readonly nint ReturnAttributes = Constant(s_security, "kSecReturnAttributes");
        public static readonly nint ReturnData = Constant(s_security, "kSecReturnData");
        public static readonly nint True = Constant(s_cf, "kCFBooleanTrue");
    }
}
