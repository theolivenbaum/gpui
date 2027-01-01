namespace Gpui;

public sealed partial class Window
{
    private MouseDownEvent? _pendingMouseDown;
    private FocusId? _focusedId;

    public FocusId? FocusedId => _focusedId;

    /// <summary>The focused handle, if any (GPUI's <c>window.focused()</c>).</summary>
    public FocusHandle? FocusedHandle => _focusedHandle is { } weak && weak.TryGetTarget(out FocusHandle? handle) ? handle : null;

    // Weak, like GPUI's ref-counted focus handles: once no one holds the handle, the window blurs.
    private WeakReference<FocusHandle>? _focusedHandle;

    private void HookPlatformCallbacks()
    {
        PlatformWindowCallbacks callbacks = PlatformWindow.Callbacks;
        callbacks.RequestFrame = options =>
        {
            if (_disposed)
            {
                return;
            }
            if (options.ForceRender)
            {
                // Bypass cached view reuse so stale atlas tiles aren't replayed after a device recovery (Rust's force_render).
                Refresh();
            }
            if (_dirty)
            {
                Draw();
            }
        };
        callbacks.Input = input => _app.Updating(() => DispatchEvent(input));
        callbacks.Resize = (size, scale) =>
        {
            ViewportSize = size;
            ScaleFactor = scale;
            Refresh();
            NotifyObservers(_boundsObservers);
        };
        callbacks.Moved = () => NotifyObservers(_boundsObservers);
        callbacks.ActiveStatusChange = active =>
        {
            IsActive = active;
            Capslock = PlatformWindow.Capslock;
            Refresh();
            NotifyObservers(_activationObservers);
        };
        callbacks.HoverStatusChange = _ => Invalidate();
        callbacks.ShouldClose = ShouldClose;
        callbacks.Close = () => _app.Updating(() => _app.RemoveWindow(Id));
        callbacks.AppearanceChanged = () =>
        {
            Refresh();
            NotifyObservers(_appearanceObservers);
        };
        callbacks.TextRenderingChanged = Refresh;
        callbacks.HitTestWindowControl = () => WindowControlAreaAt(PlatformWindow.MousePosition);
        HookWindowServiceCallbacks();
    }

    /// <summary>
    /// Stops the current event from reaching further listeners: those below (mouse) or higher in the tree (keys,
    /// actions). The same as <see cref="App.StopPropagation"/> (Rust's <c>cx.stop_propagation()</c>).
    /// </summary>
    public void StopPropagation() => _app.StopPropagation();

    /// <summary>
    /// Lets the action being handled go on to the next handler (Rust's <c>cx.propagate()</c>); bubble-phase action
    /// handlers stop propagation otherwise. The same as <see cref="App.Propagate"/>.
    /// </summary>
    public void Propagate() => _app.Propagate();

    private bool _defaultPrevented;

    /// <summary>
    /// Marks the current event's default action as handled, e.g. stops focusable ancestors from
    /// taking focus on this mouse down (GPUI's <c>prevent_default</c>).
    /// </summary>
    public void PreventDefault() => _defaultPrevented = true;

    /// <summary>Whether a listener called <see cref="PreventDefault"/> for the current event.</summary>
    public bool DefaultPrevented => _defaultPrevented;

    /// <summary>Feeds an input event to the window, as the platform does. Public for tests and simulators.</summary>
    public DispatchEventResult DispatchEvent(PlatformInput input)
    {
        WindowProfiler profiler = Profiler;
        ulong invalidationsBefore = _invalidations;
        profiler.BeginInput(input.GetType().Name);
        try
        {
            return DispatchEventCore(input);
        }
        finally
        {
            profiler.EndInput(_invalidations != invalidationsBefore);
        }
    }

