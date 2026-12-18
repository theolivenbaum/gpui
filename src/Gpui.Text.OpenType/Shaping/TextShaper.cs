using System.Buffers;
using System.Globalization;
using System.Text;
using Gpui.Text.OpenType.Layout;

namespace Gpui.Text.OpenType.Shaping;

/// <summary>
/// A positioned glyph. Advances and offsets are in pixels at the requested font size, y up as in
/// OpenType (a positive <see cref="YOffset"/> raises the glyph). <see cref="Cluster"/> is the
/// UTF-16 index of the first character the glyph was produced from.
/// </summary>
public readonly record struct ShapedGlyph(GlyphId Glyph, int Cluster, float XAdvance, float YAdvance, float XOffset, float YOffset)
{
    /// <summary>True when the font had no glyph for the character (glyph 0, <c>.notdef</c>).</summary>
    public bool IsMissing => Glyph.IsNotDef;
}

/// <summary>
/// A simple left-to-right OpenType shaper: cmap lookup with surrogate pairs, GSUB (ccmp, locl,
/// rlig, liga, clig, calt, rclt by default), and GPOS (kern, mark, mkmk, dist) or the legacy
/// <c>kern</c> table. Bidi reordering, complex-script shaping engines and font fallback are the
/// caller's job. Instances reuse their buffers and are not thread-safe; use <see cref="Shared"/>
/// for a per-thread instance.
/// </summary>
public sealed class TextShaper : IDisposable
{
    [ThreadStatic]
    private static TextShaper? t_shared;

    private readonly GlyphBuffer _buffer = new();
    private ShapedGlyph[] _output = ArrayPool<ShapedGlyph>.Shared.Rent(64);

    public static TextShaper Shared => t_shared ??= new TextShaper();

    /// <summary>
    /// Shapes <paramref name="text"/> with <paramref name="face"/> at <paramref name="fontSize"/>
    /// pixels per em. The returned span is valid until this shaper is used again.
    /// </summary>
    /// <param name="features">Feature overrides; defaults stay on unless switched off here.</param>
    /// <param name="script">OpenType script tag; <c>default</c> detects it from the text.</param>
    public ReadOnlySpan<ShapedGlyph> Shape(ReadOnlySpan<char> text, FontFace face, float fontSize, ReadOnlySpan<FontFeature> features = default, Tag script = default)
    {
        ArgumentNullException.ThrowIfNull(face);
        ShapeCore(text, face, features, script);
        int n = _buffer.Count;
        if (_output.Length < n)
        {
            ArrayPool<ShapedGlyph>.Shared.Return(_output);
            _output = ArrayPool<ShapedGlyph>.Shared.Rent(n);
        }
        float scale = fontSize / face.UnitsPerEm;
        var info = _buffer.Info;
        var pos = _buffer.Pos;
        for (int i = 0; i < n; i++)
        {
            ref readonly var p = ref pos[i];
            _output[i] = new ShapedGlyph(new GlyphId(info[i].Glyph), info[i].Cluster,
                p.XAdvance * scale, p.YAdvance * scale, p.XOffset * scale, p.YOffset * scale);
        }
        return _output.AsSpan(0, n);
    }

    /// <summary>Shapes into <paramref name="output"/> and returns the number of glyphs written.</summary>
    public int Shape(ReadOnlySpan<char> text, FontFace face, float fontSize, IBufferWriter<ShapedGlyph> output, ReadOnlySpan<FontFeature> features = default, Tag script = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        var glyphs = Shape(text, face, fontSize, features, script);
        glyphs.CopyTo(output.GetSpan(glyphs.Length));
        output.Advance(glyphs.Length);
        return glyphs.Length;
    }

    private void ShapeCore(ReadOnlySpan<char> text, FontFace face, ReadOnlySpan<FontFeature> features, Tag script)
    {
        var buffer = _buffer;
        buffer.Clear();
        var f = face.Data.Span;
        var layout = face.Layout;
        bool hasClasses = layout.HasGlyphClasses;

        // 1. Characters to nominal glyphs, decomposing characters the font lacks when it has their parts.
        Span<int> parts = stackalloc int[UnicodeNormalization.MaxDecompositionLength];
        bool sawMark = false;
        for (int i = 0; i < text.Length;)
        {
            if (Rune.DecodeFromUtf16(text[i..], out var rune, out int consumed) != OperationStatus.Done)
            {
                rune = Rune.ReplacementChar;
                consumed = 1;
            }
            int cp = rune.Value;
            var glyph = face.GetGlyphIndex(cp);
            if (glyph.IsNotDef && !IsDefaultIgnorable(cp))
            {
                int n = UnicodeNormalization.Decompose(cp, parts);
                if (n > 1 && AllMapped(face, parts[..n]))
                {
                    foreach (int part in parts[..n])
                    {
                        sawMark |= AddCodepoint(face, part, i);
                    }
                    i += consumed;
                    continue;
                }
            }
            sawMark |= AddCodepoint(face, cp, i);
            i += consumed;
        }
        if (sawMark)
        {
            ReorderAndCompose(face);
        }
        if (hasClasses)
        {
            foreach (ref var info in buffer.Info)
            {
                info.GlyphClass = layout.GetGlyphClass(f, info.Glyph);
            }
        }
        if (buffer.Count == 0)
        {
            return;
        }

        if (script == default)
        {
            script = DetectScript(text);
        }
        var plan = layout.HasGsub || layout.HasGpos ? face.GetPlan(script, features) : null;

        // 2. Substitution.
        if (plan is not null && plan.Gsub.Length > 0)
        {
            try
            {
                layout.ApplyGsub(f, plan, buffer);
            }
            catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or FontFormatException)
            {
                // Malformed GSUB: keep whatever was substituted before the error.
            }
        }

