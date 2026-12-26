using System.Diagnostics;

namespace Gpui.Samples.DiskUsage;

public enum ChartKind : byte
{
    Sunburst,
    Treemap,
}

public enum ScanState : byte
{
    Idle,
    Scanning,
    Done,
    Failed,
    Cancelled,
}

public sealed record SelectPrevious : IAction;
public sealed record SelectNext : IAction;
public sealed record ExpandSelected : IAction;
public sealed record CollapseSelected : IAction;
public sealed record ZoomIntoSelected : IAction;
public sealed record ZoomOut : IAction;
public sealed record RevealSelected : IAction;
public sealed record OpenSelected : IAction;
public sealed record TrashSelected : IAction;
public sealed record ChooseFolder : IAction;
public sealed record Rescan : IAction;
public sealed record ShowSunburst : IAction;
public sealed record ShowTreemap : IAction;
public sealed record Dismiss : IAction;

/// <summary>How the app was started: the folder to scan, demo mode, and the first chart.</summary>
public sealed record LaunchOptions(string? Path = null, bool Demo = false, ChartKind View = ChartKind.Sunburst)
{
    public static LaunchOptions Parse(string[] args)
    {
        string? path = null;
        bool demo = false;
        ChartKind view = ChartKind.Sunburst;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--demo":
                    demo = true;
                    break;
                case "--screenshot" or "--style" or "--state":
                    i++;
                    break;
                case "--view" when i + 1 < args.Length:
                    view = args[++i].Equals("treemap", StringComparison.OrdinalIgnoreCase) ? ChartKind.Treemap : ChartKind.Sunburst;
                    break;
                case { } arg when !arg.StartsWith("--", StringComparison.Ordinal):
                    path ??= arg;
                    break;
            }
        }
        return new LaunchOptions(path, demo, view);
    }
}

/// <summary>
/// The disk usage analyzer's window: a folder path field and scan controls in the toolbar, a sortable tree list on the
/// left, and a sunburst or treemap of the zoomed folder on the right, with the selection shared between them.
/// </summary>
public sealed partial class DiskUsageView : IRender<DiskUsageView>
{
    /// <summary>The list's row height in the macOS style (the theme's row height in others).</summary>
    public const float RowHeight = 26;
    private static readonly TimeSpan s_pollInterval = TimeSpan.FromMilliseconds(120);

    private readonly Entity<TextField> _pathField;
    private readonly FocusHandle _listFocus = new();
    private readonly FocusHandle _sheetFocus = new();
    private readonly UniformListScrollHandle _listScroll = new();
    private readonly SunburstChart _sunburst = new();
    private readonly TreemapChart _treemap = new();
    private readonly bool _demo;

    private CancellationTokenSource? _scanCancellation;
    private int _scanGeneration;
    private ScanProgress? _progress;
    private readonly Stopwatch _scanClock = new();
    private long _lastFiles;
    private TimeSpan _lastPoll;
    private Point<Pixels> _hoverPosition;

    public DiskUsageView(Context<DiskUsageView> cx, LaunchOptions options, ITrash trash)
    {
        Trash = trash;
        View = options.View;
        _demo = options.Demo;
        _pathField = TextField.Create(cx.App, "Folder to analyze");
        // Escape stays with the window (it stops a scan); Return scans the typed path.
        _pathField.Update(cx.App, (field, _) => field.ClaimedKeys = TextFieldKeys.Enter);
        cx.Subscribe<TextField, TextFieldSubmitted>(_pathField, (view, _, e, c) => view.StartScan(e.Text, c)).Detach();
    }

    public ITrash Trash { get; set; }
    public TreeListModel List { get; } = new();
    public FileNode? Root { get; private set; }
    public ExtensionStats Extensions { get; private set; } = ExtensionStats.Empty;

    /// <summary>The folder the chart shows (the sunburst's center, the treemap's whole area).</summary>
    public FileNode? Zoom { get; private set; }
    public FileNode? Selected { get; private set; }
    public FileNode? Hovered { get; private set; }
    public ChartKind View { get; private set; }
    public ScanState State { get; private set; }
    public ScanSnapshot Progress { get; private set; }
    public double FilesPerSecond { get; private set; }
    public string ScanPath { get; private set; } = "";
    public string Status { get; private set; } = "";
    public string? Error { get; private set; }
    public TimeSpan Elapsed { get; private set; }

    /// <summary>The item waiting for the Move to Trash confirmation, if the sheet is showing.</summary>
    public FileNode? PendingTrash { get; private set; }

    /// <summary>Bumped whenever the tree changes, so the charts rebuild their cached geometry.</summary>
    public int TreeVersion { get; private set; }

