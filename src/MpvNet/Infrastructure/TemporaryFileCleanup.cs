using System.Diagnostics;

namespace MpvNet;

internal sealed class TemporarySession(string root) : IDisposable
{
    readonly string _directory = Path.Combine(root, "Session-" + Guid.NewGuid().ToString("N"));
    readonly object _sync = new();
    FileStream? _lease;
    bool _disposed;

    internal string GetDirectory()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_lease != null)
                return _directory;

            TemporaryFileCleanup.CheckLocalPath(_directory);
            Directory.CreateDirectory(_directory);
            _lease = File.Open(Path.Combine(_directory, TemporaryFileCleanup.LeaseName), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None);
            return _directory;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            if (_lease == null)
                return;

            try { TemporaryFileCleanup.RemoveSession(_directory, _lease); }
            finally { _lease = null; }
        }
    }
}

internal static class TemporaryFileCleanup
{
    internal static readonly TimeSpan Retention = TimeSpan.FromDays(3);
    internal const string LeaseName = ".session";
    const FileAttributes UnsafeAttributes = FileAttributes.Offline | FileAttributes.ReparsePoint;

    public static string DefaultCacheFolder => AppPaths.Cache;
    public static string DefaultTempFolder => AppPaths.Temp;

    internal static void CheckLocalPath(string path, bool fixedDriveOnly = false)
    {
        string absolute = Path.GetFullPath(path);
        string drive = Path.GetPathRoot(absolute)!;
        DriveType driveType = new DriveInfo(drive).DriveType;
        if (driveType != DriveType.Fixed && (fixedDriveOnly || driveType != DriveType.Removable))
            throw new IOException("Storage requires a local drive.");

        string current = drive;
        foreach (string part in absolute[drive.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & UnsafeAttributes) != 0)
                    throw new IOException("Temporary storage requires a local path.");
            }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }
        }
    }

    internal static void Cleanup(string root, DateTime nowUtc)
    {
        var elapsed = Stopwatch.StartNew();
        int removed = 0;
        long bytes = 0;
        DateTime cutoff = nowUtc - Retention;
        try
        {
            CheckLocalPath(root);
            if (!Directory.Exists(root))
                return;

            DirectoryInfo directory = new(root);
            foreach (DirectoryInfo session in directory.EnumerateDirectories("Session-*"))
            {
                if (session.Name.Length != 40 || !Guid.TryParseExact(session.Name.AsSpan(8), "N", out Guid _) ||
                    (session.Attributes & UnsafeAttributes) != 0 || session.LastWriteTimeUtc >= cutoff)
                    continue;

                try
                {
                    string marker = Path.Combine(session.FullName, LeaseName);
                    CheckLocalPath(marker);
                    var lease = File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    var result = RemoveSession(session.FullName, lease);
                    removed += result.Files;
                    bytes += result.Bytes;
                }
                catch (IOException) { } // Active session, or a concurrent cleanup.
                catch (UnauthorizedAccessException ex) { Log.Debug($"Temporary session unavailable: {ex.GetType().Name}"); }
            }

            foreach (FileInfo file in directory.EnumerateFiles("*.m3u8*"))
            {
                if (!IsLegacyPlaylist(file.Name) || (file.Attributes & UnsafeAttributes) != 0 ||
                    file.LastWriteTimeUtc >= cutoff)
                    continue;

                var result = DeleteFile(file);
                removed += result.Files;
                bytes += result.Bytes;
            }

            bool? canCleanLegacyArtwork = null;
            foreach (DirectoryInfo legacy in directory.EnumerateDirectories("Artwork-*"))
            {
                if (legacy.Name.Length != 40 || !Guid.TryParseExact(legacy.Name.AsSpan(8), "N", out Guid _) ||
                    (legacy.Attributes & UnsafeAttributes) != 0 || legacy.LastWriteTimeUtc >= cutoff)
                    continue;

                // Old builds kept these folders without a lease and may still
                // need their files. A new instance always creates a fresh GUID.
                canCleanLegacyArtwork ??= !OtherPlayerIsRunning();
                if (canCleanLegacyArtwork != true)
                    break;

                FileSystemInfo[] contents = legacy.GetFileSystemInfos();
                if (!contents.All(item => item is FileInfo && (item.Attributes & UnsafeAttributes) == 0 &&
                    IsArtworkCacheFile(item.Name)))
                    continue;

                foreach (FileInfo file in contents.Cast<FileInfo>())
                {
                    var result = DeleteFile(file);
                    removed += result.Files;
                    bytes += result.Bytes;
                }
                if (!legacy.EnumerateFileSystemInfos().Any())
                    legacy.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"Temporary cleanup unavailable: {ex.GetType().Name}");
        }
        finally
        {
            Log.Debug($"Temporary cleanup: files={removed}, bytes={bytes}, elapsedMs={elapsed.ElapsedMilliseconds}");
        }
    }

    static bool OtherPlayerIsRunning()
    {
        Process[] players = Process.GetProcessesByName("mpvnet");
        try { return players.Any(process => process.Id != Environment.ProcessId); }
        finally
        {
            foreach (Process process in players)
                process.Dispose();
        }
    }

    internal static bool IsArtworkHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);

    internal static bool IsArtworkCacheFile(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        switch (Path.GetExtension(name))
        {
            case ".png":
            case ".json":
                return IsArtworkHash(stem);
            case ".tmp":
                string original = Path.GetFileNameWithoutExtension(stem);
                return Guid.TryParseExact(Path.GetExtension(stem).TrimStart('.'), "N", out Guid _) &&
                    Path.GetExtension(original) is ".json" or ".png" && IsArtworkHash(Path.GetFileNameWithoutExtension(original));
            default:
                return false;
        }
    }

    static bool IsLegacyPlaylist(string name)
    {
        const int playlistLength = 41;
        return name.Length >= playlistLength &&
            Guid.TryParseExact(name.AsSpan(0, 36), "D", out Guid _) &&
            name.AsSpan(36, 5).Equals(".m3u8", StringComparison.OrdinalIgnoreCase) &&
            (name.Length == playlistLength ||
                (name.Length == playlistLength + 37 && name[playlistLength] == '.' &&
                    Guid.TryParseExact(name.AsSpan(playlistLength + 1, 32), "N", out Guid _) &&
                    name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)));
    }

    internal static (int Files, long Bytes) RemoveSession(string path, FileStream lease)
    {
        (int Files, long Bytes) result;
        bool empty;
        using (lease)
        {
            try
            {
                CheckLocalPath(path);
                result = RemoveContents(new DirectoryInfo(path), LeaseName);
                empty = Directory.EnumerateFileSystemEntries(path).All(entry => Path.GetFileName(entry) == LeaseName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Debug($"Temporary session cleanup unavailable: {ex.GetType().Name}");
                return default;
            }
        }

        if (empty)
        {
            try
            {
                File.Delete(Path.Combine(path, LeaseName));
                Directory.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Debug($"Temporary session directory unavailable: {ex.GetType().Name}");
            }
        }
        return result;
    }

    static (int Files, long Bytes) RemoveContents(DirectoryInfo directory, string? excludeFile = null)
    {
        int removed = 0;
        long bytes = 0;
        foreach (FileSystemInfo item in directory.EnumerateFileSystemInfos())
        {
            if ((item.Attributes & UnsafeAttributes) != 0 || item.Name == excludeFile)
                continue;

            try
            {
                var result = item is DirectoryInfo child ? RemoveContents(child) : DeleteFile((FileInfo)item);
                removed += result.Files;
                bytes += result.Bytes;
                if (item is DirectoryInfo empty && !empty.EnumerateFileSystemInfos().Any())
                    empty.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Debug($"Temporary item unavailable: {ex.GetType().Name}");
            }
        }
        return (removed, bytes);
    }

    static (int Files, long Bytes) DeleteFile(FileInfo file)
    {
        try
        {
            long length = file.Length;
            file.Delete();
            return (1, length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"Temporary file unavailable: {ex.GetType().Name}");
            return default;
        }
    }
}
