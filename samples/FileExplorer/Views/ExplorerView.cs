using Gpui.Samples.FileExplorer.Model;

namespace Gpui.Samples.FileExplorer;

/// <summary>List or icon grid.</summary>
public enum ViewMode
{
    List,
    Icons,
}

/// <summary>Whether opening a folder records a history step.</summary>
public enum HistoryStep
{
    Record,
    Skip,
}

/// <summary>How the browser starts.</summary>
public sealed record ExplorerOptions
{
    /// <summary>The folder opened first.</summary>
    public required string StartPath { get; init; }
    /// <summary>The folder the sidebar's Favorites live in (the user's home, or the demo home).</summary>
    public required string Home { get; init; }
    /// <summary>A name in <see cref="StartPath"/> to select once it is loaded.</summary>
    public string? Select { get; init; }
    /// <summary>Watch the open folder for changes (off in tests, which refresh explicitly).</summary>
    public bool WatchFileSystem { get; init; } = true;
    /// <summary>Where "Move to Trash" puts things; null for the platform's trash.</summary>
    public string? TrashDirectory { get; init; }
    /// <summary>Volumes for the sidebar; null to list the mounted ones.</summary>
    public IReadOnlyList<Place>? Locations { get; init; }
    public ViewMode Mode { get; init; } = ViewMode.List;
}

/// <summary>A confirmation or error sheet: a title, a message and up to two buttons.</summary>
internal sealed record Sheet(string Title, string Message, string ConfirmLabel, bool Destructive, Action<ExplorerView, Window, Context<ExplorerView>>? OnConfirm, string? CancelLabel = "Cancel");

/// <summary>An open context menu: where, and whether it was opened on items or on the folder background.</summary>
internal sealed record ContextMenu(Point<Pixels> Position, bool OnItems);

/// <summary>
/// The file browser window (rustyfiles' workspace and folder view, reduced to a Finder-like single pane): sidebar,
/// unified toolbar, list or icon view, preview pane and status bar. Folder reads and file operations run on the background
/// executor; results come back to the foreground executor, and a stale result (the user moved on) is dropped.
/// </summary>
public sealed partial class ExplorerView : IRender<ExplorerView>
{
    public const float RowHeight = 24;
    public const float HeaderHeight = 28;
    public const float PreviewWidth = 264;
    public const float StatusHeight = 26;
    public const float TileWidth = 112;
    public const float TileHeight = 118;

    private readonly ExplorerOptions _options;
    private int _loadGeneration;
    private int _previewGeneration;
    private FolderWatcher? _watcher;
    private Subscription? _renameBlur;
    private readonly List<Subscription> _subscriptions = [];

    private ExplorerView(ExplorerOptions options, FocusHandle listFocus, Entity<TextField> search, Entity<TextField> rename, FocusHandle dialogFocus)
    {
        _options = options;
        History = new NavigationHistory(options.StartPath);
        Mode = options.Mode;
        ListFocus = listFocus;
        Search = search;
        RenameField = rename;
        DialogFocus = dialogFocus;
        Favorites = Places.Favorites(options.Home);
        Locations = options.Locations ?? Places.Locations();
    }

    public FolderModel Folder { get; } = new();
    public NavigationHistory History { get; }
    public ViewMode Mode { get; private set; }
    public bool ShowPreview { get; private set; } = true;
    public FocusHandle ListFocus { get; }
    public FocusHandle DialogFocus { get; }
    public Entity<TextField> Search { get; }
    public Entity<TextField> RenameField { get; }
    public IReadOnlyList<Place> Favorites { get; }
    public IReadOnlyList<Place> Locations { get; }
    public string Home => _options.Home;

    /// <summary>The folder shown (or being loaded).</summary>
    public string CurrentPath => History.Current;
    public bool IsLoading { get; private set; }
    public string? LoadError { get; private set; }
    /// <summary>The item being renamed inline, if any.</summary>
    public string? RenamingPath { get; private set; }
    internal Sheet? ActiveSheet { get; private set; }
    internal ContextMenu? Menu { get; private set; }
    /// <summary>A short message in the status bar ("Copied path"), cleared by a timer.</summary>
    public string? StatusMessage { get; private set; }
    private int _statusGeneration;
    public long? AvailableSpace { get; private set; }

