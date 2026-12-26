using System.Buffers.Binary;
using Gpui.Renderer.Software;
using Gpui.Text;
using HarfBuzz.Collection;

namespace Gpui.Tests;

/// <summary>Port-only: WOFF and WOFF2 fonts decode to the same font as the TrueType they were made from (Fonts/plex-subset.txt).</summary>
public sealed class WebFontTests
{
    private static byte[] Font(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", name));

    private static Dictionary<string, byte[]> Tables(byte[] sfnt)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(sfnt.AsSpan(4));
        var tables = new Dictionary<string, byte[]>();
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> record = sfnt.AsSpan(12 + (i * 16), 16);
            string tag = System.Text.Encoding.ASCII.GetString(record[..4]);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            tables[tag] = sfnt.AsSpan(offset, length).ToArray();
        }
        return tables;
    }

    [Fact]
    public void Woff2KnowsAllSixtyThreeTags() => Assert.Equal(63, WebFontDecoder.s_knownTags.Length);

    [Theory]
    [InlineData("plex-subset.woff")]
    [InlineData("plex-subset.woff2")]
    [InlineData("plex-subset-hmtx.woff2")]
    public void UntransformedTablesComeBackByteForByte(string file)
    {
        Assert.True(WebFontDecoder.IsWebFont(Font(file)));
        Assert.True(WebFontDecoder.TryDecode(Font(file), out byte[] sfnt));
        Dictionary<string, byte[]> expected = Tables(Font("plex-subset.ttf"));
        Dictionary<string, byte[]> actual = Tables(sfnt);
        Assert.Equal(string.Join(",", expected.Keys.Order()), string.Join(",", actual.Keys.Order()));
        foreach ((string tag, byte[] bytes) in expected)
        {
            if (tag is "glyf" or "loca" or "head")
            {
                continue; // glyf is re-encoded; head is compared below
            }
            Assert.True(bytes.AsSpan().SequenceEqual(actual[tag]), $"{file}: table {tag} differs");
        }
        // head: the checksum adjustment is cleared, and WOFF2 encoders set flags bit 11 ("losslessly transformed").
        byte[] head = actual["head"];
        BinaryPrimitives.WriteUInt16BigEndian(head.AsSpan(16), (ushort)(BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(16)) & ~0x0800));
        Assert.Equal(expected["head"].AsSpan(12).ToArray(), head.AsSpan(12).ToArray());
    }

    [Fact]
    public void OtherDataIsNotAWebFont()
    {
        Assert.False(WebFontDecoder.IsWebFont(Font("plex-subset.ttf")));
        Assert.False(WebFontDecoder.TryDecode(Font("plex-subset.ttf"), out _));
        byte[] truncated = Font("plex-subset.woff2")[..200];
        Assert.False(WebFontDecoder.TryDecode(truncated, out _));
    }

    // Glyph outlines (simple, composite, hinted) come back the same: the text renders identically.
    [Theory]
    [InlineData("plex-subset.woff")]
    [InlineData("plex-subset.woff2")]
    [InlineData("plex-subset-hmtx.woff2")]
    public void WebFontsRenderLikeTheirTrueType(string file)
    {
        Framebuffer Render(string font)
        {
            var collection = new FontCollection();
            var system = new OpenTypeTextSystem(collection);
            system.AddFonts([Font(font)]);
            var snapshots = new SnapshotRenderer(system);
            return snapshots.Render((_, _) => Div().Size(Px(300)).Bg(Rgb(0xffffff)).TextColor(Rgb(0)).FontFamily("IBM Plex Sans").TextSize(Px(24))
                .Child("Hamburgefonstiv").Child("éÅçñ 0123"), new Size<Pixels>(300, 80));
        }
        Framebuffer expected = Render("plex-subset.ttf");
        Framebuffer actual = Render(file);
        Assert.True(expected.Pixels.SequenceEqual(actual.Pixels), $"{file} renders differently");
        // And something was drawn at all.
        Assert.Contains(expected.Pixels.ToArray(), p => p != 0xFFFFFFFFu);
    }
}
