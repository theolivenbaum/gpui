using System.Diagnostics;
using System.Runtime.Versioning;
using Gpui.Platform.Linux.DBus;

namespace Gpui.Platform.Linux;

/// <summary>Which external program shows file dialogs.</summary>
internal enum FileDialogToolKind : byte
{
    Zenity,
    KDialog,
}

internal sealed record FileDialogTool(FileDialogToolKind Kind, string Path);

/// <summary>
/// File dialogs: the XDG desktop portal (<c>org.freedesktop.portal.FileChooser</c> over D-Bus, what
/// the Rust backend uses), else <c>zenity</c> (GTK) or <c>kdialog</c> (KDE) run as child processes.
/// Everything is awaited asynchronously, so nothing blocks the main thread.
/// </summary>
/// <remarks>
/// When there is no portal and neither tool is installed the prompts complete with null (as if
/// cancelled). <c>GPUI_FILE_DIALOG=portal|zenity|kdialog|none</c> forces one (portal: no tool fallback).
/// </remarks>
[SupportedOSPlatform("linux")]
internal static class LinuxFileDialogs
{
    private static string? Forced => Environment.GetEnvironmentVariable("GPUI_FILE_DIALOG");

    /// <summary>Whether file dialogs try the portal first (unless a tool or none is forced).</summary>
    public static bool UsePortal => Forced is not { Length: > 0 } forced || string.Equals(forced, "portal", StringComparison.OrdinalIgnoreCase);

