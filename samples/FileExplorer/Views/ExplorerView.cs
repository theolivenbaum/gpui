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
    /// <summary>More folders to open in tabs after the first.</summary>
    public IReadOnlyList<string> ExtraTabs { get; init; } = [];
    /// <summary>Record the bounds of rows, places and buttons in <see cref="ExplorerView.Probes"/> (tests click them).</summary>
    public bool RecordBounds { get; init; }
}

/// <summary>A confirmation or error sheet, and what confirming it does.</summary>
internal sealed record SheetRequest(SheetSpec Spec, Action<ExplorerView, Window, Context<ExplorerView>>? OnConfirm);

/// <summary>An open context menu: where, and whether it was opened on items or on the folder background.</summary>
internal sealed record ContextMenuState(Point<Pixels> Position, bool OnItems);

/// <summary>The command bar / toolbar dropdown that is open.</summary>
public enum ToolbarMenu : byte
{
    None,
    New,
    Sort,
    View,
    More,
}

/// <summary>
/// One tab: a folder with its own history, listing, selection, view mode, search and scroll position (rustyfiles'
/// workspace tabs, one pane each).
/// </summary>
public sealed class ExplorerTab
{
    private static int s_nextId;

    public ExplorerTab(string path, ViewMode mode)
    {
        History = new NavigationHistory(path);
        Mode = mode;
    }

    /// <summary>Stable across reorders, for element ids.</summary>
    public int Id { get; } = Interlocked.Increment(ref s_nextId);
    public NavigationHistory History { get; }
    public FolderModel Folder { get; } = new();
    public ViewMode Mode { get; set; }
    public string Query { get; set; } = "";
    public UniformListScrollHandle ListScroll { get; } = new();
    public UniformListScrollHandle GridScroll { get; } = new();
    public bool IsLoading { get; internal set; }
    public string? LoadError { get; internal set; }
    public long? AvailableSpace { get; internal set; }
    internal int LoadGeneration;
    public string CurrentPath => History.Current;
}

/// <summary>
/// The file browser window (rustyfiles' workspace and folder view, reduced to Finder / File Explorer): tabs, a sidebar,
/// the toolbar (macOS) or address and command bars (Windows 11), list or icon view, preview pane and status bar. Folder
/// reads and file operations run on the background executor; results come back to the foreground executor, and a stale
/// result (the user moved on) is dropped.
/// </summary>
public sealed partial class ExplorerView : IRender<ExplorerView>
{
    private readonly ExplorerOptions _options;
    private int _previewGeneration;
    private FolderWatcher? _watcher;
    private readonly List<Subscription> _subscriptions = [];
    private int _activeTab;

    private ExplorerView(ExplorerOptions options, App cx)
    {
        _options = options;
        Tabs.Add(new ExplorerTab(options.StartPath, options.Mode));
        foreach (string extra in options.ExtraTabs)
        {
            Tabs.Add(new ExplorerTab(extra, options.Mode));
        }
        ListFocus = cx.FocusHandle();
        DialogFocus = cx.FocusHandle();
        Search = TextField.Create(cx, "Search", chrome: TextFieldChrome.Search);
        RenameField = TextField.Create(cx, chrome: TextFieldChrome.Bare);
        AddressField = TextField.Create(cx);
        Favorites = Places.Favorites(options.Home);
        Locations = options.Locations ?? Places.Locations();
    }

    public List<ExplorerTab> Tabs { get; } = [];
    public int ActiveTabIndex => _activeTab;
    public ExplorerTab Tab => Tabs[_activeTab];

    public FolderModel Folder => Tab.Folder;
    public NavigationHistory History => Tab.History;
    public ViewMode Mode => Tab.Mode;
    public bool ShowPreview { get; private set; } = true;
    public FocusHandle ListFocus { get; }
    /// <summary>The focus of the open sheet or dialog.</summary>
    public FocusHandle DialogFocus { get; }
    public Entity<TextField> Search { get; }
    public Entity<TextField> RenameField { get; }
    /// <summary>The address bar's text field, shown while the path is edited (click the address bar, or Ctrl+L).</summary>
    public Entity<TextField> AddressField { get; }
    public bool EditingAddress { get; private set; }
    public IReadOnlyList<Place> Favorites { get; }
    public IReadOnlyList<Place> Locations { get; }
    public string Home => _options.Home;

