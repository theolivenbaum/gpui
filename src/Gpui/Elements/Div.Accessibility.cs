namespace Gpui;

/// <summary>ARIA-style accessibility properties of a div (gpui's <c>AriaProperties</c> and the a11y builders of <c>InteractiveElement</c>).</summary>
internal sealed class AriaProperties
{
    public string? AuthorId;
    public string? Label;
    public string? Description;
    public string? KeyShortcuts;
    public bool? Selected;
    public bool Disabled;
    public bool? Expanded;
    public Toggled? Toggled;
    public double? NumericValue;
    public double? MinNumericValue;
    public double? MaxNumericValue;
    public double? NumericValueStep;
    public string? Value;
    public string? Placeholder;
    public Orientation? Orientation;
    public int? Level;
    public int? PositionInSet;
    public int? SizeOfSet;
    public int? RowIndex;
    public int? ColumnIndex;
    public int? RowCount;
    public int? ColumnCount;

    public void Reset()
    {
        AuthorId = Label = Description = KeyShortcuts = Value = Placeholder = null;
        Selected = Expanded = null;
        Disabled = false;
        Toggled = null;
        NumericValue = MinNumericValue = MaxNumericValue = NumericValueStep = null;
        Orientation = null;
        Level = PositionInSet = SizeOfSet = RowIndex = ColumnIndex = RowCount = ColumnCount = null;
    }

    public void WriteTo(A11yNode node)
    {
        node.AuthorId = AuthorId;
        node.Label = Label;
        node.Description = Description;
        node.KeyboardShortcut = KeyShortcuts;
        node.Selected = Selected;
        node.Disabled = Disabled;
        node.Expanded = Expanded;
        node.Toggled = Toggled;
        node.NumericValue = NumericValue;
        node.MinNumericValue = MinNumericValue;
        node.MaxNumericValue = MaxNumericValue;
        node.NumericValueStep = NumericValueStep;
        node.Value = Value;
        node.Placeholder = Placeholder;
        node.Orientation = Orientation;
        node.Level = Level;
        // aria-posinset is 1-based (0 is ignored); AccessKit's position is 0-based.
        node.PositionInSet = PositionInSet is > 0 and { } position ? position - 1 : null;
        node.SizeOfSet = SizeOfSet;
        node.RowIndex = RowIndex;
        node.ColumnIndex = ColumnIndex;
        node.RowCount = RowCount;
        node.ColumnCount = ColumnCount;
    }
}

public partial class Div
{
    private Role? _role;
    // Kept across pooled reuses so configuring ARIA properties doesn't allocate per frame.
    private AriaProperties? _ariaStorage;
    private bool _hasAria;
    private List<(AccessibleAction Action, A11yActionListener Listener)>? _a11yListeners;
    private Action<A11ySubtreeBuilder>? _a11ySyntheticChildren;
    private bool _reportsActiveDescendant;

    private void ResetAccessibility()
    {
        _role = null;
        if (_hasAria)
        {
            _ariaStorage!.Reset();
            _hasAria = false;
        }
        _a11yListeners?.Clear();
        _a11ySyntheticChildren = null;
        _reportsActiveDescendant = false;
    }

    private AriaProperties Aria
    {
        get
        {
            _hasAria = true;
            return _ariaStorage ??= new AriaProperties();
        }
    }

    /// <summary>
    /// The accessible role: with an id, the div gets a node in the accessibility tree. Without a role
    /// (or with <see cref="Gpui.Role.GenericContainer"/>) it's left out, like a plain HTML div.
    /// </summary>
    public Div Role(Role role)
    {
        _role = role;
        return this;
    }

    /// <summary>An author-supplied id, exposed where the platform has automation ids.</summary>
    public Div AriaId(string id)
    {
        Aria.AuthorId = id;
        return this;
    }

    /// <summary>The accessible name (<c>aria-label</c>).</summary>
    public Div AriaLabel(string label)
    {
        Aria.Label = label;
        return this;
    }

    public Div AriaDescription(string description)
    {
        Aria.Description = description;
        return this;
    }

    /// <summary>Shortcut keys that activate the element (<c>aria-keyshortcuts</c>).</summary>
    public Div AriaKeyShortcuts(string shortcuts)
    {
        Aria.KeyShortcuts = shortcuts;
        return this;
    }