    private DispatchEventResult DispatchEventCore(PlatformInput input)
    {
        _app.Propagate();
        _defaultPrevented = false;
        // Track input modality for focus-visible styling and hover suppression (GPUI's `last_input_modality`):
        // hover is suppressed during keyboard modality so keyboard navigation doesn't show hover highlights on the
        // item under a resting pointer.
        InputModality oldModality = _lastInputModality;
        _lastInputModality = input switch
        {
            KeyDownEvent => InputModality.Keyboard,
            // A key pressed or repeating while a mouse button is down must not make the release find nothing
            // hovered, which would drop the click.
            MouseMoveEvent or MouseDownEvent or MouseUpEvent => InputModality.Mouse,
            // Files dragged in from another application arrive as these events instead of mouse events, so
            // without this a drop after a key press would find nothing hovered.
            FileDropEvent { Phase: FileDropPhase.Entered or FileDropPhase.Pending or FileDropPhase.Submit } => InputModality.Mouse,
            TouchEvent => InputModality.Touch,
            _ => _lastInputModality,
        };
        if (_lastInputModality != oldModality)
        {
            Refresh();
        }
        // Port-only KeepFocusedInputVisible: keys and taps may move the caret (scrolls and moves don't).
        if (input is KeyDownEvent or MouseDownEvent or MouseUpEvent or TouchEvent { Phase: TouchPhase.Started or TouchPhase.Ended })
        {
            NoteTextInputActivity();
        }
        switch (input)
        {
            case TouchEvent touch:
                DispatchTouchEvent(touch);
                break;
            case LongPressEvent longPress:
                // Gestures a platform recognizes itself: hit-tested at their position, without changing the modifiers.
                MousePosition = longPress.Position;
                if (longPress.Phase == TouchPhase.Started)
                {
                    _longPressCapture = null;
                }
                DispatchMouseEvent(longPress);
                if ((longPress.Phase == TouchPhase.Started && !_defaultPrevented) || longPress.Phase is TouchPhase.Ended or TouchPhase.Cancelled)
                {
                    _longPressCapture = null;
                }
                break;
            case TouchDragEvent or BackGestureEvent:
                MousePosition = ((MouseEvent)input).Position;
                DispatchMouseEvent(input);
                break;
            case MousePressureEvent pressure:
                // As in Rust, pressure changes don't move the mouse or change the modifiers.
                DispatchMouseEvent(pressure);
                break;
            case MouseEvent mouse:
                MousePosition = mouse.Position;
                Modifiers = mouse.Modifiers;
                DispatchMouseEvent(mouse);
                if (mouse is MouseMoveEvent move)
                {
                    // After the listeners: the last chance for drag listeners to see the pointer leave.
                    PromoteExternalDragToPlatform(move);
                }
                break;
            case FileDropEvent drop:
                DispatchFileDrop(drop);
                break;
            case KeyDownEvent keyDown:
                Modifiers = keyDown.Keystroke.Modifiers;
                _keystrokeAction = null;
                if (keyDown.Keystroke.KeyChar is not null && _app.CursorHideMode != CursorHideMode.Never)
                {
                    _app.PlatformCore.HideCursorUntilMouseMoves();
                }
                // Interceptors run first; stopping propagation there skips bindings, listeners and typing, and
                // the keystroke isn't observed (Rust's dispatch_keystroke_interceptors).
                _app.DispatchKeystrokeInterceptors(keyDown.Keystroke, this);
                if (!_app.IsPropagating)
                {
                    break;
                }
                DispatchKeyEvent(keyDown);
                _app.DispatchKeystrokeObservers(new KeystrokeEvent(keyDown.Keystroke, _keystrokeAction), this);
                break;
            case KeyUpEvent keyUp:
                Modifiers = keyUp.Keystroke.Modifiers;
                DispatchKeyEvent(keyUp);
                break;
            case ModifiersChangedEvent changed:
                Modifiers = changed.Modifiers;
                Capslock = changed.Capslock;
                DispatchKeyEvent(changed);
                break;
            default:
                break;
        }
        return new DispatchEventResult(_app.IsPropagating, _defaultPrevented);
    }

