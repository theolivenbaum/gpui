namespace Gpui;

/// <summary>How serious a prompt is; platforms pick an icon from it.</summary>
public enum PromptLevel : byte
{
    Info,
    Warning,
    Critical,
}

public enum PromptButtonKind : byte
{
    /// <summary>The default action (Enter).</summary>
    Ok,

    /// <summary>Dismisses the prompt (Escape).</summary>
    Cancel,

    Other,
}

/// <summary>A prompt answer. Strings convert to <see cref="PromptButtonKind.Other"/> buttons.</summary>
public readonly record struct PromptButton(PromptButtonKind Kind, string Label)
{
    public static PromptButton Ok(string label = "Ok") => new(PromptButtonKind.Ok, label);

    public static PromptButton Cancel(string label = "Cancel") => new(PromptButtonKind.Cancel, label);

    public static implicit operator PromptButton(string label) => new(PromptButtonKind.Other, label);
}

/// <summary>Emitted by a prompt view when an answer is chosen: the answer's index.</summary>
public readonly record struct PromptResponse(int Index);

/// <summary>A view that can be rendered as an in-window prompt.</summary>
public interface IPrompt<TSelf> : IRender<TSelf>, IEventEmitter<PromptResponse> where TSelf : class, IPrompt<TSelf>
{
    FocusHandle FocusHandle { get; }
}

/// <summary>Completes the <see cref="Window.Prompt"/> task once the prompt view answers.</summary>
public sealed class PromptHandle
{
    private readonly TaskCompletionSource<int> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task<int> Task => _answer.Task;

    /// <summary>Shows <paramref name="view"/> as the window's prompt, focusing it until it answers.</summary>
    public RenderablePromptHandle WithView<TView>(Entity<TView> view, Window window, App cx) where TView : class, IPrompt<TView>
    {
        FocusHandle? previousFocus = window.FocusedHandle;
        cx.Subscribe<TView, PromptResponse>(view, (_, response, app) =>
        {
            if (_answer.TrySetResult(response.Index))
            {
                window.ClearPrompt();
                if (previousFocus is not null)
                {
                    window.Focus(previousFocus);
                }
            }
        }).Detach();
        window.Focus(view.Read(cx).FocusHandle);
        return new RenderablePromptHandle(AnyView.From(view));
    }
}

/// <summary>A prompt view ready to be drawn above the window's contents.</summary>
public sealed class RenderablePromptHandle(AnyView view)
{
    public AnyView View { get; } = view;
}

/// <summary>Builds in-window prompts; set with <see cref="PromptExtensions.SetPromptBuilder"/>.</summary>
public delegate RenderablePromptHandle PromptBuilder(PromptLevel level, string message, string? detail, IReadOnlyList<PromptButton> answers, PromptHandle handle, Window window, App cx);

internal sealed class PromptBuilderGlobal : IGlobal
{
    public PromptBuilder? Custom { get; set; }
}

public static class PromptExtensions
{
    /// <summary>
    /// Renders every prompt with <paramref name="builder"/> instead of the platform dialog.
    /// Pass <see cref="FallbackPromptRenderer.Build"/> to always use GPUI's in-window prompt.
    /// </summary>
    public static void SetPromptBuilder(this App cx, PromptBuilder? builder) => cx.DefaultGlobal<PromptBuilderGlobal>().Custom = builder;
}

/// <summary>GPUI's default in-window prompt, used when the platform has no dialog.</summary>
public sealed class FallbackPromptRenderer : IPrompt<FallbackPromptRenderer>
{
    private readonly string _message;
    private readonly string? _detail;
    private readonly IReadOnlyList<PromptButton> _actions;

    private FallbackPromptRenderer(string message, string? detail, IReadOnlyList<PromptButton> actions)
    {
        _message = message;
        _detail = detail;
        _actions = actions;
    }

    public FocusHandle FocusHandle { get; } = new();

