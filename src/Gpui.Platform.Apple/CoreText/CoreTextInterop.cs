using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Apple.CoreText;

[StructLayout(LayoutKind.Sequential)]
internal struct CFRange(nint location, nint length)
{
    public nint Location = location;
    public nint Length = length;
}

/// <summary>The CoreFoundation, CoreText and CoreGraphics functions the CoreText text system calls.</summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
internal static unsafe partial class CT
{
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Text = "/System/Library/Frameworks/CoreText.framework/CoreText";
    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    // ---- CoreFoundation ----
    [LibraryImport(CF)] public static partial void CFRelease(nint value);
    [LibraryImport(CF)] public static partial nint CFRetain(nint value);
    [LibraryImport(CF)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool CFEqual(nint a, nint b);
    [LibraryImport(CF)] public static partial nuint CFGetTypeID(nint value);
    [LibraryImport(CF)] public static partial nuint CFStringGetTypeID();
    [LibraryImport(CF)] public static partial nuint CFNumberGetTypeID();
    [LibraryImport(CF)] public static partial nuint CFArrayGetTypeID();
    [LibraryImport(CF)] public static partial nint CFStringCreateWithCharacters(nint allocator, char* chars, nint length);
    [LibraryImport(CF)] public static partial nint CFStringGetLength(nint value);
    [LibraryImport(CF)] public static partial void CFStringGetCharacters(nint value, CFRange range, char* buffer);
    [LibraryImport(CF)] public static partial nint CFArrayGetCount(nint array);
    [LibraryImport(CF)] public static partial nint CFArrayGetValueAtIndex(nint array, nint index);
    [LibraryImport(CF)] public static partial nint CFArrayCreate(nint allocator, nint* values, nint count, nint callbacks);
    [LibraryImport(CF)] public static partial nint CFArrayCreateMutable(nint allocator, nint capacity, nint callbacks);
    [LibraryImport(CF)] public static partial void CFArrayAppendValue(nint array, nint value);
    [LibraryImport(CF)] public static partial nint CFDictionaryCreate(nint allocator, nint* keys, nint* values, nint count, nint keyCallbacks, nint valueCallbacks);
    [LibraryImport(CF)] public static partial nint CFDictionaryGetValue(nint dictionary, nint key);
    [LibraryImport(CF)] public static partial nint CFNumberCreate(nint allocator, nint type, void* value);
    [LibraryImport(CF)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool CFNumberGetValue(nint number, nint type, void* value);
    [LibraryImport(CF)] public static partial nint CFAttributedStringCreateMutable(nint allocator, nint maxLength);
    [LibraryImport(CF)] public static partial void CFAttributedStringReplaceString(nint value, CFRange range, nint replacement);
    [LibraryImport(CF)] public static partial void CFAttributedStringSetAttribute(nint value, CFRange range, nint name, nint attribute);
    [LibraryImport(CF)] public static partial nint CFDataCreate(nint allocator, byte* bytes, nint length);
    [LibraryImport(CF)] public static partial nint CFDataGetLength(nint data);
    [LibraryImport(CF)] public static partial byte* CFDataGetBytePtr(nint data);
    [LibraryImport(CF)] public static partial nint CFLocaleCopyPreferredLanguages();

    public const nint kCFNumberSInt32Type = 3, kCFNumberSInt64Type = 4, kCFNumberFloat64Type = 6;

    // ---- CoreText ----
    [LibraryImport(Text)] public static partial nint CTFontManagerCreateFontDescriptorsFromData(nint data);
    [LibraryImport(Text)] public static partial nint CTFontManagerCopyAvailableFontFamilyNames();
    [LibraryImport(Text)] public static partial nint CTFontCreateWithFontDescriptor(nint descriptor, double size, nint matrix);
    [LibraryImport(Text)] public static partial nint CTFontCreateCopyWithAttributes(nint font, double size, nint matrix, nint attributes);
    [LibraryImport(Text)] public static partial nint CTFontDescriptorCreateWithAttributes(nint attributes);
    [LibraryImport(Text)] public static partial nint CTFontDescriptorCreateMatchingFontDescriptors(nint descriptor, nint mandatoryAttributes);
    [LibraryImport(Text)] public static partial nint CTFontDescriptorCopyAttribute(nint descriptor, nint attribute);
    [LibraryImport(Text)] public static partial nint CTFontCopyFontDescriptor(nint font);
    [LibraryImport(Text)] public static partial nint CTFontCopyName(nint font, nint nameKey);
    [LibraryImport(Text)] public static partial nint CTFontCopyTraits(nint font);
    [LibraryImport(Text)] public static partial uint CTFontGetSymbolicTraits(nint font);
    [LibraryImport(Text)] public static partial double CTFontGetSize(nint font);
    [LibraryImport(Text)] public static partial uint CTFontGetUnitsPerEm(nint font);
    [LibraryImport(Text)] public static partial double CTFontGetAscent(nint font);
    [LibraryImport(Text)] public static partial double CTFontGetDescent(nint font);
    [LibraryImport(Text)] public static partial double CTFontGetLeading(nint font);
    [LibraryImport(Text)] public static partial double CTFontGetUnderlinePosition(nint font);
    [LibraryImport(Text)] public static partial double CTFontGetUnderlineThickness(nint font);
    [LibraryImport(Text)] public static partial double CTFontGetCapHeight(nint font);
    [LibraryImport(Text)] public static partial double CTFontGetXHeight(nint font);
    [LibraryImport(Text)] public static partial CGRect CTFontGetBoundingBox(nint font);
    [LibraryImport(Text)] [return: MarshalAs(UnmanagedType.U1)] public static partial bool CTFontGetGlyphsForCharacters(nint font, char* characters, ushort* glyphs, nint count);
    [LibraryImport(Text)] public static partial CGRect CTFontGetBoundingRectsForGlyphs(nint font, uint orientation, ushort* glyphs, CGRect* rects, nint count);
    [LibraryImport(Text)] public static partial double CTFontGetAdvancesForGlyphs(nint font, uint orientation, ushort* glyphs, CGSize* advances, nint count);
    [LibraryImport(Text)] public static partial void CTFontDrawGlyphs(nint font, ushort* glyphs, CGPoint* positions, nuint count, nint context);
    [LibraryImport(Text)] public static partial nint CTFontCreateForString(nint font, nint text, CFRange range);
    [LibraryImport(Text)] public static partial nint CTFontCopyDefaultCascadeListForLanguages(nint font, nint languages);
    [LibraryImport(Text)] public static partial nint CTFontCopyVariationAxes(nint font);
    [LibraryImport(Text)] public static partial nint CTFontCopyVariation(nint font);
    [LibraryImport(Text)] public static partial nint CTFontCopyAvailableTables(nint font, uint options);
    [LibraryImport(Text)] public static partial nint CTFontCopyTable(nint font, uint tag, uint options);
    [LibraryImport(Text)] public static partial nint CTLineCreateWithAttributedString(nint value);
    [LibraryImport(Text)] public static partial nint CTLineGetGlyphRuns(nint line);
    [LibraryImport(Text)] public static partial double CTLineGetTypographicBounds(nint line, double* ascent, double* descent, double* leading);
    [LibraryImport(Text)] public static partial nint CTRunGetGlyphCount(nint run);
    [LibraryImport(Text)] public static partial nint CTRunGetAttributes(nint run);
    [LibraryImport(Text)] public static partial uint CTRunGetStatus(nint run);
    [LibraryImport(Text)] public static partial void CTRunGetGlyphs(nint run, CFRange range, ushort* buffer);
    [LibraryImport(Text)] public static partial void CTRunGetPositions(nint run, CFRange range, CGPoint* buffer);
    [LibraryImport(Text)] public static partial void CTRunGetStringIndices(nint run, CFRange range, nint* buffer);

    public const uint kCTFontOrientationDefault = 0, kCTFontItalicTrait = 1, kCTRunStatusRightToLeft = 1, kCTFontTableOptionNoOptions = 0;

    // ---- CoreGraphics ----
    [LibraryImport(CG)] public static partial nint CGColorSpaceCreateDeviceRGB();
    [LibraryImport(CG)] public static partial nint CGColorSpaceCreateDeviceGray();
    [LibraryImport(CG)] public static partial void CGColorSpaceRelease(nint space);
    [LibraryImport(CG)] public static partial nint CGBitmapContextCreate(void* data, nuint width, nuint height, nuint bitsPerComponent, nuint bytesPerRow, nint space, uint bitmapInfo);
    [LibraryImport(CG)] public static partial void CGContextRelease(nint context);
    [LibraryImport(CG)] public static partial void CGContextTranslateCTM(nint context, double tx, double ty);
    [LibraryImport(CG)] public static partial void CGContextScaleCTM(nint context, double sx, double sy);
    [LibraryImport(CG)] public static partial void CGContextSetTextDrawingMode(nint context, int mode);
    [LibraryImport(CG)] public static partial void CGContextSetAllowsAntialiasing(nint context, [MarshalAs(UnmanagedType.U1)] bool value);
    [LibraryImport(CG)] public static partial void CGContextSetShouldAntialias(nint context, [MarshalAs(UnmanagedType.U1)] bool value);
    [LibraryImport(CG)] public static partial void CGContextSetAllowsFontSubpixelPositioning(nint context, [MarshalAs(UnmanagedType.U1)] bool value);
    [LibraryImport(CG)] public static partial void CGContextSetShouldSubpixelPositionFonts(nint context, [MarshalAs(UnmanagedType.U1)] bool value);
    [LibraryImport(CG)] public static partial void CGContextSetAllowsFontSubpixelQuantization(nint context, [MarshalAs(UnmanagedType.U1)] bool value);
    [LibraryImport(CG)] public static partial void CGContextSetShouldSubpixelQuantizeFonts(nint context, [MarshalAs(UnmanagedType.U1)] bool value);
    [LibraryImport(CG)] public static partial void CGContextSetShouldSmoothFonts(nint context, [MarshalAs(UnmanagedType.U1)] bool value);
    [LibraryImport(CG)] public static partial void CGContextSetGrayFillColor(nint context, double gray, double alpha);

    public const int kCGTextFill = 0;
    public const uint kCGImageAlphaPremultipliedLast = 1, kCGImageAlphaOnly = 7;

    // ---- Exported constants: CFStringRef variables and callback structs ----
    private static readonly nint s_cf = NativeLibrary.Load(CF);
    private static readonly nint s_text = NativeLibrary.Load(Text);

    /// <summary>The value of an exported <c>CFStringRef</c> variable.</summary>
    private static nint Constant(nint library, string name) => *(nint*)NativeLibrary.GetExport(library, name);

    public static readonly nint kCFTypeArrayCallBacks = NativeLibrary.GetExport(s_cf, "kCFTypeArrayCallBacks");
    public static readonly nint kCFTypeDictionaryKeyCallBacks = NativeLibrary.GetExport(s_cf, "kCFTypeDictionaryKeyCallBacks");
    public static readonly nint kCFTypeDictionaryValueCallBacks = NativeLibrary.GetExport(s_cf, "kCFTypeDictionaryValueCallBacks");

    public static readonly nint kCTFontAttributeName = Constant(s_text, "kCTFontAttributeName");
    public static readonly nint kCTFontFamilyNameAttribute = Constant(s_text, "kCTFontFamilyNameAttribute");
    public static readonly nint kCTFontTraitsAttribute = Constant(s_text, "kCTFontTraitsAttribute");
    public static readonly nint kCTFontFeatureSettingsAttribute = Constant(s_text, "kCTFontFeatureSettingsAttribute");
    public static readonly nint kCTFontCascadeListAttribute = Constant(s_text, "kCTFontCascadeListAttribute");
    public static readonly nint kCTFontVariationAttribute = Constant(s_text, "kCTFontVariationAttribute");
    public static readonly nint kCTFontOpenTypeFeatureTag = Constant(s_text, "kCTFontOpenTypeFeatureTag");
    public static readonly nint kCTFontOpenTypeFeatureValue = Constant(s_text, "kCTFontOpenTypeFeatureValue");
    public static readonly nint kCTFontFamilyNameKey = Constant(s_text, "kCTFontFamilyNameKey");
    public static readonly nint kCTFontPostScriptNameKey = Constant(s_text, "kCTFontPostScriptNameKey");
    public static readonly nint kCTFontFullNameKey = Constant(s_text, "kCTFontFullNameKey");
    public static readonly nint kCTFontWeightTrait = Constant(s_text, "kCTFontWeightTrait");
    public static readonly nint kCTFontSlantTrait = Constant(s_text, "kCTFontSlantTrait");
    public static readonly nint kCTFontWidthTrait = Constant(s_text, "kCTFontWidthTrait");
    public static readonly nint kCTFontSymbolicTrait = Constant(s_text, "kCTFontSymbolicTrait");
    public static readonly nint kCTFontVariationAxisIdentifierKey = Constant(s_text, "kCTFontVariationAxisIdentifierKey");
    public static readonly nint kCTFontVariationAxisMinimumValueKey = Constant(s_text, "kCTFontVariationAxisMinimumValueKey");
    public static readonly nint kCTFontVariationAxisMaximumValueKey = Constant(s_text, "kCTFontVariationAxisMaximumValueKey");
    public static readonly nint kCTFontVariationAxisDefaultValueKey = Constant(s_text, "kCTFontVariationAxisDefaultValueKey");

    // ---- Helpers ----

    /// <summary>A CFString of exactly these UTF-16 units (the caller releases it; unlike decoding UTF-8, a leading BOM is kept).</summary>
    public static nint String(ReadOnlySpan<char> text)
    {
        fixed (char* p = text)
        {
            return CFStringCreateWithCharacters(0, p, text.Length);
        }
    }

    /// <summary>A CFString's contents, or null for 0 or a non-string.</summary>
    public static string? ToManaged(nint value)
    {
        if (value == 0 || CFGetTypeID(value) != CFStringGetTypeID())
        {
            return null;
        }
        nint length = CFStringGetLength(value);
        if (length == 0)
        {
            return "";
        }
        return string.Create((int)length, value, static (span, s) =>
        {
            fixed (char* p = span)
            {
                CFStringGetCharacters(s, new CFRange(0, span.Length), p);
            }
        });
    }

    /// <summary>A font's name for <paramref name="key"/>, or null.</summary>
    public static string? FontName(nint font, nint key)
    {
        nint name = CTFontCopyName(font, key);
        try
        {
            return ToManaged(name);
        }
        finally
        {
            ReleaseIfNotNull(name);
        }
    }

    public static void ReleaseIfNotNull(nint value)
    {
        if (value != 0)
        {
            CFRelease(value);
        }
    }

    public static nint Number(double value) => CFNumberCreate(0, kCFNumberFloat64Type, &value);

    public static nint Number(int value) => CFNumberCreate(0, kCFNumberSInt32Type, &value);

    public static nint Number(long value) => CFNumberCreate(0, kCFNumberSInt64Type, &value);

    /// <summary>A number's value as a double, or null for 0 or a non-number.</summary>
    public static double? ToDouble(nint number)
    {
        if (number == 0 || CFGetTypeID(number) != CFNumberGetTypeID())
        {
            return null;
        }
        double value;
        return CFNumberGetValue(number, kCFNumberFloat64Type, &value) ? value : null;
    }

    /// <summary>A dictionary of CF objects (retained by it; the caller releases the dictionary).</summary>
    public static nint Dictionary(ReadOnlySpan<nint> keys, ReadOnlySpan<nint> values)
    {
        fixed (nint* k = keys)
        fixed (nint* v = values)
        {
            return CFDictionaryCreate(0, k, v, keys.Length, kCFTypeDictionaryKeyCallBacks, kCFTypeDictionaryValueCallBacks);
        }
    }

    public static nint Array(ReadOnlySpan<nint> values)
    {
        fixed (nint* v = values)
        {
            return CFArrayCreate(0, v, values.Length, kCFTypeArrayCallBacks);
        }
    }
}
