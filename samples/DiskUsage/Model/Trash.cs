using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Gpui.Samples.DiskUsage;

/// <summary>Moves files and folders to the system trash (never deletes them outright).</summary>
public interface ITrash
{
    /// <summary>Moves <paramref name="path"/> to the trash; throws <see cref="IOException"/> when it can't.</summary>
    void MoveToTrash(string path);
}

/// <summary>The platform's trash: Finder on macOS, the Recycle Bin on Windows, the freedesktop.org trash elsewhere.</summary>
public static partial class SystemTrash
{
    public static ITrash Create() =>
        OperatingSystem.IsMacOS() ? new MacTrash()
        : OperatingSystem.IsWindows() ? new WindowsTrash()
        : new FreedesktopTrash(FreedesktopTrash.HomeTrashDirectory());

    private sealed class MacTrash : ITrash
    {
        public void MoveToTrash(string path)
        {
            // Finder's delete keeps "Put Back" working, unlike moving into ~/.Trash by hand.
            var start = new ProcessStartInfo("osascript") { RedirectStandardError = true, UseShellExecute = false };
            start.ArgumentList.Add("-e");
            start.ArgumentList.Add($"tell application \"Finder\" to delete POSIX file \"{path.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"");
            using Process process = Process.Start(start) ?? throw new IOException("Could not start osascript.");
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new IOException(error.Trim());
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private sealed partial class WindowsTrash : ITrash
    {
        private const uint FO_DELETE = 3;
        private const ushort FOF_SILENT = 0x4;
        private const ushort FOF_NOCONFIRMATION = 0x10;
        private const ushort FOF_ALLOWUNDO = 0x40;
        private const ushort FOF_NOERRORUI = 0x400;

        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct ShFileOpStruct
        {
            public nint Hwnd;
            public uint Func;
            public char* From;
            public char* To;
            public ushort Flags;
            public int AnyOperationsAborted;
            public nint NameMappings;
            public char* ProgressTitle;
        }

        [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
        private static unsafe partial int SHFileOperation(ShFileOpStruct* operation);

        public unsafe void MoveToTrash(string path)
        {
            // pFrom is a list of paths ending with an extra NUL.
            string from = Path.GetFullPath(path) + "\0\0";
            fixed (char* fromPtr = from)
            {
                var op = new ShFileOpStruct
                {
                    Func = FO_DELETE,
                    From = fromPtr,
                    Flags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
                };
                // SAFETY: `op` and the pinned `from` buffer live until SHFileOperationW returns; it keeps no pointers.
                int result = SHFileOperation(&op);
                if (result != 0 || op.AnyOperationsAborted != 0)
                {
                    throw new IOException($"Could not move “{path}” to the Recycle Bin (error 0x{result:x}).");
                }
            }
        }
    }
}

/// <summary>
/// The freedesktop.org home trash (<c>$XDG_DATA_HOME/Trash</c>): the item moves to <c>files/</c> and a
/// <c>.trashinfo</c> record in <c>info/</c> remembers where it came from, so file managers can restore it.
/// </summary>
public sealed class FreedesktopTrash(string trashDirectory) : ITrash
{
    public string TrashDirectory { get; } = trashDirectory;

    public static string HomeTrashDirectory()
    {
        string? dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(dataHome))
        {
            dataHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        }
        return Path.Combine(dataHome, "Trash");
    }

    public void MoveToTrash(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        bool isDirectory = (File.GetAttributes(full) & FileAttributes.Directory) != 0 && new FileInfo(full).LinkTarget is null;
        string files = Path.Combine(TrashDirectory, "files"), info = Path.Combine(TrashDirectory, "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);

        string baseName = Path.GetFileName(full);
        string name = baseName;
        FileStream? record = null;
        for (int n = 2; record is null; n++)
        {
            try
            {
                // Creating the info file exclusively reserves the name (the spec's atomicity rule).
                record = new FileStream(Path.Combine(info, name + ".trashinfo"), FileMode.CreateNew, FileAccess.Write);
            }
            catch (IOException) when (n < 10_000)
            {
                name = $"{Path.GetFileNameWithoutExtension(baseName)} {n}{Path.GetExtension(baseName)}";
            }
        }
        using (record)
        {
            byte[] content = Encoding.UTF8.GetBytes(
                $"[Trash Info]\nPath={EscapePath(full)}\nDeletionDate={DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n");
            record.Write(content);
        }
        string target = Path.Combine(files, name);
        try
        {
            if (isDirectory)
            {
                Directory.Move(full, target);
            }
            else
            {
                File.Move(full, target);
            }
        }
        catch
        {
            File.Delete(Path.Combine(info, name + ".trashinfo"));
            throw;
        }
    }

    /// <summary>Percent-encodes a path as the spec asks (RFC 2396 escaping, slashes kept).</summary>
    public static string EscapePath(string path)
    {
        var builder = new StringBuilder(path.Length);
        foreach (byte b in Encoding.UTF8.GetBytes(path))
        {
            char c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.' or '~')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return builder.ToString();
    }
}