    /// <summary>The selected item the preview pane shows, its text, and a folder's item count.</summary>
    public string? PreviewPath { get; private set; }
    public string? PreviewText { get; private set; }
    public int? PreviewItemCount { get; private set; }
    /// <summary>An image's pixel size, read from its header.</summary>
    public (int Width, int Height)? PreviewDimensions { get; private set; }

    public UniformListScrollHandle ListScroll { get; } = new();
    public UniformListScrollHandle GridScroll { get; } = new();
    private int _gridColumns = 1;

    public static Entity<ExplorerView> Build(Window window, App cx, ExplorerOptions options)
    {
        Entity<TextField> search = cx.New(() => new TextField { FocusHandle = cx.FocusHandle(), Placeholder = "Search" });
        Entity<TextField> rename = cx.New(() => new TextField { FocusHandle = cx.FocusHandle() });
        Entity<ExplorerView> view = cx.New<ExplorerView>(vcx =>
        {
            ExplorerView explorer = new(options, cx.FocusHandle(), search, rename, cx.FocusHandle());
            explorer._subscriptions.Add(vcx.Subscribe<TextField, TextFieldChanged>(search, (v, _, e, c) => v.OnSearchChanged(e.Text, c)));
            explorer._subscriptions.Add(vcx.Subscribe<TextField, TextFieldCancelled>(search, (v, f, _, c) =>
            {
                f.Update(c, (field, fcx) => field.Clear(fcx));
                v.FocusList(window, c);
            }));
            explorer._subscriptions.Add(vcx.Subscribe<TextField, TextFieldConfirmed>(search, (v, _, _, c) =>
            {
                // Enter in the search field moves to the first match.
                if (v.Folder.Visible.Count > 0 && v.Folder.SelectedCount == 0)
                {
                    v.Folder.MoveCursorTo(0, CursorMove.Move);
                    v.AfterSelectionChange(c);
                }
                v.FocusList(window, c);
            }));
            explorer._subscriptions.Add(vcx.SubscribeIn<TextField, TextFieldConfirmed>(rename, window, (v, _, e, w, c) => v.CommitRename(e.Text, w, c)));
            explorer._subscriptions.Add(vcx.SubscribeIn<TextField, TextFieldCancelled>(rename, window, (v, _, _, w, c) => v.CancelRename(w, c)));
            explorer._renameBlur = vcx.OnBlur(rename.Read(cx).FocusHandle, window, (v, w, c) =>
            {
                if (v.RenamingPath is not null)
                {
                    v.CommitRename(v.RenameField.Read(c.App).Content, w, c);
                }
            });
            vcx.OnRelease((v, _) => v._watcher?.Dispose()).Detach();
            return explorer;
        });
        window.Focus(view.Read(cx).ListFocus);
        view.Update(cx, (v, c) => v.Load(options.StartPath, options.Select, c));
        return view;
    }

    // ---- Navigation -----------------------------------------------------------------------

    /// <summary>Opens <paramref name="path"/>; <paramref name="select"/> is selected once the listing arrives.</summary>
    public void Navigate(string path, HistoryStep step, string? select, Context<ExplorerView> cx)
    {
        if (RenamingPath is not null)
        {
            RenamingPath = null;
        }
        Menu = null;
        if (step == HistoryStep.Record)
        {
            History.Visit(path);
        }
        else
        {
            History.ReplaceCurrent(path);
        }
        Search.Update(cx, (field, fcx) => field.SetText("", new Range(0, 0), fcx));
        Load(path, select, cx);
    }

    public void GoBack(Context<ExplorerView> cx)
    {
        string left = CurrentPath;
        if (History.GoBack() is { } path)
        {
            Navigate(path, HistoryStep.Skip, ChildOf(path, left), cx);
        }
    }

    public void GoForward(Context<ExplorerView> cx)
    {
        string left = CurrentPath;
        if (History.GoForward() is { } path)
        {
            Navigate(path, HistoryStep.Skip, ChildOf(path, left), cx);
        }
    }

    /// <summary>Opens the parent folder with the folder we came from selected, as Finder does.</summary>
    public void GoUp(Context<ExplorerView> cx)
    {
        string current = Path.TrimEndingDirectorySeparator(CurrentPath);
        if (Path.GetDirectoryName(current) is { } parent)
        {
            Navigate(parent, HistoryStep.Record, current, cx);
        }
    }

