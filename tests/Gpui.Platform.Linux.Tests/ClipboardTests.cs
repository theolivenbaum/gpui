using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Platform.Linux.Tests;

/// <summary>Selections round-trip with xclip, a separate X client, through the real ICCCM protocol.</summary>
[SupportedOSPlatform("linux")]
public sealed class ClipboardTests(XvfbFixture fixture) : IClassFixture<XvfbFixture>
{
    private XvfbServer Server => fixture.Server;

    private X11TestApp StartApp()
    {
        X11TestApp app = X11TestApp.Start(Server);
        if (XvfbServer.FindOnPath("xclip") is null)
        {
            app.Dispose();
            Assert.Skip("xclip is not installed.");
        }
        return app;
    }

    /// <summary>Starts xclip owning <paramref name="selection"/> with <paramref name="text"/>, and waits until it does.</summary>
    private Process XclipOwn(string selection, string text)
    {
        using var x = new XClient(Server.Display!);
        nuint before = x.SelectionOwner(selection.ToUpperInvariant());
        Process xclip = Process.Start(Server.Tool("xclip", "-selection", selection, "-i", "-quiet"))!;
        xclip.StandardInput.Write(text);
        xclip.StandardInput.Close();
        X11TestApp.Poll(() => x.SelectionOwner(selection.ToUpperInvariant()) is var owner && owner != 0 && owner != before,
            "xclip owns the selection");
        return xclip;
    }

