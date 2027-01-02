using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Engine.Persistence;

// Who may write, replace or delete which file. Only local Windows paths are covered; see
// docs/greenfield/persistence.md for what is refused and what is not claimed.

/// <summary>
/// The lifetime lock of a recovery database: a file beside it that is held open without sharing. A running
/// session holds it until its writer has closed the database, so the database is neither offered nor deleted.
/// </summary>
internal sealed class Lease : IDisposable
{
    public const string Suffix = ".lease";

    private readonly FileStream _stream;

    private Lease(FileStream stream, bool existed)
    {
        _stream = stream;
        Existed = existed;
    }

    /// <summary>Whether the lease file was there before; one made only to look is taken away again.</summary>
    public bool Existed { get; }

    /// <summary>Null while someone else holds it.</summary>
    public static Lease? TryAcquire(string database)
    {
        var path = database + Suffix;
        var existed = File.Exists(path);
        try
        {
            return new(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None), existed);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Releases the lock and removes the lease file, when nobody has taken it in between.</summary>
    public void Remove()
    {
        _stream.Dispose();
        try
        {
            File.Delete(_stream.Name);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next owner holds it; a lease file without a database means nothing.
        }
    }

    public void Dispose() => _stream.Dispose();
}

/// <summary>Where a named save may be written.</summary>
internal static class Destination
{
    private static readonly string[] Devices =
    [
        "CON", "PRN", "AUX", "NUL", "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    /// <summary>
    /// The full path of a recovery file that a new session may delete, or why it may not. It has to be a file of
    /// the recovery namespace, which holds <c>{session}.recovery</c> and never a named save, reached by a path that
    /// names it once. Nothing is created or changed.
    /// </summary>
    public static (string Path, string? Refusal) CheckReplaced(SavedFile replaces)
    {
        var path = replaces.Path;
        if (replaces.Problem is not null || replaces.Session is not { } session || replaces.Point <= 0)
        {
            return (path, "it holds no readable committed point");
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            return (path, "network, device and extended paths are not supported");
        }

        try
        {
            var full = System.IO.Path.GetFullPath(path);
            var name = System.IO.Path.GetFileName(full);
            if (!name.Equals(session + ".recovery", StringComparison.OrdinalIgnoreCase))
            {
                return (full, "it is not the recovery file of a session but a named save or a copy");
            }

            if (OperatingSystem.IsWindows() && CheckWindows(full, name, path) is { } why)
            {
                return (full, why);
            }

            var file = new FileInfo(full);
            return file.Exists && (file.Attributes & FileAttributes.ReparsePoint) != 0
                ? (full, "it is a link or another reparse point")
                : (full, null);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException
            or UnauthorizedAccessException)
        {
            return (path, exception.Message);
        }
    }

    /// <summary>The full path, or why it is refused. Nothing is created or changed.</summary>
    public static (string Path, PersistenceIssue? Issue) Check(string path, string recoveryDirectory)
    {
        (string, PersistenceIssue?) Refuse(string why) => (path, new("file.path", $"'{path}' cannot be a save: {why}."));

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            return Refuse("network, device and extended paths are not supported");
        }

        string full;
        try
        {
            full = System.IO.Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Refuse(exception.Message);
        }

        var name = System.IO.Path.GetFileName(full);
        if (name.Length == 0)
        {
            return Refuse("it names no file");
        }

        // The names SQLite and this engine give the files of a recovery database, in any directory.
        if (name.Contains(".recovery", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("-journal", StringComparison.OrdinalIgnoreCase))
        {
            return Refuse("the name is reserved");
        }

        if (IsInside(full, System.IO.Path.GetFullPath(recoveryDirectory)))
        {
            return Refuse("it lies in the recovery directory");
        }

        var directory = System.IO.Path.GetDirectoryName(full);
        if (directory is null || !Directory.Exists(directory))
        {
            return (full, new("file.write", $"The directory of '{full}' does not exist."));
        }

        if (OperatingSystem.IsWindows() && CheckWindows(full, name, path) is { } why)
        {
            return Refuse(why);
        }

        try
        {
            if (Directory.Exists(full))
            {
                return Refuse("it is a directory");
            }

            for (FileSystemInfo? part = new FileInfo(full); part is not null; part = Parent(part))
            {
                if (part.Exists && (part.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return Refuse($"'{part.FullName}' is a link or another reparse point");
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (full, new("file.write", exception.Message));
        }

        return (full, null);
    }

    private static FileSystemInfo? Parent(FileSystemInfo part) => part switch
    {
        FileInfo file => file.Directory,
        DirectoryInfo directory => directory.Parent,
        _ => null,
    };

    private static bool IsInside(string path, string directory) =>
        path.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(directory) + System.IO.Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static string? CheckWindows(string full, string name, string given)
    {
        if (full.Length < 3 || full[1] != ':' || !char.IsAsciiLetter(full[0]))
        {
            return "only paths on a drive letter are supported";
        }

        if (full.IndexOf(':', 2) >= 0)
        {
            return "alternate data streams are not supported";
        }

        // Windows silently drops trailing dots and spaces, which would make two names one file.
        var asked = System.IO.Path.GetFileName(given.TrimEnd('\\', '/'));
        if (asked.Length != 0 && asked[^1] is '.' or ' ')
        {
            return "a name that ends with a dot or a space is ambiguous";
        }

        var stem = name.Split('.')[0].TrimEnd(' ');
        if (Devices.Contains(stem, StringComparer.OrdinalIgnoreCase))
        {
            return "it names a device";
        }

        // A short (8.3) alias names a file whose long name the checks above would not see.
        var tilde = name.IndexOf('~', StringComparison.Ordinal);
        if (tilde >= 0 && tilde + 1 < name.Length && char.IsAsciiDigit(name[tilde + 1]))
        {
            return "a short file name alias is ambiguous";
        }

        try
        {
            if (new DriveInfo(full[..1]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            {
                return "only local drives are supported";
            }

            if (File.Exists(full))
            {
                using var handle = File.OpenHandle(
                    full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (GetFileInformationByHandle(handle, out var information) && information.Links > 1)
                {
                    return "the file has more than one hard link";
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Held by someone without sharing: the swap waits for it and reports what is still wrong.
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct FileInformation
    {
        public uint Attributes;
        public long Created;
        public long Accessed;
        public long Written;
        public uint Volume;
        public uint SizeHigh;
        public uint SizeLow;
        public uint Links;
        public uint IndexHigh;
        public uint IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}

internal static class AtomicFile
{
    private const int ReplaceExisting = 1;
    private const int WriteThrough = 8;

    /// <summary>Renames over an existing file and writes the rename through.</summary>
    public static void Replace(string from, string to)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.Move(from, to, overwrite: true);
        }
        else if (!MoveFileExW(from, to, ReplaceExisting | WriteThrough))
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException($"'{to}' could not be replaced: {Marshal.GetPInvokeErrorMessage(error)} ({error}).");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool MoveFileExW(string existing, string replacement, int flags);
}
