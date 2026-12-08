using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MpvNet.Windows.Services.MediaTransport;

public sealed class AudioArtworkCache
{
    public const long MaxCacheBytes = 256L * 1024 * 1024;
    public const int MaxFiles = 3072;
    const int MaxEntryBytes = 16 * 1024;
    const string LockName = ".cache-lock";
    readonly Lazy<string> _directory;
    readonly object _maintenanceLock = new();
    readonly CancellationTokenSource _maintenanceStop = new();
    Task? _maintenance;
    bool _maintenanceRequested;
    bool _maintenanceStopped;

    public AudioArtworkCache(string directory)
    {
        string path = Path.GetFullPath(directory);
        _directory = new(path);
    }

    internal AudioArtworkCache(Func<string> directory) => _directory = new(directory);

    public string DirectoryPath => _directory.Value;
    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public sealed record Entry(string? ImageHash, DateTimeOffset Expires, ArtistArtworkSource? Artist = null);
    internal sealed record Image(string? Path, byte[] Png);

    public async Task<(bool Found, string? Path)> FindAsync(string key, CancellationToken token)
    {
        var result = await FindImageAsync(key, null, token).ConfigureAwait(false);
        return (result.Found, result.Artwork?.Path);
    }

    internal async Task<(bool Found, Image? Artwork)> FindImageAsync(string key,
        Func<ArtistArtworkSource, bool>? validateArtist, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            // Resolving a session cache for reading must not create a session.
            if (!_directory.IsValueCreated)
                return default;

            using var lease = await LockAsync(create: false, token).ConfigureAwait(false);
            if (lease == null)
                return default;

            string entryPath = EntryPath(key);
            if (!MediaTransportThumbnailLoader.IsAvailableLocalFile(entryPath))
                return default;
            Entry? entry = ReadEntry(entryPath);
            if (entry == null || entry.Expires <= DateTimeOffset.UtcNow)
                return default;
            if (entry.ImageHash == null)
                return (true, null);
            if (!TemporaryFileCleanup.IsArtworkHash(entry.ImageHash) ||
                (validateArtist != null && (entry.Artist == null || !validateArtist(entry.Artist))))
                return default;

            string path = Path.Combine(DirectoryPath, entry.ImageHash + ".png");
            byte[]? png = await AudioArtworkImage.ReadLocalAsync(path, token, entry.ImageHash).ConfigureAwait(false);
            if (png != null)
                return (true, new Image(path, png));
            ScheduleCleanup();
            TryDelete(new FileInfo(entryPath));
            return default;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Debug($"Artwork cache read unavailable: {ex.GetType().Name}");
            return default;
        }
    }

    public async Task<string> StoreImageAsync(byte[] png, CancellationToken token)
    {
        using var lease = await LockAsync(create: true, token).ConfigureAwait(false);
        return await StoreBlobAsync(png, token).ConfigureAwait(false);
    }

    public Task RememberAsync(string key, string? image, TimeSpan validity, CancellationToken token) =>
        RememberAsync(key, image, validity, null, token);

    internal async Task RememberAsync(string key, string? image, TimeSpan validity, ArtistArtworkSource? artist,
        CancellationToken token)
    {
        using var lease = await LockAsync(create: true, token).ConfigureAwait(false);
        await WriteEntryAsync(key, image, validity, artist, token).ConfigureAwait(false);
    }

    internal async Task<string?> StoreEntryAsync(string key, byte[]? png, TimeSpan validity,
        ArtistArtworkSource? artist, CancellationToken token)
    {
        using var lease = await LockAsync(create: true, token).ConfigureAwait(false);
        string? path = png == null ? null : await StoreBlobAsync(png, token).ConfigureAwait(false);
        await WriteEntryAsync(key, path, validity, artist, token).ConfigureAwait(false);
        return path;
    }

    async Task<string> StoreBlobAsync(byte[] png, CancellationToken token)
    {
        if (png.Length is 0 or > AudioArtworkImage.MaxBytes)
            throw new InvalidDataException("Artwork exceeds the cache limit.");

        string path = Path.Combine(DirectoryPath, Convert.ToHexString(SHA256.HashData(png)) + ".png");
        if (MediaTransportThumbnailLoader.IsAvailableLocalFile(path))
        {
            using var stream = File.OpenRead(path);
            if (stream.Length == png.Length &&
                Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false)) ==
                Path.GetFileNameWithoutExtension(path))
                return path;
        }

        await WriteAtomicAsync(path, png, token).ConfigureAwait(false);
        ScheduleCleanup();
        return path;
    }

    string EntryPath(string key) => Path.Combine(DirectoryPath, Hash(key) + ".json");

    async Task WriteEntryAsync(string key, string? image, TimeSpan validity, ArtistArtworkSource? artist, CancellationToken token)
    {
        var entry = new Entry(image == null ? null : Path.GetFileNameWithoutExtension(image), DateTimeOffset.UtcNow + validity, artist);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(entry);
        if (data.Length > MaxEntryBytes)
            throw new InvalidDataException("Artwork metadata exceeds the cache limit.");
        await WriteAtomicAsync(EntryPath(key), data, token).ConfigureAwait(false);
        ScheduleCleanup();
    }

    static Entry? ReadEntry(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is 0 or > MaxEntryBytes)
            return null;
        try { return JsonSerializer.Deserialize<Entry>(stream); }
        catch (JsonException) { return null; }
    }

    async Task<FileStream?> LockAsync(bool create, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TemporaryFileCleanup.CheckLocalPath(DirectoryPath, fixedDriveOnly: true);
        if (create)
            Directory.CreateDirectory(DirectoryPath);
        else if (!Directory.Exists(DirectoryPath))
            return null;

        string path = Path.Combine(DirectoryPath, LockName);
        TemporaryFileCleanup.CheckLocalPath(path);
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (attempt < 20 && (ex.HResult & 0xFFFF) is 32 or 33)
            {
                await Task.Delay(25, token).ConfigureAwait(false);
            }
        }
    }

    internal static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken token)
    {
        TemporaryFileCleanup.CheckLocalPath(path);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous))
                await file.WriteAsync(bytes, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, true);
        }
        finally
        {
            TryDelete(new FileInfo(temp));
        }
    }

    void ScheduleCleanup()
    {
        lock (_maintenanceLock)
        {
            if (_maintenanceStopped)
                return;
            _maintenanceRequested = true;
            _maintenance ??= Task.Run(RunMaintenanceAsync);
        }
    }

    async Task RunMaintenanceAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), _maintenanceStop.Token).ConfigureAwait(false);
                lock (_maintenanceLock)
                    _maintenanceRequested = false;
                await CleanupAsync().ConfigureAwait(false);
                lock (_maintenanceLock)
                {
                    if (_maintenanceRequested)
                        continue;
                    _maintenance = null;
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (_maintenanceStop.IsCancellationRequested) { }
    }

    internal async Task StopMaintenanceAsync(bool flush)
    {
        Task? work;
        bool pending;
        lock (_maintenanceLock)
        {
            if (_maintenanceStopped)
                return;
            _maintenanceStopped = true;
            work = _maintenance;
            pending = _maintenanceRequested;
        }
        await _maintenanceStop.CancelAsync().ConfigureAwait(false);
        if (work != null)
            await work.ConfigureAwait(false);
        if (flush && pending)
            await Task.Run(CleanupAsync).ConfigureAwait(false);
        _maintenanceStop.Dispose();
    }

    public async Task CleanupAsync()
    {
        var elapsed = Stopwatch.StartNew();
        try
        {
            using var lease = await LockAsync(create: false, CancellationToken.None).ConfigureAwait(false);
            if (lease == null)
                return;
            var result = Cleanup(DateTimeOffset.UtcNow);
            Log.Debug($"Artwork cleanup: files={result.Removed}, bytes={result.RemovedBytes}, remainingFiles={result.Files}, " +
                $"remainingBytes={result.Bytes}, elapsedMs={elapsed.ElapsedMilliseconds}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"Artwork cache cleanup unavailable: {ex.GetType().Name}");
        }
    }

    (int Removed, long RemovedBytes, int Files, long Bytes) Cleanup(DateTimeOffset now)
    {
        FileInfo[] files = new DirectoryInfo(DirectoryPath).GetFiles()
            .Where(file => TemporaryFileCleanup.IsArtworkCacheFile(file.Name) &&
                (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0)
            .ToArray();
        var images = files.Where(file => file.Extension == ".png")
            .ToDictionary(file => Path.GetFileNameWithoutExtension(file.Name), StringComparer.OrdinalIgnoreCase);
        var entries = new List<(FileInfo File, string? Hash)>();
        Dictionary<string, int> references = new(StringComparer.OrdinalIgnoreCase);
        int remaining = files.Length;
        long bytes = files.Sum(file => file.Length);
        int removed = 0;
        long removedBytes = 0;
        bool allEntriesReadable = true;

        bool Delete(FileInfo file)
        {
            long length = file.Length;
            if (!TryDelete(file))
                return false;
            remaining--;
            bytes -= length;
            removed++;
            removedBytes += length;
            return true;
        }

        foreach (FileInfo file in files)
        {
            if (file.Extension == ".tmp")
            {
                // All writers hold the same lease. A partial here was abandoned.
                Delete(file);
                continue;
            }
            if (file.Extension != ".json")
                continue;

            try
            {
                Entry? entry = ReadEntry(file.FullName);
                string? hash = entry?.ImageHash;
                if (entry == null || entry.Expires <= now || (entry.Artist != null && !entry.Artist.IsVerified) ||
                    (hash != null && (!TemporaryFileCleanup.IsArtworkHash(hash) || !images.TryGetValue(hash, out FileInfo? png) ||
                        png.Length is <= 0 or > AudioArtworkImage.MaxBytes)))
                {
                    allEntriesReadable &= Delete(file);
                    continue;
                }

                entries.Add((file, hash));
                if (hash != null)
                    references[hash] = references.GetValueOrDefault(hash) + 1;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A locked entry could still reference any image.
                allEntriesReadable = false;
                Log.Debug($"Artwork entry unavailable for cleanup: {ex.GetType().Name}");
            }
        }

        if (allEntriesReadable)
        {
            foreach (var image in images)
                if (!references.ContainsKey(image.Key))
                    Delete(image.Value);

            foreach (var entry in entries.OrderBy(entry => entry.File.LastWriteTimeUtc))
            {
                if (remaining <= MaxFiles && bytes <= MaxCacheBytes)
                    break;
                if (Delete(entry.File) && entry.Hash is { } hash && --references[hash] == 0)
                    Delete(images[hash]);
            }
        }
        return (removed, removedBytes, remaining, bytes);
    }

    static bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"Artwork file unavailable for cleanup: {ex.GetType().Name}");
            return false;
        }
    }
}