    /// <summary>
    /// Native drags (Rust's translation of <c>FileDropEvent</c>s): entering makes the files the active drag
    /// (<see cref="ExternalPaths"/>, or the app's own drag coming back from the platform), motion and the drop act as a
    /// left-button mouse move and release, so drop listeners see them like an in-app drag, and leaving or the end of the
    /// native session clears it. Unlike Rust, the <see cref="FileDropEvent"/> itself is then dispatched in every phase too,
    /// for listeners that want the raw phases.
    /// </summary>
    private void DispatchFileDrop(FileDropEvent drop)
    {
        // Rust's Exited and Ended carry no position; the platforms send the last one, so hover stays where the drag was.
        MousePosition = drop.Position;
        switch (drop.Phase)
        {
            case FileDropPhase.Entered:
                _app.EnterPlatformFileDrag(Id, drop.Position, drop.Paths);
                DispatchMouseEvent(new MouseMoveEvent(drop.Position, MouseButton.Left, Modifiers.None));
                break;
            case FileDropPhase.Pending:
                DispatchMouseEvent(new MouseMoveEvent(drop.Position, MouseButton.Left, Modifiers.None));
                break;
            case FileDropPhase.Submit:
                _app.Activate(true);
                DispatchMouseEvent(new MouseUpEvent(MouseButton.Left, drop.Position, Modifiers.None, 1));
                break;
            case FileDropPhase.Exited:
                _app.ExitPlatformFileDrag(Id);
                Refresh();
                break;
            case FileDropPhase.Ended:
                _app.EndPlatformDrag(Id);
                Refresh();
                break;
        }
        DispatchMouseEvent(drop);
    }

    /// <summary>A left-button drag that leaves the window is offered to the platform (Rust's <c>promote_external_drag_to_platform</c>).</summary>
    private void PromoteExternalDragToPlatform(MouseMoveEvent move)
    {
        if (move.PressedButton != MouseButton.Left || new Bounds<Pixels>(default, ViewportSize).Contains(move.Position) || !PlatformWindow.CanStartExternalDrag)
        {
            return;
        }
        _app.PromoteActiveDrag(this);
    }

    private readonly HitTest _previousHitTest = new();
    private MouseListener[] _listenerSnapshot = [];

    private void DispatchMouseEvent(PlatformInput input)
    {
        _previousHitTest.CopyFrom(_renderedFrame.HitTest);
        _renderedFrame.ComputeHitTest(MousePosition, TouchHoveredElements);
        // While the inspector picks, it gets the mouse and the app's handlers are skipped (as in GPUI).
        if (HandleInspectorMouseEvent(input))
        {
            return;
        }
        if (!_previousHitTest.SameAs(_renderedFrame.HitTest))
        {
            // Hover changed: the views owning hitboxes that were entered or left render again.
            MarkHoverChangedViews(_previousHitTest, _renderedFrame.HitTest);
            Invalidate();
            UpdateCursorStyle();
        }

        if (input is MouseDownEvent down)
        {
            _pendingMouseDown = down;
        }

        // Listeners may register more listeners (by drawing); dispatch to the ones present now.
        List<MouseListener> listeners = _renderedFrame.MouseListeners;
        int count = listeners.Count;
        MouseListener[] snapshot = _listenerSnapshot.Length >= count ? _listenerSnapshot : (_listenerSnapshot = new MouseListener[Math.Max(count, _listenerSnapshot.Length * 2)]);
        listeners.CopyTo(snapshot);
        try
        {
            Type type = input.GetType();
            for (int i = 0; i < count && _app.IsPropagating; i++)
            {
                MouseListener listener = snapshot[i];
                if (listener.EventType.IsAssignableFrom(type))
                {
                    listener.Handler(input, DispatchPhase.Capture, this, _app);
                }
            }
            for (int i = count - 1; i >= 0 && _app.IsPropagating; i--)
            {
                MouseListener listener = snapshot[i];
                if (listener.EventType.IsAssignableFrom(type))
                {
                    listener.Handler(input, DispatchPhase.Bubble, this, _app);
                }
            }
        }
        finally
        {
            Array.Clear(snapshot, 0, count);
        }

        if (input is MouseUpEvent)
        {
            _pendingMouseDown = null;
            FinishMouseDrag();
            // A mouse up ends pointer capture (Rust's auto-release in dispatch_mouse_event).
            _capturedHitbox = null;
        }
        else if (input is MouseMoveEvent && _app.HasActiveDrag)
        {
            // The preview follows the cursor.
            Refresh();
        }
        // After the listeners, so a drag they start shows its cursor in this event (Rust's reset_cursor_style).
        if (_app.ActiveDragCursorStyle is not null)
        {
            UpdateCursorStyle();
        }
    }

