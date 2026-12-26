namespace Gpui;

/// <summary>A user command that key bindings and menus can trigger. Declare as a record.</summary>
public interface IAction
{
    /// <summary>The name used in keymaps, e.g. <c>"editor::Copy"</c>. Defaults to the type name.</summary>
    string Name => GetType().Name;
}

/// <summary>
/// Binds a keystroke sequence (e.g. <c>"ctrl-k ctrl-c"</c>) to an action, optionally only where a
/// context predicate holds. A null action is GPUI's <c>NoAction</c>: it disables lower-precedence bindings.
/// </summary>
public sealed record KeyBinding(IReadOnlyList<Keystroke> Keystrokes, IAction? Action, KeyBindingContextPredicate? Context = null)
{
    public static KeyBinding Create(string keystrokes, IAction? action, string? context = null) =>
        new([.. keystrokes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Keystroke.Parse)], action,
            context is null ? null : KeyBindingContextPredicate.Parse(context));

    /// <summary>The first keystroke, for single-key bindings.</summary>
    public Keystroke Keystroke => Keystrokes[0];

    /// <summary>
    /// Null if <paramref name="typed"/> doesn't match; false if it matches completely; true if it's a
    /// prefix of this binding (more keystrokes needed).
    /// </summary>
    public bool? Match(IReadOnlyList<Keystroke> typed)
    {
        if (typed.Count > Keystrokes.Count)
        {
            return null;
        }
        for (int i = 0; i < typed.Count; i++)
        {
            if (!typed[i].Matches(Keystrokes[i]))
            {
                return null;
            }
        }
        return typed.Count < Keystrokes.Count;
    }
}

/// <summary>The outcome of matching typed keystrokes against the keymap.</summary>
public readonly record struct KeymapMatch(IReadOnlyList<KeyBinding> Bindings, bool Pending);

/// <summary>
/// The app's key bindings. Bindings whose context matches deeper in the focus path win; among
/// equal depths, later bindings win. A binding with a null action (NoAction) disables bindings
/// for the same keystrokes that it outranks.
/// </summary>
public sealed class Keymap
{
    private readonly List<KeyBinding> _bindings = [];

    public IReadOnlyList<KeyBinding> Bindings => _bindings;

    public int Version { get; private set; }

    public void Add(params ReadOnlySpan<KeyBinding> bindings)
    {
        _bindings.AddRange(bindings);
        Version++;
    }

    public void Clear()
    {
        _bindings.Clear();
        Version++;
    }

    /// <summary>Finds the bindings for a typed sequence, given the context stack from root to focus.</summary>
    public KeymapMatch BindingsForInput(IReadOnlyList<Keystroke> input, IReadOnlyList<KeyContext> contexts)
    {
        var matched = new List<(int Depth, int Index, KeyBinding Binding)>();
        bool pending = false;
        for (int i = _bindings.Count - 1; i >= 0; i--)
        {
            KeyBinding binding = _bindings[i];
            if (binding.Match(input) is not { } isPending)
            {
                continue;
            }
            int? depth = binding.Context is null ? 0 : binding.Context.DepthOf(contexts);
            if (depth is not { } d)
            {
                continue;
            }
            if (isPending)
            {
                pending |= binding.Action is not null;
            }
            else
            {
                matched.Add((d, i, binding));
            }
        }
        matched.Sort((a, b) => b.Depth != a.Depth ? b.Depth.CompareTo(a.Depth) : b.Index.CompareTo(a.Index));
        var result = new List<KeyBinding>(matched.Count);
        foreach ((_, _, KeyBinding binding) in matched)
        {
            if (binding.Action is null)
            {
                // NoAction: everything it outranks is disabled.
                break;
            }
            result.Add(binding);
        }
        return new KeymapMatch(result, pending);
    }

    /// <summary>The single action for one keystroke, for simple callers.</summary>
    public IAction? Match(Keystroke keystroke, IReadOnlyList<KeyContext> contexts)
    {
        KeymapMatch match = BindingsForInput([keystroke], contexts);
        return match.Bindings.Count > 0 ? match.Bindings[0].Action : null;
    }

    /// <summary>
    /// The binding a menu or tooltip should show for <paramref name="action"/> in <paramref name="contexts"/>:
    /// the most recently added one whose keystrokes would really dispatch it there (not shadowed by
    /// another binding or disabled by NoAction).
    /// </summary>
    public KeyBinding? HighestPrecedenceBindingFor(IAction action, IReadOnlyList<KeyContext> contexts)
    {
        for (int i = _bindings.Count - 1; i >= 0; i--)
        {
            if (WinsFor(_bindings[i], action, contexts))
            {
                return _bindings[i];
            }
        }
        return null;
    }

    /// <summary>
    /// The bindings for <paramref name="action"/> whose keystrokes would dispatch it in <paramref name="contexts"/>, in
    /// the order they were added (Rust's <c>bindings_for_action_in_context</c>): the winning binding for those keystrokes
    /// there has an equal action, so shadowed and NoAction-disabled bindings are left out.
    /// </summary>
    public IReadOnlyList<KeyBinding> BindingsForActionInContext(IAction action, IReadOnlyList<KeyContext> contexts)
    {
        var result = new List<KeyBinding>();
        foreach (KeyBinding binding in _bindings)
        {
            if (WinsFor(binding, action, contexts))
            {
                result.Add(binding);
            }
        }
        return result;
    }

    private bool WinsFor(KeyBinding binding, IAction action, IReadOnlyList<KeyContext> contexts)
    {
        if (!Equals(binding.Action, action))
        {
            return false;
        }
        KeymapMatch match = BindingsForInput(binding.Keystrokes, contexts);
        return match.Bindings.Count > 0 && Equals(match.Bindings[0].Action, action);
    }

    /// <summary>The bindings that would trigger <paramref name="action"/>, for menus and tooltips.</summary>
    public IEnumerable<KeyBinding> BindingsFor(IAction action) => _bindings.Where(b => Equals(b.Action, action));
}