    public SunburstChart Sunburst => _sunburst;
    public TreemapChart Treemap => _treemap;
    public Entity<TextField> PathField => _pathField;
    public FocusHandle ListFocus => _listFocus;

    public static void BindKeys(App cx)
    {
        Controls.BindKeys(cx);
        const string list = "DiskList";
        cx.BindKeys(
            KeyBinding.Create("up", new SelectPrevious(), list),
            KeyBinding.Create("down", new SelectNext(), list),
            KeyBinding.Create("right", new ExpandSelected(), list),
            KeyBinding.Create("left", new CollapseSelected(), list),
            KeyBinding.Create("enter", new ZoomIntoSelected(), list),
            KeyBinding.Create("secondary-up", new ZoomOut(), list),
            KeyBinding.Create("secondary-down", new OpenSelected(), list),
            KeyBinding.Create("secondary-backspace", new TrashSelected(), list),
            KeyBinding.Create("delete", new TrashSelected(), list),
            KeyBinding.Create("secondary-shift-r", new RevealSelected()),
            KeyBinding.Create("secondary-o", new ChooseFolder()),
            KeyBinding.Create("secondary-r", new Rescan()),
            KeyBinding.Create("secondary-1", new ShowSunburst()),
            KeyBinding.Create("secondary-2", new ShowTreemap()),
            KeyBinding.Create("escape", new Dismiss()));
    }

    // ---- Scanning ---------------------------------------------------------------------------

    /// <summary>Starts scanning <paramref name="path"/> on the background executor, cancelling any running scan.</summary>
    public void StartScan(string path, Context<DiskUsageView> cx)
    {
        if (path.Length == 0)
        {
            return;
        }
        path = ExpandHome(path);
        CancelScan(cx, quiet: true);
        int generation = ++_scanGeneration;
        var cancellation = new CancellationTokenSource();
        var progress = new ScanProgress();
        _scanCancellation = cancellation;
        _progress = progress;
        ScanPath = path;
        State = ScanState.Scanning;
        Error = null;
        Progress = default;
        FilesPerSecond = 0;
        _lastFiles = 0;
        _lastPoll = TimeSpan.Zero;
        _scanClock.Restart();
        Hovered = null;
        Status = $"Scanning {path}…";
        _pathField.Update(cx, (field, fcx) => field.SetText(path, fcx));

        CancellationToken token = cancellation.Token;
        Gpui.Scheduler.BackgroundExecutor executor = cx.BackgroundExecutor;
        Task<ScanResult> work = executor.Spawn(() => Scanner.ScanAsync(path, progress, executor, token));
        _ = cx.Spawn(async (self, acx) =>
        {
            ScanResult? result = null;
            Exception? error = null;
            try
            {
                result = await work;
            }
            catch (Exception ex)
            {
                error = ex;
            }
            acx.Update(self, (view, vcx) => view.FinishScan(generation, result, error, vcx));
        });
        _ = cx.Spawn(async (self, acx) =>
        {
            bool running = true;
            while (running)
            {
                await acx.Timer(s_pollInterval);
                running = false;
                acx.Update(self, (view, vcx) => running = view.PollProgress(generation, vcx));
            }
        });
        cx.Notify();
    }

    /// <summary>Stops the running scan; the previous results (if any) stay.</summary>
    public void CancelScan(Context<DiskUsageView> cx, bool quiet = false)
    {
        if (State != ScanState.Scanning)
        {
            return;
        }
        _scanCancellation?.Cancel();
        _scanGeneration++;
        State = Root is null ? ScanState.Cancelled : ScanState.Done;
        if (!quiet)
        {
            Status = $"Scan of {ScanPath} cancelled.";
        }
        cx.Notify();
    }

    private bool PollProgress(int generation, Context<DiskUsageView> cx)
    {
        if (generation != _scanGeneration || State != ScanState.Scanning || _progress is null)
        {
            return false;
        }
        Progress = _progress.Snapshot();
        TimeSpan now = _scanClock.Elapsed;
        double seconds = (now - _lastPoll).TotalSeconds;
        if (seconds > 0.05)
        {
            double rate = (Progress.Files - _lastFiles) / seconds;
            FilesPerSecond = FilesPerSecond == 0 ? rate : (FilesPerSecond * 0.6) + (rate * 0.4);
            _lastFiles = Progress.Files;
            _lastPoll = now;
        }
        cx.Notify();
        return true;
    }

