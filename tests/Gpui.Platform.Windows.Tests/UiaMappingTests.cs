using Gpui.Platform.Windows.Accessibility;

namespace Gpui.Platform.Windows.Tests;

/// <summary>The UI Automation provider's pure parts: control types, patterns, properties, navigation and the events tree changes raise.</summary>
public sealed class UiaMappingTests
{
    private static readonly A11yNodeId Root = A11yNodeId.Root;
    private static readonly A11yNodeId A = new(1), B = new(2), C = new(3);

    private static A11yNode Node(A11yNodeId id, Role role, params A11yNodeId[] children)
    {
        var node = new A11yNode(id, role) { Bounds = new A11yRect(0, 0, 10, 10) };
        foreach (A11yNodeId child in children)
        {
            node.PushChild(child);
        }
        return node;
    }

    private static A11yMirror Mirror(params A11yNode[] nodes)
    {
        var mirror = new A11yMirror();
        mirror.Apply(nodes, [], Root, focusChanged: true, isFullTree: true);
        return mirror;
    }

    private static List<UiaEvent> Events(A11yMirror mirror, A11yNode[] nodes, A11yNodeId[]? removed = null, A11yNodeId? focus = null, bool windowFocused = true)
    {
        var changes = new List<A11yChange>();
        mirror.Apply(nodes, removed ?? [], focus ?? mirror.Focus, focus is not null, isFullTree: false, changes);
        var events = new List<UiaEvent>();
        UiaMapping.PlanEvents(mirror, changes, windowFocused, events);
        return events;
    }

    [Fact]
    public void EveryRoleHasAControlType()
    {
        foreach (Role role in Enum.GetValues<Role>())
        {
            Assert.InRange(UiaMapping.ControlType(role), Uia.ButtonControlTypeId, Uia.SeparatorControlTypeId);
        }
        Assert.Equal(Uia.ButtonControlTypeId, UiaMapping.ControlType(Role.Button));
        Assert.Equal(Uia.CheckBoxControlTypeId, UiaMapping.ControlType(Role.CheckBox));
        Assert.Equal(Uia.EditControlTypeId, UiaMapping.ControlType(Role.PasswordInput));
        Assert.Equal(Uia.TabItemControlTypeId, UiaMapping.ControlType(Role.Tab));
        Assert.Equal(Uia.TextControlTypeId, UiaMapping.ControlType(Role.Heading));
        Assert.Equal(Uia.WindowControlTypeId, UiaMapping.ControlType(Role.Window));
    }

    [Fact]
    public void PatternsFollowWhatTheNodeSupports()
    {
        A11yNode button = Node(A, Role.Button);
        button.AddAction(AccessibleAction.Click);
        Assert.Equal(UiaPatterns.Invoke, UiaMapping.Patterns(button));

        // A check box toggles instead of invoking.
        A11yNode checkBox = Node(A, Role.CheckBox);
        checkBox.AddAction(AccessibleAction.Click);
        checkBox.Toggled = Toggled.False;
        Assert.Equal(UiaPatterns.Toggle, UiaMapping.Patterns(checkBox));

        A11yNode field = Node(A, Role.TextInput);
        Assert.Equal(UiaPatterns.Value, UiaMapping.Patterns(field));
        Assert.True(UiaMapping.IsValueReadOnly(field));
        field.AddAction(AccessibleAction.SetValue);
        Assert.False(UiaMapping.IsValueReadOnly(field));

        A11yNode slider = Node(A, Role.Slider);
        slider.NumericValue = 5;
        Assert.Equal(UiaPatterns.RangeValue, UiaMapping.Patterns(slider));

        A11yNode disclosure = Node(A, Role.Button);
        disclosure.AddAction(AccessibleAction.Click);
        disclosure.Expanded = false;
        Assert.Equal(UiaPatterns.Invoke | UiaPatterns.ExpandCollapse, UiaMapping.Patterns(disclosure));

        A11yNode tab = Node(A, Role.Tab);
        tab.AddAction(AccessibleAction.Click);
        tab.Selected = true;
        Assert.Equal(UiaPatterns.SelectionItem, UiaMapping.Patterns(tab));
        Assert.Equal(UiaPatterns.Selection, UiaMapping.Patterns(Node(A, Role.TabList)));

        // A label's text is its name, not a value.
        A11yNode label = Node(A, Role.Label);
        label.Value = "Hello";
        Assert.Equal(UiaPatterns.None, UiaMapping.Patterns(label));

        Assert.Equal(UiaPatterns.Toggle, UiaMapping.PatternFromId(Uia.TogglePatternId));
        Assert.Equal(UiaPatterns.None, UiaMapping.PatternFromId(10004)); // Scroll: GPUI's nodes have no scroll offsets
    }

