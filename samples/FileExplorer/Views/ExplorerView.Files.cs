using Gpui.Samples.FileExplorer.Model;

namespace Gpui.Samples.FileExplorer;

/// <summary>Files being dragged within the app (rows and tiles of a folder view).</summary>
public sealed record DraggedFiles(IReadOnlyList<string> Paths);

/// <summary>
/// The app's file clipboard: what Copy or Cut put there (an app-wide global, so every window and tab pastes it). The
/// paths also go on the system clipboard as text; when that text changes outside the app, the global no longer applies.
/// </summary>
public sealed class FileClipboard : IGlobal
{
    public IReadOnlyList<string> Paths { get; set; } = [];
    public TransferKind Kind { get; set; }
    /// <summary>The text written to the system clipboard with these paths.</summary>
    public string Text { get; set; } = "";
}

/// <summary>A copy or move waiting for an answer about names already taken at the destination.</summary>
internal sealed record ConflictPrompt(TransferJob Job, IReadOnlyList<string> Conflicts);

/// <summary>A copy or move running on the background executor.</summary>
public sealed class RunningTransfer(TransferJob job)
{
    public TransferJob Job { get; } = job;
    public TransferProgress Progress { get; } = new();
    internal CancellationTokenSource Cancellation { get; } = new();
}

public sealed partial class ExplorerView
{
    /// <summary>The transfers in flight; the status bar shows the first with its progress.</summary>
    public List<RunningTransfer> Transfers { get; } = [];
    internal ConflictPrompt? PendingConflict { get; private set; }
    public UndoStack Undo { get; } = new();
    /// <summary>How often the progress of a running transfer is redrawn.</summary>
    public static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

    private List<string> SelectedPaths() => [.. Folder.SelectedEntries.Select(e => e.FullPath)];

    // ---- Rename, new folder, trash, delete ------------------------------------------------

    public void StartRename(Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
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
        RunOperation("Couldn't rename “" + oldName + "”", () => FileOperations.Rename(path, newName), (v, renamed, c) =>
        {
            v.Undo.Push(new UndoOp.Renamed(path, renamed));
            v.Load(v.Tab, v.CurrentPath, renamed, c);
        }, cx);
    }

    public void CreateFolder(Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        string parent = CurrentPath;
        WindowId windowId = window.Id;
        RunOperation("Couldn't create a folder", () => FileOperations.CreateFolder(parent), (v, created, c) =>
        {
            v.Undo.Push(new UndoOp.CreatedFolder(created));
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
            v.Load(v.Tab, parent, created, c);
        }, cx);
    }

    /// <summary>New › Text Document: an empty "New Text Document.txt" (numbered when taken), renamed in place.</summary>
    public void CreateTextFile(Window window, Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        string parent = CurrentPath;
        WindowId windowId = window.Id;
        RunOperation("Couldn't create a file", () =>
        {
            string path = Path.Combine(parent, FileOperations.UniqueName(parent, "New Text Document.txt"));
            using (File.Create(path))
            {
            }
            return path;
        }, (v, created, c) =>
        {
            v.Undo.Push(new UndoOp.CreatedFolder(created));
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
            v.Load(v.Tab, parent, created, c);
        }, cx);
    }

    public void TrashSelection(Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        List<string> paths = SelectedPaths();
        if (paths.Count == 0 || RenamingPath is not null)
        {
            return;
        }
        string? trash = _options.TrashDirectory;
        _ = cx.Spawn(async (weak, acx) =>
        {
            (IReadOnlyList<(string, string?)>? moved, string? error) = await acx.BackgroundExecutor.Spawn(() =>
            {
                try
                {
                    return Task.FromResult<(IReadOnlyList<(string, string?)>?, string?)>((FileOperations.MoveToTrash(paths, trash), null));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return Task.FromResult<(IReadOnlyList<(string, string?)>?, string?)>((null, e.Message));
                }
            });
            acx.Update(weak, (v, c) =>
            {
                v.Refresh(c);
                if (moved is not null && moved.Any(m => m.Item2 is not null))
                {
                    v.Undo.Push(new UndoOp.Trashed(moved));
                }
                if (error is not null)
                {
                    v.ShowSheet(new SheetSpec(
                        paths.Count == 1 ? $"“{Path.GetFileName(paths[0])}” can't be moved to the Trash." : $"{paths.Count} items can't be moved to the Trash.", "Delete")
                    {
                        Message = error + " Do you want to delete it immediately? You can't undo this action.",
                        Icon = Symbol.Trash,
                        Tone = SheetTone.Destructive,
                    }, (vv, _, cc) => vv.DeletePaths(paths, cc), c);
                }
            });
        });
    }

