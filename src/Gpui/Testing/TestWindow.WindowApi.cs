namespace Gpui.Testing;

// Window-level platform calls on the test window (Rust's TestWindow): visibility, app id, background
// appearance, edited state and the rest are recorded so tests can assert on them.
public sealed partial class TestWindow
{
    /// <summary>The platform that opened the window.</summary>
    internal TestPlatform? Platform { get; init; }

    /// <summary>The GPUI window this platform window belongs to.</summary>
    public WindowId Id { get; init; }

    public WindowVisibility Visibility { get; private set; } = WindowVisibility.Visible;

    /// <summary>Changes the visibility and tells GPUI, as the platform would.</summary>
    public void SimulateVisibilityChange(WindowVisibility visibility)
    {
        Visibility = visibility;
        Callbacks.VisibilityChange?.Invoke(visibility);
    }

    /// <summary>
    /// The user asks to close the window (the title bar button, Alt+F4): as the platforms do, GPUI is asked whether it
    /// may close (<see cref="Window.OnWindowShouldClose"/>) and the window closes only if so. Returns whether it closed.
    /// </summary>
    /// <summary>Asks GPUI's close handler whether the window may close, without closing it (Rust's <c>simulate_should_close</c>).</summary>
    public bool SimulateShouldClose() => Callbacks.ShouldClose?.Invoke() ?? false;

    public bool SimulateCloseRequest()
    {
        if (!(Callbacks.ShouldClose?.Invoke() ?? true))
        {
            return false;
        }
        Callbacks.Close?.Invoke();
        return true;
    }

    private readonly Queue<(string Message, string? Detail, TaskCompletionSource<int> Answer)> _nativePrompts = new();

    /// <summary>
    /// Whether the window shows prompts as native dialogs (Rust's test window always does; here off by default, so
    /// GPUI draws them in the window). Answer them with <see cref="SimulatePromptAnswer"/>.
    /// </summary>
    public bool NativePrompts { get; set; }

    /// <summary>Whether a native prompt is waiting for an answer (Rust's <c>has_pending_prompt</c>).</summary>
    public bool HasPendingPrompt => _nativePrompts.Count > 0;

    /// <summary>The message of the oldest unanswered native prompt.</summary>
    public string? PendingPromptMessage => _nativePrompts.TryPeek(out var prompt) ? prompt.Message : null;

    public Task<int>? Prompt(PromptLevel level, string message, string? detail, IReadOnlyList<PromptButton> answers)
    {
        if (!NativePrompts)
        {
            return null;
        }
        var answer = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        _nativePrompts.Enqueue((message, detail, answer));
        return answer.Task;
    }

    /// <summary>Answers the oldest native prompt with the answer at <paramref name="index"/> (Rust's <c>simulate_prompt_answer</c>).</summary>
    public void SimulatePromptAnswer(int index)
    {
        if (!_nativePrompts.TryDequeue(out var prompt))
        {
            throw new InvalidOperationException("No native prompt is pending.");
        }
        prompt.Answer.SetResult(index);
    }

    /// <summary>Tells GPUI the window moved to another display, as the platform would.</summary>
    public void SimulateDisplayChange() => Callbacks.DisplayChanged?.Invoke();

    public WindowBackgroundAppearance BackgroundAppearance { get; private set; } = options.Options.WindowBackground;

    public void SetBackgroundAppearance(WindowBackgroundAppearance appearance) => BackgroundAppearance = appearance;

    public string? AppId { get; private set; } = options.Options.AppId;

    public void SetAppId(string appId) => AppId = appId;

    public bool Edited { get; private set; }

    public void SetEdited(bool edited) => Edited = edited;

    /// <summary>The last <see cref="SetNativeTitlebarVisibility"/> value (true until changed).</summary>
    public bool NativeTitlebarVisible { get; private set; } = true;

    public void SetNativeTitlebarVisibility(bool visible) => NativeTitlebarVisible = visible;

    /// <summary>The traffic light position: <see cref="TitlebarOptions.TrafficLightPosition"/> until <see cref="SetTrafficLightPosition"/>.</summary>
    public Point<Pixels>? TrafficLightPosition { get; private set; } = options.Options.Titlebar?.TrafficLightPosition;

    public void SetTrafficLightPosition(Point<Pixels> position) => TrafficLightPosition = position;

    public int CharacterPalettesShown { get; private set; }

    public void ShowCharacterPalette() => CharacterPalettesShown++;

    /// <summary>The insets the test set (zero by default, as on desktops).</summary>
    public WindowInsets Insets { get; set; }

    /// <summary>
    /// Renders scenes for <see cref="Window.RenderToImage"/> (Rust's test window <c>HeadlessRenderer</c>), e.g. the
    /// software renderer; set <see cref="SpriteAtlas"/> to its atlas too.
    /// </summary>
    public Func<Scene, Size<DevicePixels>, BgraImage>? HeadlessRenderer { get; set; }

    public BgraImage RenderToImage(Scene scene) =>
        HeadlessRenderer is { } renderer
            ? renderer(scene, new Size<DevicePixels>((int)MathF.Round(Bounds.Size.Width.Value * ScaleFactor), (int)MathF.Round(Bounds.Size.Height.Value * ScaleFactor)))
            : throw new NotSupportedException("render_to_image not available: no HeadlessRenderer configured");

    /// <summary>Whether the window reports subpixel text support (off by default, as Rust's test window).</summary>
    public bool IsSubpixelRenderingSupported { get; set; }

    /// <summary>Tells GPUI the desktop's text antialiasing changed, as the Linux platforms do after the portal reports it.</summary>
    public void SimulateTextRenderingChange() => Callbacks.TextRenderingChanged?.Invoke();

    /// <summary>Whether the window offers native drags (off by default, like platforms that can't).</summary>
    public bool CanStartExternalDrag { get; set; }

    /// <summary>The payloads of the native drags GPUI started.</summary>
    public List<ExternalDragPayload> ExternalDrags { get; } = [];

    public bool StartExternalDrag(ExternalDragPayload payload)
    {
        ExternalDrags.Add(payload);
        return CanStartExternalDrag;
    }
}
