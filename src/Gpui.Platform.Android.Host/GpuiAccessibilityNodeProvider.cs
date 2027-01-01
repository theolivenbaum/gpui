using Android.OS;
using Android.Views;
using Android.Views.Accessibility;
using Gpui.Platform.Android.Accessibility;

namespace Gpui.Platform.Android.Host;

/// <summary>
/// The GPUI view's accessibility tree for TalkBack, Switch Access and UI tests: every exposed GPUI node is a virtual view
/// of <see cref="GpuiSurfaceView"/>. The mapping is <see cref="AndroidA11yAdapter"/>'s (tested on Linux); this only copies
/// its answers into <see cref="AccessibilityNodeInfo"/>s and hands it actions.
/// </summary>
internal sealed class GpuiAccessibilityNodeProvider(GpuiSurfaceView view) : AccessibilityNodeProvider
{
    private readonly AndroidA11yNodeInfo _info = new();

    private static AndroidA11yAdapter? Adapter => AndroidPlatform.Current?.Accessibility;

    public override AccessibilityNodeInfo? CreateAccessibilityNodeInfo(int virtualViewId)
    {
        if (Adapter is not { } adapter || !adapter.CreateNodeInfo(virtualViewId, _info))
        {
            if (virtualViewId == HostViewId)
            {
                // No GPUI window (yet): the plain view.
                AccessibilityNodeInfo plain = Obtain(null);
                view.OnInitializeAccessibilityNodeInfo(plain);
                return plain;
            }
            return null;
        }
        AccessibilityNodeInfo info;
        if (virtualViewId == HostViewId)
        {
            info = Obtain(null);
            view.OnInitializeAccessibilityNodeInfo(info);
        }
        else
        {
            info = Obtain(virtualViewId);
            info.PackageName = view.Context!.PackageName;
            info.SetParent(view, _info.ParentId);
            Fill(info, _info);
        }
        foreach (int child in _info.Children)
        {
            info.AddChild(view, child);
        }
        info.SetBoundsInScreen(Rect(_info.BoundsInScreen));
        info.VisibleToUser = _info.VisibleToUser;
        return info;
    }

    private AccessibilityNodeInfo Obtain(int? virtualId)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            return virtualId is { } id ? new AccessibilityNodeInfo(view, id) : new AccessibilityNodeInfo(view);
        }
#pragma warning disable CA1422 // The pre-API 30 way, used only there.
        return virtualId is { } virtualView ? AccessibilityNodeInfo.Obtain(view, virtualView)! : AccessibilityNodeInfo.Obtain(view)!;
