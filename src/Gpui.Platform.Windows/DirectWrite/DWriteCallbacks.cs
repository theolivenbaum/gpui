using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.Windows.DirectWrite;

/// <summary>Receives the glyph runs <c>IDWriteTextLayout::Draw</c> reports through <see cref="DWriteTextRenderer"/>.</summary>
internal unsafe interface IDWriteGlyphRunSink
{
    void DrawGlyphRun(float baselineOriginX, DWriteGlyphRun* glyphRun, DWriteGlyphRunDescription* description);
}

/// <summary>
/// A hand-written COM object implementing <c>IDWriteTextRenderer</c> (and <c>IDWritePixelSnapping</c>) with a static
/// vtable of <see cref="UnmanagedCallersOnlyAttribute"/> functions, as Rust's <c>TextRenderer</c> does with
/// <c>#[implement]</c>. The drawing context DirectWrite hands back is a <see cref="GCHandle"/> to the
/// <see cref="IDWriteGlyphRunSink"/> of the line being laid out. The object lives in native memory until
/// <see cref="Dispose"/>; DirectWrite holds references only during <c>Draw</c>, so reference counting is not needed to
/// free it.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class DWriteTextRenderer : IDisposable
{
    private static readonly void** s_vtable = CreateVtable();

    private nint _object;

    public DWriteTextRenderer()
    {
        // SAFETY: one pointer-sized field, the vtable, which is static and never freed.
        _object = (nint)NativeMemory.AllocZeroed((nuint)sizeof(nint));
        *(void***)_object = s_vtable;
    }

    /// <summary>The <c>IDWriteTextRenderer*</c>.</summary>
    public nint Pointer => _object;

    public void Dispose()
    {
        if (_object != 0)
        {
            NativeMemory.Free((void*)_object);
            _object = 0;
        }
    }

    private static void** CreateVtable()
    {
        void** v = (void**)NativeMemory.AllocZeroed(10, (nuint)sizeof(nint));
        v[0] = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&QueryInterface;
        v[1] = (delegate* unmanaged[Stdcall]<nint, uint>)&AddRef;
        v[2] = (delegate* unmanaged[Stdcall]<nint, uint>)&Release;
        v[3] = (delegate* unmanaged[Stdcall]<nint, nint, int*, int>)&IsPixelSnappingDisabled;
        v[4] = (delegate* unmanaged[Stdcall]<nint, nint, DWriteMatrix*, int>)&GetCurrentTransform;
        v[5] = (delegate* unmanaged[Stdcall]<nint, nint, float*, int>)&GetPixelsPerDip;
        v[6] = (delegate* unmanaged[Stdcall]<nint, nint, float, float, int, DWriteGlyphRun*, DWriteGlyphRunDescription*, nint, int>)&DrawGlyphRun;
        v[7] = (delegate* unmanaged[Stdcall]<nint, nint, float, float, nint, nint, int>)&DrawLine;
        v[8] = (delegate* unmanaged[Stdcall]<nint, nint, float, float, nint, nint, int>)&DrawLine;
        v[9] = (delegate* unmanaged[Stdcall]<nint, nint, float, float, nint, int, int, nint, int>)&DrawInlineObject;
        return v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(nint self, Guid* iid, nint* result)
    {
        if (result is null)
        {
            return Com.E_POINTER;
        }
        if (*iid == Com.IID_IUnknown || *iid == Com.IID_IDWritePixelSnapping || *iid == Com.IID_IDWriteTextRenderer)
        {
            *result = self;
            return Com.S_OK;
        }
        *result = 0;
        return Com.E_NOINTERFACE;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int IsPixelSnappingDisabled(nint self, nint context, int* disabled)
    {
        if (disabled is null)
        {
            return Com.E_POINTER;
        }
        *disabled = 0;
        return Com.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetCurrentTransform(nint self, nint context, DWriteMatrix* transform)
    {
        if (transform is null)
        {
            return Com.E_POINTER;
        }
        *transform = new DWriteMatrix { M11 = 1, M22 = 1 };
        return Com.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetPixelsPerDip(nint self, nint context, float* pixelsPerDip)
    {
        if (pixelsPerDip is null)
        {
            return Com.E_POINTER;
        }
        *pixelsPerDip = 1;
        return Com.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int DrawGlyphRun(nint self, nint context, float baselineOriginX, float baselineOriginY, int measuringMode,
        DWriteGlyphRun* glyphRun, DWriteGlyphRunDescription* description, nint effect)
    {
        if (context == 0 || glyphRun is null || description is null)
        {
            return Com.E_INVALIDARG;
        }
        try
        {
            // SAFETY: the context is the GCHandle the text system passed to Draw, alive for the whole call.
            if (GCHandle.FromIntPtr(context).Target is IDWriteGlyphRunSink sink)
            {
                sink.DrawGlyphRun(baselineOriginX, glyphRun, description);
            }
            return Com.S_OK;
        }
        catch (Exception e)
        {
            return e.HResult < 0 ? e.HResult : Com.E_FAIL;
        }
    }

    // GPUI draws underlines and strikethroughs itself; the layouts have none.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int DrawLine(nint self, nint context, float x, float y, nint line, nint effect) => Com.E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int DrawInlineObject(nint self, nint context, float x, float y, nint inlineObject, int sideways, int rightToLeft, nint effect) => Com.E_NOTIMPL;
}

/// <summary>
/// A hand-written COM <c>IDWriteTextAnalysisSource</c> over one character, for <c>IDWriteFontFallback::MapCharacters</c>
/// (Rust's <c>FallbackAnalysisSource</c>). The object and its text and locale live in one native block, so DirectWrite's
/// pointers into it stay valid until <see cref="Dispose"/>.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class DWriteFallbackSource : IDisposable
{
    private static readonly void** s_vtable = CreateVtable();

    [StructLayout(LayoutKind.Sequential)]
    private struct Native
    {
        public void** Vtable;
        public char* Locale;
        public uint Length;
        public fixed char Text[2];
    }

    private Native* _object;

    public DWriteFallbackSource(string locale)
    {
        // SAFETY: the block holds the object; the locale is a separate NUL-terminated native copy freed with it.
        _object = (Native*)NativeMemory.AllocZeroed((nuint)sizeof(Native));
        _object->Vtable = s_vtable;
        _object->Locale = (char*)NativeMemory.AllocZeroed((nuint)(locale.Length + 1), sizeof(char));
        locale.AsSpan().CopyTo(new Span<char>(_object->Locale, locale.Length));
    }

    /// <summary>The <c>IDWriteTextAnalysisSource*</c>, holding <paramref name="codepoint"/> as its text.</summary>
    public nint For(int codepoint)
    {
        Span<char> units = stackalloc char[2];
        int length = System.Text.Rune.TryCreate(codepoint, out System.Text.Rune rune) ? rune.EncodeToUtf16(units) : 0;
        _object->Text[0] = units[0];
        _object->Text[1] = length > 1 ? units[1] : '\0';
        _object->Length = (uint)length;
        return (nint)_object;
    }

    public uint Length => _object->Length;

    public void Dispose()
    {
        if (_object is not null)
        {
            NativeMemory.Free(_object->Locale);
            NativeMemory.Free(_object);
            _object = null;
        }
    }

    private static void** CreateVtable()
    {
        void** v = (void**)NativeMemory.AllocZeroed(8, (nuint)sizeof(nint));
        v[0] = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&QueryInterface;
        v[1] = (delegate* unmanaged[Stdcall]<nint, uint>)&AddRef;
        v[2] = (delegate* unmanaged[Stdcall]<nint, uint>)&Release;
        v[3] = (delegate* unmanaged[Stdcall]<Native*, uint, char**, uint*, int>)&GetTextAtPosition;
        v[4] = (delegate* unmanaged[Stdcall]<Native*, uint, char**, uint*, int>)&GetTextBeforePosition;
        v[5] = (delegate* unmanaged[Stdcall]<nint, int>)&GetParagraphReadingDirection;
        v[6] = (delegate* unmanaged[Stdcall]<Native*, uint, uint*, char**, int>)&GetLocaleName;
        v[7] = (delegate* unmanaged[Stdcall]<Native*, uint, uint*, nint*, int>)&GetNumberSubstitution;
        return v;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int QueryInterface(nint self, Guid* iid, nint* result)
    {
        if (result is null)
        {
            return Com.E_POINTER;
        }
        if (*iid == Com.IID_IUnknown || *iid == Com.IID_IDWriteTextAnalysisSource)
        {
            *result = self;
            return Com.S_OK;
        }
        *result = 0;
        return Com.E_NOINTERFACE;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint AddRef(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint Release(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetTextAtPosition(Native* self, uint position, char** text, uint* length)
    {
        if (text is null || length is null)
        {
            return Com.E_POINTER;
        }
        uint remaining = position < self->Length ? self->Length - position : 0;
        *text = remaining == 0 ? null : self->Text + position;
        *length = remaining;
        return Com.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetTextBeforePosition(Native* self, uint position, char** text, uint* length)
    {
        if (text is null || length is null)
        {
            return Com.E_POINTER;
        }
        bool none = position == 0 || position > self->Length;
        *text = none ? null : self->Text;
        *length = none ? 0 : position;
        return Com.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetParagraphReadingDirection(nint self) => DWrite.READING_DIRECTION_LEFT_TO_RIGHT;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetLocaleName(Native* self, uint position, uint* length, char** locale)
    {
        if (locale is null || length is null)
        {
            return Com.E_POINTER;
        }
        *locale = self->Locale;
        *length = position < self->Length ? self->Length - position : 0;
        return Com.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int GetNumberSubstitution(Native* self, uint position, uint* length, nint* substitution)
    {
        if (length is null || substitution is null)
        {
            return Com.E_POINTER;
        }
        *length = position < self->Length ? self->Length - position : 0;
        *substitution = 0;
        return Com.S_OK;
    }
}
