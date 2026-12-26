using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Gpui.Platform.MacOS.Accessibility;

/// <summary>
/// One window's NSAccessibility tree (what <c>accesskit_macos::SubclassingAdapter</c> is to Rust GPUI): the GPUI
/// content view answers the accessibility queries for the window's root node, and every other node is a
/// <c>GpuiAccessibilityElement</c> (an <c>NSAccessibilityElement</c> subclass registered with the Objective-C runtime,
/// its methods <see cref="UnmanagedCallersOnlyAttribute"/> functions) whose parent is its parent node's element or the
/// view.
/// </summary>
/// <remarks>
/// <para>Lazy like AccessKit: the tree is requested (<see cref="A11yCallbacks.Activation"/>, which only queues a redraw)
/// the first time the accessibility API asks the view for its children, focused element or hit test.</para>
/// <para>AppKit asks on the main thread, which is GPUI's foreground thread on macOS; the mirror is still read under a
/// lock so a query that arrives during an update sees a consistent tree. Actions go through
/// <see cref="A11yCallbacks.Action"/>, which queues them for the foreground executor: nothing touches the app from inside
/// an AppKit callback.</para>
/// </remarks>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MacA11yAdapter : IDisposable
{
    private static readonly Dictionary<nint, MacA11yAdapter> s_byView = [];
    private static readonly Dictionary<nint, (MacA11yAdapter Adapter, A11yNodeId Node)> s_byElement = [];
    private static readonly object s_registry = new();
    private static nint s_elementClass;

    private readonly object _gate = new();
    private readonly nint _window;
    private readonly nint _view;
    private readonly A11yCallbacks _callbacks;
    private readonly A11yMirror _mirror = new();
    private readonly Dictionary<A11yNodeId, nint> _elements = [];
    private readonly List<A11yChange> _changes = [];
    private readonly List<MacPost> _posts = [];
    private readonly List<(nint Target, MacNotification Notification)> _posting = [];
    private bool _active;
    private bool _closed;
    private bool _windowFocused;

    public MacA11yAdapter(nint window, nint view, A11yCallbacks callbacks, bool windowFocused)
    {
        _window = window;
        _view = view;
        _callbacks = callbacks;
        _windowFocused = windowFocused;
        RegisterElementClass();
        lock (s_registry)
        {
            s_byView[view] = this;
        }
    }

    // ---- Tree updates (foreground thread) ----------------------------------------------------------

    public void Update(A11yTreeUpdate update)
    {
        lock (_gate)
        {
            if (!_active || _closed)
            {
                return;
            }
            _changes.Clear();
            _mirror.Apply(update, _changes);
            _posts.Clear();
            MacA11yMapping.PlanNotifications(_mirror, _changes, _windowFocused, _posts);
            foreach (MacPost post in _posts)
            {
                // Only focus makes an element: a node no client has asked about has nobody to notify.
                nint target = post.Notification == MacNotification.LayoutChanged || post.Node == A11yNodeId.Root ? _view
                    : post.Notification == MacNotification.FocusedUIElementChanged ? ElementLocked(post.Node)
                    : _elements.GetValueOrDefault(post.Node);
                if (target != 0)
                {
                    _posting.Add((target, post.Notification));
                }
            }
            foreach (A11yChange change in _changes)
            {
                if (change.Kind == A11yChangeKind.Removed && _elements.Remove(change.Node, out nint element))
                {
                    lock (s_registry)
                    {
                        s_byElement.Remove(element);
                    }
                    // Released after its UIElementDestroyed notification below.
                    _posting.Add((element, (MacNotification)byte.MaxValue));
                }
            }
        }
        Post();
    }

    /// <summary>The window became or stopped being key: becoming key reports the focused element (AccessKit's <c>update_view_focus_state</c>).</summary>
    public void SetWindowFocused(bool focused)
    {
        lock (_gate)
        {
            _windowFocused = focused;
            if (!focused || !_active || _closed || !_mirror.HasTree)
            {
                return;
            }
            _posting.Add((_mirror.Focus == A11yNodeId.Root ? _view : ElementLocked(_mirror.Focus), MacNotification.FocusedUIElementChanged));
        }
        Post();
    }

    private void Post()
    {
        foreach ((nint target, MacNotification notification) in _posting)
        {
            if ((byte)notification == byte.MaxValue)
            {
                ObjC.Send(target, "release");
            }
            else
            {
                AppKit.NSAccessibilityPostNotification(target, NotificationString(notification));
            }
        }
        _posting.Clear();
    }

    private static readonly Dictionary<MacNotification, nint> s_notificationNames = [];

    private static nint NotificationString(MacNotification notification)
    {
        if (!s_notificationNames.TryGetValue(notification, out nint name))
        {
            string text = MacA11yMapping.NotificationName(notification);
            // AppKit exports each as an `NSString *const` named NSAccessibility…Notification whose value is the AX name.
            name = ObjC.Send(ObjC.NSString(text), "retain");
            s_notificationNames[notification] = name;
        }
        return name;
    }

    // ---- Elements --------------------------------------------------------------------------------

    /// <summary>The element of a node (the view for the root), made on first use. Call under the lock.</summary>
    private nint ElementLocked(A11yNodeId id)
    {
        if (id == A11yNodeId.Root)
        {
            return _view;
        }
        if (!_elements.TryGetValue(id, out nint element))
        {
            // Retained by the dictionary (alloc/init), released when the node leaves or the window closes.
            element = ObjC.Send(ObjC.Send(s_elementClass, "alloc"), "init");
            _elements[id] = element;
            lock (s_registry)
            {
                s_byElement[element] = (this, id);
            }
        }
        return element;
    }

    /// <summary>Activates the tree on the first query (AccessKit's lazy activation).</summary>
    private void EnsureActiveLocked()
    {
        if (!_active && !_closed)
        {
            _active = true;
            _mirror.Apply(_callbacks.Activation());
        }
    }

    /// <summary>An autoreleased NSArray of the elements of a node's children, lifting the children of nodes that aren't elements.</summary>
    private nint ChildrenLocked(A11yNode node)
    {
        nint array = ObjC.Send(ObjC.Class("NSMutableArray"), "array");
        AppendChildren(node, array);
        return array;
    }

    private void AppendChildren(A11yNode node, nint array)
    {
        foreach (A11yNodeId child in node.Children)
        {
            if (!_mirror.TryGetNode(child, out A11yNode? childNode))
            {
                continue;
            }
            if (MacA11yMapping.IsAccessibilityElement(childNode))
            {
                ObjC.Send(array, "addObject:", ElementLocked(child));
            }
            else
            {
                AppendChildren(childNode, array);
            }
        }
    }

    /// <summary>The element that is an exposed node's parent: its nearest exposed ancestor's element, or the view.</summary>
    private nint ParentLocked(A11yNodeId id)
    {
        A11yNode? parent = _mirror.Parent(id);
        while (parent is not null && parent.Id != A11yNodeId.Root && !MacA11yMapping.IsAccessibilityElement(parent))
        {
            parent = _mirror.Parent(parent.Id);
        }
        return parent is null || parent.Id == A11yNodeId.Root ? _view : ElementLocked(parent.Id);
    }

    private (double X, double Y, double Width, double Height) ContentOnScreen()
    {
        CGRect bounds = ObjC.SendReturnRect(_view, "bounds");
        CGRect inWindow = MacA11yObjC.SendRectRect(_view, "convertRect:toView:", bounds, 0);
        CGRect onScreen = MacA11yObjC.SendRect(_window, "convertRectToScreen:", inWindow);
        return (onScreen.Origin.X, onScreen.Origin.Y, onScreen.Size.Width, onScreen.Size.Height);
    }

    private double Scale => ObjC.SendReturnDouble(_window, "backingScaleFactor");

    private nint HitTestLocked(CGPoint screen)
    {
        (double x, double y) = MacA11yMapping.DevicePoint(screen.X, screen.Y, Scale, ContentOnScreen());
        A11yNode? hit = _mirror.HitTest(x, y);
        while (hit is not null && hit.Id != A11yNodeId.Root && !MacA11yMapping.IsAccessibilityElement(hit))
        {
            hit = _mirror.Parent(hit.Id);
        }
        return hit is null || hit.Id == A11yNodeId.Root ? _view : ElementLocked(hit.Id);
    }

    private void Do(A11yNodeId id, AccessibleAction action, A11yActionData? data = null) =>
        _callbacks.Action(new A11yActionRequest(id, action, data));

    /// <summary>Releases every element and stops answering (the window is closing).</summary>
    public void Dispose()
    {
        nint[] elements;
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }
            _closed = true;
            elements = [.. _elements.Values];
            _elements.Clear();
            _mirror.Clear();
        }
        lock (s_registry)
        {
            s_byView.Remove(_view);
            foreach (nint element in elements)
            {
                s_byElement.Remove(element);
            }
        }
        foreach (nint element in elements)
        {
            AppKit.NSAccessibilityPostNotification(element, NotificationString(MacNotification.UIElementDestroyed));
            ObjC.Send(element, "release");
        }
    }

    // ---- Objective-C methods ------------------------------------------------------------------

    /// <summary>Adds the root's accessibility methods to the GPUI view class (before it is registered).</summary>
    public static void AddViewMethods(nint viewClass)
    {
        ObjC.AddMethod(viewClass, "accessibilityChildren", (delegate* unmanaged<nint, nint, nint>)&ViewChildren, "@@:");
        ObjC.AddMethod(viewClass, "accessibilityFocusedUIElement", (delegate* unmanaged<nint, nint, nint>)&ViewFocusedUIElement, "@@:");
        ObjC.AddMethod(viewClass, "accessibilityHitTest:", (delegate* unmanaged<nint, nint, CGPoint, nint>)&ViewHitTest, "@@:{CGPoint=dd}");
        ObjC.AddMethod(viewClass, "accessibilityLabel", (delegate* unmanaged<nint, nint, nint>)&ViewLabel, "@@:");
    }

    private static void RegisterElementClass()
    {
        if (s_elementClass != 0)
        {
            return;
        }
        nint cls = ObjC.AllocateClass("NSAccessibilityElement", "GpuiAccessibilityElement");
        ObjC.AddMethod(cls, "accessibilityRole", (delegate* unmanaged<nint, nint, nint>)&ElementRole, "@@:");
        ObjC.AddMethod(cls, "accessibilitySubrole", (delegate* unmanaged<nint, nint, nint>)&ElementSubrole, "@@:");
        ObjC.AddMethod(cls, "accessibilityLabel", (delegate* unmanaged<nint, nint, nint>)&ElementLabel, "@@:");
        ObjC.AddMethod(cls, "accessibilityHelp", (delegate* unmanaged<nint, nint, nint>)&ElementHelp, "@@:");
        ObjC.AddMethod(cls, "accessibilityPlaceholderValue", (delegate* unmanaged<nint, nint, nint>)&ElementPlaceholder, "@@:");
        ObjC.AddMethod(cls, "accessibilityIdentifier", (delegate* unmanaged<nint, nint, nint>)&ElementIdentifier, "@@:");
        ObjC.AddMethod(cls, "accessibilityValue", (delegate* unmanaged<nint, nint, nint>)&ElementValue, "@@:");
        ObjC.AddMethod(cls, "accessibilityMinValue", (delegate* unmanaged<nint, nint, nint>)&ElementMinValue, "@@:");
        ObjC.AddMethod(cls, "accessibilityMaxValue", (delegate* unmanaged<nint, nint, nint>)&ElementMaxValue, "@@:");
        ObjC.AddMethod(cls, "accessibilityOrientation", (delegate* unmanaged<nint, nint, long>)&ElementOrientation, "q@:");
        ObjC.AddMethod(cls, "accessibilityFrame", (delegate* unmanaged<nint, nint, CGRect>)&ElementFrame, "{CGRect={CGPoint=dd}{CGSize=dd}}@:");
        ObjC.AddMethod(cls, "accessibilityParent", (delegate* unmanaged<nint, nint, nint>)&ElementParent, "@@:");
        ObjC.AddMethod(cls, "accessibilityChildren", (delegate* unmanaged<nint, nint, nint>)&ElementChildren, "@@:");
        ObjC.AddMethod(cls, "accessibilityWindow", (delegate* unmanaged<nint, nint, nint>)&ElementWindow, "@@:");
        ObjC.AddMethod(cls, "accessibilityTopLevelUIElement", (delegate* unmanaged<nint, nint, nint>)&ElementWindow, "@@:");
        ObjC.AddMethod(cls, "accessibilityHitTest:", (delegate* unmanaged<nint, nint, CGPoint, nint>)&ElementHitTest, "@@:{CGPoint=dd}");
        ObjC.AddMethod(cls, "isAccessibilityElement", (delegate* unmanaged<nint, nint, byte>)&ElementIsElement, "c@:");
        ObjC.AddMethod(cls, "isAccessibilityEnabled", (delegate* unmanaged<nint, nint, byte>)&ElementIsEnabled, "c@:");
        ObjC.AddMethod(cls, "isAccessibilityFocused", (delegate* unmanaged<nint, nint, byte>)&ElementIsFocused, "c@:");
        ObjC.AddMethod(cls, "isAccessibilitySelected", (delegate* unmanaged<nint, nint, byte>)&ElementIsSelected, "c@:");
        ObjC.AddMethod(cls, "isAccessibilityExpanded", (delegate* unmanaged<nint, nint, byte>)&ElementIsExpanded, "c@:");
        ObjC.AddMethod(cls, "setAccessibilityFocused:", (delegate* unmanaged<nint, nint, byte, void>)&ElementSetFocused, "v@:c");
        ObjC.AddMethod(cls, "setAccessibilityExpanded:", (delegate* unmanaged<nint, nint, byte, void>)&ElementSetExpanded, "v@:c");
        ObjC.AddMethod(cls, "setAccessibilityValue:", (delegate* unmanaged<nint, nint, nint, void>)&ElementSetValue, "v@:@");
        ObjC.AddMethod(cls, "accessibilityPerformPress", (delegate* unmanaged<nint, nint, byte>)&ElementPress, "c@:");
        ObjC.AddMethod(cls, "accessibilityPerformIncrement", (delegate* unmanaged<nint, nint, byte>)&ElementIncrement, "c@:");
        ObjC.AddMethod(cls, "accessibilityPerformDecrement", (delegate* unmanaged<nint, nint, byte>)&ElementDecrement, "c@:");
        ObjC.AddMethod(cls, "accessibilityPerformShowMenu", (delegate* unmanaged<nint, nint, byte>)&ElementShowMenu, "c@:");
        ObjC.AddMethod(cls, "isAccessibilitySelectorAllowed:", (delegate* unmanaged<nint, nint, nint, byte>)&ElementSelectorAllowed, "c@::");
        ObjC.objc_registerClassPair(cls);
        s_elementClass = cls;
        foreach (MacSelector selector in Enum.GetValues<MacSelector>())
        {
            s_selectors[ObjC.Sel(MacA11yMapping.SelectorName(selector))] = selector;
        }
    }

    private static readonly Dictionary<nint, MacSelector> s_selectors = [];

    private static MacA11yAdapter? ForView(nint view)
    {
        lock (s_registry)
        {
            return s_byView.GetValueOrDefault(view);
        }
    }

    /// <summary>
    /// Runs <paramref name="read"/> on an element's node under its adapter's lock; <paramref name="fallback"/> when the
    /// element's node is gone (clients may hold elements past their node) or the read throws (exceptions must not cross
    /// into Objective-C).
    /// </summary>
    private static T OnElement<T>(nint self, T fallback, Func<MacA11yAdapter, A11yNode, T> read)
    {
        MacA11yAdapter adapter;
        A11yNodeId id;
        lock (s_registry)
        {
            if (!s_byElement.TryGetValue(self, out (MacA11yAdapter Adapter, A11yNodeId Node) entry))
            {
                return fallback;
            }
            (adapter, id) = entry;
        }
        try
        {
            lock (adapter._gate)
            {
                return !adapter._closed && adapter._mirror.TryGetNode(id, out A11yNode? node) ? read(adapter, node) : fallback;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return fallback;
        }
    }

    private static nint OnView(nint self, Func<MacA11yAdapter, A11yNode, nint> read)
    {
        if (ForView(self) is not { } adapter)
        {
            return 0;
        }
        try
        {
            lock (adapter._gate)
            {
                adapter.EnsureActiveLocked();
                return !adapter._closed && adapter._mirror.Root is { } root ? read(adapter, root) : 0;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return 0;
        }
    }

    private static nint String(string? value) => value is null ? 0 : ObjC.NSString(value);

    private static byte Bool(bool value) => value ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly]
    private static nint ViewChildren(nint self, nint sel) => OnView(self, (adapter, root) => adapter.ChildrenLocked(root));

    [UnmanagedCallersOnly]
    private static nint ViewFocusedUIElement(nint self, nint sel) => OnView(self, (adapter, _) =>
        adapter._mirror.Focus == A11yNodeId.Root ? self : adapter.ElementLocked(adapter._mirror.Focus));

    [UnmanagedCallersOnly]
    private static nint ViewHitTest(nint self, nint sel, CGPoint point) => OnView(self, (adapter, _) => adapter.HitTestLocked(point));

    [UnmanagedCallersOnly]
    private static nint ViewLabel(nint self, nint sel) => OnView(self, (_, root) => String(root.Label));

    [UnmanagedCallersOnly]
    private static nint ElementRole(nint self, nint sel) => OnElement(self, 0, (_, node) => String(MacA11yMapping.Role(node.Role)));

    [UnmanagedCallersOnly]
    private static nint ElementSubrole(nint self, nint sel) => OnElement(self, 0, (_, node) => String(MacA11yMapping.Subrole(node.Role)));

    [UnmanagedCallersOnly]
    private static nint ElementLabel(nint self, nint sel) => OnElement(self, 0, (_, node) => String(MacA11yMapping.Label(node)));

    [UnmanagedCallersOnly]
    private static nint ElementHelp(nint self, nint sel) => OnElement(self, 0, (_, node) => String(node.Description));

    [UnmanagedCallersOnly]
    private static nint ElementPlaceholder(nint self, nint sel) => OnElement(self, 0, (_, node) => String(node.Placeholder));

    [UnmanagedCallersOnly]
    private static nint ElementIdentifier(nint self, nint sel) => OnElement(self, 0, (_, node) => String(node.AuthorId));

    [UnmanagedCallersOnly]
    private static nint ElementValue(nint self, nint sel) => OnElement(self, 0, (_, node) => MacA11yMapping.Value(node) switch
    {
        { Number: { } number } => MacA11yObjC.Number(number),
        { Text: { } text } => ObjC.NSString(text),
        _ => 0,
    });

    [UnmanagedCallersOnly]
    private static nint ElementMinValue(nint self, nint sel) =>
        OnElement(self, 0, (_, node) => node.MinNumericValue is { } min ? MacA11yObjC.Number(min) : 0);

    [UnmanagedCallersOnly]
    private static nint ElementMaxValue(nint self, nint sel) =>
        OnElement(self, 0, (_, node) => node.MaxNumericValue is { } max ? MacA11yObjC.Number(max) : 0);

    [UnmanagedCallersOnly]
    private static long ElementOrientation(nint self, nint sel) => OnElement(self, 0L, (_, node) => MacA11yMapping.OrientationValue(node.Orientation));

    [UnmanagedCallersOnly]
    private static CGRect ElementFrame(nint self, nint sel) => OnElement(self, default(CGRect), (adapter, node) =>
    {
        (double x, double y, double width, double height) = MacA11yMapping.ScreenFrame(node.Bounds, adapter.Scale, adapter.ContentOnScreen());
        return new CGRect(x, y, width, height);
    });

    [UnmanagedCallersOnly]
    private static nint ElementParent(nint self, nint sel) => OnElement(self, 0, (adapter, node) => adapter.ParentLocked(node.Id));

    [UnmanagedCallersOnly]
    private static nint ElementChildren(nint self, nint sel) => OnElement(self, 0, (adapter, node) => adapter.ChildrenLocked(node));

    [UnmanagedCallersOnly]
    private static nint ElementWindow(nint self, nint sel) => OnElement(self, 0, (adapter, _) => adapter._window);

    [UnmanagedCallersOnly]
    private static nint ElementHitTest(nint self, nint sel, CGPoint point) => OnElement(self, self, (adapter, _) => adapter.HitTestLocked(point));

    [UnmanagedCallersOnly]
    private static byte ElementIsElement(nint self, nint sel) => OnElement(self, (byte)0, (_, node) => Bool(MacA11yMapping.IsAccessibilityElement(node)));

    [UnmanagedCallersOnly]
    private static byte ElementIsEnabled(nint self, nint sel) => OnElement(self, (byte)0, (_, node) => Bool(!node.Disabled));

    [UnmanagedCallersOnly]
    private static byte ElementIsFocused(nint self, nint sel) =>
        OnElement(self, (byte)0, (adapter, node) => Bool(adapter._windowFocused && adapter._mirror.Focus == node.Id));

    [UnmanagedCallersOnly]
    private static byte ElementIsSelected(nint self, nint sel) => OnElement(self, (byte)0, (_, node) => Bool(node.Selected == true));

    [UnmanagedCallersOnly]
    private static byte ElementIsExpanded(nint self, nint sel) => OnElement(self, (byte)0, (_, node) => Bool(node.Expanded == true));

    private static byte Request(nint self, AccessibleAction action, A11yActionData? data = null) => OnElement(self, (byte)0, (adapter, node) =>
    {
        if (!node.SupportsAction(action) || node.Disabled)
        {
            return (byte)0;
        }
        adapter.Do(node.Id, action, data);
        return (byte)1;
    });

    [UnmanagedCallersOnly]
    private static void ElementSetFocused(nint self, nint sel, byte focused)
    {
        if (focused != 0)
        {
            Request(self, AccessibleAction.Focus);
        }
    }

    [UnmanagedCallersOnly]
    private static void ElementSetExpanded(nint self, nint sel, byte expanded) => OnElement(self, (byte)0, (adapter, node) =>
    {
        if (!node.Disabled && MacA11yMapping.ExpandAction(node, expanded != 0) is { } action)
        {
            adapter.Do(node.Id, action);
        }
        return (byte)0;
    });

    [UnmanagedCallersOnly]
    private static void ElementSetValue(nint self, nint sel, nint value)
    {
        if (value == 0)
        {
            return;
        }
        A11yActionData data = MacA11yObjC.SendReturnBool(value, "isKindOfClass:", ObjC.Class("NSNumber"))
            ? new A11yActionData(NumericValue: ObjC.SendReturnDouble(value, "doubleValue"))
            : new A11yActionData(Value: ObjC.ToManagedString(ObjC.Send(value, "description")));
        Request(self, AccessibleAction.SetValue, data);
    }

    [UnmanagedCallersOnly]
    private static byte ElementPress(nint self, nint sel) => Request(self, AccessibleAction.Click);

    [UnmanagedCallersOnly]
    private static byte ElementIncrement(nint self, nint sel) => Request(self, AccessibleAction.Increment);

    [UnmanagedCallersOnly]
    private static byte ElementDecrement(nint self, nint sel) => Request(self, AccessibleAction.Decrement);

    [UnmanagedCallersOnly]
    private static byte ElementShowMenu(nint self, nint sel) => Request(self, AccessibleAction.ShowContextMenu);

    [UnmanagedCallersOnly]
    private static byte ElementSelectorAllowed(nint self, nint sel, nint selector) =>
        !s_selectors.TryGetValue(selector, out MacSelector known)
            ? (byte)1
            : OnElement(self, (byte)0, (_, node) => Bool(MacA11yMapping.IsSelectorAllowed(node, known)));
}

