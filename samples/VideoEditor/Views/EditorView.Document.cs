using Gpui.Samples.VideoEditor.Media;
using Gpui.Samples.VideoEditor.Model;

namespace Gpui.Samples.VideoEditor.Views;

/// <summary>The file pickers project commands use (the platform's, or a fake in tests).</summary>
public interface IProjectDialogs
{
    /// <summary>A project file to open, or null when cancelled.</summary>
    Task<string?> ChooseProjectToOpen(App cx);

    /// <summary>Where to save, or null when cancelled.</summary>
    Task<string?> ChooseSavePath(App cx, string directory, string suggestedName);
}

/// <summary>The platform's open and save panels.</summary>
public sealed class PlatformDialogs : IProjectDialogs
{
    public async Task<string?> ChooseProjectToOpen(App cx) =>
        await cx.PromptForPaths(new PathPromptOptions(Files: true, Directories: false, Multiple: false, Prompt: "Open")) is [{ } path, ..] ? path : null;

    public Task<string?> ChooseSavePath(App cx, string directory, string suggestedName) => cx.PromptForNewPath(directory, suggestedName);
}

public enum SaveMode
{
    /// <summary>To the project's file (asks for one when it has none).</summary>
    Save,
    /// <summary>Asks for a new file.</summary>
    SaveAs,
}

/// <summary>Where imported files go besides the bin.</summary>
public enum DropPlacement
{
    BinOnly,
    /// <summary>Each at the end of the first track that takes it (command-line files).</summary>
    AppendToTracks,
    /// <summary>One after another from the drop position (a drop on the timeline).</summary>
    AtTime,
}

public sealed partial class EditorView
{
    private Project _savedProject;
    private bool _prompting;
    private bool _closeApproved;
    private string? _windowTitle;

    /// <summary>The file the project was opened from or last saved to.</summary>
    public string? ProjectPath { get; private set; }

    public IProjectDialogs Dialogs { get; set; }

    /// <summary>Whether the project changed since it was opened or saved (undoing back to the saved state clears it).</summary>
    public bool IsDirty => !ReferenceEquals(Project, _savedProject);

    /// <summary>The name shown in the title: the file's name, else the project's.</summary>
    public string DocumentName => ProjectPath is { } path ? Path.GetFileNameWithoutExtension(path) : Project.Name;

    /// <summary>The latest import/open/save started from the UI (tests wait on it).</summary>
    public Task? PendingWork { get; private set; }

    /// <summary>Whether the in-window File menu is open.</summary>
    public bool FileMenuOpen { get; set; }

    /// <summary>The window title for the style: macOS "Name — Edited", Windows "*Name - Video Editor".</summary>
    public string WindowTitle(Theme theme) => theme.IsWindows
        ? (IsDirty ? "*" : "") + DocumentName + " - Video Editor"
        : DocumentName + (IsDirty ? " — Edited" : "");

    private void UpdateWindowTitle(Window window, Theme theme)
    {
        string title = WindowTitle(theme);
        if (title != _windowTitle)
        {
            _windowTitle = title;
            window.SetTitle(title);
        }
    }

    // ---- Commands ---------------------------------------------------------------------------------------------

    public void NewDocument(Window window, Context<EditorView> cx) =>
        PendingWork = cx.Spawn(async (weak, acx) =>
        {
            if (await ConfirmDiscardAsync(window, weak, acx.App))
            {
                weak.Update(acx.App, (v, c) => v.ReplaceProject(DemoProject.Empty("Untitled"), null, c));
            }
        });

    public void OpenDocument(Window window, Context<EditorView> cx) =>
        PendingWork = cx.Spawn(async (weak, acx) =>
        {
            if (!await ConfirmDiscardAsync(window, weak, acx.App))
            {
                return;
            }
            IProjectDialogs? dialogs = null;
            weak.Update(acx.App, (v, _) => dialogs = v.Dialogs);
            if (dialogs is null || await dialogs.ChooseProjectToOpen(acx.App) is not { } path)
            {
                return;
            }
            await OpenPathAsync(path, weak, acx);
        });

