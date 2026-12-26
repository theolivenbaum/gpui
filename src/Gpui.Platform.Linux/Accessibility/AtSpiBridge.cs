using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Channels;
using Gpui.Platform.Linux.DBus;

namespace Gpui.Platform.Linux.Accessibility;

/// <summary>When the AT-SPI bridge connects to the accessibility bus.</summary>
public enum AccessibilityMode : byte
{
    /// <summary>When the session's <c>org.a11y.Status</c> says assistive technology is enabled (and whenever it later does).</summary>
    Auto,
    /// <summary>Always (<c>GPUI_A11Y=1</c>).</summary>
    Enabled,
    /// <summary>Never (<c>GPUI_A11Y=0</c>).</summary>
    Disabled,
}

/// <summary>
/// Exposes GPUI windows' accessibility trees to Linux assistive technology over AT-SPI2, in pure C#
/// on <see cref="DBusConnection"/> (what AccessKit's <c>accesskit_unix</c> adapter does for Rust GPUI).
/// </summary>
/// <remarks>
/// One bridge serves a platform's windows as one AT-SPI application. It starts lazily: the first
/// window to register makes it ask the session bus (<c>org.a11y.Bus</c>) whether assistive
/// technology is enabled, and only then does it connect to the accessibility bus, export its objects
/// (<c>org.a11y.atspi.Accessible</c>, <c>Application</c>, <c>Component</c>, <c>Action</c>, <c>Text</c>,
/// <c>Value</c>) and embed the application in the registry (<c>Socket.Embed</c>). Windows then build
/// their trees and send changes, which the bridge mirrors and announces with <c>StateChanged</c>,
/// <c>ChildrenChanged</c> and <c>PropertyChange</c> events. Method calls arrive on D-Bus reader
/// threads and read the mirror under a lock; actions are handed to the window's callbacks, which
/// queue them for the foreground thread.
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed class AtSpiBridge : IDisposable
{
    private readonly object _gate = new();
    private readonly string? _sessionBusAddress;
    private readonly string? _accessibilityBusAddress;
    private readonly AccessibilityMode _mode;
    private readonly List<AtSpiWindow> _windows = [];
    private readonly Channel<DBusMessage> _signals = Channel.CreateUnbounded<DBusMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly TaskCompletionSource _activated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _disposing = new();
    private Task? _monitor;
    private DBusConnection? _session;
    private DBusConnection? _bus;
    private IDisposable? _statusWatch;
    private object[] _registryRoot = [AtSpi.RegistryName, new DBusObjectPath(AtSpi.RootPath)];
    private string _busName = "";
    private int _applicationId;
    private int _nextWindow;
    private bool _active;
    private bool _activating;
    private bool _disposed;

    /// <param name="sessionBusAddress">The session bus to find the accessibility bus on (default: the session bus).</param>
    /// <param name="mode">When to connect; defaults to <c>GPUI_A11Y</c> (<c>1</c> always, <c>0</c> never, else <see cref="AccessibilityMode.Auto"/>).</param>
    /// <param name="accessibilityBusAddress">The accessibility bus itself, skipping the session bus (default: <c>AT_SPI_BUS_ADDRESS</c>).</param>
    /// <param name="applicationName">The application's accessible name (default: the process name).</param>
    public AtSpiBridge(string? sessionBusAddress = null, AccessibilityMode? mode = null, string? accessibilityBusAddress = null, string? applicationName = null)
    {
        _sessionBusAddress = sessionBusAddress;
        _mode = mode ?? Environment.GetEnvironmentVariable("GPUI_A11Y") switch
        {
            "1" or "true" => AccessibilityMode.Enabled,
            "0" or "false" => AccessibilityMode.Disabled,
            _ => AccessibilityMode.Auto,
        };
        _accessibilityBusAddress = accessibilityBusAddress ?? NullIfEmpty(Environment.GetEnvironmentVariable("AT_SPI_BUS_ADDRESS"));
        ApplicationName = applicationName ?? AppDomain.CurrentDomain.FriendlyName;
        _ = PumpSignalsAsync();
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    public string ApplicationName { get; }

    /// <summary>Whether the bridge is connected to the accessibility bus and embedded in the registry.</summary>
    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _active;
            }
        }
    }

    /// <summary>Completes once the bridge is active (for tests and diagnostics).</summary>
    public Task Activated => _activated.Task;

    /// <summary>The bridge's unique name on the accessibility bus ("" before it connects).</summary>
    public string BusName
    {
        get
        {
            lock (_gate)
            {
                return _busName;
            }
        }
    }

    /// <summary>Why the bridge isn't active, if it gave up (no session bus, accessibility disabled, ...).</summary>
    public string? Status { get; private set; }

    /// <summary>Registers a window (from <see cref="IPlatformWindow.A11yInit"/>); starts the bridge on first use.</summary>
    public AtSpiWindow AddWindow(A11yCallbacks callbacks)
    {
        var window = new AtSpiWindow(this, callbacks, Interlocked.Increment(ref _nextWindow));
        bool activateNow;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _windows.Add(window);
            activateNow = _active;
            _monitor ??= _mode == AccessibilityMode.Disabled ? Task.CompletedTask : Task.Run(MonitorAsync);
        }
        if (activateNow)
        {
            ActivateWindow(window);
        }
        return window;
    }

    internal void RemoveWindow(AtSpiWindow window)
    {
        bool announce;
        lock (_gate)
        {
            announce = window.HasTree && _active;
            int index = IndexInApplication(window);
            _windows.Remove(window);
            window.Clear();
            if (announce && index >= 0)
            {
                Emit(ChildrenChanged(AtSpi.RootPath, "remove", index, window.PathOf(A11yNodeId.Root)));
            }
        }
    }

    // ---- Lazy start ---------------------------------------------------------------------------

    private async Task MonitorAsync()
    {
        try
        {
            if (_mode == AccessibilityMode.Enabled && _accessibilityBusAddress is { } direct)
            {
                await ActivateAsync(direct).ConfigureAwait(false);
                return;
            }
            string? sessionAddress = _sessionBusAddress ?? DBusConnection.SessionBusAddress;
            if (sessionAddress is null)
            {
                Status = "No session bus.";
                return;
            }
            DBusConnection session = await DBusConnection.ConnectAsync(sessionAddress, _disposing.Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed)
                {
                    session.Dispose();
                    return;
                }
                _session = session;
            }
            if (_mode == AccessibilityMode.Auto)
            {
                // Follow org.a11y.Status: screen readers starting later turn it on.
                _statusWatch = await session.SubscribeAsync(
                    new DBusSignalMatch(Path: AtSpi.BusPath, Interface: AtSpi.Properties, Member: "PropertiesChanged", Arg0: AtSpi.StatusInterface),
                    message => _ = OnStatusChangedAsync(message)).ConfigureAwait(false);
                if (!await IsEnabledAsync(session).ConfigureAwait(false))
                {
                    Status = "Assistive technology is not enabled (org.a11y.Status).";
                    return;
                }
            }
            await ActivateAsync(_accessibilityBusAddress ?? await GetBusAddressAsync(session).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // Accessibility is best effort: a missing or broken bus must never take the app down.
            Status = "Accessibility bus unavailable: " + e.Message;
        }
    }

    private static async Task<bool> IsEnabledAsync(DBusConnection session)
    {
        DBusMessage reply = await session.CallAsync(AtSpi.BusName, AtSpi.BusPath, AtSpi.Properties, "GetAll", "s", AtSpi.StatusInterface).ConfigureAwait(false);
        var properties = (Dictionary<object, object>)reply.Body[0];
        return IsTrue(properties, "IsEnabled") || IsTrue(properties, "ScreenReaderEnabled");
    }

    private static bool IsTrue(Dictionary<object, object> properties, string name) =>
        properties.TryGetValue(name, out object? value) && value is DBusVariant { Innermost: true };

    private static async Task<string> GetBusAddressAsync(DBusConnection session)
    {
        DBusMessage reply = await session.CallAsync(AtSpi.BusName, AtSpi.BusPath, AtSpi.BusName, "GetAddress").ConfigureAwait(false);
        return (string)reply.Body[0];
    }

    private async Task OnStatusChangedAsync(DBusMessage message)
    {
        try
        {
            DBusConnection? session = _session;
            if (session is null || message.Body.Count < 2)
            {
                return;
            }
            bool enabled = await IsEnabledAsync(session).ConfigureAwait(false);
            bool active;
            lock (_gate)
            {
                active = _active || _activating;
            }
            if (enabled && !active)
            {
                await ActivateAsync(_accessibilityBusAddress ?? await GetBusAddressAsync(session).ConfigureAwait(false)).ConfigureAwait(false);
            }
            else if (!enabled && active)
            {
                Deactivate();
            }
        }
        catch (Exception e) when (e is DBusException or IOException or System.Net.Sockets.SocketException or InvalidCastException)
        {
            Status = "Accessibility bus unavailable: " + e.Message;
        }
    }

    private async Task ActivateAsync(string address)
    {
        lock (_gate)
        {
            if (_active || _activating || _disposed)
            {
                return;
            }
            _activating = true;
        }
        DBusConnection? bus = null;
        try
        {
            bus = await DBusConnection.ConnectAsync(address, _disposing.Token).ConfigureAwait(false);
            bus.MethodCallHandler = call => HandleCallAsync(bus, call);
            lock (_gate)
            {
                _busName = bus.UniqueName;
            }
            DBusMessage reply = await bus.CallAsync(AtSpi.RegistryName, AtSpi.RootPath, AtSpi.Socket, "Embed", "(so)",
                (object)new object[] { bus.UniqueName, new DBusObjectPath(AtSpi.RootPath) }).ConfigureAwait(false);
            AtSpiWindow[] windows;
            lock (_gate)
            {
                if (_disposed)
                {
                    bus.Dispose();
                    return;
                }
                _registryRoot = (object[])reply.Body[0];
                _bus = bus;
                _active = true;
                windows = [.. _windows];
            }
            foreach (AtSpiWindow window in windows)
            {
                ActivateWindow(window);
            }
            Status = null;
            _activated.TrySetResult();
        }
        catch
        {
            bus?.Dispose();
            throw;
        }
        finally
        {
            lock (_gate)
            {
                _activating = false;
            }
        }
    }

    private void ActivateWindow(AtSpiWindow window)
    {
        lock (_gate)
        {
            if (!_active || window.IsActive || !_windows.Contains(window))
            {
                return;
            }
            window.IsActive = true;
            // The window's callback only flips a flag and queues a redraw, so it's safe under the lock;
            // holding it keeps the first full update from overtaking this initial tree.
            A11yTreeUpdate initial = window.Callbacks.Activation();
            ApplyLocked(window, initial);
        }
    }

    private void Deactivate()
    {
        AtSpiWindow[] windows;
        DBusConnection? bus;
        lock (_gate)
        {
            if (!_active)
            {
                return;
            }
            _active = false;
            bus = _bus;
            _bus = null;
            windows = [.. _windows];
            foreach (AtSpiWindow window in windows)
            {
                window.IsActive = false;
                window.Clear();
            }
        }
        foreach (AtSpiWindow window in windows)
        {
            window.Callbacks.Deactivation();
        }
        bus?.Dispose();
    }

    // ---- Tree updates -----------------------------------------------------------------------

    internal void Apply(AtSpiWindow window, A11yTreeUpdate update)
    {
        lock (_gate)
        {
            if (window.IsActive)
            {
                ApplyLocked(window, update);
            }
        }
    }

    /// <summary>Mirrors <paramref name="update"/> and queues the events it implies. Call under the lock.</summary>
    private void ApplyLocked(AtSpiWindow window, A11yTreeUpdate update)
    {
        bool hadTree = window.HasTree;
        if (update.IsFullTree)
        {
            // Nodes the full tree doesn't mention are gone.
            var present = new HashSet<A11yNodeId>(update.Nodes.Count);
            foreach (A11yNode node in update.Nodes)
            {
                present.Add(node.Id);
            }
            foreach (A11yNodeId id in window.Nodes.Keys.ToArray())
            {
                if (!present.Contains(id))
                {
                    window.Nodes.Remove(id);
                    window.Parents.Remove(id);
                }
            }
        }
        foreach (A11yNode source in update.Nodes)
        {
            A11yNode node = source.Clone();
            if (window.Nodes.TryGetValue(node.Id, out A11yNode? old))
            {
                QueueChangeEvents(window, old, node);
            }
            window.Nodes[node.Id] = node;
            foreach (A11yNodeId child in node.Children)
            {
                window.Parents[child] = node.Id;
            }
        }
        foreach (A11yNodeId removed in update.Removed)
        {
            window.Nodes.Remove(removed);
            window.Parents.Remove(removed);
        }
        if (update.FocusChanged || update.IsFullTree)
        {
            A11yNodeId previous = window.Focus;
            window.Focus = update.Focus;
            if (hadTree && previous != update.Focus)
            {
                if (window.Nodes.ContainsKey(previous))
                {
                    Emit(StateChanged(window.PathOf(previous), "focused", false));
                }
                Emit(StateChanged(window.PathOf(update.Focus), "focused", true));
            }
        }
        foreach ((AtSpiWindow changedWindow, A11yNodeId container) in _selectionChanged)
        {
            if (changedWindow.Nodes.ContainsKey(container))
            {
                Emit(DBusMessage.Signal(changedWindow.PathOf(container), AtSpi.ObjectEvents, "SelectionChanged", AtSpi.EventSignature, "", 0, 0,
                    new DBusVariant("i", 0), EmptyProperties()));
            }
        }
        _selectionChanged.Clear();
        if (!hadTree && window.HasTree)
        {
            Emit(ChildrenChanged(AtSpi.RootPath, "add", IndexInApplication(window), window.PathOf(A11yNodeId.Root)));
        }
    }

    private readonly HashSet<(AtSpiWindow Window, A11yNodeId Container)> _selectionChanged = [];

    /// <summary>The nearest selection container above <paramref name="id"/> (AccessKit's <c>selection_container</c>).</summary>
    private static A11yNodeId? SelectionContainerOf(AtSpiWindow window, A11yNodeId id)
    {
        while (window.Parents.TryGetValue(id, out A11yNodeId parent))
        {
            if (window.Nodes.TryGetValue(parent, out A11yNode? node) && IsSelectionContainer(node))
            {
                return parent;
            }
            id = parent;
        }
        return null;
    }

    private void QueueChangeEvents(AtSpiWindow window, A11yNode old, A11yNode node)
    {
        string path = window.PathOf(node.Id);
        if (!string.Equals(Name(old), Name(node), StringComparison.Ordinal))
        {
            Emit(PropertyChange(path, "accessible-name", Name(node)));
        }
        if (!string.Equals(old.Description, node.Description, StringComparison.Ordinal))
        {
            Emit(PropertyChange(path, "accessible-description", node.Description ?? ""));
        }
        if (!old.NumericValue.Equals(node.NumericValue) || !string.Equals(old.Value, node.Value, StringComparison.Ordinal))
        {
            Emit(PropertyChange(path, "accessible-value", node.Value ?? node.NumericValue?.ToString(CultureInfo.InvariantCulture) ?? ""));
        }
        if (old.Selected != node.Selected && IsItemLike(node) && SelectionContainerOf(window, node.Id) is { } container)
        {
            // accesskit_atspi_common's emit_selection_changed: the item's container reports it, once per update.
            _selectionChanged.Add((window, container));
        }
        ulong before = StateBits(window, old, includeFocus: false);
        ulong after = StateBits(window, node, includeFocus: false);
        for (ulong changed = before ^ after; changed != 0; changed &= changed - 1)
        {
            int bit = System.Numerics.BitOperations.TrailingZeroCount(changed);
            if (StateName((AtSpi.State)bit) is { } name)
            {
                Emit(StateChanged(path, name, (after & (1UL << bit)) != 0));
            }
        }
        // Children: removals (at their old index) first, then additions (at their new index).
        IReadOnlyList<A11yNodeId> oldChildren = old.Children;
        IReadOnlyList<A11yNodeId> newChildren = node.Children;
        if (!oldChildren.SequenceEqual(newChildren))
        {
            var kept = new HashSet<A11yNodeId>(newChildren);
            for (int i = oldChildren.Count - 1; i >= 0; i--)
            {
                if (!kept.Contains(oldChildren[i]))
                {
                    Emit(ChildrenChanged(path, "remove", i, window.PathOf(oldChildren[i])));
                }
            }
            var existing = new HashSet<A11yNodeId>(oldChildren);
            for (int i = 0; i < newChildren.Count; i++)
            {
                if (!existing.Contains(newChildren[i]))
                {
                    Emit(ChildrenChanged(path, "add", i, window.PathOf(newChildren[i])));
                }
            }
        }
    }

    private static string? StateName(AtSpi.State state) => state switch
    {
        AtSpi.State.Checked => "checked",
        AtSpi.State.Indeterminate => "indeterminate",
        AtSpi.State.Expanded => "expanded",
        AtSpi.State.Collapsed => "collapsed",
        AtSpi.State.Selected => "selected",
        AtSpi.State.Enabled => "enabled",
        AtSpi.State.Sensitive => "sensitive",
        AtSpi.State.Focusable => "focusable",
        AtSpi.State.Showing => "showing",
        AtSpi.State.Visible => "visible",
        _ => null,
    };

    internal void WindowActivationChanged(AtSpiWindow window, bool active)
    {
        lock (_gate)
        {
            if (!window.IsActive || !window.HasTree)
            {
                return;
            }
            string path = window.PathOf(A11yNodeId.Root);
            Emit(StateChanged(path, "active", active));
            Emit(DBusMessage.Signal(path, AtSpi.WindowEvents, active ? "Activate" : "Deactivate", AtSpi.EventSignature,
                "", 0, 0, new DBusVariant("s", Name(window.Nodes[A11yNodeId.Root])), EmptyProperties()));
        }
    }

    // ---- Events -------------------------------------------------------------------------------

    private static Dictionary<string, DBusVariant> EmptyProperties() => [];

    private DBusMessage StateChanged(string path, string state, bool value) =>
        DBusMessage.Signal(path, AtSpi.ObjectEvents, "StateChanged", AtSpi.EventSignature, state, value ? 1 : 0, 0, new DBusVariant("i", 0), EmptyProperties());

    private DBusMessage ChildrenChanged(string path, string detail, int index, string child) =>
        DBusMessage.Signal(path, AtSpi.ObjectEvents, "ChildrenChanged", AtSpi.EventSignature, detail, index, 0, new DBusVariant("(so)", Reference(child)), EmptyProperties());

    private static DBusMessage PropertyChange(string path, string property, string value) =>
        DBusMessage.Signal(path, AtSpi.ObjectEvents, "PropertyChange", AtSpi.EventSignature, property, 0, 0, new DBusVariant("s", value), EmptyProperties());

    private void Emit(DBusMessage signal)
    {
        if (_bus is not null)
        {
            _signals.Writer.TryWrite(signal);
        }
    }

    /// <summary>Sends queued signals in order on the accessibility bus.</summary>
    private async Task PumpSignalsAsync()
    {
        try
        {
            await foreach (DBusMessage signal in _signals.Reader.ReadAllAsync(_disposing.Token).ConfigureAwait(false))
            {
                DBusConnection? bus = _bus;
                if (bus is null)
                {
                    continue;
                }
                try
                {
                    await bus.SendAsync(signal).ConfigureAwait(false);
                }
                catch (DBusException)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---- Objects ------------------------------------------------------------------------------

    private object[] Reference(string path) => [_busName, new DBusObjectPath(path)];

    private static object[] NullReference() => ["", new DBusObjectPath(AtSpi.NullPath)];

    private int IndexInApplication(AtSpiWindow window)
    {
        int index = 0;
        foreach (AtSpiWindow other in _windows)
        {
            if (other == window)
            {
                return index;
            }
            if (other.HasTree)
            {
                index++;
            }
        }
        return -1;
    }

    /// <summary>The window and node an object path names, or false for the application root and unknown paths.</summary>
    private bool TryResolve(string path, out AtSpiWindow window, out A11yNode node)
    {
        window = null!;
        node = null!;
        if (!path.StartsWith(AtSpi.ObjectPrefix, StringComparison.Ordinal))
        {
            return false;
        }
        ReadOnlySpan<char> rest = path.AsSpan(AtSpi.ObjectPrefix.Length);
        int split = rest.IndexOf('_');
        if (split < 0
            || !int.TryParse(rest[..split], NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            || !ulong.TryParse(rest[(split + 1)..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong id))
        {
            return false;
        }
        foreach (AtSpiWindow candidate in _windows)
        {
            if (candidate.Index == index && candidate.Nodes.TryGetValue(new A11yNodeId(id), out A11yNode? found))
            {
                window = candidate;
                node = found;
                return true;
            }
        }
        return false;
    }

    /// <summary>The accessible name: the label, else a label's text.</summary>
    internal static string Name(A11yNode node) => node.Label ?? (node.Role is Gpui.Role.Label or Gpui.Role.Heading or Gpui.Role.Paragraph ? node.Value : null) ?? "";

    private static string TextOf(A11yNode node) => node.Value ?? node.Label ?? "";

    private static bool HasText(A11yNode node) => node.Role is Gpui.Role.Label or Gpui.Role.Heading or Gpui.Role.Paragraph
        or Gpui.Role.TextInput or Gpui.Role.MultilineTextInput or Gpui.Role.SearchInput or Gpui.Role.PasswordInput || node.Value is not null;

    private static List<AccessibleAction> ExposedActions(A11yNode node)
    {
        var actions = new List<AccessibleAction>();
        foreach (AccessibleAction action in Enum.GetValues<AccessibleAction>())
        {
            if (node.SupportsAction(action) && AtSpi.IsExposedAction(action))
            {
                actions.Add(action);
            }
        }
        return actions;
    }

    private static List<string> Interfaces(A11yNode node)
    {
        List<string> interfaces = [AtSpi.Accessible, AtSpi.Component];
        if (ExposedActions(node).Count > 0)
        {
            interfaces.Add(AtSpi.Action);
        }
        if (HasText(node))
        {
            interfaces.Add(AtSpi.Text);
        }
        if (node.NumericValue is not null)
        {
            interfaces.Add(AtSpi.Value);
        }
        if (IsSelectionContainer(node))
        {
            interfaces.Add(AtSpi.Selection);
        }
        return interfaces;
    }

    /// <summary>Roles whose children are selected (AccessKit's <c>is_container_with_selectable_children</c>): they get <c>Selection</c>.</summary>
    private static bool IsSelectionContainer(A11yNode node) =>
        node.Role is Role.ComboBox or Role.Grid or Role.ListBox or Role.Menu or Role.MenuBar or Role.RadioGroup or Role.TabList
            or Role.Toolbar or Role.Tree;

    /// <summary>AccessKit's <c>is_item_like</c>, for the roles GPUI has.</summary>
    private static bool IsItemLike(A11yNode node) =>
        node.Role is Role.ListItem or Role.MenuItem or Role.MenuItemRadio or Role.Tab or Role.MenuItemCheckBox or Role.TreeItem
            or Role.ListBoxOption or Role.RadioButton;

    /// <summary>
    /// A selection container's items (AccessKit's <c>items</c>): item-like descendants, looking through the ones that
    /// aren't items but not into items.
    /// </summary>
    private static void Items(AtSpiWindow window, A11yNode node, List<A11yNode> items)
    {
        foreach (A11yNodeId id in node.Children)
        {
            if (!window.Nodes.TryGetValue(id, out A11yNode? child))
            {
                continue;
            }
            if (IsItemLike(child))
            {
                items.Add(child);
            }
            else
            {
                Items(window, child, items);
            }
        }
    }

    /// <summary>
    /// The <c>Selection</c> interface as accesskit_atspi_common implements it: counts and lists the selected items; selecting
    /// or deselecting a child clicks it when it is selectable (has a selected state, enabled) and clickable, and reports
    /// success at once when it already is in that state; select-all and clear-selection aren't supported.
    /// </summary>
    private DBusMessage DispatchSelection(DBusMessage call, string member, AtSpiWindow window, A11yNode node)
    {
        if (!IsSelectionContainer(node))
        {
            return Unknown(call);
        }
        var items = new List<A11yNode>();
        Items(window, node, items);
        List<A11yNode> selected = items.FindAll(item => item.Selected == true);
        A11yNode? Child(int index) =>
            index >= 0 && index < node.Children.Count && window.Nodes.TryGetValue(node.Children[index], out A11yNode? child) ? child : null;
        bool Clickable(A11yNode child) => child.SupportsAction(AccessibleAction.Click);
        bool Selectable(A11yNode child) => child.Selected is not null && !child.Disabled;
        DBusMessage Click(A11yNode child)
        {
            window.Callbacks.Action(new A11yActionRequest(child.Id, AccessibleAction.Click));
            return call.CreateReply("b", true);
        }
        DBusMessage Defunct() => call.CreateError("org.freedesktop.DBus.Error.Failed", "Defunct");
        switch (member)
        {
            case "GetSelectedChild":
            {
                int index = (int)call.Body[0];
                return ReplyOne(call, "(so)", index >= 0 && index < selected.Count ? Reference(window.PathOf(selected[index].Id)) : NullReference());
            }
            case "SelectChild":
            {
                if (Child((int)call.Body[0]) is not { } child)
                {
                    return Defunct();
                }
                return child.Selected == true ? call.CreateReply("b", true)
                    : Selectable(child) && Clickable(child) ? Click(child)
                    : call.CreateReply("b", false);
            }
            case "DeselectSelectedChild":
            {
                int index = (int)call.Body[0];
                if (index < 0 || index >= selected.Count)
                {
                    return Defunct();
                }
                return Clickable(selected[index]) ? Click(selected[index]) : call.CreateReply("b", false);
            }
            case "IsChildSelected":
                return Child((int)call.Body[0]) is { } c ? call.CreateReply("b", IsItemLike(c) && c.Selected == true) : Defunct();
            case "SelectAll" or "ClearSelection":
                return call.CreateReply("b", false);
            case "DeselectChild":
            {
                if (Child((int)call.Body[0]) is not { } child)
                {
                    return Defunct();
                }
                return child.Selected == false ? call.CreateReply("b", true)
                    : Selectable(child) && Clickable(child) ? Click(child)
                    : call.CreateReply("b", false);
            }
            default:
                return Unknown(call);
        }
    }

    private static ulong StateBits(AtSpiWindow window, A11yNode node, bool includeFocus)
    {
        ulong bits = 0;
        void Set(AtSpi.State state) => bits |= 1UL << (int)state;
        if (!node.Disabled)
        {
            Set(AtSpi.State.Enabled);
            Set(AtSpi.State.Sensitive);
        }
        if (node.Bounds.Width > 0 && node.Bounds.Height > 0)
        {
            Set(AtSpi.State.Visible);
            Set(AtSpi.State.Showing);
        }
        if (node.SupportsAction(AccessibleAction.Focus))
        {
            Set(AtSpi.State.Focusable);
        }
        if (includeFocus && window.Focus == node.Id)
        {
            Set(AtSpi.State.Focused);
        }
        if (node.Id == A11yNodeId.Root && window.WindowActive)
        {
            Set(AtSpi.State.Active);
        }
        switch (node.Toggled)
        {
            case Toggled.True:
                Set(AtSpi.State.Checkable);
                Set(AtSpi.State.Checked);
                break;
            case Toggled.Mixed:
                Set(AtSpi.State.Checkable);
                Set(AtSpi.State.Indeterminate);
                break;
            case Toggled.False:
                Set(AtSpi.State.Checkable);
                break;
            case null:
                break;
        }
        if (node.Expanded is { } expanded)
        {
            Set(AtSpi.State.Expandable);
            Set(expanded ? AtSpi.State.Expanded : AtSpi.State.Collapsed);
        }
        if (node.Selected is { } selected)
        {
            Set(AtSpi.State.Selectable);
            if (selected)
            {
                Set(AtSpi.State.Selected);
            }
        }
        switch (node.Orientation)
        {
            case Orientation.Horizontal:
                Set(AtSpi.State.Horizontal);
                break;
            case Orientation.Vertical:
                Set(AtSpi.State.Vertical);
                break;
            case null:
                break;
        }
        switch (node.Role)
        {
            case Gpui.Role.TextInput or Gpui.Role.SearchInput or Gpui.Role.PasswordInput:
                Set(AtSpi.State.SingleLine);
                Set(AtSpi.State.Editable);
                break;
            case Gpui.Role.MultilineTextInput:
                Set(AtSpi.State.MultiLine);
                Set(AtSpi.State.Editable);
                break;
            default:
                break;
        }
        return bits;
    }

    private static uint[] StateSet(ulong bits) => [(uint)bits, (uint)(bits >> 32)];

    private (int X, int Y, int W, int H) Extents(AtSpiWindow window, A11yNode node, uint coordType)
    {
        A11yRect rect = node.Bounds;
        double x = rect.X0, y = rect.Y0;
        switch (coordType)
        {
            case AtSpi.CoordScreen:
                x += window.OriginX;
                y += window.OriginY;
                break;
            case AtSpi.CoordParent:
                if (window.Parents.TryGetValue(node.Id, out A11yNodeId parentId) && window.Nodes.TryGetValue(parentId, out A11yNode? parent))
                {
                    x -= parent.Bounds.X0;
                    y -= parent.Bounds.Y0;
                }
                else
                {
                    x += window.OriginX;
                    y += window.OriginY;
                }
                break;
            default:
                break;
        }
        return ((int)Math.Round(x), (int)Math.Round(y), (int)Math.Round(rect.Width), (int)Math.Round(rect.Height));
    }

    /// <summary>The deepest node of <paramref name="window"/> at a point in window coordinates.</summary>
    private static A11yNode? HitTest(AtSpiWindow window, A11yNode node, double x, double y)
    {
        for (int i = node.Children.Count - 1; i >= 0; i--)
        {
            if (window.Nodes.TryGetValue(node.Children[i], out A11yNode? child) && child.Bounds.Contains(x, y))
            {
                return HitTest(window, child, x, y) ?? child;
            }
        }
        return null;
    }

    // ---- Method calls -------------------------------------------------------------------------

    private async Task HandleCallAsync(DBusConnection bus, DBusMessage call)
    {
        DBusMessage reply;
        try
        {
            lock (_gate)
            {
                reply = Dispatch(call);
            }
        }
        catch (Exception e) when (e is InvalidCastException or IndexOutOfRangeException or ArgumentOutOfRangeException or KeyNotFoundException)
        {
            reply = call.CreateError("org.freedesktop.DBus.Error.InvalidArgs", e.Message);
        }
        if ((call.Flags & DBusMessageFlags.NoReplyExpected) == 0)
        {
            await bus.SendAsync(reply).ConfigureAwait(false);
        }
    }

    private DBusMessage Dispatch(DBusMessage call)
    {
        string path = call.Path ?? "";
        string member = call.Member ?? "";
        if (call.Interface == AtSpi.Introspectable && member == "Introspect")
        {
            return call.CreateReply("s", Introspect(path));
        }
        if (path == AtSpi.CachePath)
        {
            return call.Interface == AtSpi.Cache && member == "GetItems"
                ? ReplyOne(call, "a((so)(so)(so)iiassusau)", Array.Empty<object>())
                : Unknown(call);
        }
        if (path == AtSpi.RootPath)
        {
            return DispatchApplication(call, member);
        }
        if (!TryResolve(path, out AtSpiWindow window, out A11yNode node))
        {
            return call.CreateError(DBusException.UnknownObject, $"No accessible at {path}.");
        }
        return call.Interface switch
        {
            AtSpi.Properties => DispatchProperties(call, member, window, node),
            AtSpi.Accessible => DispatchAccessible(call, member, window, node),
            AtSpi.Component => DispatchComponent(call, member, window, node),
            AtSpi.Action => DispatchAction(call, member, window, node),
            AtSpi.Text => DispatchText(call, member, node),
            AtSpi.Value => Unknown(call),
            AtSpi.Selection => DispatchSelection(call, member, window, node),
            _ => Unknown(call),
        };
    }

    /// <summary>A reply with one value (an array passed to <c>CreateReply</c> would be spread into several).</summary>
    private static DBusMessage ReplyOne(DBusMessage call, string signature, object value) => call.CreateReply(signature, [value]);

    private static DBusMessage Unknown(DBusMessage call) =>
        call.CreateError(DBusException.UnknownMethod, $"No method {call.Interface}.{call.Member} here.");

    private object[] ApplicationChildren()
    {
        var children = new List<object>();
        foreach (AtSpiWindow window in _windows)
        {
            if (window.HasTree)
            {
                children.Add(Reference(window.PathOf(A11yNodeId.Root)));
            }
        }
        return [.. children];
    }

    private DBusMessage DispatchApplication(DBusMessage call, string member)
    {
        object[] children = ApplicationChildren();
        switch (call.Interface, member)
        {
            case (AtSpi.Properties, "Get"):
            {
                DBusVariant? value = ApplicationProperty((string)call.Body[0], (string)call.Body[1], children);
                return value is { } v ? call.CreateReply("v", v) : call.CreateError("org.freedesktop.DBus.Error.UnknownProperty", (string)call.Body[1]);
            }
            case (AtSpi.Properties, "GetAll"):
            {
                string iface = (string)call.Body[0];
                var all = new Dictionary<string, DBusVariant>();
                string[] names = iface == AtSpi.Application ? ["ToolkitName", "Version", "AtspiVersion", "Id"]
                    : iface == AtSpi.Accessible ? ["Name", "Description", "Parent", "ChildCount", "Locale", "AccessibleId", "HelpText"] : [];
                foreach (string name in names)
                {
                    all[name] = ApplicationProperty(iface, name, children)!.Value;
                }
                return call.CreateReply("a{sv}", all);
            }
            case (AtSpi.Properties, "Set"):
                if ((string)call.Body[0] == AtSpi.Application && (string)call.Body[1] == "Id")
                {
                    _applicationId = Convert.ToInt32(((DBusVariant)call.Body[2]).Innermost, CultureInfo.InvariantCulture);
                }
                return call.CreateReply();
            case (AtSpi.Accessible, "GetChildAtIndex"):
            {
                int index = (int)call.Body[0];
                return ReplyOne(call, "(so)", index >= 0 && index < children.Length ? children[index] : NullReference());
            }
            case (AtSpi.Accessible, "GetChildren"):
                return ReplyOne(call, "a(so)", children);
            case (AtSpi.Accessible, "GetIndexInParent"):
                return call.CreateReply("i", -1);
            case (AtSpi.Accessible, "GetRelationSet"):
                return ReplyOne(call, "a(ua(so))", Array.Empty<object>());
            case (AtSpi.Accessible, "GetRole"):
                return call.CreateReply("u", (uint)AtSpi.Role.Application);
            case (AtSpi.Accessible, "GetRoleName" or "GetLocalizedRoleName"):
                return call.CreateReply("s", AtSpi.RoleName(AtSpi.Role.Application));
            case (AtSpi.Accessible, "GetState"):
                return call.CreateReply("au", StateSet(0));
            case (AtSpi.Accessible, "GetAttributes"):
                return call.CreateReply("a{ss}", new Dictionary<string, string> { ["toolkit"] = "GPUI" });
            case (AtSpi.Accessible, "GetApplication"):
                return ReplyOne(call, "(so)", Reference(AtSpi.RootPath));
            case (AtSpi.Accessible, "GetInterfaces"):
                return ReplyOne(call, "as", new[] { AtSpi.Accessible, AtSpi.Application });
            case (AtSpi.Application, "GetLocale"):
                return call.CreateReply("s", CultureInfo.CurrentCulture.Name);
            default:
                return Unknown(call);
        }
    }

    private DBusVariant? ApplicationProperty(string iface, string name, object[] children) => (iface, name) switch
    {
        (AtSpi.Accessible, "Name") => DBusVariant.String(ApplicationName),
        (AtSpi.Accessible, "Description" or "Locale" or "AccessibleId" or "HelpText") => DBusVariant.String(""),
        (AtSpi.Accessible, "Parent") => new DBusVariant("(so)", _registryRoot),
        (AtSpi.Accessible, "ChildCount") => DBusVariant.Int32(children.Length),
        (AtSpi.Application, "ToolkitName") => DBusVariant.String("GPUI"),
        (AtSpi.Application, "Version") => DBusVariant.String("0.1"),
        (AtSpi.Application, "AtspiVersion") => DBusVariant.String("2.1"),
        (AtSpi.Application, "Id") => DBusVariant.Int32(_applicationId),
        _ => null,
    };

    private object[] ParentOf(AtSpiWindow window, A11yNode node) =>
        node.Id == A11yNodeId.Root ? Reference(AtSpi.RootPath)
        : window.Parents.TryGetValue(node.Id, out A11yNodeId parent) ? Reference(window.PathOf(parent))
        : NullReference();

    private int IndexInParent(AtSpiWindow window, A11yNode node)
    {
        if (node.Id == A11yNodeId.Root)
        {
            return IndexInApplication(window);
        }
        if (window.Parents.TryGetValue(node.Id, out A11yNodeId parentId) && window.Nodes.TryGetValue(parentId, out A11yNode? parent))
        {
            for (int i = 0; i < parent.Children.Count; i++)
            {
                if (parent.Children[i] == node.Id)
                {
                    return i;
                }
            }
        }
        return -1;
    }

    private DBusVariant? NodeProperty(string iface, string name, AtSpiWindow window, A11yNode node) => (iface, name) switch
    {
        (AtSpi.Accessible, "Name") => DBusVariant.String(Name(node)),
        (AtSpi.Accessible, "Description") => DBusVariant.String(node.Description ?? ""),
        (AtSpi.Accessible, "Parent") => new DBusVariant("(so)", ParentOf(window, node)),
        (AtSpi.Accessible, "ChildCount") => DBusVariant.Int32(node.Children.Count),
        (AtSpi.Accessible, "Locale" or "HelpText") => DBusVariant.String(""),
        (AtSpi.Accessible, "AccessibleId") => DBusVariant.String(node.AuthorId ?? ""),
        (AtSpi.Action, "NActions") => DBusVariant.Int32(ExposedActions(node).Count),
        (AtSpi.Text, "CharacterCount") => DBusVariant.Int32(Runes(TextOf(node)).Length),
        (AtSpi.Text, "CaretOffset") => DBusVariant.Int32(0),
        (AtSpi.Value, "CurrentValue") => new DBusVariant("d", node.NumericValue ?? 0),
        (AtSpi.Value, "MinimumValue") => new DBusVariant("d", node.MinNumericValue ?? double.MinValue),
        (AtSpi.Value, "MaximumValue") => new DBusVariant("d", node.MaxNumericValue ?? double.MaxValue),
        (AtSpi.Value, "MinimumIncrement") => new DBusVariant("d", node.NumericValueStep ?? 0),
        (AtSpi.Value, "Text") => DBusVariant.String(node.Value ?? ""),
        (AtSpi.Selection, "NSelectedChildren") => DBusVariant.Int32(SelectedCount(window, node)),
        _ => null,
    };

    private static int SelectedCount(AtSpiWindow window, A11yNode node)
    {
        var items = new List<A11yNode>();
        Items(window, node, items);
        return items.Count(item => item.Selected == true);
    }

    private static readonly Dictionary<string, string[]> PropertyNames = new()
    {
        [AtSpi.Accessible] = ["Name", "Description", "Parent", "ChildCount", "Locale", "AccessibleId", "HelpText"],
        [AtSpi.Action] = ["NActions"],
        [AtSpi.Text] = ["CharacterCount", "CaretOffset"],
        [AtSpi.Value] = ["CurrentValue", "MinimumValue", "MaximumValue", "MinimumIncrement", "Text"],
        [AtSpi.Component] = [],
        [AtSpi.Selection] = ["NSelectedChildren"],
    };

    private DBusMessage DispatchProperties(DBusMessage call, string member, AtSpiWindow window, A11yNode node)
    {
        string iface = (string)call.Body[0];
        switch (member)
        {
            case "Get":
            {
                DBusVariant? value = NodeProperty(iface, (string)call.Body[1], window, node);
                return value is { } v ? call.CreateReply("v", v) : call.CreateError("org.freedesktop.DBus.Error.UnknownProperty", (string)call.Body[1]);
            }
            case "GetAll":
            {
                var all = new Dictionary<string, DBusVariant>();
                if (PropertyNames.TryGetValue(iface, out string[]? names))
                {
                    foreach (string name in names)
                    {
                        all[name] = NodeProperty(iface, name, window, node)!.Value;
                    }
                }
                return call.CreateReply("a{sv}", all);
            }
            case "Set":
                if (iface == AtSpi.Value && (string)call.Body[1] == "CurrentValue")
                {
                    double value = Convert.ToDouble(((DBusVariant)call.Body[2]).Innermost, CultureInfo.InvariantCulture);
                    window.Callbacks.Action(new A11yActionRequest(node.Id, AccessibleAction.SetValue, new A11yActionData(NumericValue: value)));
                    return call.CreateReply();
                }
                return call.CreateError("org.freedesktop.DBus.Error.PropertyReadOnly", (string)call.Body[1]);
            default:
                return Unknown(call);
        }
    }

    private DBusMessage DispatchAccessible(DBusMessage call, string member, AtSpiWindow window, A11yNode node)
    {
        switch (member)
        {
            case "GetChildAtIndex":
            {
                int index = (int)call.Body[0];
                return ReplyOne(call, "(so)", index >= 0 && index < node.Children.Count ? Reference(window.PathOf(node.Children[index])) : NullReference());
            }
            case "GetChildren":
            {
                var children = new object[node.Children.Count];
                for (int i = 0; i < children.Length; i++)
                {
                    children[i] = Reference(window.PathOf(node.Children[i]));
                }
                return ReplyOne(call, "a(so)", children);
            }
            case "GetIndexInParent":
                return call.CreateReply("i", IndexInParent(window, node));
            case "GetRelationSet":
                return ReplyOne(call, "a(ua(so))", Array.Empty<object>());
            case "GetRole":
                return call.CreateReply("u", (uint)AtSpi.MapRole(node.Role));
            case "GetRoleName" or "GetLocalizedRoleName":
                return call.CreateReply("s", AtSpi.RoleName(AtSpi.MapRole(node.Role)));
            case "GetState":
                return call.CreateReply("au", StateSet(StateBits(window, node, includeFocus: true)));
            case "GetAttributes":
            {
                var attributes = new Dictionary<string, string> { ["toolkit"] = "GPUI" };
                if (node.Level is { } level)
                {
                    attributes["level"] = level.ToString(CultureInfo.InvariantCulture);
                }
                if (node.PositionInSet is { } position)
                {
                    attributes["posinset"] = (position + 1).ToString(CultureInfo.InvariantCulture);
                }
                if (node.SizeOfSet is { } size)
                {
                    attributes["setsize"] = size.ToString(CultureInfo.InvariantCulture);
                }
                if (node.Placeholder is { } placeholder)
                {
                    attributes["placeholder-text"] = placeholder;
                }
                if (node.KeyboardShortcut is { } shortcut)
                {
                    attributes["keyshortcuts"] = shortcut;
                }
                if (node.AuthorId is { } id)
                {
                    attributes["id"] = id;
                }
                return call.CreateReply("a{ss}", attributes);
            }
            case "GetApplication":
                return ReplyOne(call, "(so)", Reference(AtSpi.RootPath));
            case "GetInterfaces":
                return ReplyOne(call, "as", Interfaces(node));
            default:
                return Unknown(call);
        }
    }

    private DBusMessage DispatchComponent(DBusMessage call, string member, AtSpiWindow window, A11yNode node)
    {
        switch (member)
        {
            case "GetExtents":
            {
                (int x, int y, int w, int h) = Extents(window, node, (uint)call.Body[0]);
                return ReplyOne(call, "(iiii)", new object[] { x, y, w, h });
            }
            case "GetPosition":
            {
                (int x, int y, _, _) = Extents(window, node, (uint)call.Body[0]);
                return call.CreateReply("ii", x, y);
            }
            case "GetSize":
            {
                (_, _, int w, int h) = Extents(window, node, AtSpi.CoordWindow);
                return call.CreateReply("ii", w, h);
            }
            case "Contains":
            {
                (int x, int y, int w, int h) = Extents(window, node, (uint)call.Body[2]);
                int px = (int)call.Body[0], py = (int)call.Body[1];
                return call.CreateReply("b", px >= x && py >= y && px < x + w && py < y + h);
            }
            case "GetAccessibleAtPoint":
            {
                int px = (int)call.Body[0], py = (int)call.Body[1];
                uint coordType = (uint)call.Body[2];
                (int x, int y, _, _) = Extents(window, node, coordType);
                // Back to window coordinates, which node bounds use.
                double wx = px - x + node.Bounds.X0, wy = py - y + node.Bounds.Y0;
                A11yNode? hit = node.Bounds.Contains(wx, wy) ? HitTest(window, node, wx, wy) : null;
                return ReplyOne(call, "(so)", hit is null ? NullReference() : Reference(window.PathOf(hit.Id)));
            }
            case "GetLayer":
                return call.CreateReply("u", node.Id == A11yNodeId.Root ? AtSpi.LayerWindow : AtSpi.LayerWidget);
            case "GetMDIZOrder":
                return call.CreateReply("n", (short)0);
            case "GetAlpha":
                return call.CreateReply("d", 1.0);
            case "GrabFocus":
            {
                bool focusable = node.SupportsAction(AccessibleAction.Focus);
                if (focusable)
                {
                    window.Callbacks.Action(new A11yActionRequest(node.Id, AccessibleAction.Focus));
                }
                return call.CreateReply("b", focusable);
            }
            case "ScrollTo" or "ScrollToPoint" or "SetExtents" or "SetPosition" or "SetSize":
                return call.CreateReply("b", false);
            default:
                return Unknown(call);
        }
    }

    private DBusMessage DispatchAction(DBusMessage call, string member, AtSpiWindow window, A11yNode node)
    {
        List<AccessibleAction> actions = ExposedActions(node);
        switch (member)
        {
            case "GetActions":
            {
                var list = new object[actions.Count];
                for (int i = 0; i < list.Length; i++)
                {
                    string name = AtSpi.ActionName(actions[i]);
                    list[i] = new object[] { name, name, "" };
                }
                return ReplyOne(call, "a(sss)", list);
            }
            case "GetName" or "GetLocalizedName" or "GetDescription":
            {
                int index = (int)call.Body[0];
                return call.CreateReply("s", index >= 0 && index < actions.Count ? AtSpi.ActionName(actions[index]) : "");
            }
            case "GetKeyBinding":
                return call.CreateReply("s", node.KeyboardShortcut ?? "");
            case "DoAction":
            {
                int index = (int)call.Body[0];
                if (index < 0 || index >= actions.Count)
                {
                    return call.CreateReply("b", false);
                }
                window.Callbacks.Action(new A11yActionRequest(node.Id, actions[index]));
                return call.CreateReply("b", true);
            }
            default:
                return Unknown(call);
        }
    }

    private static string[] Runes(string text)
    {
        var runes = new List<string>(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            runes.Add(rune.ToString());
        }
        return [.. runes];
    }

    private static DBusMessage DispatchText(DBusMessage call, string member, A11yNode node)
    {
        string[] runes = Runes(TextOf(node));
        (int Start, int End) Clamp(int start, int end)
        {
            if (end < 0 || end > runes.Length)
            {
                end = runes.Length;
            }
            start = Math.Clamp(start, 0, end);
            return (start, end);
        }
        switch (member)
        {
            case "GetText":
            {
                (int start, int end) = Clamp((int)call.Body[0], (int)call.Body[1]);
                return call.CreateReply("s", string.Concat(runes[start..end]));
            }
            case "GetCharacterAtOffset":
            {
                int offset = (int)call.Body[0];
                return call.CreateReply("i", offset >= 0 && offset < runes.Length ? Rune.GetRuneAt(runes[offset], 0).Value : 0);
            }
            case "GetStringAtOffset" or "GetTextAtOffset" or "GetTextBeforeOffset" or "GetTextAfterOffset":
            {
                int offset = (int)call.Body[0];
                uint granularity = (uint)call.Body[1];
                if (member == "GetStringAtOffset" ? granularity == 0 : granularity == AtSpi.BoundaryChar)
                {
                    int at = member switch
                    {
                        "GetTextBeforeOffset" => offset - 1,
                        "GetTextAfterOffset" => offset + 1,
                        _ => offset,
                    };
                    return at >= 0 && at < runes.Length
                        ? call.CreateReply("sii", runes[at], at, at + 1)
                        : call.CreateReply("sii", "", 0, 0);
                }
                // Coarser units: the whole text is one line, sentence and paragraph.
                return call.CreateReply("sii", string.Concat(runes), 0, runes.Length);
            }
            case "GetNSelections":
                return call.CreateReply("i", 0);
            case "GetSelection":
                return call.CreateReply("ii", 0, 0);
            case "GetDefaultAttributes" or "GetDefaultAttributeSet":
                return call.CreateReply("a{ss}", new Dictionary<string, string>());
            case "GetAttributes" or "GetAttributeRun":
                return call.CreateReply("a{ss}ii", new Dictionary<string, string>(), 0, runes.Length);
            case "GetCharacterExtents" or "GetRangeExtents":
                return call.CreateReply("iiii", 0, 0, 0, 0);
            default:
                return Unknown(call);
        }
    }

    private string Introspect(string path)
    {
        var xml = new StringBuilder("<!DOCTYPE node PUBLIC \"-//freedesktop//DTD D-BUS Object Introspection 1.0//EN\" \"http://www.freedesktop.org/standards/dbus/1.0/introspect.dtd\">\n<node>\n");
        IEnumerable<string> interfaces = path == AtSpi.RootPath ? [AtSpi.Accessible, AtSpi.Application]
            : TryResolve(path, out _, out A11yNode node) ? Interfaces(node) : [];
        foreach (string iface in interfaces.Append(AtSpi.Properties).Append(AtSpi.Introspectable))
        {
            xml.Append("  <interface name=\"").Append(iface).Append("\"/>\n");
        }
        return xml.Append("</node>\n").ToString();
    }

    public void Dispose()
    {
        DBusConnection? bus, session;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _active = false;
            bus = _bus;
            session = _session;
            _bus = _session = null;
            _windows.Clear();
        }
        _disposing.Cancel();
        _signals.Writer.TryComplete();
        _statusWatch?.Dispose();
        bus?.Dispose();
        session?.Dispose();
    }
}

/// <summary>One window's mirror of its accessibility tree, as the AT-SPI bridge exposes it.</summary>
[SupportedOSPlatform("linux")]
public sealed class AtSpiWindow : IDisposable
{
    private readonly AtSpiBridge _bridge;

    internal AtSpiWindow(AtSpiBridge bridge, A11yCallbacks callbacks, int index)
    {
        _bridge = bridge;
        Callbacks = callbacks;
        Index = index;
    }

    internal A11yCallbacks Callbacks { get; }

    /// <summary>The window's number in its object paths (<c>/org/a11y/atspi/accessible/&lt;index&gt;_&lt;node&gt;</c>).</summary>
    public int Index { get; }

    // Guarded by the bridge's lock.
    internal readonly Dictionary<A11yNodeId, A11yNode> Nodes = [];
    internal readonly Dictionary<A11yNodeId, A11yNodeId> Parents = [];
    internal A11yNodeId Focus;
    internal bool IsActive;
    internal bool HasTree => Nodes.ContainsKey(A11yNodeId.Root);
    internal volatile bool WindowActive;
    private double _originX;
    private double _originY;

    internal double OriginX => Volatile.Read(ref _originX);

    internal double OriginY => Volatile.Read(ref _originY);

    public string PathOf(A11yNodeId node) => AtSpi.ObjectPrefix + Index.ToString(CultureInfo.InvariantCulture) + "_" + node;

    internal void Clear()
    {
        Nodes.Clear();
        Parents.Clear();
        Focus = A11yNodeId.Root;
    }

    /// <summary>Mirrors a tree update (from <see cref="IPlatformWindow.A11yTreeUpdate"/>, on the foreground thread).</summary>
    public void Update(A11yTreeUpdate update) => _bridge.Apply(this, update);

    /// <summary>Where the window's content area is on screen, in device pixels.</summary>
    public void SetScreenOrigin(double x, double y)
    {
        Volatile.Write(ref _originX, x);
        Volatile.Write(ref _originY, y);
    }

    /// <summary>The window gained or lost keyboard focus.</summary>
    public void SetWindowActive(bool active)
    {
        if (WindowActive != active)
        {
            WindowActive = active;
            _bridge.WindowActivationChanged(this, active);
        }
    }

    public void Dispose() => _bridge.RemoveWindow(this);
}
