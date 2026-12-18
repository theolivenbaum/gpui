namespace Gpui;

/// <summary>A user command that key bindings and menus can trigger. Declare as a record.</summary>
public interface IAction
{
    /// <summary>The name used in keymaps, e.g. <c>"editor::Copy"</c>. Defaults to the type name.</summary>
    string Name => GetType().Name;
}

/// <summary>Binds a keystroke to an action, optionally only within a key context.</summary>
public sealed record KeyBinding(Keystroke Keystroke, IAction Action, string? Context = null)
{
    public static KeyBinding Create(string keystroke, IAction action, string? context = null) =>
        new(Keystroke.Parse(keystroke), action, context);
}

/// <summary>
/// The app's key bindings. Later bindings take precedence; bindings whose context matches a
/// deeper element take precedence over shallower ones.
/// </summary>
/// <remarks>TODO(port): multi-keystroke sequences and the full context predicate grammar.</remarks>
public sealed class Keymap
{
    private readonly List<KeyBinding> _bindings = [];

    public IReadOnlyList<KeyBinding> Bindings => _bindings;

    public void Add(params ReadOnlySpan<KeyBinding> bindings) => _bindings.AddRange(bindings);

    public void Clear() => _bindings.Clear();

    /// <summary>Finds the action for <paramref name="keystroke"/> given the contexts from root to focus.</summary>
    public IAction? Match(Keystroke keystroke, IReadOnlyList<KeyContext> contexts)
    {
        IAction? best = null;
        int bestDepth = -2;
        for (int i = _bindings.Count - 1; i >= 0; i--)
        {
            KeyBinding binding = _bindings[i];
            if (!keystroke.Matches(binding.Keystroke))
            {
                continue;
            }
            int depth;
            if (binding.Context is null)
            {
                depth = -1;
            }
            else
            {
                depth = -2;
                for (int c = contexts.Count - 1; c >= 0; c--)
                {
                    if (contexts[c].Name == binding.Context)
                    {
                        depth = c;
                        break;
                    }
                }
                if (depth == -2)
                {
                    continue;
                }
            }
            if (depth > bestDepth)
            {
                best = binding.Action;
                bestDepth = depth;
            }
        }
        return best;
    }

    /// <summary>The bindings that would trigger <paramref name="action"/>, for menus and tooltips.</summary>
    public IEnumerable<KeyBinding> BindingsFor(IAction action) => _bindings.Where(b => Equals(b.Action, action));
}