    /// <summary>Reads <paramref name="path"/> on the background executor and shows it (errors go to the status line).</summary>
    public static async Task OpenPathAsync(string path, WeakEntity<EditorView> weak, AsyncApp acx)
    {
        Project? project = null;
        string? error = null;
        try
        {
            project = await acx.BackgroundExecutor.Run(() => ProjectFile.Load(path));
        }
        catch (Exception e) when (e is ProjectFileException or IOException or UnauthorizedAccessException)
        {
            error = $"Can't open {Path.GetFileName(path)}: {e.Message}";
        }
        weak.Update(acx.App, (v, c) =>
        {
            if (project is not null)
            {
                v.ReplaceProject(project, path, c);
                v.Status = $"Opened {Path.GetFileName(path)}";
            }
            else
            {
                v.Status = error;
            }
            c.Notify();
        });
    }

    public void SaveDocument(SaveMode mode, Window window, Context<EditorView> cx) =>
        PendingWork = cx.Spawn(async (weak, acx) => await SaveAsync(mode, weak, acx.App));

    /// <summary>
    /// Saves the project (asking where when it has no file, or for Save As) on the background executor. Returns
    /// whether it was saved. Media paths are written relative to the file's folder.
    /// </summary>
    public static async Task<bool> SaveAsync(SaveMode mode, WeakEntity<EditorView> weak, App app)
    {
        string? path = null, current = null;
        string name = "Untitled";
        IProjectDialogs? dialogs = null;
        Project? project = null;
        weak.Update(app, (v, _) =>
        {
            path = mode == SaveMode.Save ? v.ProjectPath : null;
            current = v.ProjectPath;
            name = v.DocumentName;
            dialogs = v.Dialogs;
            project = v.Project;
        });
        if (project is null)
        {
            return false;
        }
        if (path is null)
        {
            string folder = current is not null ? Path.GetDirectoryName(current)! : DefaultProjectFolder();
            path = await dialogs!.ChooseSavePath(app, folder, name + ProjectFile.Extension);
            if (path is null)
            {
                return false;
            }
            if (!path.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
            {
                path += ProjectFile.Extension;
            }
        }
        string target = path;
        Project snapshot = project;
        string? error = null;
        try
        {
            await app.BackgroundExecutor.Run(() =>
            {
                ProjectFile.Save(snapshot, target);
                return true;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = $"Can't save {Path.GetFileName(target)}: {e.Message}";
        }
        weak.Update(app, (v, c) =>
        {
            if (error is null)
            {
                v.ProjectPath = target;
                v._savedProject = snapshot;
                v.Status = $"Saved {Path.GetFileName(target)}";
            }
            else
            {
                v.Status = error;
            }
            c.Notify();
        });
        return error is null;
    }

    private static string DefaultProjectFolder()
    {
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        return string.IsNullOrEmpty(folder) || !Directory.Exists(folder) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : folder;
    }

    /// <summary>
    /// When the project has unsaved changes, asks (in the themed prompt sheet) whether to save them: Save (then saves;
    /// false if that's cancelled or fails), Don't Save, or Cancel. Returns whether the caller may go on.
    /// </summary>
    public static async Task<bool> ConfirmDiscardAsync(Window window, WeakEntity<EditorView> weak, App app)
    {
        bool dirty = false, prompting = false;
        string name = "";
        weak.Update(app, (v, _) =>
        {
            dirty = v.IsDirty;
            prompting = v._prompting;
            name = v.DocumentName;
            v._prompting = v._prompting || v.IsDirty;
            v.FileMenuOpen = false;
        });
        if (!dirty)
        {
            return true;
        }
        if (prompting)
        {
            return false;
        }
        weak.Update(app, (v, c) => v.Pause(c));
        int answer;
        try
        {
            answer = await window.Prompt(PromptLevel.Warning, $"Do you want to save the changes you made to “{name}”?",
                "Your changes will be lost if you don't save them.", [PromptButton.Ok("Save"), "Don't Save", PromptButton.Cancel()]);
        }
        finally
        {
            weak.Update(app, (v, _) => v._prompting = false);
        }
        return answer switch
        {
            0 => await SaveAsync(SaveMode.Save, weak, app),
            1 => true,
            _ => false,
        };
    }

    /// <summary>The window's close request: closes a clean project; for unsaved changes, asks first and closes after.</summary>
    private static Func<Window, App, bool> ShouldClose(WeakEntity<EditorView> weak) => (window, app) =>
    {
        bool close = true;
        weak.Update(app, (v, _) => close = v._closeApproved || !v.IsDirty);
        if (close)
        {
            return true;
        }
        _ = app.Spawn(async _ =>
        {
            if (await ConfirmDiscardAsync(window, weak, app))
            {
                weak.Update(app, (v, _) => v._closeApproved = true);
                window.Close();
            }
        });
        return false;
    };

    /// <summary>Shows another project: a fresh history, media caches and audio; the playhead at the start.</summary>
    public void ReplaceProject(Project project, string? path, Context<EditorView> cx)
    {
        Pause(cx);
        CloseExport(cx);
        History = new EditHistory(project);
        _savedProject = project;
        ProjectPath = path;
        Selected = null;
        Playhead = 0;
        ScrollSeconds = 0;
        _zoomFitted = false;
        Tab = InspectorTab.Clip;
        Status = null;
        MediaLibrary old = Media;
        Media = CreateMedia(cx);
        old.Dispose();
        _mediaGeneration++;
        Audio?.SetProject(project);
        cx.Notify();
    }

    // ---- File menu (in the window; macOS also gets it in the menu bar) ------------------------------------------

    private IReadOnlyList<MenuEntry> FileMenuEntries(Context<EditorView> cx)
    {
        WeakEntity<EditorView> weak = cx.WeakEntity;
        void Run(Window w, App a, Action<EditorView, Window, Context<EditorView>> action) => weak.Update(a, (v, c) => action(v, w, c));
        return
        [
            new MenuEntry("file-new", "New Project", (w, a) => Run(w, a, (v, win, c) => v.NewDocument(win, c))) { Icon = Symbol.Document, Shortcut = Controls.Shortcut("Ctrl+N") },
            new MenuEntry("file-open", "Open…", (w, a) => Run(w, a, (v, win, c) => v.OpenDocument(win, c))) { Icon = Symbol.Open, Shortcut = Controls.Shortcut("Ctrl+O") },
            MenuEntry.Separator,
            new MenuEntry("file-save", "Save", (w, a) => Run(w, a, (v, win, c) => v.SaveDocument(SaveMode.Save, win, c))) { Icon = Symbol.Disk, Shortcut = Controls.Shortcut("Ctrl+S") },
            new MenuEntry("file-save-as", "Save As…", (w, a) => Run(w, a, (v, win, c) => v.SaveDocument(SaveMode.SaveAs, win, c))) { Shortcut = Controls.Shortcut("Ctrl+Shift+S") },
            MenuEntry.Separator,
            new MenuEntry("file-import", "Import Media…", (w, a) => Run(w, a, (v, _, c) => v.PromptImport(c))) { Icon = Symbol.Import, Shortcut = Controls.Shortcut("Ctrl+I") },
            new MenuEntry("file-export", "Export…", Project.Duration > 0 ? (w, a) => Run(w, a, (v, win, c) => v.OpenExport(win, c)) : null) { Icon = Symbol.Export },
        ];
    }

    private IIntoElement RenderFileMenu(Window window, Context<EditorView> cx, Theme theme)
    {
        Bounds<Pixels> anchor = _bounds.TryGetValue("file-menu-button", out Bounds<Pixels> b) ? b : new Bounds<Pixels>(new Point<Pixels>(Px(12), Px(40)), new Size<Pixels>(Px(40), Px(28)));
        Div menu = Controls.Menu("file-menu", theme, FileMenuEntries(cx), (_, a) => cx.Entity.Update(a, (v, c) =>
        {
            v.FileMenuOpen = false;
            c.Notify();
        }), minWidth: 230);
        return Controls.ContextMenu(new Point<Pixels>(anchor.Left, anchor.Bottom + Px(4)), menu);
    }
}
