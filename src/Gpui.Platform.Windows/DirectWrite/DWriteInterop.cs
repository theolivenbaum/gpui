using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Windows.DirectWrite;

// Hand-written COM for DirectWrite: interface pointers are nint, and each method is a call through the slot of the
// interface's vtable that windows-rs's metadata (and dwrite_3.h, with MSVC's overload order) gives it. This keeps the
// backend AOT and trim safe with no COM interop marshalling. Slot numbers count IUnknown's three methods.

/// <summary>A failed DirectWrite call.</summary>
public sealed class DirectWriteException : Exception
{
    public DirectWriteException(string call, int hresult) : base($"{call} failed with HRESULT 0x{hresult:X8}.") => HResult = hresult;
}

[SupportedOSPlatform("windows")]
internal static unsafe class Com
{
    public const int S_OK = 0;
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int E_POINTER = unchecked((int)0x80004003);
    public const int E_INVALIDARG = unchecked((int)0x80070057);
    public const int DWRITE_E_NOCOLOR = unchecked((int)0x8898500C);

    public static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IID_IDWriteFactory5 = new("958db99a-be2a-4f09-af7d-65189803d1d3");
    public static readonly Guid IID_IDWriteFontFace3 = new("d37d7598-09be-4222-a236-2081341cc1f2");
    public static readonly Guid IID_IDWriteTextFormat1 = new("5f174b49-0d8b-4cfb-8bca-f1cce9d06c67");
    public static readonly Guid IID_IDWriteTextRenderer = new("ef8a8135-5cc6-45fe-8825-c5a0724eb819");
    public static readonly Guid IID_IDWritePixelSnapping = new("eaf3a2da-ecf4-4d24-b644-b34f6842024b");
    public static readonly Guid IID_IDWriteTextAnalysisSource = new("688e1a58-5094-47c8-adc8-fbcea60ae92b");
    public static readonly Guid IID_IDWriteColorGlyphRunEnumerator1 = new("7c5f86da-c7a1-4f05-b8e1-55a179fe5a35");
    public static readonly Guid IID_IDWriteRenderingParams1 = new("94413cf4-a6fc-4248-8b50-6674348fcad3");
    public static readonly Guid IID_IDWriteFontCollection1 = new("53585141-d9f8-4095-8321-d73cf6bd116c");

    public static void** Vtbl(nint p) => *(void***)p;

    public static void Check(int hr, string call)
    {
        if (hr < 0)
        {
            throw new DirectWriteException(call, hr);
        }
    }

