using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Android.Native;

/// <summary><c>ANativeWindow_Buffer</c>: a locked buffer of a native window (<c>android/native_window.h</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ANativeWindowBuffer
{
    public int Width;
    public int Height;
    /// <summary>Pixels per row (not bytes).</summary>
    public int Stride;
    public int Format;
    public void* Bits;
    public fixed uint Reserved[6];
}

/// <summary><c>ARect</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ARect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

/// <summary>The NDK's <c>ANativeWindow</c> API (<c>libandroid.so</c>, API 9+ except where noted).</summary>
[SupportedOSPlatform("android")]
internal static unsafe partial class NativeWindow
{
    private const string Library = "android";

    /// <summary><c>WINDOW_FORMAT_RGBA_8888</c>: bytes R, G, B, A.</summary>
    public const int FormatRgba8888 = 1;

    /// <summary><c>WINDOW_FORMAT_RGBX_8888</c>.</summary>
    public const int FormatRgbx8888 = 2;

    /// <summary>
    /// The <c>ANativeWindow*</c> behind a <c>android.view.Surface</c>, with a reference the caller releases with
    /// <see cref="Release"/>.
    /// </summary>
    [LibraryImport(Library, EntryPoint = "ANativeWindow_fromSurface")]
    public static partial nint FromSurface(nint jniEnv, nint surface);

    [LibraryImport(Library, EntryPoint = "ANativeWindow_release")]
    public static partial void Release(nint window);

    [LibraryImport(Library, EntryPoint = "ANativeWindow_getWidth")]
    public static partial int GetWidth(nint window);

    [LibraryImport(Library, EntryPoint = "ANativeWindow_getHeight")]
    public static partial int GetHeight(nint window);

    [LibraryImport(Library, EntryPoint = "ANativeWindow_setBuffersGeometry")]
    public static partial int SetBuffersGeometry(nint window, int width, int height, int format);

    [LibraryImport(Library, EntryPoint = "ANativeWindow_lock")]
    public static partial int Lock(nint window, ANativeWindowBuffer* buffer, ARect* dirty);

    [LibraryImport(Library, EntryPoint = "ANativeWindow_unlockAndPost")]
    public static partial int UnlockAndPost(nint window);
}

/// <summary>Android system properties (<c>__system_property_get</c> in bionic's libc).</summary>
[SupportedOSPlatform("android")]
internal static unsafe partial class SystemProperties
{
    // PROP_VALUE_MAX.
    private const int ValueMax = 92;

    [LibraryImport("c", EntryPoint = "__system_property_get", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Get(string name, byte* value);

    /// <summary>The property's value, or null when it is unset or empty.</summary>
    public static string? Get(string name)
    {
        byte* value = stackalloc byte[ValueMax];
        // SAFETY: bionic writes at most PROP_VALUE_MAX bytes, NUL included, into value.
        int length = Get(name, value);
        return length > 0 ? Marshal.PtrToStringUTF8((nint)value, Math.Min(length, ValueMax - 1)) : null;
    }
}
