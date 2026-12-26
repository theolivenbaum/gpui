namespace Gpui.Samples.Paint.Tests;

/// <summary>The unsaved-changes prompt on close, and opening images dropped from the file manager.</summary>
public class CloseAndDropTests
{
    private static (TestAppContext Cx, TestWindowHandle<PaintWindow> Window, PaintState State) Open(bool nativePrompts = true, UiStyle style = UiStyle.MacOS)
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = WindowTests.Open(style: style);
        // Native prompts (answered with SimulatePromptAnswer) unless the themed in-window sheet is under test.
        window.PlatformWindow.NativePrompts = nativePrompts;
        if (nativePrompts)
        {
            cx.Update(app => app.SetPromptBuilder(null));
        }
        return (cx, window, state);
    }

    private static void Scribble(TestAppContext cx, TestWindowHandle<PaintWindow> window)
    {
        window.SimulateKeystrokes("p");
        WindowTests.Drag(cx, window, new Vector2(10.5f, 10.5f), new Vector2(40.5f, 10.5f));
    }

    private static bool IsOpen(TestAppContext cx, TestWindowHandle<PaintWindow> window)
    {
        cx.RunUntilParked();
        return cx.App.GetWindow(window.Window.Id) is not null;
    }

    [Fact]
    public void AWindowWithoutChangesClosesAtOnce()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, _) = Open();
        Assert.True(window.PlatformWindow.SimulateCloseRequest());
        Assert.False(window.PlatformWindow.HasPendingPrompt);
        Assert.False(IsOpen(cx, window));
    }

    [Fact]
    public void CancelKeepsTheWindowAndItsChanges()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        Scribble(cx, window);
        Assert.True(state.IsModified);
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        Assert.True(window.PlatformWindow.HasPendingPrompt);
        Assert.Contains("Untitled", window.PlatformWindow.PendingPromptMessage);
        Assert.True(View(cx, window).ClosePromptOpen);
        // Asking again while the prompt is up doesn't stack a second one.
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        window.PlatformWindow.SimulatePromptAnswer(2);
        Assert.False(window.PlatformWindow.HasPendingPrompt);
        Assert.True(IsOpen(cx, window));
        Assert.True(state.IsModified);
        Assert.False(View(cx, window).ClosePromptOpen);
        // And the next close asks again.
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        Assert.True(window.PlatformWindow.HasPendingPrompt);
    }

    [Fact]
    public void DontSaveClosesWithoutWriting()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        string path = Path.Combine(Path.GetTempPath(), $"paint-close-{Guid.NewGuid():N}.png");
        state.FilePath = path;
        Scribble(cx, window);
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        window.PlatformWindow.SimulatePromptAnswer(1);
        Assert.False(IsOpen(cx, window));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void SaveWritesTheFileThenCloses()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        string path = Path.Combine(Path.GetTempPath(), $"paint-close-{Guid.NewGuid():N}.png");
        try
        {
            state.FilePath = path;
            Scribble(cx, window);
            Assert.False(window.PlatformWindow.SimulateCloseRequest());
            window.PlatformWindow.SimulatePromptAnswer(0);
            Assert.False(IsOpen(cx, window));
            Assert.True(File.Exists(path));
            Bitmap saved = ImageCodec.Decode(File.ReadAllBytes(path))!;
            Assert.True(saved.SameAs(state.Document.Pixels));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SavingAnUntitledImageThatIsNotSavedKeepsTheWindowOpen()
    {
        // The test platform's save dialog is dismissed: nothing is written, so the window must stay.
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        Scribble(cx, window);
        Assert.False(window.PlatformWindow.SimulateCloseRequest());
        window.PlatformWindow.SimulatePromptAnswer(0);
        Assert.True(IsOpen(cx, window));
        Assert.True(state.IsModified);
    }

    [Theory]
    [InlineData(UiStyle.MacOS)]
    [InlineData(UiStyle.Windows11)]
    public void TheThemedSheetAsksInTheWindowAndReturnSaves(UiStyle style)
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open(nativePrompts: false, style);
        string path = Path.Combine(Path.GetTempPath(), $"paint-close-{Guid.NewGuid():N}.png");
        try
        {
            state.FilePath = path;
            Scribble(cx, window);
            Assert.False(window.PlatformWindow.SimulateCloseRequest());
            cx.RunUntilParked();
            window.DrawIfDirty();
            Assert.True(View(cx, window).ClosePromptOpen);
            Assert.False(window.PlatformWindow.HasPendingPrompt);
            // Escape cancels the sheet; the window stays.
            window.SimulateKeystrokes("escape");
            Assert.True(IsOpen(cx, window));
            Assert.False(View(cx, window).ClosePromptOpen);
            // Return picks the default button, Save.
            Assert.False(window.PlatformWindow.SimulateCloseRequest());
            cx.RunUntilParked();
            window.DrawIfDirty();
            window.SimulateKeystrokes("enter");
            Assert.False(IsOpen(cx, window));
            Assert.True(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Whether the scene has the drop highlight: a quad framed 2 px in the accent.</summary>
    private static bool HasAccentFrame(TestWindowHandle<PaintWindow> window, Hsla accent)
    {
        foreach (Quad q in window.Scene.Quads.AsSpan())
        {
            if (q.BorderColor == accent && q.BorderWidths.Left.Value >= 2)
            {
                return true;
            }
        }
        return false;
    }

    private static PaintWindow View(TestAppContext cx, TestWindowHandle<PaintWindow> window) => WindowTests.View(cx, window);

    [Fact]
    public void ADroppedImageIsHighlightedWhileOverTheCanvasAndOpensOnDrop()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        Bitmap picture = new(40, 30);
        picture.Fill(PaintColor.FromRgb(0x336699).Premultiplied);
        string path = Path.Combine(Path.GetTempPath(), $"paint-drop-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, ImageCodec.EncodePng(picture));
        try
        {
            Hsla accent = Theme.For(window.Window).Accent;
            bool Highlighted() => HasAccentFrame(window, accent);
            Point<Pixels> over = View(cx, window).WindowPoint(new Vector2(150, 100));
            Assert.False(Highlighted());
            window.SimulateInput(new FileDropEvent(over, [path], FileDropPhase.Entered));
            window.SimulateInput(new FileDropEvent(over, [path], FileDropPhase.Pending));
            window.DrawIfDirty();
            Assert.True(Highlighted());
            window.SimulateInput(new FileDropEvent(over, [path], FileDropPhase.Submit));
            cx.RunUntilParked();
            window.DrawIfDirty();
            Assert.False(Highlighted());
            Assert.Equal((40, 30), (state.Document.Width, state.Document.Height));
            Assert.Equal(PaintColor.FromRgb(0x336699), PaintColor.FromPremultiplied(state.Document.Pixels[5, 5]));
            Assert.Equal(path, state.FilePath);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FilesThatAreNotImagesAreNotOffered()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        Hsla accent = Theme.For(window.Window).Accent;
        Point<Pixels> over = View(cx, window).WindowPoint(new Vector2(150, 100));
        window.SimulateInput(new FileDropEvent(over, ["/tmp/notes.txt"], FileDropPhase.Entered));
        window.SimulateInput(new FileDropEvent(over, ["/tmp/notes.txt"], FileDropPhase.Pending));
        window.DrawIfDirty();
        Assert.False(HasAccentFrame(window, accent));
        window.SimulateInput(new FileDropEvent(over, ["/tmp/notes.txt"], FileDropPhase.Submit));
        cx.RunUntilParked();
        Assert.Equal((300, 200), (state.Document.Width, state.Document.Height));
    }

    [Fact]
    public void DroppingOnAModifiedImageAsksFirst()
    {
        (TestAppContext cx, TestWindowHandle<PaintWindow> window, PaintState state) = Open();
        Scribble(cx, window);
        string path = Path.Combine(Path.GetTempPath(), $"paint-drop-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, ImageCodec.EncodePng(new Bitmap(20, 20)));
        try
        {
            Point<Pixels> over = View(cx, window).WindowPoint(new Vector2(150, 100));
            window.SimulateInput(new FileDropEvent(over, [path], FileDropPhase.Entered));
            window.SimulateInput(new FileDropEvent(over, [path], FileDropPhase.Submit));
            cx.RunUntilParked();
            Assert.True(window.PlatformWindow.HasPendingPrompt);
            window.PlatformWindow.SimulatePromptAnswer(1);
            cx.RunUntilParked();
            Assert.Equal((300, 200), (state.Document.Width, state.Document.Height));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