    public static void Release(nint p)
    {
        if (p != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)Vtbl(p)[2])(p);
        }
    }

    public static void AddRef(nint p)
    {
        if (p != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)Vtbl(p)[1])(p);
        }
    }

    /// <summary>The interface <paramref name="iid"/> of an object, or 0 (the caller owns the reference).</summary>
    public static nint Query(nint p, in Guid iid)
    {
        if (p == 0)
        {
            return 0;
        }
        nint result = 0;
        fixed (Guid* g = &iid)
        {
            int hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Vtbl(p)[0])(p, g, &result);
            return hr < 0 ? 0 : result;
        }
    }

    // Calls by shape: the object, then the arguments. Every DirectWrite method returns an HRESULT unless noted.
    public static int Call(nint p, int slot) => ((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(p)[slot])(p);
    public static int Call(nint p, int slot, nint a) => ((delegate* unmanaged[Stdcall]<nint, nint, int>)Vtbl(p)[slot])(p, a);
    public static int Call(nint p, int slot, nint a, nint b) => ((delegate* unmanaged[Stdcall]<nint, nint, nint, int>)Vtbl(p)[slot])(p, a, b);
    public static int Call(nint p, int slot, uint a, nint b) => ((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Vtbl(p)[slot])(p, a, b);
    public static int Call(nint p, int slot, int a) => ((delegate* unmanaged[Stdcall]<nint, int, int>)Vtbl(p)[slot])(p, a);
    public static int Call(nint p, int slot, float a) => ((delegate* unmanaged[Stdcall]<nint, float, int>)Vtbl(p)[slot])(p, a);
    public static uint CallUInt(nint p, int slot) => ((delegate* unmanaged[Stdcall]<nint, uint>)Vtbl(p)[slot])(p);
    public static int CallInt(nint p, int slot) => ((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(p)[slot])(p);
    public static float CallFloat(nint p, int slot) => ((delegate* unmanaged[Stdcall]<nint, float>)Vtbl(p)[slot])(p);
}

/// <summary>Vtable slots of the DirectWrite interfaces the text system calls.</summary>
internal static class Slot
{
    // IDWriteFactory … IDWriteFactory5
    public const int Factory_CreateRenderingParams = 10;
    public const int Factory_RegisterFontFileLoader = 13;
    public const int Factory_UnregisterFontFileLoader = 14;
    public const int Factory_CreateTextFormat = 15;
    public const int Factory_CreateTypography = 16;
    public const int Factory_CreateTextLayout = 18;
    public const int Factory2_GetSystemFontFallback = 26;
    public const int Factory2_CreateFontFallbackBuilder = 27;
    public const int Factory3_CreateGlyphRunAnalysis = 31;
    public const int Factory3_CreateFontCollectionFromFontSet = 37;
    public const int Factory3_GetSystemFontCollection = 38;
    public const int Factory4_TranslateColorGlyphRun = 40;
    public const int Factory5_CreateFontSetBuilder = 43;
    public const int Factory5_CreateInMemoryFontFileLoader = 44;

    // IDWriteFontFace … IDWriteFontFace3
    public const int FontFace_GetFiles = 4;
    public const int FontFace_GetIndex = 5;
    public const int FontFace_GetDesignGlyphMetrics = 10;
    public const int FontFace_GetGlyphIndices = 11;
    public const int FontFace_TryGetFontTable = 12;
    public const int FontFace_ReleaseFontTable = 13;
    public const int FontFace1_GetMetrics = 18;
    public const int FontFace1_GetUnicodeRanges = 21;
    public const int FontFace3_GetFontFaceReference = 35;
    public const int FontFace3_GetWeight = 37;
    public const int FontFace3_GetStretch = 38;
    public const int FontFace3_GetStyle = 39;
    public const int FontFace3_GetFamilyNames = 40;
    public const int FontFace3_GetRecommendedRenderingMode = 44;

    // IDWriteFontFaceReference
    public const int FaceReference_CreateFontFace = 3;
    public const int FaceReference_Equals = 5;

    // IDWriteFontCollection, IDWriteFontCollection1
    public const int Collection_GetFontFamilyCount = 3;
    public const int Collection_GetFontFamily = 4;
    public const int Collection_FindFamilyName = 5; // (familyName, UINT32* index, BOOL* exists)
    public const int Collection1_GetFontSet = 7;

    // IDWriteFontList, IDWriteFontFamily, IDWriteFont
    public const int FontList_GetFontCollection = 3;
    public const int Family_GetFamilyNames = 6;
    public const int Family_GetFirstMatchingFont = 7; // (weight, stretch, style, IDWriteFont**)
    public const int Font_GetFontFamily = 3;
    public const int Font_CreateFontFace = 13;

    // IDWriteFontSet
    public const int FontSet_GetFontCount = 3;
    public const int FontSet_GetFontFaceReference = 4;
    public const int FontSet_GetPropertyValues = 7; // (propertyId, IDWriteStringList**)
    public const int FontSet_GetPropertyValuesForLocale = 8; // (propertyId, preferredLocaleNames, IDWriteStringList**)
    public const int FontSet_GetMatchingFonts = 11; // (familyName, weight, stretch, style, IDWriteFontSet**)
    public const int FontSet_GetMatchingFontsByProperty = 12; // (properties, count, IDWriteFontSet**)

    // IDWriteLocalizedStrings, IDWriteStringList
    public const int Localized_GetCount = 3;
    public const int Localized_FindLocaleName = 4;
    public const int Localized_GetStringLength = 7;
    public const int Localized_GetString = 8;
    public const int StringList_GetCount = 3;
    public const int StringList_GetStringLength = 6;
    public const int StringList_GetString = 7;

    // IDWriteFontFile, IDWriteFontFileLoader, IDWriteFontFileStream, IDWriteInMemoryFontFileLoader
    public const int File_GetReferenceKey = 3;
    public const int File_GetLoader = 4;
    public const int Loader_CreateStreamFromKey = 3;
    public const int Stream_ReadFileFragment = 3;
    public const int Stream_ReleaseFileFragment = 4;
    public const int Stream_GetFileSize = 5;
    public const int InMemoryLoader_CreateInMemoryFontFileReference = 4;

    // IDWriteFontSetBuilder, IDWriteFontSetBuilder1
    public const int SetBuilder_CreateFontSet = 6;
    public const int SetBuilder1_AddFontFile = 7;

    // IDWriteFontFallback, IDWriteFontFallbackBuilder
    public const int Fallback_MapCharacters = 3;
    public const int FallbackBuilder_AddMapping = 3;
    public const int FallbackBuilder_AddMappings = 4;
    public const int FallbackBuilder_CreateFontFallback = 5;

    // IDWriteTypography
    public const int Typography_AddFontFeature = 3;

    // IDWriteTextFormat, IDWriteTextFormat1, IDWriteTextLayout
    public const int Format_SetWordWrapping = 5;
    public const int Format_SetReadingDirection = 6;
    public const int Format1_SetFontFallback = 34;
    public const int Layout_SetMaxWidth = 28;
    public const int Layout_SetFontCollection = 30;
    public const int Layout_SetFontFamilyName = 31;
    public const int Layout_SetFontWeight = 32;
    public const int Layout_SetFontStyle = 33;
    public const int Layout_SetFontSize = 35;
    public const int Layout_SetTypography = 40;
    public const int Layout_Draw = 58;
    public const int Layout_GetMetrics = 60;

    // IDWriteGlyphRunAnalysis, IDWriteColorGlyphRunEnumerator(1), IDWriteRenderingParams(1)
    public const int Analysis_GetAlphaTextureBounds = 3;
    public const int Analysis_CreateAlphaTexture = 4;
    public const int ColorEnum_MoveNext = 3;
    public const int ColorEnum1_GetCurrentRun = 5;
    public const int RenderingParams_GetGamma = 3;
    public const int RenderingParams1_GetGrayscaleEnhancedContrast = 8;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DWriteTextRange(uint start, uint length)
{
    public uint StartPosition = start;
    public uint Length = length;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DWriteFontFeature(uint tag, uint parameter)
{
    public uint NameTag = tag;
    public uint Parameter = parameter;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DWriteGlyphRun
{
    public nint FontFace;
    public float FontEmSize;
    public uint GlyphCount;
    public ushort* GlyphIndices;
    public float* GlyphAdvances;
    public DWriteGlyphOffset* GlyphOffsets;
    public int IsSideways;
    public uint BidiLevel;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DWriteGlyphRunDescription
{
    public char* LocaleName;
    public char* String;
    public uint StringLength;
    public ushort* ClusterMap;
    public uint TextPosition;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DWriteColorF
{
    public float R, G, B, A;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DWriteColorGlyphRun
{
    public DWriteGlyphRun GlyphRun;
    public DWriteGlyphRunDescription* GlyphRunDescription;
    public float BaselineOriginX;
    public float BaselineOriginY;
    public DWriteColorF RunColor;
    public ushort PaletteIndex;
}

/// <summary>
/// <c>DWRITE_COLOR_GLYPH_RUN1</c>, which derives from <c>DWRITE_COLOR_GLYPH_RUN</c> in C++: its own members follow the
/// base's padded size (88 bytes on x64), not the base's last member (windows-rs nests it as <c>Base</c> the same way).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DWriteColorGlyphRun1
{
    public DWriteColorGlyphRun Base;
    public uint GlyphImageFormat;
    public int MeasuringMode;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DWriteFontMetrics1
{
    public ushort DesignUnitsPerEm, Ascent, Descent;
    public short LineGap;
    public ushort CapHeight, XHeight;
    public short UnderlinePosition;
    public ushort UnderlineThickness;
    public short StrikethroughPosition;
    public ushort StrikethroughThickness;
    public short GlyphBoxLeft, GlyphBoxTop, GlyphBoxRight, GlyphBoxBottom;
    public short SubscriptPositionX, SubscriptPositionY, SubscriptSizeX, SubscriptSizeY;
    public short SuperscriptPositionX, SuperscriptPositionY, SuperscriptSizeX, SuperscriptSizeY;
    public int HasTypographicMetrics;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DWriteGlyphMetrics
{
    public int LeftSideBearing;
    public uint AdvanceWidth;
    public int RightSideBearing, TopSideBearing;
    public uint AdvanceHeight;
    public int BottomSideBearing, VerticalOriginY;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DWriteTextMetrics
{
    public float Left, Top, Width, WidthIncludingTrailingWhitespace, Height, LayoutWidth, LayoutHeight;
    public uint MaxBidiReorderingDepth, LineCount;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DWriteFontProperty
{
    public int PropertyId;
    public char* PropertyValue;
    public char* LocaleName;
}

[StructLayout(LayoutKind.Sequential)]
internal struct DWriteMatrix
{
    public float M11, M12, M21, M22, Dx, Dy;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Win32Rect
{
    public int Left, Top, Right, Bottom;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D2DPoint2F(float x, float y)
{
    public float X = x;
    public float Y = y;
}

/// <summary>DirectWrite constants (from dwrite*.h).</summary>
internal static class DWrite
{
    public const int FACTORY_TYPE_SHARED = 0;
    public const int FONT_STRETCH_NORMAL = 5;
    public const int FONT_WEIGHT_NORMAL = 400;
    public const int FONT_STYLE_NORMAL = 0, FONT_STYLE_OBLIQUE = 1, FONT_STYLE_ITALIC = 2;
    public const int READING_DIRECTION_RIGHT_TO_LEFT = 1;
    public const int WORD_WRAPPING_NO_WRAP = 1;
    public const int FONT_PROPERTY_ID_WEIGHT_STRETCH_STYLE_FAMILY_NAME = 1;
    public const int FONT_PROPERTY_ID_TYPOGRAPHIC_FAMILY_NAME = 2;
    public const int MEASURING_MODE_NATURAL = 0;
    public const int OUTLINE_THRESHOLD_ANTIALIASED = 0;
    public const int RENDERING_MODE1_OUTLINE = 6, RENDERING_MODE1_NATURAL_SYMMETRIC = 5;
    public const int TEXT_ANTIALIAS_MODE_CLEARTYPE = 0, TEXT_ANTIALIAS_MODE_GRAYSCALE = 1;
    public const int TEXTURE_ALIASED_1x1 = 0, TEXTURE_CLEARTYPE_3x1 = 1;
    public const uint GLYPH_IMAGE_FORMATS_TRUETYPE = 1, GLYPH_IMAGE_FORMATS_COLR = 4;
    public const int READING_DIRECTION_LEFT_TO_RIGHT = 0;
}

[SupportedOSPlatform("windows")]
internal static unsafe partial class DWriteNative
{
    [LibraryImport("dwrite.dll")]
    public static partial int DWriteCreateFactory(int factoryType, Guid* iid, nint* factory);

    [LibraryImport("kernel32.dll")]
    public static partial int GetUserDefaultLocaleName(char* localeName, int length);

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SystemParametersInfo(uint action, uint param, void* value, uint winIni);

    public const uint SPI_GETICONTITLELOGFONT = 0x001F, SPI_GETFONTSMOOTHINGTYPE = 0x200A, FE_FONTSMOOTHINGCLEARTYPE = 2;

    /// <summary>The size of <c>LOGFONTW</c>; the face name (32 UTF-16 units) starts at byte 28.</summary>
    public const int LogFontSize = 92, LogFontFaceNameOffset = 28;
}