/// <summary>The <c>objc_msgSend</c> shapes and AppKit functions the accessibility adapter needs beyond <see cref="ObjC"/>.</summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class MacA11yObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";
    private static readonly nint s_lib = NativeLibrary.Load(Lib);
    private static readonly nint s_msgSend = NativeLibrary.GetExport(s_lib, "objc_msgSend");
    private static readonly nint s_msgSendStret = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? NativeLibrary.GetExport(s_lib, "objc_msgSend_stret") : 0;

    /// <summary>An NSRect-returning message with an NSRect and an object argument (<c>convertRect:toView:</c>); stret on x86-64.</summary>
    public static CGRect SendRectRect(nint receiver, string selector, CGRect rect, nint arg)
    {
        if (s_msgSendStret != 0)
        {
            CGRect result;
            // SAFETY: result is a stack CGRect the stret call writes; the arguments are passed by value.
            ((delegate* unmanaged<CGRect*, nint, nint, CGRect, nint, void>)s_msgSendStret)(&result, receiver, ObjC.Sel(selector), rect, arg);
            return result;
        }
        return ((delegate* unmanaged<nint, nint, CGRect, nint, CGRect>)s_msgSend)(receiver, ObjC.Sel(selector), rect, arg);
    }

    /// <summary>An NSRect-returning message with an NSRect argument (<c>convertRectToScreen:</c>); stret on x86-64.</summary>
    public static CGRect SendRect(nint receiver, string selector, CGRect rect)
    {
        if (s_msgSendStret != 0)
        {
            CGRect result;
            // SAFETY: as above.
            ((delegate* unmanaged<CGRect*, nint, nint, CGRect, void>)s_msgSendStret)(&result, receiver, ObjC.Sel(selector), rect);
            return result;
        }
        return ((delegate* unmanaged<nint, nint, CGRect, CGRect>)s_msgSend)(receiver, ObjC.Sel(selector), rect);
    }

    public static bool SendReturnBool(nint receiver, string selector, nint arg) =>
        ((delegate* unmanaged<nint, nint, nint, byte>)s_msgSend)(receiver, ObjC.Sel(selector), arg) != 0;

    /// <summary>An autoreleased <c>NSNumber</c>.</summary>
    public static nint Number(double value) =>
        ((delegate* unmanaged<nint, nint, double, nint>)s_msgSend)(ObjC.Class("NSNumber"), ObjC.Sel("numberWithDouble:"), value);
}

[SupportedOSPlatform("macos")]
internal static partial class AppKit
{
    private const string Lib = "/System/Library/Frameworks/AppKit.framework/AppKit";

    [LibraryImport(Lib)] public static partial void NSAccessibilityPostNotification(nint element, nint notification);
}
