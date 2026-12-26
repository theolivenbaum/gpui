using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace Gpui.Platform.Windows.Accessibility;

// The UI Automation provider interfaces (UIAutomationCore.idl), declared for the COM source generator: the vtables
// and their stubs are generated at compile time and wrapped by StrategyBasedComWrappers, so nothing is generated at
// run time (AOT and trim safe). Members are listed in vtable order; names are the port's, the slots are what count.
// Property getters (`get_X`) are methods returning the value, which the generator turns into `[out, retval]`.
// Exceptions thrown by an implementation become the HRESULT in their HResult.

/// <summary>
/// A blittable <c>VARIANT</c> (16 bytes on 32-bit, 24 on 64-bit: the type tag, three reserved words, then a union two
/// pointers wide). <c>ComVariant</c> isn't usable here without disabling runtime marshalling for the whole assembly.
/// Holds only what UIA properties need: empty, <c>VT_I4</c>, <c>VT_BOOL</c>, <c>VT_R8</c> and <c>VT_BSTR</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Variant
{
    public const ushort VT_EMPTY = 0, VT_I4 = 3, VT_R8 = 5, VT_BSTR = 8, VT_BOOL = 11;

    public ushort Vt;
    private ushort _reserved1;
    private ushort _reserved2;
    private ushort _reserved3;
    private nint _data0;
    private nint _data1;

    public static Variant FromInt(int value) => new() { Vt = VT_I4, _data0 = (nint)(uint)value };

    /// <summary><c>VARIANT_BOOL</c>: -1 (all 16 bits set) is true.</summary>
    public static Variant FromBool(bool value) => new() { Vt = VT_BOOL, _data0 = value ? 0xFFFF : 0 };

    public static Variant FromDouble(double value)
    {
        long bits = BitConverter.DoubleToInt64Bits(value);
        // The 8-byte union starts at offset 8: one pointer on 64-bit, two on 32-bit.
        return nint.Size == 8
            ? new Variant { Vt = VT_R8, _data0 = (nint)bits }
            : new Variant { Vt = VT_R8, _data0 = (nint)(uint)bits, _data1 = (nint)(uint)(bits >> 32) };
    }

    /// <summary>A <c>VT_BSTR</c>; whoever ends up owning the variant frees the string (UI Automation, or <see cref="Clear"/>).</summary>
    public static Variant FromString(string value) => new() { Vt = VT_BSTR, _data0 = Marshal.StringToBSTR(value) };

    // Little-endian: the union's low bytes are the low bits of _data0.
    public readonly int AsInt => (int)_data0;

    public readonly bool AsBool => (short)_data0 != 0;

    public readonly double AsDouble => BitConverter.Int64BitsToDouble(nint.Size == 8 ? _data0 : (uint)_data0 | ((long)_data1 << 32));

    public readonly string? AsString => Vt == VT_BSTR ? Marshal.PtrToStringBSTR(_data0) : null;

    /// <summary>Frees what the variant owns (its BSTR) and empties it.</summary>
    public void Clear()
    {
        if (Vt == VT_BSTR && _data0 != 0)
        {
            Marshal.FreeBSTR(_data0);
        }
        this = default;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct UiaRect
{
    public double Left;
    public double Top;
    public double Width;
    public double Height;
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("d6dd68d1-86fd-4332-8666-9abedea2d24c")]
internal partial interface IRawElementProviderSimple
{
    int GetProviderOptions();

    /// <summary>The pattern object's IUnknown (AddRef'd), or 0 when the node doesn't support the pattern.</summary>
    nint GetPatternProvider(int patternId);

    Variant GetPropertyValue(int propertyId);

    /// <summary>The HWND host provider (AddRef'd) for the fragment root, 0 for every other fragment.</summary>
    nint GetHostRawElementProvider();
}

[GeneratedComInterface]
[Guid("f7063da8-8359-439c-9297-bbc5299a7d87")]
internal partial interface IRawElementProviderFragment
{
    IRawElementProviderFragment? Navigate(int direction);

    /// <summary>A <c>SAFEARRAY</c> of <c>VT_I4</c> the caller frees, or 0 for the fragment root (the host supplies its id).</summary>
    nint GetRuntimeId();

    UiaRect GetBoundingRectangle();

    /// <summary>A <c>SAFEARRAY</c> of embedded fragment roots; GPUI embeds none, so 0.</summary>
    nint GetEmbeddedFragmentRoots();

    void SetFocus();

    IRawElementProviderFragmentRoot GetFragmentRoot();
}

[GeneratedComInterface]
[Guid("620ce2a5-ab8f-40a9-86cb-de3c75599b58")]
internal partial interface IRawElementProviderFragmentRoot
{
    IRawElementProviderFragment? ElementProviderFromPoint(double x, double y);

    IRawElementProviderFragment? GetFocus();
}

[GeneratedComInterface]
[Guid("54fcb24b-e18e-47a2-b4d3-eccbe77599a2")]
internal partial interface IInvokeProvider
{
    void Invoke();
}

[GeneratedComInterface]
[Guid("56d00bd0-c4f4-433c-a836-1a52a57e0892")]
internal partial interface IToggleProvider
{
    void Toggle();

    int GetToggleState();
}

[GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
[Guid("c7935180-6fb3-4201-b174-7df73adbf64a")]
internal partial interface IValueProvider
{
    void SetValue(string value);

    [return: MarshalUsing(typeof(BStrStringMarshaller))]
    string GetValue();

    /// <summary>A Win32 <c>BOOL</c>.</summary>
    int GetIsReadOnly();
}

[GeneratedComInterface]
[Guid("36dc7aef-33e6-4691-afe1-2be7274b3d33")]
internal partial interface IRangeValueProvider
{
    void SetRangeValue(double value);

    double GetRangeValue();

    int GetRangeIsReadOnly();

    double GetMaximum();

    double GetMinimum();

    double GetLargeChange();

    double GetSmallChange();
}

[GeneratedComInterface]
[Guid("d847d3a5-cab0-4a98-8c32-ecb45c59ad24")]
internal partial interface IExpandCollapseProvider
{
    void Expand();

    void Collapse();

    int GetExpandCollapseState();
}

[GeneratedComInterface]
[Guid("2acad808-b2d4-452d-a407-91ff1ad167b2")]
internal partial interface ISelectionItemProvider
{
    void Select();

    void AddToSelection();

    void RemoveFromSelection();

    int GetIsSelected();

    IRawElementProviderSimple? GetSelectionContainer();
}

[GeneratedComInterface]
[Guid("fb8b03af-3bdf-48d4-bd36-1a65793be168")]
internal partial interface ISelectionProvider
{
    /// <summary>A <c>SAFEARRAY</c> of <c>VT_UNKNOWN</c> providers of the selected items.</summary>
    nint GetSelection();

    int GetCanSelectMultiple();

    int GetIsSelectionRequired();
}

/// <summary>UIAutomationCore.dll's provider-side API and the OLE Automation calls runtime ids need.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class UiaCore
{
    private const string Lib = "UIAutomationCore.dll";

    [LibraryImport(Lib)] public static partial nint UiaReturnRawElementProvider(nint hwnd, nuint wParam, nint lParam, nint element);
    [LibraryImport(Lib)] public static partial int UiaHostProviderFromHwnd(nint hwnd, nint* provider);
    [LibraryImport(Lib)] public static partial int UiaRaiseAutomationEvent(nint provider, int eventId);
    [LibraryImport(Lib)] public static partial int UiaRaiseAutomationPropertyChangedEvent(nint provider, int propertyId, Variant oldValue, Variant newValue);
    [LibraryImport(Lib)] public static partial int UiaRaiseStructureChangedEvent(nint provider, int structureChangeType, int* runtimeId, int runtimeIdLength);
    [LibraryImport(Lib)] public static partial int UiaDisconnectProvider(nint provider);
    [LibraryImport(Lib)] [return: MarshalAs(UnmanagedType.Bool)] public static partial bool UiaClientsAreListening();
}

[SupportedOSPlatform("windows")]
internal static unsafe partial class OleAut32
{
    private const string Lib = "oleaut32.dll";

    public const ushort VT_I4 = 3, VT_UNKNOWN = 13;

    [LibraryImport(Lib)] public static partial nint SafeArrayCreateVector(ushort vt, int lowerBound, uint count);
    [LibraryImport(Lib)] public static partial int SafeArrayPutElement(nint array, int* index, void* value);
}