    public static RenderablePromptHandle Build(PromptLevel level, string message, string? detail, IReadOnlyList<PromptButton> answers, PromptHandle handle, Window window, App cx)
    {
        Entity<FallbackPromptRenderer> view = cx.New(() => new FallbackPromptRenderer(message, detail, answers));
        return handle.WithView(view, window, cx);
    }

    public IIntoElement Render(Window window, Context<FallbackPromptRenderer> cx)
    {
        Div prompt = Elements.Div()
            .CursorDefault()
            .TrackFocus(FocusHandle)
            .W72()
            .Bg(Hsla.White)
            .RoundedLg()
            .OverflowHidden()
            .P3()
            .Child(Elements.Div().WFull().Flex().FlexRow().JustifyAround()
                .Child(Elements.Div().OverflowHidden().Child(_message)));
        if (_detail is { } detail)
        {
            prompt.Child(Elements.Div().WFull().Flex().FlexRow().JustifyAround().TextSm().Mb2().Child(Elements.Div().Child(detail)));
        }
        for (int i = 0; i < _actions.Count; i++)
        {
            int index = i;
            prompt.Child(Elements.Div()
                .Flex().FlexRow().JustifyAround()
                .Border1().BorderColor(Hsla.OpaqueGrey(0.2f, 0.5f))
                .Mt1().RoundedXs().CursorPointer().TextSm()
                .Child(_actions[i].Label)
                .WithId(index)
                .OnClick(cx.Listener<ClickEvent>((_, _, w, vcx) =>
                {
                    vcx.Emit(new PromptResponse(index));
                    w.StopPropagation();
                })));
        }
        return Elements.Div().SizeFull()
            .Child(Elements.Div().SizeFull().Bg(Hsla.OpaqueGrey(0.5f, 0.6f)).Absolute().Top0().Left0())
            .Child(Elements.Div().SizeFull().Absolute().Top0().Left0().Flex().FlexCol().JustifyAround()
                .Child(Elements.Div().WFull().Flex().FlexRow().JustifyAround().Child(prompt)));
    }
}

public sealed partial class Window
{
    private RenderablePromptHandle? _prompt;
    private Element? _promptElement;

    /// <summary>Whether a prompt rendered by GPUI is showing in this window (not a native dialog).</summary>
    public bool HasActivePrompt => _prompt is not null;

    /// <summary>
    /// Asks the user to pick one of <paramref name="answers"/>, with a native dialog where the platform has
    /// one and otherwise a prompt drawn in the window. Completes with the chosen answer's index.
    /// </summary>
    public Task<int> Prompt(PromptLevel level, string message, string? detail, IReadOnlyList<PromptButton> answers)
    {
        PromptBuilder? custom = _app.TryGlobal<PromptBuilderGlobal>()?.Custom;
        if (custom is null && PlatformWindow.Prompt(level, message, detail, answers) is { } native)
        {
            return native;
        }
        var handle = new PromptHandle();
        _prompt = (custom ?? FallbackPromptRenderer.Build)(level, message, detail, answers, handle, this, _app);
        Refresh();
        return handle.Task;
    }

    internal void ClearPrompt()
    {
        _prompt = null;
        Refresh();
    }

    /// <summary>Lays out the prompt over the whole window; returns false if there is none.</summary>
    private bool PrepaintPrompt()
    {
        _promptElement = null;
        if (_prompt is not { } prompt)
        {
            return false;
        }
        Element element = prompt.View.IntoElement();
        element.LayoutAsRoot(new SizeOf<AvailableSpace>(AvailableSpace.Definite(ViewportSize.Width), AvailableSpace.Definite(ViewportSize.Height)), this, _app);
        element.PrepaintAt(default, this, _app);
        _promptElement = element;
        return true;
    }

    private void PaintPrompt()
    {
        if (_promptElement is { } element)
        {
            Scene.PushLayer();
            element.PaintInternal(this, _app);
            Scene.PopLayer();
            _promptElement = null;
        }
    }
}
