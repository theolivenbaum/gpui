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
}