    /// <summary>The mouse-down that started the current press, for click detection.</summary>
    internal MouseDownEvent? PendingMouseDown => _pendingMouseDown;

    // ---- Focus -----------------------------------------------------------------------------

    public void Focus(FocusHandle handle)
    {
        if (_focusedId == handle.Id)
        {
            return;
        }
        EndCompositionBeforeFocusingNativeView(handle.Id);
        _focusedId = handle.Id;
        _focusedHandle = new WeakReference<FocusHandle>(handle);
        FocusGeneration++;
        ResolveFocusPath(_renderedFrame);
        SyncNativeViewFocus();
        Refresh();
    }

    /// <summary>Incremented whenever focus moves (Rust's <c>focus_generation</c>), so a key press can tell focus didn't change.</summary>
    internal ulong FocusGeneration { get; private set; }

    public void Blur()
    {
        FocusGeneration++;
        _focusedId = null;
        _focusedHandle = null;
        _renderedFrame.FocusPath.Clear();
        SyncNativeViewFocus();
        Refresh();
    }

    /// <summary>Blurs the window if its focused handle was garbage collected (GPUI's <c>release_dropped_focus_handles</c>).</summary>
    internal void BlurIfFocusReleased()
    {
        if (_focusedHandle is { } weak && !weak.TryGetTarget(out _))
        {
            Blur();
        }
    }

    internal bool FocusPathContains(FocusId id) => CurrentFrameForQueries.FocusPath.Contains(id);

    private void ResolveFocusPath(Frame frame)
    {
        frame.FocusPath.Clear();
        if (_focusedId is not { } focused || !frame.FocusableNodes.TryGetValue(focused, out int node))
        {
            return;
        }
        while (node >= 0)
        {
            if (frame.DispatchNodes[node].FocusId is { } id)
            {
                frame.FocusPath.Add(id);
            }
            node = frame.DispatchNodes[node].Parent;
        }
    }

    // ---- Dispatch tree (built during paint) ------------------------------------------------

    /// <summary>Starts a dispatch node for an element with a key context, focus or key listeners.</summary>
    public void PushDispatchNode(KeyContext? context, FocusHandle? focus)
    {
        Frame frame = _nextFrame;
        DispatchNode node = frame.RentNode();
        node.Parent = frame.DispatchStack.Count > 0 ? frame.DispatchStack[^1] : -1;
        node.Context = context;
        node.FocusId = focus?.Id;
        int index = frame.DispatchNodes.Count;
        frame.DispatchNodes.Add(node);
        frame.DispatchStack.Add(index);
        if (focus is not null)
        {
            frame.FocusableNodes[focus.Id] = index;
        }
    }

    public void PopDispatchNode() => _nextFrame.DispatchStack.RemoveAt(_nextFrame.DispatchStack.Count - 1);

    private DispatchNode CurrentDispatchNode()
    {
        Frame frame = _nextFrame;
        if (frame.DispatchStack.Count == 0)
        {
            PushDispatchNode(null, null);
        }
        return frame.DispatchNodes[frame.DispatchStack[^1]];
    }

    /// <summary>Registers a key event listener on the current dispatch node.</summary>
    public void OnKeyEvent<TEvent>(Action<TEvent, DispatchPhase, Window, App> handler) where TEvent : PlatformInput
    {
        DispatchNode node = CurrentDispatchNode();
        (node.KeyListeners ??= []).Add((e, phase, w, cx) =>
        {
            if (e is TEvent typed)
            {
                handler(typed, phase, w, cx);
            }
        });
    }

    /// <summary>
    /// Registers a bubble-phase action handler on the current dispatch node (Rust's <c>Interactivity::on_action</c>).
    /// It stops the action from going further up the tree unless it calls <see cref="Propagate"/>.
    /// </summary>
    public void OnAction<TAction>(Action<TAction, Window, App> handler) where TAction : IAction
    {
        OnAction(typeof(TAction), (action, phase, w, cx) =>
        {
            if (phase == DispatchPhase.Bubble)
            {
                handler((TAction)action, w, cx);
            }
        });
    }

