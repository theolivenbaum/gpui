using System.Diagnostics;
using System.Runtime.Versioning;

namespace Gpui.Platform.Linux;

/// <summary>Which external program shows file dialogs.</summary>
internal enum FileDialogToolKind : byte
{
    Zenity,
    KDialog,
}

internal sealed record FileDialogTool(FileDialogToolKind Kind, string Path);

/// <summary>
/// File dialogs through <c>zenity</c> (GTK) or <c>kdialog</c> (KDE), run as child processes and awaited
/// asynchronously, so nothing blocks the main thread.
/// </summary>
/// <remarks>
/// The Rust backend uses the XDG desktop portal (<c>org.freedesktop.portal.FileChooser</c>) over
/// D-Bus. That needs a D-Bus client; until the port has one, these tools are the fallback, and when
/// neither is installed the prompts complete with null (as if cancelled).
/// <c>GPUI_FILE_DIALOG=zenity|kdialog|none</c> overrides the choice.
/// </remarks>
[SupportedOSPlatform("linux")]
internal static class LinuxFileDialogs
{
    public static FileDialogTool? FindTool()
    {
        string? forced = Environment.GetEnvironmentVariable("GPUI_FILE_DIALOG");
        if (string.Equals(forced, "none", StringComparison.OrdinalIgnoreCase))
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

    /// <summary>Runs the tool; returns its stdout when it exits with 0 (a choice was made), else null.</summary>
    private static async Task<string?> RunAsync(string path, List<string> args)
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
                return null;
            }
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            string output = await stdout.ConfigureAwait(false);
            await stderr.ConfigureAwait(false);
            return process.ExitCode == 0 ? output : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