    /// <summary>Asks, then deletes the selection permanently.</summary>
    public void ConfirmDeleteSelection(Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        List<string> paths = SelectedPaths();
        if (paths.Count == 0 || RenamingPath is not null)
        {
            return;
        }
        string title = paths.Count == 1
            ? $"Are you sure you want to delete “{Path.GetFileName(paths[0])}”?"
            : $"Are you sure you want to delete these {paths.Count} items?";
        ShowSheet(new SheetSpec(title, "Delete")
        {
            Message = "This item will be deleted immediately. You can't undo this action.",
            Icon = Symbol.Trash,
            Tone = SheetTone.Destructive,
        }, (v, _, c) => v.DeletePaths(paths, c), cx);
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
        OpenToolbarMenu = ToolbarMenu.None;
        List<string> paths = SelectedPaths();
        if (paths.Count == 0)
        {
            paths.Add(CurrentPath);
        }
        cx.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(string.Join('\n', paths)));
        Flash(paths.Count == 1 ? "Copied path" : $"Copied {paths.Count} paths", cx);
    }

    // ---- Copy, cut, paste -----------------------------------------------------------------

    /// <summary>Copy (<paramref name="kind"/> Copy) or Cut (Move) the selection onto the app's file clipboard.</summary>
    public void PutSelectionOnClipboard(TransferKind kind, Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        List<string> paths = SelectedPaths();
        if (paths.Count == 0 || RenamingPath is not null)
        {
            return;
        }
        string text = string.Join('\n', paths);
        cx.App.SetGlobal(new FileClipboard { Paths = paths, Kind = kind, Text = text });
        cx.App.WriteClipboard(ClipboardKind.Standard, new ClipboardItem(text));
        string what = paths.Count == 1 ? $"“{Path.GetFileName(paths[0])}”" : $"{paths.Count} items";
        Flash(kind == TransferKind.Copy ? $"Copied {what}" : $"Cut {what}", cx);
    }

    /// <summary>
    /// What Paste would paste: the app's file clipboard while the system clipboard still holds its text, else absolute
    /// paths of existing items copied as text by another app (one per line), as a copy.
    /// </summary>
    public (IReadOnlyList<string> Paths, TransferKind Kind)? ClipboardContents(App cx)
    {
        string? text = cx.ReadClipboard(ClipboardKind.Standard)?.Text;
        if (cx.TryGlobal<FileClipboard>() is { Paths.Count: > 0 } files && (text is null || text == files.Text))
        {
            return (files.Paths, files.Kind);
        }
        if (text is null)
        {
            return null;
        }
        List<string> paths = [];
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string path = line.StartsWith("file://", StringComparison.Ordinal) ? Uri.UnescapeDataString(line[7..]) : line;
            if (!Path.IsPathFullyQualified(path) || !FileOperations.Exists(path))
            {
                return null;
            }
            paths.Add(path);
        }
        return paths.Count > 0 ? (paths, TransferKind.Copy) : null;
    }

    public bool CanPaste(App cx) => LoadError is null && ClipboardContents(cx) is not null;

    /// <summary>Whether <paramref name="path"/> was cut and waits for a paste (drawn dimmed).</summary>
    public bool IsCut(string path, App cx) =>
        cx.TryGlobal<FileClipboard>() is { Kind: TransferKind.Move } files && files.Paths.Contains(path, StringComparer.Ordinal);

    /// <summary>Pastes into the open folder: copies, or moves what was cut (<paramref name="forceMove"/>: Finder's ⌥⌘V).</summary>
    public void Paste(bool forceMove, Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        if (RenamingPath is not null || ClipboardContents(cx.App) is not { } contents || LoadError is not null)
        {
            return;
        }
        TransferKind kind = forceMove ? TransferKind.Move : contents.Kind;
        StartTransfer(new TransferJob(contents.Paths, CurrentPath, kind), cx);
    }

    // ---- Drag and drop --------------------------------------------------------------------

    /// <summary>Whether a drag of <paramref name="paths"/> may drop into <paramref name="folder"/> (not into itself, not where they already are).</summary>
    public static bool CanDropInto(IReadOnlyList<string> paths, string folder) =>
        paths.Count > 0
        && !paths.Any(p => FileTransfer.IsInsideItself(p, folder))
        && !paths.All(p => NavigationHistory.PathsEqual(FileTransfer.Parent(p), Path.TrimEndingDirectorySeparator(folder)));

    /// <summary>
    /// A drop of items dragged within the app: a move on the same volume, a copy across volumes (Finder's and Explorer's
    /// rule); Option/Alt (Ctrl on Windows and Linux too) forces a copy, Shift (or ⌘) a move.
    /// </summary>
    public void DropFiles(DraggedFiles files, string folder, Modifiers modifiers, Context<ExplorerView> cx)
    {
        if (!CanDropInto(files.Paths, folder))
        {
            return;
        }
        bool copy = modifiers.Has(Modifiers.Alt) || (!OperatingSystem.IsMacOS() && modifiers.Has(Modifiers.Control));
        bool move = modifiers.Has(Modifiers.Shift) || (OperatingSystem.IsMacOS() && modifiers.Has(Modifiers.Platform));
        TransferKind kind = copy ? TransferKind.Copy
            : move ? TransferKind.Move
            : files.Paths.All(p => FileTransfer.SameVolume(p, folder)) ? TransferKind.Move : TransferKind.Copy;
        StartTransfer(new TransferJob(files.Paths, folder, kind), cx);
    }

    /// <summary>Files dropped from another app (the OS file manager): copied, or moved with Shift.</summary>
    public void DropExternal(ExternalPaths files, string folder, Modifiers modifiers, Context<ExplorerView> cx)
    {
        List<string> paths = [.. files.Paths.Where(FileOperations.Exists)];
        if (paths.Count == 0 || paths.Any(p => FileTransfer.IsInsideItself(p, folder)))
        {
            return;
        }
        TransferKind kind = modifiers.Has(Modifiers.Shift) ? TransferKind.Move : TransferKind.Copy;
        StartTransfer(new TransferJob(paths, folder, kind), cx);
    }

    // ---- Transfers ------------------------------------------------------------------------

    /// <summary>Checks <paramref name="job"/> for name clashes (on the background executor), asks about them, then runs it.</summary>
    public void StartTransfer(TransferJob job, Context<ExplorerView> cx)
    {
        _ = cx.Spawn(async (weak, acx) =>
        {
            IReadOnlyList<string> conflicts = await acx.BackgroundExecutor.Spawn(() => Task.FromResult(FileTransfer.FindConflicts(job.Sources, job.Destination)));
            acx.Update(weak, (v, c) =>
            {
                if (conflicts.Count > 0)
                {
                    v.PendingConflict = new ConflictPrompt(job, conflicts);
                    c.Notify();
                }
                else
                {
                    v.RunTransfer(job, c);
                }
            });
        });
    }

    /// <summary>The answer to the conflict dialog; null stops the whole operation.</summary>
    public void ResolveConflict(ConflictChoice? choice, Window window, Context<ExplorerView> cx)
    {
        if (PendingConflict is not { } prompt)
        {
            return;
        }
        PendingConflict = null;
        window.Focus(ListFocus);
        if (choice is { } answer)
        {
            RunTransfer(prompt.Job with { Conflicts = answer }, cx);
        }
        cx.Notify();
    }

    /// <summary>Runs <paramref name="job"/> without the conflict check (tests watch its progress).</summary>
    internal void RunTransferNow(TransferJob job, Context<ExplorerView> cx) => RunTransfer(job, cx);

    private void RunTransfer(TransferJob job, Context<ExplorerView> cx)
    {
        RunningTransfer running = new(job);
        Transfers.Add(running);
        cx.Notify();
        CancellationToken token = running.Cancellation.Token;
        // Redraw the progress while it runs.
        _ = cx.Spawn(async (weak, acx) =>
        {
            bool active = true;
            while (active)
            {
                await acx.Timer(ProgressInterval);
                active = false;
                acx.Update(weak, (v, c) =>
                {
                    if (v.Transfers.Contains(running))
                    {
                        active = true;
                        c.Notify();
                    }
                });
            }
        });
        _ = cx.Spawn(async (weak, acx) =>
        {
            TransferResult result = await acx.BackgroundExecutor.Spawn(() => Task.FromResult(FileTransfer.Run(job, running.Progress, token)));
            acx.Update(weak, (v, c) => v.FinishTransfer(running, result, c));
        });
    }

    public void CancelTransfer(RunningTransfer transfer, Context<ExplorerView> cx)
    {
        transfer.Cancellation.Cancel();
        cx.Notify();
    }

    private void FinishTransfer(RunningTransfer running, TransferResult result, Context<ExplorerView> cx)
    {
        Transfers.Remove(running);
        TransferJob job = running.Job;
        if (result.Placed.Count > 0)
        {
            Undo.Push(job.Kind == TransferKind.Move
                ? new UndoOp.Moved(result.Placed)
                : new UndoOp.Copied([.. result.Placed.Select(p => p.Result)]));
        }
        if (job.Kind == TransferKind.Move && cx.App.TryGlobal<FileClipboard>() is { Kind: TransferKind.Move } clip
            && clip.Paths.Any(p => result.Placed.Any(r => r.Source == p)))
        {
            // A cut is used up by its paste, as in Finder and Explorer.
            cx.App.SetGlobal(new FileClipboard());
        }
        List<string> placed = [.. result.Placed.Select(p => p.Result)];
        RefreshFolder(job.Destination, placed, cx);
        if (job.Kind == TransferKind.Move)
        {
            foreach (string parent in job.Sources.Select(FileTransfer.Parent).Distinct(StringComparer.Ordinal))
            {
                if (!NavigationHistory.PathsEqual(parent, job.Destination))
                {
                    RefreshFolder(parent, null, cx);
                }
            }
        }
        if (result.Error is { } error)
        {
            ShowError(job.Kind == TransferKind.Copy ? "The copy couldn't be completed." : "The move couldn't be completed.", error, cx);
        }
        else if (result.Cancelled)
        {
            Flash(job.Kind == TransferKind.Copy ? "Copy stopped" : "Move stopped", cx);
        }
        else if (placed.Count > 0)
        {
            string what = Formatting.Items(placed.Count);
            Flash((job.Kind == TransferKind.Copy ? "Copied " : "Moved ") + what + " to “" + DisplayName(job.Destination) + "”", cx);
        }
        cx.Notify();
    }

    // ---- Undo -----------------------------------------------------------------------------

    /// <summary>Takes back the last file operation (move, copy, rename, trash, new folder).</summary>
    public void UndoLast(Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        if (RenamingPath is not null || Undo.Pop() is not { } op)
        {
            return;
        }
        string? trash = _options.TrashDirectory;
        RunOperation("Couldn't undo " + op.Name.ToLowerInvariant(), () => string.Join('\n', UndoStack.Revert(op, trash)), (v, selected, c) =>
        {
            List<string> select = [.. selected.Split('\n', StringSplitOptions.RemoveEmptyEntries)];
            foreach (ExplorerTab tab in v.Tabs)
            {
                v.Load(tab, tab.CurrentPath, null, c, ReferenceEquals(tab, v.Tab) ? select : null);
            }
            v.Flash("Undid " + op.Name, c);
        }, cx);
    }

    // ---- Status and sheets ----------------------------------------------------------------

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

    private void ShowSheet(SheetSpec spec, Action<ExplorerView, Window, Context<ExplorerView>>? onConfirm, Context<ExplorerView> cx)
    {
        Menu = null;
        OpenToolbarMenu = ToolbarMenu.None;
        ActiveSheet = new SheetRequest(spec, onConfirm);
        cx.Notify();
    }

    private void ShowError(string title, string message, Context<ExplorerView> cx) =>
        ShowSheet(new SheetSpec(title, "OK") { Message = message, Icon = Symbol.Warning, CancelLabel = null }, null, cx);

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
}