    private static void Stop(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
            process.WaitForExit(TimeSpan.FromSeconds(5));
        }
        process.Dispose();
    }

    [Fact]
    public void AppClipboardIsReadableByOtherClients()
    {
        using X11TestApp app = StartApp();
        app.Invoke(a => a.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("héllo from GPUI ✓")));
        Assert.Equal("héllo from GPUI ✓", Server.RunTool("xclip", "-selection", "clipboard", "-o"));
        // TARGETS lists what we offer.
        string targets = Server.RunTool("xclip", "-selection", "clipboard", "-o", "-t", "TARGETS");
        Assert.Contains("UTF8_STRING", targets, StringComparison.Ordinal);
        Assert.Contains("STRING", targets, StringComparison.Ordinal);
        // Our own reads don't go through the server.
        Assert.Equal("héllo from GPUI ✓", app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard))?.Text);
    }

    /// <summary>PNG-signed bytes with NULs and high bytes: the clipboard moves them untouched.</summary>
    private static byte[] ImageBytes(int length)
    {
        byte[] bytes = new byte[length];
        new Random(7).NextBytes(bytes);
        "\x89PNG\r\n\x1a\n"u8.ToArray().CopyTo(bytes, 0);
        bytes[9] = 0;
        return bytes;
    }

    [Fact]
    public void AppClipboardImagesAreReadableByOtherClients()
    {
        using X11TestApp app = StartApp();
        byte[] png = ImageBytes(5000);
        app.Invoke(a => a.WriteClipboard(ClipboardKind.Standard, ClipboardItem.FromImage(new Image(ImageFormat.Png, png))));
        string targets = Server.RunTool("xclip", "-selection", "clipboard", "-o", "-t", "TARGETS");
        Assert.Contains("image/png", targets, StringComparison.Ordinal);
        // An image-only item offers no text.
        Assert.DoesNotContain("UTF8_STRING", targets, StringComparison.Ordinal);
        string file = Path.GetTempFileName();
        try
        {
            Server.RunTool("sh", "-c", "xclip -selection clipboard -o -t image/png > \"$0\"", file);
            Assert.Equal(png, File.ReadAllBytes(file));
        }
        finally
        {
            File.Delete(file);
        }
        Assert.Equal(png, app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard))?.Image?.Bytes);
    }

    [Fact]
    public void OtherClientsClipboardImagesAreReadByTheApp()
    {
        using X11TestApp app = StartApp();
        // Large binary data, as real screenshots are.
        byte[] png = ImageBytes(400_000);
        string file = Path.GetTempFileName();
        File.WriteAllBytes(file, png);
        using var x = new XClient(Server.Display!);
        nuint before = x.SelectionOwner("CLIPBOARD");
        Process xclip = Process.Start(Server.Tool("xclip", "-selection", "clipboard", "-t", "image/png", "-i", "-quiet", file))!;
        try
        {
            X11TestApp.Poll(() => x.SelectionOwner("CLIPBOARD") is var owner && owner != 0 && owner != before, "xclip owns the clipboard");
            ClipboardItem? item = app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard));
            Assert.NotNull(item?.Image);
            Assert.Equal(ImageFormat.Png, item.Image.Format);
            Assert.Equal(png, item.Image.Bytes);
        }
        finally
        {
            Stop(xclip);
            File.Delete(file);
        }
    }

    [Fact]
    public void OtherClientsClipboardIsReadableByTheApp()
    {
        using X11TestApp app = StartApp();
        Process xclip = XclipOwn("clipboard", "from xclip — ünïcode");
        try
        {
            Assert.Equal("from xclip — ünïcode", app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard))?.Text);
            Assert.False(app.Invoke(_ => app.Platform.Clipboard.LastReadUsedIncr));
        }
        finally
        {
            Stop(xclip);
        }
    }

    [Fact]
    public void PrimarySelectionRoundTrips()
    {
        using X11TestApp app = StartApp();
        app.Invoke(_ => app.Platform.WriteClipboard(ClipboardKind.Primary, new ClipboardItem("primary text")));
        Assert.Equal("primary text", Server.RunTool("xclip", "-selection", "primary", "-o"));
        // The clipboard is separate.
        Assert.NotEqual("primary text", app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard))?.Text);

        Process xclip = XclipOwn("primary", "selected elsewhere");
        try
        {
            Assert.Equal("selected elsewhere", app.Invoke(_ => app.Platform.ReadClipboard(ClipboardKind.Primary))?.Text);
        }
        finally
        {
            Stop(xclip);
        }
    }

    [Fact]
    public void LosingOwnershipDropsOurData()
    {
        using X11TestApp app = StartApp();
        app.Invoke(a => a.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("ours")));
        Process xclip = XclipOwn("clipboard", "theirs");
        try
        {
            app.WaitUntil(_ => !app.Platform.Clipboard.IsOwner(Gpui.Platform.Linux.X11.X11Selection.Clipboard), "SelectionClear dropped our data");
            Assert.Equal("theirs", app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard))?.Text);
        }
        finally
        {
            Stop(xclip);
        }
    }

    [Fact]
    public void LargeDataIsSentIncrementally()
    {
        using X11TestApp app = StartApp();
        string text = BigText(1_000_000);
        app.Invoke(a => a.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(text)));
        string read = Server.RunTool("xclip", "-selection", "clipboard", "-o");
        Assert.Equal(text.Length, read.Length);
        Assert.Equal(text, read);
        Assert.True(app.Invoke(_ => app.Platform.Clipboard.CompletedIncrSends) >= 1, "the transfer should have used INCR");
    }

    [Fact]
    public void LargeDataIsReceivedIncrementally()
    {
        using X11TestApp app = StartApp();
        string text = BigText(6_000_000);
        Process xclip = XclipOwn("clipboard", text);
        try
        {
            string? read = app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard), TimeSpan.FromSeconds(30))?.Text;
            Assert.Equal(text.Length, read?.Length);
            Assert.Equal(text, read);
            Assert.True(app.Invoke(_ => app.Platform.Clipboard.LastReadUsedIncr), "xclip sends this much with INCR");
        }
        finally
        {
            Stop(xclip);
        }
    }

    [Fact]
    public void UnresponsiveOwnerTimesOutInsteadOfHanging()
    {
        using X11TestApp app = StartApp();
        using var squatter = new XClient(Server.Display!);
        // A client that owns CLIPBOARD but never answers SelectionRequest.
        nuint window = squatter.CreateWindow(0, 0, 1, 1, 0, map: false);
        Gpui.Platform.Linux.X11.Xlib.XSetSelectionOwner(squatter.Display, squatter.Atom("CLIPBOARD"), window, 0);
        squatter.Sync();
        Assert.Null(app.Invoke(a => a.ReadClipboard(ClipboardKind.Standard), TimeSpan.FromSeconds(30)));
        // The app keeps working afterwards.
        app.Invoke(a => a.WriteClipboard(ClipboardKind.Standard, new ClipboardItem("after")));
        Assert.Equal("after", Server.RunTool("xclip", "-selection", "clipboard", "-o"));
    }

    [Fact]
    public void EventsArrivingDuringAReadAreDeliveredAfterwards()
    {
        using X11TestApp app = StartApp();
        var window = app.OpenWindow(() => new ProbeView());
        using var x = new XClient(Server.Display!);
        Process xclip = XclipOwn("clipboard", "data");
        try
        {
            // Queue a click, then read the clipboard before the loop sees it: the read must not
            // dispatch the click re-entrantly, and the loop must still deliver it afterwards.
            string? text = app.Invoke(a =>
            {
                x.MoveTo(50, 40);
                x.Click();
                return a.ReadClipboard(ClipboardKind.Standard)?.Text;
            });
            Assert.Equal("data", text);
            app.WaitUntil(a => window.Handle.RootView(a).Read(a).Clicks.Count == 1, "the click queued during the read was delivered");
        }
        finally
        {
            Stop(xclip);
        }
    }

    private static string BigText(int length)
    {
        var builder = new StringBuilder(length);
        for (int i = 0; builder.Length < length; i++)
        {
            builder.Append("line ").Append(i).Append('\n');
        }
        return builder.ToString(0, length);
    }
}