    public static FileDialogTool? FindTool()
    {
        string? forced = Forced;
        if (string.Equals(forced, "none", StringComparison.OrdinalIgnoreCase) || string.Equals(forced, "portal", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        bool kdeFirst = string.Equals(forced, "kdialog", StringComparison.OrdinalIgnoreCase)
            || (forced is null && (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("KDE", StringComparison.OrdinalIgnoreCase));
        FileDialogToolKind[] order = kdeFirst ? [FileDialogToolKind.KDialog, FileDialogToolKind.Zenity] : [FileDialogToolKind.Zenity, FileDialogToolKind.KDialog];
        foreach (FileDialogToolKind kind in order)
        {
            string name = kind switch
            {
                FileDialogToolKind.Zenity => "zenity",
                FileDialogToolKind.KDialog => "kdialog",
            };
            if (FindOnPath(name) is { } path)
            {
                return new FileDialogTool(kind, path);
            }
        }
        return null;
    }

    private static string? FindOnPath(string name)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>The portal's open dialog, falling back to <paramref name="tool"/> when the portal is unavailable.</summary>
    public static async Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options, string parentWindow, XdgDesktopPortal? portal, FileDialogTool? tool)
    {
        if (portal is not null)
        {
            PortalReply<IReadOnlyList<string>> reply = await portal.OpenFileAsync(parentWindow, options).ConfigureAwait(false);
            switch (reply.Outcome)
            {
                case PortalOutcome.Success:
                    return reply.Value;
                case PortalOutcome.Cancelled or PortalOutcome.Failed:
                    return null;
                case PortalOutcome.Unavailable:
                    break;
            }
        }
        return await PromptForPaths(options, tool).ConfigureAwait(false);
    }

    /// <summary>The portal's save dialog, falling back to <paramref name="tool"/> when the portal is unavailable.</summary>
    public static async Task<string?> PromptForNewPath(string directory, string? suggestedName, string parentWindow, XdgDesktopPortal? portal, FileDialogTool? tool)
    {
        if (portal is not null)
        {
            PortalReply<string> reply = await portal.SaveFileAsync(parentWindow, directory, suggestedName).ConfigureAwait(false);
            switch (reply.Outcome)
            {
                case PortalOutcome.Success:
                    return reply.Value;
                case PortalOutcome.Cancelled or PortalOutcome.Failed:
                    return null;
                case PortalOutcome.Unavailable:
                    break;
            }
        }
        return await PromptForNewPath(directory, suggestedName, tool).ConfigureAwait(false);
    }

    /// <summary>
    /// Opens <paramref name="uri"/> like the Rust backend: the first of <paramref name="commands"/>
    /// (default <c>xdg-open</c>) that exits successfully, else the portal's <c>OpenURI</c>.
    /// </summary>
    /// <remarks>
    /// The commands run in <paramref name="environment"/>'s graphical session (Rust's <c>apply_to</c>) and get
    /// <paramref name="activationToken"/> as <c>XDG_ACTIVATION_TOKEN</c>; the portal gets it as <c>activation_token</c>
    /// (Rust's <c>run_open_commands</c>/<c>open_uri_internal</c>), so the opened program can take focus on Wayland.
    /// </remarks>
    public static async Task<bool> OpenUri(string uri, string parentWindow, XdgDesktopPortal? portal, IReadOnlyList<string>? commands = null,
        string? activationToken = null, GraphicalEnvironment? environment = null)
    {
        foreach (string command in commands ?? ["xdg-open"])
        {
            if (await ExitCodeAsync(command, uri, activationToken, environment).ConfigureAwait(false) == 0)
            {
                return true;
            }
        }
        return portal is not null && await portal.OpenUriAsync(parentWindow, uri, activationToken: activationToken).ConfigureAwait(false) == PortalOutcome.Success;
    }

    /// <summary>
    /// Shows <paramref name="path"/> in the file manager (Rust's <c>reveal_path</c>): the portal's
    /// <c>OpenDirectory</c> with a descriptor for it, else the first of <paramref name="commands"/>
    /// (default <c>xdg-open</c>) on its folder.
    /// </summary>
    public static async Task<bool> RevealPath(string path, string parentWindow, XdgDesktopPortal? portal, IReadOnlyList<string>? commands = null,
        string? activationToken = null, GraphicalEnvironment? environment = null)
    {
        if (portal is not null && await portal.OpenDirectoryAsync(parentWindow, path, activationToken: activationToken).ConfigureAwait(false) == PortalOutcome.Success)
        {
            return true;
        }
        string directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? "";
        foreach (string command in commands ?? ["xdg-open"])
        {
            if (await ExitCodeAsync(command, directory, activationToken, environment).ConfigureAwait(false) == 0)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Opens <paramref name="path"/> with its default application (Rust's <c>open_with_system</c>, which
    /// runs xdg-open): the first of <paramref name="commands"/> that succeeds, else the portal's
    /// <c>OpenFile</c> with a descriptor for it.
    /// </summary>
    public static async Task<bool> OpenWithSystem(string path, string parentWindow, XdgDesktopPortal? portal, IReadOnlyList<string>? commands = null,
        GraphicalEnvironment? environment = null)
    {
        foreach (string command in commands ?? ["xdg-open"])
        {
            if (await ExitCodeAsync(command, path, null, environment).ConfigureAwait(false) == 0)
            {
                return true;
            }
        }
        return portal is not null && await portal.OpenFileAsync(parentWindow, path).ConfigureAwait(false) == PortalOutcome.Success;
    }

    public static async Task<IReadOnlyList<string>?> PromptForPaths(PathPromptOptions options, FileDialogTool? tool)
    {
        if (tool is null)
        {
            return null;
        }
        List<string> args = tool.Kind switch
        {
            FileDialogToolKind.Zenity => ZenityOpenArgs(options),
            FileDialogToolKind.KDialog => KDialogOpenArgs(options),
        };
        string? output = await RunAsync(tool.Path, args).ConfigureAwait(false);
        if (output is null)
        {
            return null;
        }
        string[] paths = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return paths.Length == 0 ? null : paths;
    }

    public static async Task<string?> PromptForNewPath(string directory, string? suggestedName, FileDialogTool? tool)
    {
        if (tool is null)
        {
            return null;
        }
        string start = suggestedName is null ? directory.TrimEnd('/') + "/" : Path.Combine(directory, suggestedName);
        List<string> args = tool.Kind switch
        {
            FileDialogToolKind.Zenity => ["--file-selection", "--save", "--confirm-overwrite", "--filename=" + start],
            FileDialogToolKind.KDialog => ["--getsavefilename", start],
        };
        string? output = await RunAsync(tool.Path, args).ConfigureAwait(false);
        string? path = output?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return string.IsNullOrEmpty(path) ? null : path;
    }

    private static List<string> ZenityOpenArgs(PathPromptOptions options)
    {
        List<string> args = ["--file-selection", "--separator=\n"];
        if (options.Directories && !options.Files)
        {
            args.Add("--directory");
        }
        if (options.Multiple)
        {
            args.Add("--multiple");
        }
        if (options.Prompt is { } prompt)
        {
            args.Add("--title=" + prompt);
        }
        return args;
    }

    private static List<string> KDialogOpenArgs(PathPromptOptions options)
    {
        List<string> args = [];
        if (options.Prompt is { } prompt)
        {
            args.Add("--title");
            args.Add(prompt);
        }
        if (options.Directories && !options.Files)
        {
            args.Add("--getexistingdirectory");
            args.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }
        else
        {
            args.Add("--getopenfilename");
            args.Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (options.Multiple)
            {
                args.Add("--multiple");
                args.Add("--separate-output");
            }
        }
        return args;
    }

    /// <summary>
    /// A message dialog for <see cref="IPlatformWindow.Prompt"/>. The default answer (the Ok-kind
    /// button, else the first) is the dialog's OK button, the Cancel-kind button (else the last) its
    /// cancel button, and any others become zenity extra buttons. Closing the dialog picks cancel.
    /// </summary>
    public static async Task<int> Prompt(FileDialogTool tool, PromptLevel level, string message, string? detail, IReadOnlyList<PromptButton> answers)
    {
        string text = detail is null ? message : message + "\n\n" + detail;
        int ok = IndexOf(answers, PromptButtonKind.Ok) ?? 0;
        int cancel = answers.Count < 2 ? ok : IndexOf(answers, PromptButtonKind.Cancel) ?? (ok == answers.Count - 1 ? 0 : answers.Count - 1);
        List<string> args;
        switch (tool.Kind)
        {
            case FileDialogToolKind.Zenity:
                if (answers.Count < 2)
                {
                    string kind = level switch
                    {
                        PromptLevel.Info => "--info",
                        PromptLevel.Warning => "--warning",
                        PromptLevel.Critical => "--error",
                    };
                    args = [kind, "--no-markup", "--text=" + text, "--ok-label=" + (answers.Count == 1 ? answers[0].Label : "OK")];
                }
                else
                {
                    args = ["--question", "--no-markup", "--text=" + text, "--ok-label=" + answers[ok].Label, "--cancel-label=" + answers[cancel].Label];
                    for (int i = 0; i < answers.Count; i++)
                    {
                        if (i != ok && i != cancel)
                        {
                            args.Add("--extra-button=" + answers[i].Label);
                        }
                    }
                }
                break;
            case FileDialogToolKind.KDialog:
                args = answers.Count < 2
                    ? [level == PromptLevel.Critical ? "--error" : "--msgbox", text]
                    : ["--yesno", text, "--yes-label", answers[ok].Label, "--no-label", answers[cancel].Label];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(tool));
        }
        (int exitCode, string output) = await RunWithExitCodeAsync(tool.Path, args).ConfigureAwait(false);
        if (exitCode == 0)
        {
            return ok;
        }
        // zenity prints an extra button's label and exits with 1.
        string chosen = output.Trim();
        for (int i = 0; i < answers.Count; i++)
        {
            if (chosen.Length > 0 && answers[i].Label == chosen && i != ok)
            {
                return i;
            }
        }
        return cancel;
    }

    private static int? IndexOf(IReadOnlyList<PromptButton> answers, PromptButtonKind kind)
    {
        for (int i = 0; i < answers.Count; i++)
        {
            if (answers[i].Kind == kind)
            {
                return i;
            }
        }
        return null;
    }

    /// <summary>
    /// Runs <paramref name="path"/> without redirecting its output (a browser it starts may keep the
    /// pipes open long after it exits) and returns its exit code, or -1 if it can't start.
    /// </summary>
    private static async Task<int> ExitCodeAsync(string path, string argument, string? activationToken = null, GraphicalEnvironment? environment = null)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false };
        info.ArgumentList.Add(argument);
        environment?.ApplyTo(info);
        if (activationToken is not null)
        {
            info.Environment["XDG_ACTIVATION_TOKEN"] = activationToken;
        }
        try
        {
            using Process? process = Process.Start(info);
            if (process is null)
            {
                return -1;
            }
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return -1;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunWithExitCodeAsync(string path, List<string> args)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        try
        {
            using Process? process = Process.Start(info);
            if (process is null)
            {
                return (-1, "");
            }
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            string output = await stdout.ConfigureAwait(false);
            await stderr.ConfigureAwait(false);
            return (process.ExitCode, output);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (-1, "");
        }
    }

    /// <summary>Runs the tool; returns its stdout when it exits with 0 (a choice was made), else null.</summary>
    private static async Task<string?> RunAsync(string path, List<string> args)
    {
        (int exitCode, string output) = await RunWithExitCodeAsync(path, args).ConfigureAwait(false);
        return exitCode == 0 ? output : null;
    }
}
