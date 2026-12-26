namespace Gpui.Tests;

/// <summary>Ports of <c>image_format.rs</c>'s tests: open-ended MIME types and clipboard image preferences.</summary>
public sealed class ImageFormatTests
{
    [Fact]
    public void ImageMimeTypesAreCanonicalAndOpenEnded()
    {
        ImageFormat? format = ImageFormat.FromMimeType("IMAGE/vnd.Example+Raster; version=1");
        Assert.Equal("image/vnd.example+raster", format?.MimeType);
        Assert.Equal(ImageFormat.Jpeg, ImageFormat.FromMimeType("image/JPG"));
        Assert.Equal(ImageFormat.Tiff, ImageFormat.FromMimeType("image/tif"));
        Assert.Equal(ImageFormat.Ico, ImageFormat.FromMimeType("image/x-icon"));
        Assert.Equal(ImageFormat.Svg, ImageFormat.FromMimeType("image/svg+xml;charset=utf-8"));
        foreach (string invalid in (string[])["text/plain", "image/*", "image/", "image/.bad", "image/a/b", "image/a b", "image/a\0b"])
        {
            Assert.Null(ImageFormat.FromMimeType(invalid));
        }
    }

    [Fact]
    public void ImageCacheIdentityIncludesDeclaredFormat()
    {
        byte[] bytes = [1, 2, 3];
        var image = new Image(ImageFormat.Png, bytes);
        var other = new Image(ImageFormat.FromMimeType("image/jxl")!.Value, bytes);
        Assert.NotEqual(image.Id, other.Id);
    }

    [Fact]
    public void ClipboardPreferencesRankButDoNotFilterFormats()
    {
        ImageFormat jxl = ImageFormat.FromMimeType("image/jxl")!.Value;
        var prefs = new ClipboardImagePreferences([jxl, ImageFormat.Tiff, jxl]);
        Assert.Equal([jxl, ImageFormat.Tiff, ImageFormat.Png], prefs.Formats.Take(3));
        Assert.Equal(ImageFormat.BuiltIns.Count + 1, prefs.Formats.Count);
        ImageFormat unlisted = ImageFormat.FromMimeType("image/custom")!.Value;
        Assert.True(prefs.Rank(ImageFormat.Png) < prefs.Rank(unlisted));
        Assert.Equal(1, prefs.Rank(ImageFormat.Tiff));
    }

    [Fact]
    public void CandidatesAreOfferedImagesBestFirstKeepingTheSourcesOrderForTies()
    {
        var prefs = new ClipboardImagePreferences([ImageFormat.FromMimeType("image/jxl")!.Value]);
        string[] offered = ["text/plain", "image/b-custom", "image/png", "image/a-custom", "image/JXL", "image/jpg"];
        Assert.Equal(["image/JXL", "image/png", "image/jpg", "image/b-custom", "image/a-custom"],
            prefs.Candidates(offered).Select(c => c.MimeType));
        Assert.Equal(ImageFormat.Jpeg, prefs.Candidates(offered)[2].Format);
    }
}
