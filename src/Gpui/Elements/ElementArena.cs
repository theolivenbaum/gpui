namespace Gpui;

/// <summary>
/// Recycles element objects between frames, the C# counterpart of Rust's per-frame element
/// arena. While a window draws, element constructors in <see cref="Elements"/> rent from the
/// frame's arena; when that frame's records (listeners, hitboxes) are discarded two frames
/// later, its elements are reset and returned to their pools.
/// </summary>
/// <remarks>
/// Consequently an element must not be kept and returned again from a later <c>Render</c>,
/// which Rust's ownership rules forbid anyway; doing so throws when it is laid out twice.
/// </remarks>
internal sealed class ElementArena
{
    [ThreadStatic]
    private static ElementArena? t_current;

    private readonly List<Element> _elements = [];

    public static ElementArena? Current => t_current;

    public static ElementArena? Enter(ElementArena arena)
    {
        ElementArena? previous = t_current;
        t_current = arena;
        return previous;
    }

    public static void Exit(ElementArena? previous) => t_current = previous;

    public static T Rent<T>() where T : Element, new()
    {
        if (t_current is not { } arena)
        {
            return new T();
        }
        T element = Pool<T>.Items.TryPop(out T? pooled) ? pooled : new T();
        arena._elements.Add(element);
        return element;
    }

    /// <summary>Resets every element rented in this arena and returns it to its pool.</summary>
    public void Release()
    {
        foreach (Element element in _elements)
        {
            element.ReturnToPool();
        }
        _elements.Clear();
    }

    /// <summary>
    /// Per-thread pools: each app's foreground thread rents and releases its own elements, and apps on
    /// different threads (parallel tests) must not share a non-thread-safe stack.
    /// </summary>
    internal static class Pool<T> where T : Element
    {
        [ThreadStatic]
        private static Stack<T>? t_items;

        public static Stack<T> Items => t_items ??= new Stack<T>();
    }
}