    private void FinishScan(int generation, ScanResult? result, Exception? error, Context<DiskUsageView> cx)
    {
        if (generation != _scanGeneration)
        {
            return;
        }
        _scanClock.Stop();
        if (_progress is not null)
        {
            Progress = _progress.Snapshot();
        }
        if (result is null)
        {
            State = error is OperationCanceledException ? ScanState.Cancelled : ScanState.Failed;
            Error = error is OperationCanceledException ? null : error?.Message ?? "The scan failed.";
            Status = Error ?? $"Scan of {ScanPath} cancelled.";
            cx.Notify();
            return;
        }
        State = ScanState.Done;
        Root = result.Root;
        Extensions = result.Extensions;
        Elapsed = result.Elapsed;
        Zoom = Root;
        Selected = null;
        Hovered = null;
        PendingTrash = null;
        List.Root = Root;
        TreeVersion++;
        _listScroll.ScrollToItem(0, ScrollStrategy.Top);
        Status = result.Errors > 0
            ? $"{Format.Items(Root.Items)} in {Format.Duration(result.Elapsed)} · {Format.Count(result.Errors)} unreadable"
            : $"{Format.Items(Root.Items)} in {Format.Duration(result.Elapsed)}";
        if (_demo && Root.Children.Count > 0)
        {
            // Demo mode opens on something interesting: the largest folder's largest entry.
            FileNode first = Root.Children[0];
            Select(first.HasChildren ? first.Children[0] : first, cx);
        }
        cx.Notify();
    }

