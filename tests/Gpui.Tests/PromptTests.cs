namespace Gpui.Tests;

public class PromptTests
{
    private sealed class RootView : IRender<RootView>
    {
        public readonly FocusHandle Focus = new();
        public int Clicks;

        public IIntoElement Render(Window window, Context<RootView> cx) =>
            Div().SizeFull().TrackFocus(Focus).Child(Div().WithId("under").Size(Px(800)).OnClick((_, _, _) => Clicks++));
    }

    [Fact]
    public async Task FallbackPromptRendersAnswersAndCompletesWithTheClickedIndex()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RootView()));
        RootView root = cx.Update(app => window.RootView.Read(app));
        window.Window.Focus(root.Focus);

        Task<int> answer = cx.Update(_ => window.Window.Prompt(PromptLevel.Warning, "Discard changes?", "They will be lost.", [PromptButton.Ok("Discard"), PromptButton.Cancel()]));
        window.DrawIfDirty();
        Assert.True(window.Window.HasActivePrompt);
        Assert.False(root.Focus.IsFocused(window.Window));

        // The answer buttons are bordered quads, stacked under the message and detail.
        Quad[] buttons = [.. window.Scene.Quads.AsSpan().ToArray().Where(q => q.BorderWidths.Top.Value > 0).OrderBy(q => q.Bounds.Origin.Y.Value)];
        Assert.Equal(2, buttons.Length);
        Point<Pixels> center = new(buttons[1].Bounds.Origin.X.Value + 5, buttons[1].Bounds.Origin.Y.Value + 5);
        window.SimulateClick(center);

        Assert.True(answer.IsCompletedSuccessfully);
        Assert.Equal(1, await answer);
        Assert.False(window.Window.HasActivePrompt);
        Assert.True(root.Focus.IsFocused(window.Window));
        Assert.Equal(0, root.Clicks); // the overlay received the click, not the content under it
    }

    [Fact]
    public void CustomPromptBuilderReplacesTheFallback()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RootView()));
        string? seen = null;
        cx.Update(app => app.SetPromptBuilder((level, message, detail, answers, handle, w, a) =>
        {
            seen = $"{level}:{message}:{answers.Count}";
            return FallbackPromptRenderer.Build(level, message, detail, answers, handle, w, a);
        }));
        _ = cx.Update(_ => window.Window.Prompt(PromptLevel.Info, "Hi", null, ["A", "B", "C"]));
        Assert.Equal("Info:Hi:3", seen);
    }

    /// <summary>An app's own prompt, as the samples' themed sheet: its own look, answered by its buttons or the keyboard.</summary>
    private sealed class ThemedSheet(string message, IReadOnlyList<PromptButton> answers) : IPrompt<ThemedSheet>
    {
        public static readonly Hsla Accent = Rgb(0x3366cc);

        public FocusHandle FocusHandle { get; } = new();

        public IIntoElement Render(Window window, Context<ThemedSheet> cx)
        {
            Div buttons = Div().Flex().FlexRow().Gap2();
            for (int i = 0; i < answers.Count; i++)
            {
                int index = i;
                buttons.Child(Div().WithId(index).W(Px(60)).H(Px(20)).Bg(Accent).Child(answers[i].Label)
                    .OnClick(cx.Listener<ClickEvent>((_, _, w, vcx) => vcx.Emit(new PromptResponse(index)))));
            }
            return Div().SizeFull().Occlude().Flex().ItemsCenter().JustifyCenter()
                .Child(Div().TrackFocus(FocusHandle)
                    .OnKeyDown((e, _, _) =>
                    {
                        int answer = e.Keystroke.Key switch
                        {
                            "enter" => IndexOf(PromptButtonKind.Ok),
                            "escape" => IndexOf(PromptButtonKind.Cancel),
                            _ => -1,
                        };
                        if (answer >= 0)
                        {
                            cx.Emit(new PromptResponse(answer));
                        }
                    })
                    .P4().Bg(Rgb(0x202020)).Child(message).Child(buttons));
        }

        private int IndexOf(PromptButtonKind kind)
        {
            for (int i = 0; i < answers.Count; i++)
            {
                if (answers[i].Kind == kind)
                {
                    return i;
                }
            }
            return -1;
        }
    }

    [Fact]
    public async Task ACustomPromptViewReplacesTheFallbackAndAnswersFromTheKeyboard()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RootView()));
        RootView root = cx.Update(app => window.RootView.Read(app));
        window.Window.Focus(root.Focus);
        cx.Update(app => app.SetPromptBuilder((_, message, _, answers, handle, w, a) =>
            handle.WithView(a.New(() => new ThemedSheet(message, answers)), w, a)));

        Task<int> answer = cx.Update(_ => window.Window.Prompt(PromptLevel.Warning, "Save changes?", null, ["Save", PromptButton.Ok("Discard"), PromptButton.Cancel()]));
        window.DrawIfDirty();
        Assert.True(window.Window.HasActivePrompt);
        // The app's sheet is drawn, not the fallback (whose buttons are bordered).
        Assert.Equal(3, window.Scene.Quads.AsSpan().ToArray().Count(q => q.Background.AsSolid == ThemedSheet.Accent));
        Assert.DoesNotContain(window.Scene.Quads.AsSpan().ToArray(), q => q.BorderWidths.Top.Value > 0);
        Assert.False(root.Focus.IsFocused(window.Window));

        // Clicks don't reach the content under the sheet; Enter picks the Ok answer.
        window.SimulateClick(new Point<Pixels>(5, 5));
        Assert.Equal(0, root.Clicks);
        window.SimulateKeystrokes("enter");
        Assert.Equal(1, await answer);
        Assert.False(window.Window.HasActivePrompt);
        Assert.True(root.Focus.IsFocused(window.Window));

        // A second prompt, answered with Escape; then the builder is removed and the fallback is back.
        Task<int> second = cx.Update(_ => window.Window.Prompt(PromptLevel.Info, "Again?", null, ["Save", PromptButton.Ok("Discard"), PromptButton.Cancel()]));
        window.DrawIfDirty();
        window.SimulateKeystrokes("escape");
        Assert.Equal(2, await second);
        cx.Update(app => app.SetPromptBuilder(null));
        _ = cx.Update(_ => window.Window.Prompt(PromptLevel.Info, "Fallback", null, ["A"]));
        window.DrawIfDirty();
        Assert.Contains(window.Scene.Quads.AsSpan().ToArray(), q => q.BorderWidths.Top.Value > 0);
    }

    [Fact]
    public async Task ACustomPromptBuilderWinsOverNativeDialogs()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new RootView()));
        window.PlatformWindow.NativePrompts = true;
        Task<int> native = cx.Update(_ => window.Window.Prompt(PromptLevel.Info, "Native?", null, ["A", "B"]));
        Assert.True(window.PlatformWindow.HasPendingPrompt);
        Assert.False(window.Window.HasActivePrompt);
        window.PlatformWindow.SimulatePromptAnswer(1);
        Assert.Equal(1, await native);

        cx.Update(app => app.SetPromptBuilder((_, message, _, answers, handle, w, a) =>
            handle.WithView(a.New(() => new ThemedSheet(message, answers)), w, a)));
        _ = cx.Update(_ => window.Window.Prompt(PromptLevel.Info, "Themed?", null, ["A", "B"]));
        Assert.False(window.PlatformWindow.HasPendingPrompt);
        Assert.True(window.Window.HasActivePrompt);
    }
}