    /// <summary>The folder shown (or being loaded).</summary>
    public string CurrentPath => History.Current;
    public bool IsLoading => Tab.IsLoading;
    public string? LoadError => Tab.LoadError;
    public long? AvailableSpace => Tab.AvailableSpace;
    /// <summary>The item being renamed inline, if any.</summary>
    public string? RenamingPath { get; private set; }
    internal SheetRequest? ActiveSheet { get; private set; }
    internal ContextMenuState? Menu { get; private set; }
    public ToolbarMenu OpenToolbarMenu { get; private set; }
    /// <summary>A short message in the status bar ("Copied path"), cleared by a timer.</summary>
    public string? StatusMessage { get; private set; }
    private int _statusGeneration;

    /// <summary>The selected item the preview pane shows, its text, and a folder's item count.</summary>
    public string? PreviewPath { get; private set; }
    public string? PreviewText { get; private set; }
    public int? PreviewItemCount { get; private set; }
    /// <summary>An image's pixel size, read from its header.</summary>
    public (int Width, int Height)? PreviewDimensions { get; private set; }
    /// <summary>The preview's background read is still running (screenshots wait for it).</summary>
    public bool PreviewPending { get; private set; }

    public UniformListScrollHandle ListScroll => Tab.ListScroll;
    public UniformListScrollHandle GridScroll => Tab.GridScroll;
    private int _gridColumns = 1;

    /// <summary>Bounds of named elements from the last frame, when <see cref="ExplorerOptions.RecordBounds"/> is set.</summary>
    public Dictionary<string, Bounds<Pixels>> Probes { get; } = [];

    public static Entity<ExplorerView> Build(Window window, App cx, ExplorerOptions options)
    {
        Entity<ExplorerView> view = cx.New<ExplorerView>(vcx =>
        {
            ExplorerView explorer = new(options, cx);
            Entity<TextField> search = explorer.Search, rename = explorer.RenameField, address = explorer.AddressField;
            explorer._subscriptions.Add(vcx.Subscribe<TextField, TextFieldChanged>(search, (v, _, e, c) => v.OnSearchChanged(e.Text, c)));
            explorer._subscriptions.Add(vcx.Subscribe<TextField, TextFieldCancelled>(search, (v, f, _, c) =>
            {
                f.Update(c, (field, fcx) => field.Clear(fcx));
                v.FocusList(window, c);
            }));
            explorer._subscriptions.Add(vcx.Subscribe<TextField, TextFieldSubmitted>(search, (v, _, _, c) =>
            {
                // Return in the search field moves to the first match.
                if (v.Folder.Visible.Count > 0 && v.Folder.SelectedCount == 0)
                {
                    v.Folder.MoveCursorTo(0, CursorMove.Move);
                    v.AfterSelectionChange(c);
                }
                v.FocusList(window, c);
            }));
            explorer._subscriptions.Add(vcx.SubscribeIn<TextField, TextFieldSubmitted>(rename, window, (v, _, e, w, c) => v.CommitRename(e.Text, w, c)));
            explorer._subscriptions.Add(vcx.SubscribeIn<TextField, TextFieldCancelled>(rename, window, (v, _, _, w, c) => v.CancelRename(w, c)));
            explorer._subscriptions.Add(vcx.OnBlur(rename.Read(cx).FocusHandle, window, (v, w, c) =>
            {
                if (v.RenamingPath is not null)
                {
                    v.CommitRename(v.RenameField.Read(c.App).Content, w, c);
                }
            }));
            explorer._subscriptions.Add(vcx.SubscribeIn<TextField, TextFieldSubmitted>(address, window, (v, _, e, w, c) => v.CommitAddress(e.Text, w, c)));
            explorer._subscriptions.Add(vcx.SubscribeIn<TextField, TextFieldCancelled>(address, window, (v, _, _, w, c) => v.StopEditingAddress(w, c)));
            explorer._subscriptions.Add(vcx.OnBlur(address.Read(cx).FocusHandle, window, (v, _, c) =>
            {
                v.EditingAddress = false;
                c.Notify();
            }));
            vcx.OnRelease((v, _) => v._watcher?.Dispose()).Detach();
            return explorer;
        });
        window.Focus(view.Read(cx).ListFocus);
        view.Update(cx, (v, c) =>
        {
            for (int i = 1; i < v.Tabs.Count; i++)
            {
                v.Load(v.Tabs[i], v.Tabs[i].CurrentPath, null, c);
            }
            v.Load(v.Tab, options.StartPath, options.Select, c);
            v.Watch(options.StartPath, c);
        });
        return view;
    }