#pragma warning restore CA1422
    }

    private static global::Android.Graphics.Rect Rect(AndroidRect r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private static void Fill(AccessibilityNodeInfo info, AndroidA11yNodeInfo source)
    {
        info.ClassName = source.ClassName;
        info.Text = source.Text;
        info.ContentDescription = source.ContentDescription;
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            info.HintText = source.HintText;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(28))
        {
            info.TooltipText = source.TooltipText;
            info.Heading = source.Heading;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            info.StateDescription = source.StateDescription;
        }
        info.ViewIdResourceName = source.ViewIdResourceName;
#pragma warning disable CA1422 // Bounds in parent: deprecated (API 29) but still read by older services.
        info.SetBoundsInParent(Rect(source.BoundsInParent));
#pragma warning restore CA1422
        info.Enabled = source.Enabled;
        info.Focusable = source.Focusable;
        info.Focused = source.Focused;
        info.AccessibilityFocused = source.AccessibilityFocused;
        info.Checkable = source.Checkable;
#pragma warning disable CA1422 // setChecked(boolean) is what API 24-35 read.
        info.Checked = source.Checked;
#pragma warning restore CA1422
        info.Selected = source.Selected;
        info.Clickable = source.Clickable;
        info.LongClickable = source.LongClickable;
        info.Editable = source.Editable;
        info.Password = source.Password;
        info.MultiLine = source.MultiLine;
        info.Scrollable = source.Scrollable;
        if (source.CollectionInfo is { } collection)
        {
#pragma warning disable CA1422 // obtain is deprecated on API 33+, where the Builder replaces it; still supported.
            info.SetCollectionInfo(AccessibilityNodeInfo.CollectionInfo.Obtain(collection.RowCount, collection.ColumnCount, collection.Hierarchical));
#pragma warning restore CA1422
        }
        if (source.CollectionItemInfo is { } item)
        {
#pragma warning disable CA1422
            info.SetCollectionItemInfo(AccessibilityNodeInfo.CollectionItemInfo.Obtain(item.RowIndex, 1, item.ColumnIndex, 1, item.Heading));
#pragma warning restore CA1422
        }
        if (source.RangeInfo is { } range)
        {
#pragma warning disable CA1422
            info.SetRangeInfo(AccessibilityNodeInfo.RangeInfo.Obtain(RangeType.Float, range.Min, range.Max, range.Current));
#pragma warning restore CA1422
        }
        foreach (AndroidA11yAction action in source.Actions)
        {
            info.AddAction(Action(action));
        }
    }

    // One Java object per action id, shared by every node info.
    private static readonly Dictionary<AndroidA11yAction, AccessibilityNodeInfo.AccessibilityAction> s_actions = [];

    private static AccessibilityNodeInfo.AccessibilityAction Action(AndroidA11yAction action)
    {
        if (!s_actions.TryGetValue(action, out AccessibilityNodeInfo.AccessibilityAction? java))
        {
            s_actions[action] = java = new AccessibilityNodeInfo.AccessibilityAction((int)action, (string?)null);
        }
        return java;
    }

    public override bool PerformAction(int virtualViewId, [global::Android.Runtime.GeneratedEnum] global::Android.Views.Accessibility.Action action, Bundle? arguments)
    {
        if (Adapter is not { } adapter)
        {
            return false;
        }
        if (virtualViewId == HostViewId && (int)action is not ((int)AndroidA11yAction.AccessibilityFocus or (int)AndroidA11yAction.ClearAccessibilityFocus))
        {
            return view.PerformAccessibilityAction(action, arguments);
        }
        string? text = arguments?.GetCharSequence(AccessibilityNodeInfo.ActionArgumentSetTextCharsequence);
        float? progress = arguments is not null && OperatingSystem.IsAndroidVersionAtLeast(24) && arguments.ContainsKey(AccessibilityNodeInfo.ActionArgumentProgressValue)
            ? arguments.GetFloat(AccessibilityNodeInfo.ActionArgumentProgressValue)
            : null;
        return adapter.PerformAction(virtualViewId, (AndroidA11yAction)(int)action, text, progress);
    }

    public override AccessibilityNodeInfo? FindFocus([global::Android.Runtime.GeneratedEnum] NodeFocus focus)
    {
        if (Adapter is not { } adapter || adapter.FindFocus(accessibility: focus == NodeFocus.Accessibility) is not { } id)
        {
            return null;
        }
        return CreateAccessibilityNodeInfo(id);
    }

    /// <summary>Sends an event sourced at a virtual view (the host view for the root) while a service listens.</summary>
    internal static void Send(View view, AndroidA11yEvent e)
    {
        if (view.Context?.GetSystemService(global::Android.Content.Context.AccessibilityService) is not AccessibilityManager { IsEnabled: true }
            || view.Parent is not { } parent)
        {
            return;
        }
        AccessibilityEvent ev;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            ev = new AccessibilityEvent { EventType = (EventTypes)(int)e.Type };
        }
        else
        {
#pragma warning disable CA1422 // The pre-API 30 way, used only there.
            ev = AccessibilityEvent.Obtain((EventTypes)(int)e.Type)!;
#pragma warning restore CA1422
        }
        ev.PackageName = view.Context!.PackageName;
        ev.SetSource(view, e.VirtualId);
        ev.ClassName = e.ClassName ?? view.Class.Name;
        if (e.Text is { } text)
        {
            ev.Text?.Add(new Java.Lang.String(text));
        }
        ev.ContentDescription = e.ContentDescription;
        if (e.Type == AndroidA11yEventType.WindowContentChanged)
        {
            ev.ContentChangeTypes = (ContentChangeTypes)(int)e.ContentChanges;
        }
        parent.RequestSendAccessibilityEvent(view, ev);
    }
}