    /// <summary>
    /// Registers a capture-phase action handler on the current dispatch node (Rust's
    /// <c>Interactivity::capture_action</c>): it runs root first, before any bubble handler, and the action goes on
    /// unless it calls <see cref="StopPropagation"/>.
    /// </summary>
    public void CaptureAction<TAction>(Action<TAction, Window, App> handler) where TAction : IAction
    {
        OnAction(typeof(TAction), (action, phase, w, cx) =>
        {
            if (phase == DispatchPhase.Capture)
            {
                handler((TAction)action, w, cx);
            }
            else
            {
                cx.Propagate();
            }
        });
    }

    /// <summary>
    /// Registers a listener for actions of <paramref name="actionType"/> on the current dispatch node for both phases
    /// (Rust's <c>Window::on_action</c>). Propagation stops before each bubble-phase call; the listener calls
    /// <see cref="Propagate"/> to let the action go on.
    /// </summary>
    public void OnAction(Type actionType, Action<IAction, DispatchPhase, Window, App> listener)
    {
        DispatchNode node = CurrentDispatchNode();
        (node.ActionListeners ??= []).Add((actionType, listener));
    }

    private List<int> DispatchPath()
    {
        Frame frame = _renderedFrame;
        var path = new List<int>();
        int node = -1;
        if (_focusedId is { } focused && frame.FocusableNodes.TryGetValue(focused, out int focusedNode))
        {
            node = focusedNode;
        }
        else if (frame.DispatchNodes.Count > 0)
        {
            node = 0;
        }
        while (node >= 0)
        {
            path.Add(node);
            node = frame.DispatchNodes[node].Parent;
        }
        path.Reverse();
        return path;
    }

    private readonly List<Keystroke> _pendingKeystrokes = [];
    private int _pendingGeneration;