    // ---- Tabs -----------------------------------------------------------------------------

    /// <summary>Opens a tab on <paramref name="path"/> (the current folder by default) and switches to it.</summary>
    public void OpenTab(string? path, Context<ExplorerView> cx)
    {
        ExplorerTab tab = new(path ?? CurrentPath, Mode);
        tab.Folder.SetSort(Folder.Sort);
        tab.Folder.SetShowHidden(Folder.ShowHidden);
        Tabs.Insert(_activeTab + 1, tab);
        ActivateTab(_activeTab + 1, cx);
    }

    /// <summary>Closes tab <paramref name="index"/>; closing the last one closes the window.</summary>
    public void CloseTab(int index, Window window, Context<ExplorerView> cx)
    {
        if (Tabs.Count <= 1)
        {
            window.Close();
            return;
        }
        int active = _activeTab;
        Tabs.RemoveAt(index);
        int next = index < active ? active - 1 : Math.Min(active, Tabs.Count - 1);
        _activeTab = -1;
        ActivateTab(next, cx);
    }

    public void ActivateTab(int index, Context<ExplorerView> cx)
    {
        index = ((index % Tabs.Count) + Tabs.Count) % Tabs.Count;
        bool changed = index != _activeTab;
        _activeTab = index;
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        RenamingPath = null;
        EditingAddress = false;
        if (changed)
        {
            Search.Update(cx, (field, fcx) => field.SetText(Tab.Query, fcx));
                PreviewPath = null;
            Watch(CurrentPath, cx);
            Load(Tab, CurrentPath, null, cx);
        }
        AfterSelectionChange(cx);
    }