        // 3. Nominal advances.
        var infos = buffer.Info;
        var pos = buffer.Pos;
        for (int i = 0; i < infos.Length; i++)
        {
            pos[i] = default;
            pos[i].XAdvance = face.GetAdvanceWidth(new GlyphId(infos[i].Glyph));
        }

        // 4. Positioning, then zero mark advances late (as HarfBuzz's default shaper does).
        bool gpos = plan is not null && plan.Gpos.Length > 0;
        if (gpos)
        {
            try
            {
                layout.ApplyGpos(f, plan!, buffer);
            }
            catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or FontFormatException)
            {
                // Malformed GPOS: keep the adjustments made before the error.
            }
        }
        else if (face.HasLegacyKerning && KerningEnabled(features))
        {
            for (int i = 0; i + 1 < infos.Length; i++)
            {
                if (infos[i].GlyphClass == 3)
                {
                    continue;
                }
                int j = i + 1;
                while (j < infos.Length && infos[j].GlyphClass == 3)
                {
                    j++;
                }
                if (j < infos.Length)
                {
                    pos[i].XAdvance += face.GetLegacyKerning(infos[i].Glyph, infos[j].Glyph);
                }
            }
        }
        for (int i = 0; i < infos.Length; i++)
        {
            if (infos[i].GlyphClass == 3)
            {
                if (!gpos)
                {
                    // Without GPOS, keep the mark where its advance would have put it.
                    pos[i].XOffset -= pos[i].XAdvance;
                }
                pos[i].XAdvance = 0;
                pos[i].YAdvance = 0;
            }
        }
        if (gpos)
        {
            OpenTypeLayout.PropagateAttachments(buffer);
        }

        // 5. Hide default ignorables the font did not substitute: show them as zero-width spaces.
        var space = face.GetGlyphIndex(' ');
        for (int i = 0; i < buffer.Count; i++)
        {
            ref var info = ref buffer[i];
            if ((info.Flags & (GlyphInfo.FlagIgnorable | GlyphInfo.FlagSubstituted)) != GlyphInfo.FlagIgnorable)
            {
                continue;
            }
            if (space.IsNotDef)
            {
                buffer.RemoveAt(i);
                i--;
                continue;
            }
            info.Glyph = space.Value;
            buffer.Pos[i] = default;
        }
    }

    private static bool IsPictographic(int c) =>
        c is (>= 0x1F000 and <= 0x1FAFF) or (>= 0x2600 and <= 0x27BF) or (>= 0x2300 and <= 0x23FF)
            or (>= 0x2B00 and <= 0x2BFF) or 0xA9 or 0xAE or 0x203C or 0x2049 or 0x2122 or 0x2139
            or (>= 0x2194 and <= 0x21AA) or (>= 0x25AA and <= 0x25FE) or 0x3030 or 0x303D or 0x3297 or 0x3299;

    private static bool AllMapped(FontFace face, ReadOnlySpan<int> codepoints)
    {
        foreach (int c in codepoints)
        {
            if (!face.HasGlyph(c))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Appends a character; returns true when it is a combining mark.</summary>
    private bool AddCodepoint(FontFace face, int cp, int index)
    {
        var category = Rune.IsValid(cp) ? Rune.GetUnicodeCategory(new Rune(cp)) : UnicodeCategory.OtherNotAssigned;
        bool isMark = category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark;
        int previous = _buffer.Count > 0 ? _buffer[_buffer.Count - 1].Codepoint : -1;
        // Marks, joiners, emoji modifiers and ZWJ sequences continue the previous cluster, as in
        // HarfBuzz's default (grapheme) cluster level.
        bool continuation = previous >= 0 && (isMark
            || cp == 0x200D
            || cp is >= 0x1F3FB and <= 0x1F3FF
            || cp is >= 0xE0020 and <= 0xE007F
            || (previous == 0x200D && IsPictographic(cp)));
        int cluster = continuation ? _buffer[_buffer.Count - 1].Cluster : index;
        _buffer.Add(face.GetGlyphIndex(cp).Value, cluster, cp);
        ref var info = ref _buffer[_buffer.Count - 1];
        // Without GDEF, glyph classes are synthesized from the general category as HarfBuzz does.
        info.GlyphClass = category == UnicodeCategory.NonSpacingMark ? (byte)3 : (byte)1;
        if (IsDefaultIgnorable(cp))
        {
            info.Flags |= GlyphInfo.FlagIgnorable;
        }
        return isMark;
    }

    /// <summary>
    /// Sorts runs of combining marks by combining class and composes base + mark pairs into
    /// precomposed characters the font has glyphs for.
    /// </summary>
    private void ReorderAndCompose(FontFace face)
    {
        var buffer = _buffer;
        // Canonical ordering: stable insertion sort of each run of non-zero combining classes.
        for (int i = 1; i < buffer.Count; i++)
        {
            int ccc = UnicodeNormalization.CombiningClass(buffer[i].Codepoint);
            if (ccc == 0)
            {
                continue;
            }
            for (int j = i; j > 0; j--)
            {
                int prev = UnicodeNormalization.CombiningClass(buffer[j - 1].Codepoint);
                if (prev <= ccc)
                {
                    break;
                }
                (buffer[j - 1], buffer[j]) = (buffer[j], buffer[j - 1]);
            }
        }

        int starter = -1;
        int lastClass = 0;
        for (int i = 0; i < buffer.Count; i++)
        {
            int cp = buffer[i].Codepoint;
            int ccc = UnicodeNormalization.CombiningClass(cp);
            bool unblocked = starter >= 0 && (ccc != 0 ? lastClass < ccc : lastClass == 0 && i == starter + 1);
            if (unblocked
                && UnicodeNormalization.TryCompose(buffer[starter].Codepoint, cp, out int composite)
                && face.GetGlyphIndex(composite) is { IsNotDef: false } composed)
            {
                ref var s = ref buffer[starter];
                s.Codepoint = composite;
                s.Glyph = composed.Value;
                buffer.RemoveAt(i);
                i--;
                continue;
            }
            if (ccc == 0)
            {
                starter = i;
                lastClass = 0;
            }
            else
            {
                lastClass = ccc;
            }
        }
    }

    private static bool KerningEnabled(ReadOnlySpan<FontFeature> features)
    {
        for (int i = features.Length - 1; i >= 0; i--)
        {
            if (features[i].Tag == Tags.KernFeature)
            {
                return features[i].IsEnabled;
            }
        }
        return true;
    }

    private static bool IsDefaultIgnorable(int c) =>
        c is 0x00AD or 0x034F or 0x061C or (>= 0x115F and <= 0x1160) or (>= 0x17B4 and <= 0x17B5)
            or (>= 0x180B and <= 0x180F) or (>= 0x200B and <= 0x200F) or (>= 0x202A and <= 0x202E)
            or (>= 0x2060 and <= 0x206F) or 0x3164 or (>= 0xFE00 and <= 0xFE0F) or 0xFEFF or 0xFFA0
            or (>= 0x1BCA0 and <= 0x1BCA3) or (>= 0x1D173 and <= 0x1D17A) or (>= 0xE0000 and <= 0xE0FFF);

    /// <summary>Returns the OpenType script tag of the first character with a distinctive script.</summary>
    public static Tag DetectScript(ReadOnlySpan<char> text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            int c = rune.Value;
            Tag? tag = c switch
            {
                (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A) or (>= 0xC0 and <= 0x24F) or (>= 0x1E00 and <= 0x1EFF) => (Tag?)Tags.ScriptLatin,
                >= 0x370 and <= 0x3FF => Tag.Create('g', 'r', 'e', 'k'),
                >= 0x400 and <= 0x52F => Tag.Create('c', 'y', 'r', 'l'),
                >= 0x530 and <= 0x58F => Tag.Create('a', 'r', 'm', 'n'),
                >= 0x590 and <= 0x5FF => Tag.Create('h', 'e', 'b', 'r'),
                (>= 0x600 and <= 0x6FF) or (>= 0x750 and <= 0x77F) => Tag.Create('a', 'r', 'a', 'b'),
                >= 0x900 and <= 0x97F => Tag.Create('d', 'e', 'v', '2'),
                >= 0xE00 and <= 0xE7F => Tag.Create('t', 'h', 'a', 'i'),
                (>= 0x10A0 and <= 0x10FF) => Tag.Create('g', 'e', 'o', 'r'),
                (>= 0x1100 and <= 0x11FF) or (>= 0xAC00 and <= 0xD7AF) => Tag.Create('h', 'a', 'n', 'g'),
                >= 0x3040 and <= 0x30FF => Tag.Create('k', 'a', 'n', 'a'),
                (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0x20000 and <= 0x2FFFF) => Tag.Create('h', 'a', 'n', 'i'),
                _ => null,
            };
            if (tag is { } t)
            {
                return t;
            }
        }
        return Tags.ScriptDefault;
    }

    public void Dispose()
    {
        _buffer.Dispose();
        ArrayPool<ShapedGlyph>.Shared.Return(_output);
        _output = [];
    }
}