    /// <summary>How long a partial multi-keystroke binding waits for its next keystroke.</summary>
    public static TimeSpan PendingKeystrokeTimeout { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Keystrokes typed so far toward a multi-keystroke binding.</summary>
    public IReadOnlyList<Keystroke> PendingKeystrokes => _pendingKeystrokes;

    /// <summary>The key contexts along the focus path, root first, starting with the window's defaults.</summary>
    public List<KeyContext> ContextStack()
    {
        List<int> path = DispatchPath();
        var contexts = new List<KeyContext>(path.Count + 1) { s_defaultContext };
        foreach (int index in path)
        {
            if (_renderedFrame.DispatchNodes[index].Context is { } context)
            {
                contexts.Add(context);
            }
        }
        return contexts;
    }

    private static readonly KeyContext s_defaultContext = KeyContext.Parse(
        OperatingSystem.IsMacOS() ? "os=macos" : OperatingSystem.IsWindows() ? "os=windows" : "os=linux");

    private void DispatchKeyEvent(PlatformInput input)
    {
        Frame frame = _renderedFrame;
        List<int> path = DispatchPath();

        // Capture phase: root to focus.
        foreach (int index in path)
        {
            if (frame.DispatchNodes[index].KeyListeners is { } listeners)
            {
                foreach (var listener in listeners.ToArray())
                {
                    listener(input, DispatchPhase.Capture, this, _app);
                    if (!_app.IsPropagating)
                    {
                        return;
                    }
                }
            }
        }

        // Key bindings, including multi-keystroke sequences.
        if (input is KeyDownEvent keyDown && MatchKeyBindings(keyDown.Keystroke, path))
        {
            return;
        }

        // Bubble phase: focus to root.
        for (int i = path.Count - 1; i >= 0; i--)
        {
            if (frame.DispatchNodes[path[i]].KeyListeners is { } listeners)
            {
                foreach (var listener in listeners.ToArray())
                {
                    listener(input, DispatchPhase.Bubble, this, _app);
                    if (!_app.IsPropagating)
                    {
                        return;
                    }
                }
            }
        }

        if (input is KeyDownEvent typed)
        {
            DispatchTextInput(typed.Keystroke);
        }
    }

    /// <summary>Returns true if the keystroke was consumed by a binding (or is pending).</summary>
    private bool MatchKeyBindings(Keystroke keystroke, List<int> path)
    {
        List<KeyContext> contexts = ContextStack();
        _pendingKeystrokes.Add(keystroke);
        KeymapMatch match = _app.Keymap.BindingsForInput(_pendingKeystrokes, contexts);
        if (match.Bindings.Count == 0 && match.Pending)
        {
            int generation = ++_pendingGeneration;
            _app.ForegroundExecutorCore.Spawn(async () =>
            {
                await _app.ForegroundExecutorCore.Timer(PendingKeystrokeTimeout);
                if (generation == _pendingGeneration && _pendingKeystrokes.Count > 0 && !_disposed)
                {
                    _app.Updating(FlushPendingKeystrokes);
                }
            });
            return true;
        }
        if (match.Bindings.Count > 0)
        {
            _pendingKeystrokes.Clear();
            _pendingGeneration++;
            foreach (KeyBinding binding in match.Bindings)
            {
                if (binding.Action is { } action && DispatchAction(action, path))
                {
                    _keystrokeAction = action;
                    if (_app.CursorHideMode == CursorHideMode.OnTypingAndAction)
                    {
                        _app.PlatformCore.HideCursorUntilMouseMoves();
                    }
                    return true;
                }
            }
            return false;
        }
        if (_pendingKeystrokes.Count > 1)
        {
            // The sequence broke: replay the earlier keystrokes as input, then retry this one alone.
            _pendingKeystrokes.RemoveAt(_pendingKeystrokes.Count - 1);
            FlushPendingKeystrokes();
            return MatchKeyBindings(keystroke, path);
        }
        _pendingKeystrokes.Clear();
        return false;
    }

    /// <summary>
    /// Registers the focused element's text input handler during paint. Only the handler of the
    /// element whose <paramref name="focus"/> is focused takes effect.
    /// </summary>
    public void HandleInput(FocusHandle focus, IInputHandler handler)
    {
        if (focus.IsFocused(this))
        {
            _nextFrame.InputHandlers.Add(handler);
            if (_revealTracking)
            {
                RecordRevealInput(handler);
            }
        }
    }

    /// <summary>The text input handler from the last frame, if a text field is focused.</summary>
    public IInputHandler? InputHandler => _renderedFrame.InputHandler;

    private IInputHandler? _platformInputHandler;

    /// <summary>Tells the platform which handler receives IME text after each frame.</summary>
    internal void SyncPlatformInputHandler()
    {
        IInputHandler? handler = _renderedFrame.InputHandler;
        if (!ReferenceEquals(handler, _platformInputHandler))
        {
            _platformInputHandler = handler;
            PlatformWindow.SetInputHandler(handler is null ? null : new PlatformInputHandlerAdapter(this, handler, _focusedId));
        }
        SyncTextInputState(handler);
    }

    /// <summary>
    /// Inserts a typed character into the focused text input when no binding or listener
    /// consumed the keystroke. Control/command chords never type text.
    /// </summary>
    private void DispatchTextInput(Keystroke keystroke)
    {
        if (keystroke.KeyChar is not { Length: > 0 } text || _renderedFrame.InputHandler is not { } handler)
        {
            return;
        }
        Modifiers blocking = OperatingSystem.IsMacOS() ? Modifiers.Control | Modifiers.Platform : Modifiers.Control | Modifiers.Platform | Modifiers.Alt;
        if ((keystroke.Modifiers & blocking) != 0 && !(keystroke.Modifiers.Has(Modifiers.Control | Modifiers.Alt) && !OperatingSystem.IsMacOS()))
        {
            return; // AltGr arrives as ctrl+alt on Windows and still types.
        }
        handler.ReplaceTextInRange(null, text, this, _app);
        // The text was typed: report the key as handled so backends that type unhandled keys
        // themselves (X11's handle_input, as in Rust) don't insert it a second time.
        _app.StopPropagation();
    }

    /// <summary>Drops a half-typed key sequence (e.g. when a menu opens).</summary>
    public void ClearPendingKeystrokes()
    {
        _pendingKeystrokes.Clear();
        _pendingGeneration++;
    }

    private void FlushPendingKeystrokes()
    {
        Keystroke[] pending = [.. _pendingKeystrokes];
        _pendingKeystrokes.Clear();
        _pendingGeneration++;
        foreach (Keystroke keystroke in pending)
        {
            DispatchTextInput(keystroke);
        }
    }

    /// <summary>Whether dispatching <paramref name="action"/> now would reach a handler (focused path or app-level).</summary>
    public bool IsActionAvailable(IAction action)
    {
        Type type = action.GetType();
        Frame frame = _renderedFrame;
        foreach (int index in DispatchPath())
        {
            if (frame.DispatchNodes[index].ActionListeners is { } listeners)
            {
                foreach (var (actionType, _) in listeners)
                {
                    if (actionType == type)
                    {
                        return true;
                    }
                }
            }
        }
        return _app.HasGlobalActionListener(type);
    }

    /// <summary>The binding to show for <paramref name="action"/> given the current focus.</summary>
    public KeyBinding? HighestPrecedenceBindingForAction(IAction action) =>
        _app.Keymap.HighestPrecedenceBindingFor(action, ContextStack());

    /// <summary>
    /// Dispatches <paramref name="action"/> on the element that rendered <paramref name="focus"/> in the last
    /// frame, whether or not it is focused; does nothing if it wasn't rendered (GPUI's
    /// <c>FocusHandle::dispatch_action</c>).
    /// </summary>
    internal bool DispatchActionOn(FocusId focus, IAction action)
    {
        Frame frame = _renderedFrame;
        if (!frame.FocusableNodes.TryGetValue(focus, out int node))
        {
            return false;
        }
        var path = new List<int>();
        while (node >= 0)
        {
            path.Add(node);
            node = frame.DispatchNodes[node].Parent;
        }
        path.Reverse();
        return DispatchActionPreservingPropagation(action, path);
    }

    /// <summary>
    /// Dispatches an action through the focused element's path, then to app-level handlers (Rust's
    /// <c>dispatch_action_on_node</c>). Returns true if a handler stopped propagation, i.e. took the action.
    /// </summary>
    /// <remarks>
    /// Rust's <c>Window::dispatch_action</c> defers the dispatch to the end of the effect cycle; this one runs now,
    /// so the propagation state of an event being dispatched around it is saved and restored.
    /// </remarks>
    public bool DispatchAction(IAction action) => DispatchActionPreservingPropagation(action, DispatchPath());

    private bool DispatchActionPreservingPropagation(IAction action, List<int> path)
    {
        bool outer = _app.IsPropagating;
        try
        {
            return DispatchAction(action, path);
        }
        finally
        {
            _app.SetPropagating(outer);
        }
    }

    /// <summary>Returns true if some handler stopped propagation (took the action).</summary>
    private bool DispatchAction(IAction action, List<int> path)
    {
        WindowProfiler profiler = Profiler;
        profiler.BeginActionHandler(action.GetType().Name);
        try
        {
            DispatchActionCore(action, path);
            return !_app.IsPropagating;
        }
        finally
        {
            profiler.EndActionHandler();
        }
    }

    // Rust's dispatch_action_on_node: global capture (no API registers global capture listeners, so it's empty),
    // element capture root to focus, element bubble focus to root, global bubble. Each phase stops at the first
    // listener that leaves propagation stopped.
    private void DispatchActionCore(IAction action, List<int> path)
    {
        _app.Propagate();
        Frame frame = _renderedFrame;
        Type type = action.GetType();
        for (int i = 0; i < path.Count && _app.IsPropagating; i++)
        {
            DispatchActionPhase(frame.DispatchNodes[path[i]], action, type, DispatchPhase.Capture);
        }
        for (int i = path.Count - 1; i >= 0 && _app.IsPropagating; i--)
        {
            DispatchActionPhase(frame.DispatchNodes[path[i]], action, type, DispatchPhase.Bubble);
        }
        if (_app.IsPropagating)
        {
            _app.DispatchGlobalActionBubble(action, this);
        }
    }

    private void DispatchActionPhase(DispatchNode node, IAction action, Type type, DispatchPhase phase)
    {
        if (node.ActionListeners is not { } listeners)
        {
            return;
        }
        foreach (var (actionType, listener) in listeners.ToArray())
        {
            if (actionType != type)
            {
                continue;
            }
            // Rust's invoke_action_handler: a bubble-phase handler consumes the action unless it calls Propagate.
            if (phase == DispatchPhase.Bubble)
            {
                _app.StopPropagation();
            }
            listener(action, phase, this, _app);
            if (!_app.IsPropagating)
            {
                return;
            }
        }
    }
}