    [Fact]
    public void PropertiesComeFromTheNode()
    {
        A11yNode heading = Node(A, Role.Heading);
        heading.Value = "Settings";
        heading.Level = 2;
        A11yNode item = Node(B, Role.ListItem);
        item.Label = "Second";
        item.PositionInSet = 1;
        item.SizeOfSet = 3;
        item.AddAction(AccessibleAction.Focus);
        item.AuthorId = "item-2";
        item.Placeholder = "hint";
        A11yNode password = Node(C, Role.PasswordInput);
        password.Bounds = default;
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B, C), heading, item, password);
        mirror.Apply([], [], B, focusChanged: true, isFullTree: false);

        Assert.Equal(UiaValue.Of("Settings"), UiaMapping.PropertyValue(mirror, heading, Uia.NamePropertyId, true));
        Assert.Equal(UiaValue.Of(Uia.HeadingLevelNone + 2), UiaMapping.PropertyValue(mirror, heading, Uia.HeadingLevelPropertyId, true));
        Assert.Equal(UiaValue.Of("heading"), UiaMapping.PropertyValue(mirror, heading, Uia.LocalizedControlTypePropertyId, true));
        // UIA's position in set is 1-based; GPUI's (AccessKit's) is 0-based.
        Assert.Equal(UiaValue.Of(2), UiaMapping.PropertyValue(mirror, item, Uia.PositionInSetPropertyId, true));
        Assert.Equal(UiaValue.Of(3), UiaMapping.PropertyValue(mirror, item, Uia.SizeOfSetPropertyId, true));
        Assert.Equal(UiaValue.Of("item-2"), UiaMapping.PropertyValue(mirror, item, Uia.AutomationIdPropertyId, true));
        Assert.Equal(UiaValue.Of("hint"), UiaMapping.PropertyValue(mirror, item, Uia.HelpTextPropertyId, true));
        Assert.Equal(UiaValue.Of(true), UiaMapping.PropertyValue(mirror, item, Uia.IsKeyboardFocusablePropertyId, true));
        Assert.Equal(UiaValue.Of(true), UiaMapping.PropertyValue(mirror, item, Uia.HasKeyboardFocusPropertyId, true));
        Assert.Equal(UiaValue.Of(false), UiaMapping.PropertyValue(mirror, item, Uia.HasKeyboardFocusPropertyId, false));
        Assert.Equal(UiaValue.Of(true), UiaMapping.PropertyValue(mirror, password, Uia.IsPasswordPropertyId, true));
        Assert.Equal(UiaValue.Of(true), UiaMapping.PropertyValue(mirror, password, Uia.IsOffscreenPropertyId, true));
        Assert.Equal(UiaValue.Empty, UiaMapping.PropertyValue(mirror, password, Uia.NamePropertyId, true));
        Assert.Equal(UiaValue.Empty, UiaMapping.PropertyValue(mirror, item, 30002, true)); // ProcessId: the host's
    }

    [Fact]
    public void NavigationStopsAtTheRoot()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.Group, C), Node(B, Role.Button), Node(C, Role.Button));
        Assert.Null(UiaMapping.Navigate(mirror, Root, Uia.NavigateParent));
        Assert.Null(UiaMapping.Navigate(mirror, Root, Uia.NavigateNextSibling));
        Assert.Equal(A, UiaMapping.Navigate(mirror, Root, Uia.NavigateFirstChild)!.Id);
        Assert.Equal(B, UiaMapping.Navigate(mirror, Root, Uia.NavigateLastChild)!.Id);
        Assert.Equal(B, UiaMapping.Navigate(mirror, A, Uia.NavigateNextSibling)!.Id);
        Assert.Equal(A, UiaMapping.Navigate(mirror, B, Uia.NavigatePreviousSibling)!.Id);
        Assert.Null(UiaMapping.Navigate(mirror, B, Uia.NavigateNextSibling));
        Assert.Equal(A, UiaMapping.Navigate(mirror, C, Uia.NavigateParent)!.Id);
        Assert.Null(UiaMapping.Navigate(mirror, new A11yNodeId(42), Uia.NavigateParent));
    }

    [Fact]
    public void RuntimeIdsAppendTheNodeIdToTheHosts()
    {
        Span<int> id = stackalloc int[UiaMapping.RuntimeIdLength];
        UiaMapping.RuntimeId(new A11yNodeId(0x1234_5678_9abc_def0), id);
        Assert.Equal([Uia.AppendRuntimeId, unchecked((int)0x9abc_def0), 0x1234_5678], id.ToArray());
    }

    // Port of Rust's hidden_titlebar_getobject_result test.
    [Fact]
    public void GetObjectAnswersUiaAndHidesTheNativeTitlebarOfClientDecoratedWindows()
    {
        nint signExtended = Uia.ObjIdTitlebar;
        nint zeroExtended = unchecked((nint)(long)(uint)Uia.ObjIdTitlebar);
        Assert.Equal(GetObjectTarget.HiddenTitlebar, UiaMapping.ClassifyGetObject(signExtended, drawsOwnTitlebar: true));
        Assert.Equal(GetObjectTarget.HiddenTitlebar, UiaMapping.ClassifyGetObject(zeroExtended, drawsOwnTitlebar: true));
        Assert.Equal(GetObjectTarget.Other, UiaMapping.ClassifyGetObject(signExtended, drawsOwnTitlebar: false));
        Assert.Equal(GetObjectTarget.UiaRoot, UiaMapping.ClassifyGetObject(-25, drawsOwnTitlebar: true));
        Assert.Equal(GetObjectTarget.UiaRoot, UiaMapping.ClassifyGetObject(unchecked((nint)(long)(uint)Uia.RootObjectId), drawsOwnTitlebar: false));
        Assert.Equal(GetObjectTarget.Other, UiaMapping.ClassifyGetObject(-4 /* OBJID_CLIENT */, drawsOwnTitlebar: true));
    }

    [Fact]
    public void BoundsAreScreenPixelsFromTheClientOrigin() =>
        Assert.Equal((110.0, 220.0, 30.0, 40.0), UiaMapping.ScreenRect(new A11yRect(10, 20, 40, 60), 100, 200));

    [Fact]
    public void PropertyChangesRaisePropertyEvents()
    {
        A11yNode check = Node(A, Role.CheckBox);
        check.Toggled = Toggled.False;
        A11yNode slider = Node(B, Role.Slider);
        slider.NumericValue = 1;
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), check, slider);
        A11yNode checkedNow = Node(A, Role.CheckBox);
        checkedNow.Toggled = Toggled.True;
        checkedNow.Label = "Bold";
        A11yNode moved = Node(B, Role.Slider);
        moved.NumericValue = 2;
        moved.Disabled = true;
        Assert.Equal(
            [
                new(UiaEventKind.Property, A, Uia.NamePropertyId, UiaValue.Of("Bold")),
                new(UiaEventKind.Property, A, Uia.ToggleToggleStatePropertyId, UiaValue.Of(Uia.ToggleStateOn)),
                new(UiaEventKind.Property, B, Uia.RangeValueValuePropertyId, UiaValue.Of(2.0)),
                new(UiaEventKind.Property, B, Uia.IsEnabledPropertyId, UiaValue.Of(false)),
            ],
            Events(mirror, [checkedNow, moved]));
    }

    [Fact]
    public void ChildrenChangesRaiseStructureEvents()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A), Node(A, Role.List, B), Node(B, Role.ListItem));
        // One child added: reported on the child.
        Assert.Equal([new UiaEvent(UiaEventKind.Structure, C, Uia.ChildAdded, RuntimeIdOf: C)],
            Events(mirror, [Node(A, Role.List, B, C), Node(C, Role.ListItem)]));
        // One child removed: reported on the parent, with the child's runtime id.
        Assert.Equal([new UiaEvent(UiaEventKind.Structure, A, Uia.ChildRemoved, RuntimeIdOf: B)],
            Events(mirror, [Node(A, Role.List, C)], removed: [B]));
        // More than one: the parent's children are invalidated, once.
        Assert.Equal([new UiaEvent(UiaEventKind.Structure, A, Uia.ChildrenInvalidated, RuntimeIdOf: A)],
            Events(mirror, [Node(A, Role.List, B), Node(B, Role.ListItem)], removed: [C]));
        // The same children in another order.
        mirror.Apply([Node(A, Role.List, B, C), Node(C, Role.ListItem)], [], Root, false, false);
        Assert.Equal([new UiaEvent(UiaEventKind.Structure, A, Uia.ChildrenReordered, RuntimeIdOf: A)],
            Events(mirror, [Node(A, Role.List, C, B)]));
    }

    [Fact]
    public void SelectingAnItemRaisesElementSelected()
    {
        A11yNode Tab(A11yNodeId id, bool selected)
        {
            A11yNode tab = Node(id, Role.Tab);
            tab.Selected = selected;
            return tab;
        }
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A), Node(A, Role.TabList, B, C), Tab(B, true), Tab(C, false));
        Assert.Equal(
            [
                new(UiaEventKind.Property, B, Uia.SelectionItemIsSelectedPropertyId, UiaValue.Of(false)),
                new(UiaEventKind.Property, C, Uia.SelectionItemIsSelectedPropertyId, UiaValue.Of(true)),
                new(UiaEventKind.Automation, C, Uia.SelectionItemElementSelectedEventId),
            ],
            Events(mirror, [Tab(B, false), Tab(C, true)]));
    }

    [Fact]
    public void FocusIsRaisedLastAndOnlyInTheFocusedWindow()
    {
        A11yMirror mirror = Mirror(Node(Root, Role.Window, A, B), Node(A, Role.Button), Node(B, Role.Button));
        A11yNode renamed = Node(A, Role.Button);
        renamed.Label = "Go";
        List<UiaEvent> events = Events(mirror, [renamed], focus: B);
        Assert.Equal(new UiaEvent(UiaEventKind.Automation, B, Uia.AutomationFocusChangedEventId), events[^1]);
        Assert.Equal(2, events.Count);
        Assert.Empty(Events(mirror, [], focus: A, windowFocused: false));
    }

    [Fact]
    public void VariantsMatchTheNativeLayout()
    {
        Assert.Equal(nint.Size == 8 ? 24 : 16, System.Runtime.CompilerServices.Unsafe.SizeOf<Variant>());
        Assert.Equal(-7, Variant.FromInt(-7).AsInt);
        Assert.True(Variant.FromBool(true).AsBool);
        Assert.False(Variant.FromBool(false).AsBool);
        Assert.Equal(2.5, Variant.FromDouble(2.5).AsDouble);
        Assert.Equal(Variant.VT_R8, Variant.FromDouble(2.5).Vt);
        Variant text = Variant.FromString("héllo");
        Assert.Equal(Variant.VT_BSTR, text.Vt);
        Assert.Equal("héllo", text.AsString);
        text.Clear();
        Assert.Equal(Variant.VT_EMPTY, text.Vt);
    }
}