    /// <summary>The tab's title: its folder's name ("Home" for the home folder, the volume's name at a root).</summary>
    public string DisplayName(string path)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(path);
        if (NavigationHistory.PathsEqual(trimmed, Path.TrimEndingDirectorySeparator(Home)))
        {
            return "Home";
        }
        if (Path.GetDirectoryName(trimmed) is null)
        {
            return Locations.FirstOrDefault(l => NavigationHistory.PathsEqual(l.Path, path))?.Name ?? path;
        }
        return Path.GetFileName(trimmed);
    }

    // ---- Navigation -----------------------------------------------------------------------

    /// <summary>Opens <paramref name="path"/>; <paramref name="select"/> is selected once the listing arrives.</summary>
    public void Navigate(string path, HistoryStep step, string? select, Context<ExplorerView> cx)
    {
        RenamingPath = null;
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        EditingAddress = false;
        if (step == HistoryStep.Record)
        {
            History.Visit(path);
        }
        else
        {
            History.ReplaceCurrent(path);
        }
        Tab.Query = "";
        Search.Update(cx, (field, fcx) => field.SetText("", new Range(0, 0), fcx));
        Watch(path, cx);
        Load(Tab, path, select, cx);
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

    public bool CanGoUp => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(CurrentPath)) is not null;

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
    public void Refresh(Context<ExplorerView> cx) => Load(Tab, CurrentPath, null, cx);

    /// <summary>Re-reads every tab showing <paramref name="folder"/> (after a paste, a drop or an undo there); the active one selects <paramref name="select"/>.</summary>
    private void RefreshFolder(string folder, IReadOnlyList<string>? select, Context<ExplorerView> cx)
    {
        foreach (ExplorerTab tab in Tabs)
        {
            if (NavigationHistory.PathsEqual(tab.CurrentPath, folder))
            {
                Load(tab, tab.CurrentPath, null, cx, ReferenceEquals(tab, Tab) ? select : null);
            }
        }
    }

    private void Load(ExplorerTab tab, string path, string? select, Context<ExplorerView> cx, IReadOnlyList<string>? selectMany = null)
    {
        int generation = ++tab.LoadGeneration;
        tab.IsLoading = true;
        cx.Notify();
        _ = cx.Spawn(async (weak, acx) =>
        {
            (DirectoryListing listing, long? space) = await acx.BackgroundExecutor.Spawn(() =>
                Task.FromResult((DirectoryLoader.Load(path), DirectoryLoader.AvailableSpace(path))));
            acx.Update(weak, (v, c) =>
            {
                if (generation != tab.LoadGeneration || !v.Tabs.Contains(tab))
                {
                    return;
                }
                tab.IsLoading = false;
                tab.LoadError = listing.Error;
                tab.AvailableSpace = space;
                bool folderChanged = !NavigationHistory.PathsEqual(path, tab.Folder.Path);
                tab.Folder.SetListing(path, listing.Entries);
                if (folderChanged)
                {
                    tab.Folder.SetQuery(tab.Query);
                    tab.ListScroll.ScrollToItem(0, ScrollStrategy.Top);
                    tab.GridScroll.ScrollToItem(0, ScrollStrategy.Top);
                }
                if (select is not null)
                {
                    tab.Folder.SelectPath(Path.IsPathRooted(select) ? select : Path.Combine(path, select));
                }
                if (selectMany is { Count: > 0 })
                {
                    tab.Folder.SelectPaths(selectMany);
                }
                if (ReferenceEquals(tab, v.Tab))
                {
                    if (v.RenamingPath is not null && v.Folder.IndexOf(v.RenamingPath) < 0)
                    {
                        v.RenamingPath = null;
                    }
                    v.AfterSelectionChange(c);
                }
                else
                {
                    c.Notify();
                }
            });
        });
    }

    private void Watch(string path, Context<ExplorerView> cx)
    {
        if (_watcher is not null && NavigationHistory.PathsEqual(_watcher.Path, path))
        {
            return;
        }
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

    // ---- Address bar ----------------------------------------------------------------------

    public void StartEditingAddress(Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        EditingAddress = true;
        string path = CurrentPath;
        AddressField.Update(cx, (field, fcx) => field.SetText(path, new Range(0, path.Length), fcx));
        window.Focus(AddressField.Read(cx.App).FocusHandle);
        cx.Notify();
    }

    public void StopEditingAddress(Window window, Context<ExplorerView> cx)
    {
        EditingAddress = false;
        FocusList(window, cx);
    }

    /// <summary>Return in the address bar: opens the typed folder (a leading "~" is the home folder), or says it can't be found.</summary>
    public void CommitAddress(string text, Window window, Context<ExplorerView> cx)
    {
        text = text.Trim();
        if (text.StartsWith('~'))
        {
            text = Home + text[1..];
        }
        string path;
        try
        {
            path = Path.GetFullPath(text, CurrentPath);
        }
        catch (ArgumentException)
        {
            path = text;
        }
        EditingAddress = false;
        window.Focus(ListFocus);
        if (Directory.Exists(path))
        {
            Navigate(path, HistoryStep.Record, null, cx);
        }
        else if (File.Exists(path) && Path.GetDirectoryName(path) is { } parent)
        {
            Navigate(parent, HistoryStep.Record, path, cx);
        }
        else
        {
            ShowError("Can't find “" + text + "”", "Check the spelling and try again.", cx);
        }
    }

    // ---- Selection ------------------------------------------------------------------------

    public void SetMode(ViewMode mode, Context<ExplorerView> cx)
    {
        Tab.Mode = mode;
        OpenToolbarMenu = ToolbarMenu.None;
        AfterSelectionChange(cx);
    }

    public void SetShowPreview(bool show, Context<ExplorerView> cx)
    {
        ShowPreview = show;
        OpenToolbarMenu = ToolbarMenu.None;
        cx.Notify();
    }

    public void SetSort(SortSpec sort, Context<ExplorerView> cx)
    {
        Folder.SetSort(sort);
        OpenToolbarMenu = ToolbarMenu.None;
        AfterSelectionChange(cx);
    }

    public void ToggleToolbarMenu(ToolbarMenu menu, Context<ExplorerView> cx)
    {
        OpenToolbarMenu = OpenToolbarMenu == menu ? ToolbarMenu.None : menu;
        Menu = null;
        cx.Notify();
    }

    private void OnSearchChanged(string text, Context<ExplorerView> cx)
    {
        Tab.Query = text;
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
        PreviewPending = false;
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
        PreviewPending = true;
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
                    v.PreviewPending = false;
                    c.Notify();
                }
            });
        });
    }

    /// <summary>A press on an already selected item of a multi-selection: the selection collapses on release unless it is dragged.</summary>
    private int _pendingCollapse = -1;

    /// <summary>A mouse press on row <paramref name="index"/>.</summary>
    internal void PressItem(int index, MouseDownEvent e, Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        _pendingCollapse = -1;
        if (RenamingPath is not null)
        {
            CommitRename(RenameField.Read(cx.App).Content, window, cx);
        }
        window.Focus(ListFocus);
        if (e.Button == MouseButton.Right || (OperatingSystem.IsMacOS() && e.Modifiers.Has(Modifiers.Control)))
        {
            Folder.ContextClick(index);
            Menu = new ContextMenuState(e.Position, OnItems: true);
            AfterSelectionChange(cx);
            return;
        }
        SelectGesture gesture = e.Modifiers.Has(Modifiers.Shift) ? SelectGesture.Extend
            : e.Modifiers.Has(ModifiersExtensions.Secondary) ? SelectGesture.Toggle
            : SelectGesture.Replace;
        if (index >= Folder.Visible.Count)
        {
            return;
        }
        FileEntry entry = Folder.Visible[index];
        if (gesture == SelectGesture.Replace && e.ClickCount >= 2)
        {
            Folder.Click(index, gesture);
            AfterSelectionChange(cx);
            Open(entry, cx);
            return;
        }
        if (gesture == SelectGesture.Replace && Folder.IsSelected(entry) && Folder.SelectedCount > 1)
        {
            // Keep the selection so it can be dragged; a plain click collapses it on release.
            _pendingCollapse = index;
            cx.Notify();
            return;
        }
        Folder.Click(index, gesture);
        AfterSelectionChange(cx);
    }

    /// <summary>The release of a press that didn't become a drag.</summary>
    internal void ReleaseItem(int index, Context<ExplorerView> cx)
    {
        if (_pendingCollapse == index && index < Folder.Visible.Count)
        {
            _pendingCollapse = -1;
            Folder.Click(index, SelectGesture.Replace);
            AfterSelectionChange(cx);
        }
    }

    /// <summary>A press on the empty part of the list: clears the selection, or opens the folder's context menu.</summary>
    internal void PressBackground(MouseDownEvent e, Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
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
            Menu = new ContextMenuState(e.Position, OnItems: false);
        }
        AfterSelectionChange(cx);
    }

    /// <summary>Opens the item context menu at <paramref name="position"/> for the current selection (the <c>--state menu</c> screenshot).</summary>
    internal void ShowContextMenuForTest(Point<Pixels> position, Context<ExplorerView> cx)
    {
        Menu = new ContextMenuState(position, OnItems: Folder.SelectedCount > 0);
        cx.Notify();
    }

    internal void CloseMenus(Context<ExplorerView> cx)
    {
        if (Menu is not null || OpenToolbarMenu != ToolbarMenu.None)
        {
            Menu = null;
            OpenToolbarMenu = ToolbarMenu.None;
            cx.Notify();
        }
    }

    internal void FocusList(Window window, Context<ExplorerView> cx)
    {
        window.Focus(ListFocus);
        cx.Notify();
    }

    /// <summary>The selected items' total size, for the preview pane and status bar.</summary>
    public long SelectedSize => Folder.SelectedEntries.Sum(e => e.Size);
}