    /// <summary>
    /// Reports this element as focused while a focused ancestor is (<c>aria-activedescendant</c>, set
    /// on the descendant): e.g. the highlighted row of a focused list.
    /// </summary>
    public Div AriaActiveDescendant()
    {
        _reportsActiveDescendant = true;
        return this;
    }

    /// <summary>Adds nodes no element backs under this div's node. See <see cref="Element.A11ySyntheticChildren"/>.</summary>
    public Div A11ySyntheticChildren(Action<A11ySubtreeBuilder> build)
    {
        _a11ySyntheticChildren = build;
        return this;
    }

    public Div AriaSelected(bool selected)
    {
        Aria.Selected = selected;
        return this;
    }

    public Div AriaDisabled(bool disabled)
    {
        Aria.Disabled = disabled;
        return this;
    }

    public Div AriaExpanded(bool expanded)
    {
        Aria.Expanded = expanded;
        return this;
    }

    /// <summary>The checked state of a check box, switch or toggle button.</summary>
    public Div AriaToggled(Toggled toggled)
    {
        Aria.Toggled = toggled;
        return this;
    }

    public Div AriaNumericValue(double value)
    {
        Aria.NumericValue = value;
        return this;
    }

    public Div AriaMinNumericValue(double value)
    {
        Aria.MinNumericValue = value;
        return this;
    }

    public Div AriaMaxNumericValue(double value)
    {
        Aria.MaxNumericValue = value;
        return this;
    }

    public Div AriaNumericValueStep(double step)
    {
        Aria.NumericValueStep = step;
        return this;
    }

    /// <summary>The value as text (e.g. a text field's contents).</summary>
    public Div AriaValue(string value)
    {
        Aria.Value = value;
        return this;
    }

    public Div AriaPlaceholder(string placeholder)
    {
        Aria.Placeholder = placeholder;
        return this;
    }

    public Div AriaOrientation(Orientation orientation)
    {
        Aria.Orientation = orientation;
        return this;
    }

    /// <summary>Heading or tree level (1-based).</summary>
    public Div AriaLevel(int level)
    {
        Aria.Level = level;
        return this;
    }

    /// <summary>1-based position in its set (<c>aria-posinset</c>; 0 is ignored).</summary>
    public Div AriaPositionInSet(int position)
    {
        Aria.PositionInSet = position;
        return this;
    }

    /// <summary>How many items the set has (<c>aria-setsize</c>), on the container.</summary>
    public Div AriaSizeOfSet(int size)
    {
        Aria.SizeOfSet = size;
        return this;
    }

    public Div AriaRowIndex(int index)
    {
        Aria.RowIndex = index;
        return this;
    }

    public Div AriaColumnIndex(int index)
    {
        Aria.ColumnIndex = index;
        return this;
    }

    public Div AriaRowCount(int count)
    {
        Aria.RowCount = count;
        return this;
    }

    public Div AriaColumnCount(int count)
    {
        Aria.ColumnCount = count;
        return this;
    }

    /// <summary>
    /// Handles <paramref name="action"/> when assistive technology requests it on this div (which
    /// needs an id and a role), and advertises it. Without a listener, Click clicks the div's center
    /// and Focus focuses its focus handle.
    /// </summary>
    public Div OnA11yAction(AccessibleAction action, A11yActionListener listener)
    {
        (_a11yListeners ??= []).Add((action, listener));
        return this;
    }

    public override Role? A11yRole => _role;

    protected internal override void WriteA11yInfo(A11yNode node, Window window)
    {
        if (_hasAria)
        {
            _ariaStorage!.WriteTo(node);
        }
        if (_clickListeners is not null)
        {
            node.AddAction(AccessibleAction.Click);
        }
        if (_focusHandle is not null)
        {
            node.AddAction(AccessibleAction.Focus);
            node.FocusHandle = _focusHandle;
        }
        node.ActiveDescendant = _reportsActiveDescendant;
        if (_a11yListeners is { Count: > 0 } listeners)
        {
            List<(AccessibleAction, A11yActionListener)> target = node.Listeners ??= [];
            foreach ((AccessibleAction action, A11yActionListener listener) in listeners)
            {
                node.AddAction(action);
                target.Add((action, listener));
            }
        }
    }

    protected internal override void A11ySyntheticChildren(A11ySubtreeBuilder builder) => _a11ySyntheticChildren?.Invoke(builder);
}
