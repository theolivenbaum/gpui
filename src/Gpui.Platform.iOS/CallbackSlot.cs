namespace Gpui.Platform.iOS;

/// <summary>
/// One registered callback (Rust's <c>CallbackSlot</c>): while it runs it is taken out, so a native callback that
/// reenters can't run it again, and afterwards it is put back unless the callback (or anything it called) replaced or
/// removed it. Main thread only.
/// </summary>
internal sealed class CallbackSlot<T> where T : class
{
    private T? _value;
    private ulong _generation;

    public void Set(T value)
    {
        _generation++;
        _value = value;
    }

    /// <summary>Removes and returns the callback. Even an empty take counts as a change: a handler withdrawn mid-call stays withdrawn.</summary>
    public T? Take()
    {
        _generation++;
        T? value = _value;
        _value = null;
        return value;
    }

    public bool IsSet => _value is not null;

    /// <summary>Runs <paramref name="callback"/> with the stored value; false (without running it) when the slot is empty or busy.</summary>
    public bool With(Action<T> callback)
    {
        if (_value is not { } value)
        {
            return false;
        }
        _value = null;
        ulong generation = _generation;
        try
        {
            callback(value);
        }
        finally
        {
            // Don't resurrect a handler that the callback replaced or removed.
            if (_generation == generation)
            {
                _value = value;
            }
        }
        return true;
    }

    /// <summary>Like <see cref="With(Action{T})"/>, returning the callback's result, or null when the slot is empty or busy.</summary>
    public TResult? With<TResult>(Func<T, TResult> callback) where TResult : struct
    {
        TResult result = default;
        return With((Action<T>)(value => result = callback(value))) ? result : null;
    }
}