    /// <summary>The full path of the direct child of <paramref name="parent"/> that leads to <paramref name="descendant"/>.</summary>
    private static string? ChildOf(string parent, string descendant)
    {
        string? child = descendant;
        while (child is not null && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(child)) is { } up)
        {
            if (NavigationHistory.PathsEqual(up, parent))
            {
                return child;
            }
            child = up;
        }
        return null;
    }

    /// <summary>Re-reads the open folder, keeping the selection.</summary>
    public void Refresh(Context<ExplorerView> cx) => Load(CurrentPath, null, cx);

    private void Load(string path, string? select, Context<ExplorerView> cx)
    {
        int generation = ++_loadGeneration;
        IsLoading = true;
        cx.Notify();
        bool sameFolder = NavigationHistory.PathsEqual(path, Folder.Path);
        if (!sameFolder || _watcher is null || !NavigationHistory.PathsEqual(_watcher.Path, path))
        {
            Watch(path, cx);
        }
        _ = cx.Spawn(async (weak, acx) =>
        {
            (DirectoryListing listing, long? space) = await acx.BackgroundExecutor.Spawn(() =>
                Task.FromResult((DirectoryLoader.Load(path), DirectoryLoader.AvailableSpace(path))));
            acx.Update(weak, (v, c) =>
            {
                if (generation != v._loadGeneration)
                {
                    return;
                }
                v.IsLoading = false;
                v.LoadError = listing.Error;
                v.AvailableSpace = space;
                bool folderChanged = !NavigationHistory.PathsEqual(path, v.Folder.Path);
                v.Folder.SetListing(path, listing.Entries);
                if (folderChanged)
                {
                    v.Folder.SetQuery(v.Search.Read(c.App).Content);
                    v.ListScroll.ScrollToItem(0, ScrollStrategy.Top);
                    v.GridScroll.ScrollToItem(0, ScrollStrategy.Top);
                }
                if (select is not null)
                {
                    v.Folder.SelectPath(Path.IsPathRooted(select) ? select : Path.Combine(path, select));
                }
                if (v.RenamingPath is not null && v.Folder.IndexOf(v.RenamingPath) < 0)
                {
                    v.RenamingPath = null;
                }
                v.AfterSelectionChange(c);
            });
        });
    }

    private void Watch(string path, Context<ExplorerView> cx)
    {
        _watcher?.Dispose();
        _watcher = null;
        if (!_options.WatchFileSystem)
        {
            return;
        }
        FolderWatcher watcher = new(path);
        _watcher = watcher;
        _ = cx.Spawn(async (weak, acx) =>
        {
            var changes = watcher.Changes;
            while (await changes.WaitToReadAsync())
            {
                // Debounce bursts (a copy writes many events) into one reload.
                await acx.Timer(TimeSpan.FromMilliseconds(250));
                while (changes.TryRead(out _))
                {
                }
                bool alive = acx.Update(weak, (v, c) =>
                {
                    if (v._watcher == watcher)
                    {
                        v.Refresh(c);
                    }
                });
                if (!alive)
                {
                    break;
                }
            }
        });
    }

    /// <summary>Opens an item: folders in place, files with the system's default app.</summary>
    public void Open(FileEntry entry, Context<ExplorerView> cx)
    {
        if (entry.IsFolder)
        {
            Navigate(entry.FullPath, HistoryStep.Record, null, cx);
        }
        else
        {
            cx.App.OpenWithSystem(entry.FullPath);
        }
    }

    public void OpenSelection(Context<ExplorerView> cx)
    {
        List<FileEntry> selected = [.. Folder.SelectedEntries];
        if (selected.Count == 1 || selected.All(e => !e.IsFolder))
        {
            foreach (FileEntry entry in selected)
            {
                Open(entry, cx);
            }
        }
        else if (selected.FirstOrDefault(e => e.IsFolder) is { } folder)
        {
            Open(folder, cx);
        }
    }

    // ---- Selection ------------------------------------------------------------------------

    public void SetMode(ViewMode mode, Context<ExplorerView> cx)
    {
        Mode = mode;
        AfterSelectionChange(cx);
    }

    public void SetShowPreview(bool show, Context<ExplorerView> cx)
    {
        ShowPreview = show;
        cx.Notify();
    }

    private void OnSearchChanged(string text, Context<ExplorerView> cx)
    {
        Folder.SetQuery(text);
        ListScroll.ScrollToItem(0, ScrollStrategy.Top);
        GridScroll.ScrollToItem(0, ScrollStrategy.Top);
        AfterSelectionChange(cx);
    }

    internal void MoveCursor(int delta, CursorMove move, Context<ExplorerView> cx)
    {
        if (RenamingPath is not null)
        {
            return;
        }
        Folder.MoveCursor(delta, move);
        AfterSelectionChange(cx);
    }

    internal int GridColumns => _gridColumns;

    /// <summary>What has been typed for type-to-select; cleared a second after the last key.</summary>
    public string TypeSelectBuffer { get; private set; } = "";
    private int _typeSelectGeneration;
    public static readonly TimeSpan TypeSelectTimeout = TimeSpan.FromSeconds(1);

    /// <summary>A printable key typed into the list: extends the type-to-select prefix and selects the first match.</summary>
    internal void TypeSelect(KeyDownEvent e, Window window, Context<ExplorerView> cx)
    {
        Keystroke key = e.Keystroke;
        if (RenamingPath is not null || key.KeyChar is not { Length: 1 } text
            || key.Modifiers.Has(Modifiers.Control) || key.Modifiers.Has(Modifiers.Alt) || key.Modifiers.Has(Modifiers.Platform)
            || char.IsControl(text[0]) || (text[0] == ' ' && TypeSelectBuffer.Length == 0))
        {
            return;
        }
        TypeSelectBuffer += text;
        int generation = ++_typeSelectGeneration;
        if (Folder.SelectByPrefix(TypeSelectBuffer))
        {
            AfterSelectionChange(cx);
        }
        window.StopPropagation();
        _ = cx.Spawn(async (weak, acx) =>
        {
            await acx.Timer(TypeSelectTimeout);
            acx.Update(weak, (v, _) =>
            {
                if (v._typeSelectGeneration == generation)
                {
                    v.TypeSelectBuffer = "";
                }
            });
        });
    }

    /// <summary>After the selection changed: scroll the cursor into view and refresh the preview.</summary>
    internal void AfterSelectionChange(Context<ExplorerView> cx)
    {
        int cursor = Folder.CursorIndex;
        if (cursor >= 0)
        {
            ListScroll.ScrollToItem(cursor);
            GridScroll.ScrollToItem(cursor / Math.Max(1, _gridColumns));
        }
        UpdatePreview(cx);
        cx.Notify();
    }

    private void UpdatePreview(Context<ExplorerView> cx)
    {
        FileEntry? entry = Folder.SingleSelection;
        if (entry?.FullPath == PreviewPath && entry is not null)
        {
            return;
        }
        int generation = ++_previewGeneration;
        PreviewPath = entry?.FullPath;
        PreviewText = null;
        PreviewItemCount = null;
        PreviewDimensions = null;
        if (entry is null)
        {
            return;
        }
        bool image = FileTypes.HasImagePreview(entry);
        bool text = FileTypes.HasTextPreview(entry) && !image;
        if (!text && !image && !entry.IsFolder)
        {
            return;
        }
        _ = cx.Spawn(async (weak, acx) =>
        {
            (string? preview, int? count, (int, int)? size) = await acx.BackgroundExecutor.Spawn(() => Task.FromResult(
                entry.IsFolder ? ((string?)null, DirectoryLoader.CountItems(entry.FullPath), ((int, int)?)null)
                : image ? (null, null, ImageInfo.ReadDimensions(entry.FullPath))
                : (TextPreview.Load(entry.FullPath), (int?)null, ((int, int)?)null)));
            acx.Update(weak, (v, c) =>
            {
                if (generation == v._previewGeneration)
                {
                    v.PreviewText = preview;
                    v.PreviewItemCount = count;
                    v.PreviewDimensions = size;
                    c.Notify();
                }
            });
        });
    }

    /// <summary>A mouse press on row <paramref name="index"/>.</summary>
    internal void PressItem(int index, MouseDownEvent e, Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        if (RenamingPath is not null)
        {
            CommitRename(RenameField.Read(cx.App).Content, window, cx);
        }
        window.Focus(ListFocus);
        if (e.Button == MouseButton.Right || (OperatingSystem.IsMacOS() && e.Modifiers.Has(Modifiers.Control)))
        {
            Folder.ContextClick(index);
            Menu = new ContextMenu(e.Position, OnItems: true);
            AfterSelectionChange(cx);
            return;
        }
        SelectGesture gesture = e.Modifiers.Has(Modifiers.Shift) ? SelectGesture.Extend
            : e.Modifiers.Has(ModifiersExtensions.Secondary) ? SelectGesture.Toggle
            : SelectGesture.Replace;
        if (gesture == SelectGesture.Replace && e.ClickCount >= 2 && index < Folder.Visible.Count)
        {
            FileEntry entry = Folder.Visible[index];
            Folder.Click(index, gesture);
            AfterSelectionChange(cx);
            Open(entry, cx);
            return;
        }
        Folder.Click(index, gesture);
        AfterSelectionChange(cx);
    }

    /// <summary>A press on the empty part of the list: clears the selection, or opens the folder's context menu.</summary>
    internal void PressBackground(MouseDownEvent e, Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        if (RenamingPath is not null)
        {
            CommitRename(RenameField.Read(cx.App).Content, window, cx);
        }
        window.Focus(ListFocus);
        if (!e.Modifiers.Has(Modifiers.Shift) && !e.Modifiers.Has(ModifiersExtensions.Secondary))
        {
            Folder.ClearSelection();
        }
        if (e.Button == MouseButton.Right)
        {
            Menu = new ContextMenu(e.Position, OnItems: false);
        }
        AfterSelectionChange(cx);
    }

    internal void CloseMenu(Context<ExplorerView> cx)
    {
        if (Menu is not null)
        {
            Menu = null;
            cx.Notify();
        }
    }

    internal void FocusList(Window window, Context<ExplorerView> cx)
    {
        window.Focus(ListFocus);
        cx.Notify();
    }

    // ---- File operations ------------------------------------------------------------------

    public void StartRename(Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        if (Folder.SingleSelection is not { } entry)
        {
            return;
        }
        RenamingPath = entry.FullPath;
        RenameField.Update(cx, (field, fcx) => field.SetText(entry.Name, new Range(0, entry.StemLength), fcx));
        window.Focus(RenameField.Read(cx.App).FocusHandle);
        AfterSelectionChange(cx);
    }

    public void CancelRename(Window window, Context<ExplorerView> cx)
    {
        if (RenamingPath is null)
        {
            return;
        }
        RenamingPath = null;
        FocusList(window, cx);
    }

    public void CommitRename(string newName, Window window, Context<ExplorerView> cx)
    {
        if (RenamingPath is not { } path)
        {
            return;
        }
        RenamingPath = null;
        if (RenameField.Read(cx.App).FocusHandle.IsFocused(window))
        {
            window.Focus(ListFocus);
        }
        cx.Notify();
        string oldName = Path.GetFileName(path);
        newName = newName.Trim();
        if (newName == oldName)
        {
            return;
        }
        if (FileOperations.ValidateName(newName) is { } error)
        {
            ShowError("Couldn't rename “" + oldName + "”", error, cx);
            return;
        }
        RunOperation("Couldn't rename “" + oldName + "”", () => FileOperations.Rename(path, newName), (v, renamed, c) => v.Load(v.CurrentPath, renamed, c), cx);
    }

    public void CreateFolder(Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        string parent = CurrentPath;
        WindowId windowId = window.Id;
        RunOperation("Couldn't create a folder", () => FileOperations.CreateFolder(parent), (v, created, c) =>
        {
            // Show the new folder at once, selected and being renamed in place; the reload that follows keeps both.
            if (DirectoryLoader.Read(created) is { } entry)
            {
                v.Folder.SetListing(parent, [.. v.Folder.Entries, entry]);
            }
            v.Folder.SelectPath(created);
            c.App.UpdateWindow(windowId, (w, _) =>
            {
                v.StartRename(w, c);
                return true;
            });
            v.Load(parent, created, c);
        }, cx);
    }

    public void TrashSelection(Context<ExplorerView> cx)
    {
        Menu = null;
        List<string> paths = [.. Folder.SelectedEntries.Select(e => e.FullPath)];
        if (paths.Count == 0 || RenamingPath is not null)
        {
            return;
        }
        string? trash = _options.TrashDirectory;
        _ = cx.Spawn(async (weak, acx) =>
        {
            string? error = await acx.BackgroundExecutor.Spawn(() =>
            {
                try
                {
                    FileOperations.MoveToTrash(paths, trash);
                    return Task.FromResult<string?>(null);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return Task.FromResult<string?>(e.Message);
                }
            });
            acx.Update(weak, (v, c) =>
            {
                v.Refresh(c);
                if (error is not null)
                {
                    v.ActiveSheet = new Sheet(
                        paths.Count == 1 ? $"“{Path.GetFileName(paths[0])}” can't be moved to the Trash." : $"{paths.Count} items can't be moved to the Trash.",
                        error + " Do you want to delete it immediately? You can't undo this action.",
                        "Delete", Destructive: true, (vv, _, cc) => vv.DeletePaths(paths, cc));
                    c.Notify();
                }
            });
        });
    }

    /// <summary>Asks, then deletes the selection permanently.</summary>
    public void ConfirmDeleteSelection(Context<ExplorerView> cx)
    {
        Menu = null;
        List<string> paths = [.. Folder.SelectedEntries.Select(e => e.FullPath)];
        if (paths.Count == 0 || RenamingPath is not null)
        {
            return;
        }
        string title = paths.Count == 1
            ? $"Are you sure you want to delete “{Path.GetFileName(paths[0])}”?"
            : $"Are you sure you want to delete these {paths.Count} items?";
        ActiveSheet = new Sheet(title, "This item will be deleted immediately. You can't undo this action.", "Delete", Destructive: true, (v, _, c) => v.DeletePaths(paths, c));
        cx.Notify();
    }

    private void DeletePaths(List<string> paths, Context<ExplorerView> cx) =>
        RunOperation("Couldn't delete", () =>
        {
            FileOperations.Delete(paths);
            return "";
        }, (v, _, c) => v.Refresh(c), cx);

    public void CopySelectedPaths(Context<ExplorerView> cx)
    {
        Menu = null;
        List<string> paths = [.. Folder.SelectedEntries.Select(e => e.FullPath)];
        if (paths.Count == 0)
        {
            paths.Add(CurrentPath);
        }
        cx.App.WriteToClipboard(new ClipboardItem(string.Join('\n', paths)));
        Flash(paths.Count == 1 ? "Copied path" : $"Copied {paths.Count} paths", cx);
    }

    /// <summary>Shows <paramref name="message"/> in the status bar for a couple of seconds.</summary>
    private void Flash(string message, Context<ExplorerView> cx)
    {
        int generation = ++_statusGeneration;
        StatusMessage = message;
        cx.Notify();
        _ = cx.Spawn(async (weak, acx) =>
        {
            await acx.Timer(TimeSpan.FromSeconds(2.5));
            acx.Update(weak, (v, c) =>
            {
                if (v._statusGeneration == generation)
                {
                    v.StatusMessage = null;
                    c.Notify();
                }
            });
        });
    }

    private void ShowError(string title, string message, Context<ExplorerView> cx)
    {
        ActiveSheet = new Sheet(title, message, "OK", Destructive: false, null, CancelLabel: null);
        cx.Notify();
    }

    /// <summary>Runs <paramref name="work"/> on the background executor, then <paramref name="done"/> or an error sheet.</summary>
    private void RunOperation(string failure, Func<string> work, Action<ExplorerView, string, Context<ExplorerView>> done, Context<ExplorerView> cx) =>
        _ = cx.Spawn(async (weak, acx) =>
        {
            (string? result, string? error) = await acx.BackgroundExecutor.Spawn(() =>
            {
                try
                {
                    return Task.FromResult<(string?, string?)>((work(), null));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return Task.FromResult<(string?, string?)>((null, e.Message));
                }
            });
            acx.Update(weak, (v, c) =>
            {
                if (error is not null)
                {
                    v.ShowError(failure, error, c);
                    v.Refresh(c);
                }
                else
                {
                    done(v, result!, c);
                }
            });
        });

    internal void ConfirmSheet(Window window, Context<ExplorerView> cx)
    {
        if (ActiveSheet is not { } sheet)
        {
            return;
        }
        ActiveSheet = null;
        window.Focus(ListFocus);
        sheet.OnConfirm?.Invoke(this, window, cx);
        cx.Notify();
    }

    internal void CancelSheet(Window window, Context<ExplorerView> cx)
    {
        ActiveSheet = null;
        window.Focus(ListFocus);
        cx.Notify();
    }

    /// <summary>The selected items' total size, for the preview pane and status bar.</summary>
    public long SelectedSize => Folder.SelectedEntries.Sum(e => e.Size);
}
