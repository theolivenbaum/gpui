using System.Runtime.InteropServices;
using Gpui.Platform.Windows.DirectWrite;

namespace Gpui.Platform.Windows.Tests;

/// <summary>Structs DirectWrite fills in must match the Windows SDK's x64 layout.</summary>
public sealed class DirectWriteStructLayoutTests
{
    [Fact]
    public unsafe void ColorGlyphRun1MembersFollowThePaddedBase()
    {
        // DWRITE_COLOR_GLYPH_RUN1 : DWRITE_COLOR_GLYPH_RUN (C++; Rust reads it as color_run.Base.glyphRun), so
        // glyphImageFormat starts after the base's padded 88 bytes. Flattened, it was read from 84, the base's padding,
        // so COLR layers would look like no format and be skipped. (Wine 9 leaves the format NONE at either offset.)
        Assert.Equal(48, sizeof(DWriteGlyphRun));
        Assert.Equal(88, sizeof(DWriteColorGlyphRun));
        Assert.Equal(88, (int)Marshal.OffsetOf<DWriteColorGlyphRun1>(nameof(DWriteColorGlyphRun1.GlyphImageFormat)));
        Assert.Equal(92, (int)Marshal.OffsetOf<DWriteColorGlyphRun1>(nameof(DWriteColorGlyphRun1.MeasuringMode)));
        Assert.Equal(96, sizeof(DWriteColorGlyphRun1));
    }
}