    private static string ExpandHome(string path)
    {
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Length > 2 ? path[2..] : "");
        }
        return path;
    }

    // ---- Selection and zoom -----------------------------------------------------------------

    /// <summary>Selects <paramref name="node"/> in both the list (expanding and scrolling to it) and the chart.</summary>
    public void Select(FileNode? node, Context<DiskUsageView> cx)
    {
        Selected = node;
        if (node is not null)
        {
            List.Reveal(node);
            int index = List.IndexOf(node);
            if (index >= 0)
            {
                _listScroll.ScrollToItem(index);
            }
            // Keep the selection visible in the chart: zoom out to its folder if it lies outside the zoomed one.
            if (Zoom is not null && !node.IsWithin(Zoom))
            {
                Zoom = node.Parent ?? node;
            }
        }
        cx.Notify();
    }

    /// <summary>Makes <paramref name="node"/> the chart's center (folders with contents only).</summary>
    public void ZoomTo(FileNode node, Context<DiskUsageView> cx)
    {
        if (!node.IsDirectory || !node.HasChildren)
        {
            return;
        }
        Zoom = node;
        Hovered = null;
        cx.Notify();
    }

    public void ZoomOutOne(Context<DiskUsageView> cx)
    {
        if (Zoom?.Parent is { } parent)
        {
            Zoom = parent;
            Hovered = null;
            cx.Notify();
        }
    }

    public void SetView(ChartKind view, Context<DiskUsageView> cx)
    {
        View = view;
        Hovered = null;
        cx.Notify();
    }

    private void MoveSelection(int delta, Context<DiskUsageView> cx)
    {
        IReadOnlyList<TreeRow> rows = List.Rows;
        if (rows.Count == 0)
        {
            return;
        }
        int index = Selected is null ? -1 : List.IndexOf(Selected);
        index = Math.Clamp(index < 0 ? 0 : index + delta, 0, rows.Count - 1);
        Select(rows[index].Node, cx);
    }

    private void ExpandOrCollapse(bool expand, Context<DiskUsageView> cx)
    {
        if (Selected is not { } node)
        {
            return;
        }
        if (expand)
        {
            if (node.HasChildren && !List.IsExpanded(node))
            {
                List.SetExpanded(node, true);
            }
            else if (node.HasChildren)
            {
                Select(List.Rows[List.IndexOf(node) + 1].Node, cx);
            }
        }
        else if (List.IsExpanded(node) && node.Parent is not null)
        {
            List.SetExpanded(node, false);
        }
        else if (node.Parent is { } parent)
        {
            Select(parent, cx);
        }
        cx.Notify();
    }

    /// <summary>A click on the chart at <paramref name="position"/> (window coordinates).</summary>
    public void ChartClick(Point<Pixels> position, int clickCount, Context<DiskUsageView> cx)
    {
        if (Zoom is null)
        {
            return;
        }
        if (View == ChartKind.Sunburst)
        {
            if (_sunburst.Layout.HitsCenter(position))
            {
                ZoomOutOne(cx);
                return;
            }
            int hit = _sunburst.Layout.HitTest(position);
            if (hit < 0)
            {
                return;
            }
            FileNode node = _sunburst.Layout.Segments[hit].Node;
            Select(node, cx);
            ZoomTo(node, cx);
        }
        else
        {
            int hit = _treemap.Layout.HitTest(position);
            if (hit < 0)
            {
                return;
            }
            FileNode node = _treemap.Layout.Cells[hit].Node;
            Select(node, cx);
            if (clickCount >= 2 && (node.IsDirectory ? node : node.Parent) is { } folder && !ReferenceEquals(folder, Zoom))
            {
                ZoomTo(folder, cx);
            }
        }
    }

    public void ChartHover(Point<Pixels> position, Context<DiskUsageView> cx)
    {
        FileNode? hovered = null;
        if (Zoom is not null && State != ScanState.Scanning)
        {
            if (View == ChartKind.Sunburst)
            {
                int hit = _sunburst.Layout.HitTest(position);
                hovered = hit >= 0 ? _sunburst.Layout.Segments[hit].Node : null;
            }
            else
            {
                int hit = _treemap.Layout.HitTest(position);
                hovered = hit >= 0 ? _treemap.Layout.Cells[hit].Node : null;
            }
        }
        _hoverPosition = position;
        if (!ReferenceEquals(hovered, Hovered) || hovered is not null)
        {
            Hovered = hovered;
            cx.Notify();
        }
    }

    // ---- File actions -----------------------------------------------------------------------

    public void RevealSelection(Context<DiskUsageView> cx)
    {
        if (Selected is { } node)
        {
            cx.App.RevealPath(node.FullPath);
        }
    }

    public void OpenSelection(Context<DiskUsageView> cx)
    {
        if (Selected is { } node)
        {
            cx.App.OpenWithSystem(node.FullPath);
        }
    }

    /// <summary>Asks to move the selection to the trash (the confirmation sheet); the scan root itself can't be.</summary>
    public void RequestTrash(Window window, Context<DiskUsageView> cx)
    {
        if (Selected is not { Parent: not null } node || State == ScanState.Scanning)
        {
            return;
        }
        PendingTrash = node;
        window.Focus(_sheetFocus);
        cx.Notify();
    }

    public void CancelTrash(Window window, Context<DiskUsageView> cx)
    {
        PendingTrash = null;
        window.Focus(_listFocus);
        cx.Notify();
    }

    /// <summary>Moves the confirmed item to the trash on the background executor, then drops it from the tree.</summary>
    public void ConfirmTrash(Window window, Context<DiskUsageView> cx)
    {
        if (PendingTrash is not { } node)
        {
            return;
        }
        PendingTrash = null;
        window.Focus(_listFocus);
        string path = node.FullPath;
        ITrash trash = Trash;
        Task work = cx.BackgroundExecutor.Spawn(() =>
        {
            trash.MoveToTrash(path);
            return Task.CompletedTask;
        });
        _ = cx.Spawn(async (self, acx) =>
        {
            Exception? error = null;
            try
            {
                await work;
            }
            catch (Exception ex)
            {
                error = ex;
            }
            acx.Update(self, (view, vcx) => view.FinishTrash(node, error, vcx));
        });
        cx.Notify();
    }

    private void FinishTrash(FileNode node, Exception? error, Context<DiskUsageView> cx)
    {
        if (error is not null)
        {
            Error = $"Couldn’t move “{node.Name}” to the Trash: {error.Message}";
            Status = Error;
            cx.Notify();
            return;
        }
        FileNode? parent = node.Parent;
        long freed = node.Size;
        if (Root is null || !node.IsWithin(Root) || !node.Detach())
        {
            return;
        }
        Extensions = ExtensionStats.From(Root);
        TreeVersion++;
        List.Invalidate();
        if (Zoom is not null && (ReferenceEquals(Zoom, node) || !Zoom.IsWithin(Root)))
        {
            Zoom = parent;
        }
        Hovered = null;
        Error = null;
        Select(parent, cx);
        Status = $"Moved “{node.Name}” to the Trash · {Format.Size(freed)} freed";
        cx.Notify();
    }

    /// <summary>Shows the system folder picker and scans the chosen folder.</summary>
    public void PromptForFolder(Context<DiskUsageView> cx)
    {
        Task<IReadOnlyList<string>?> prompt = cx.App.PromptForPaths(new PathPromptOptions(Files: false, Directories: true, Multiple: false, Prompt: "Analyze"));
        _ = cx.Spawn(async (self, acx) =>
        {
            IReadOnlyList<string>? paths = null;
            try
            {
                paths = await prompt;
            }
            catch (Exception)
            {
                // No picker available (e.g. no portal or zenity): the path field still works.
            }
            if (paths is [{ } path, ..])
            {
                acx.Update(self, (view, vcx) => view.StartScan(path, vcx));
            }
        });
    }
}
