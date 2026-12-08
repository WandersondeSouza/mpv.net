using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MpvNet;

internal sealed class RuntimeComponentUpdateLock : IDisposable
{
    readonly Mutex _mutex;
    readonly ManualResetEventSlim _releaseSignal = new(false);
    readonly TaskCompletionSource<bool> _acquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Thread _ownerThread;
    int _disposed;

    RuntimeComponentUpdateLock(Mutex mutex)
    {
        _mutex = mutex;
        _ownerThread = new Thread(OwnMutex)
        {
            IsBackground = true,
            Name = "mpv.net runtime component lock"
        };
        _ownerThread.Start();
    }

    public static async Task<RuntimeComponentUpdateLock> AcquireAsync(CancellationToken cancellationToken)
    {
        string userKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Environment.UserDomainName + "\\" + Environment.UserName)))[..16];
        var result = new RuntimeComponentUpdateLock(new Mutex(false, $"Local\\mpv.net.RuntimeComponents.{userKey}"));

        try
        {
            await result._acquired.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _releaseSignal.Set();

        if (Thread.CurrentThread != _ownerThread)
            _ownerThread.Join();

        _mutex.Dispose();
        _releaseSignal.Dispose();
    }

    void OwnMutex()
    {
        bool acquired = false;
        try
        {
            while (!_releaseSignal.IsSet)
            {
                try
                {
                    if (_mutex.WaitOne(TimeSpan.FromSeconds(1)))
                    {
                        acquired = true;
                        break;
                    }
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                    Log.Debug("Recovered an abandoned runtime component update lock.");
                    break;
                }
            }

            if (!acquired)
            {
                _acquired.TrySetCanceled();
                return;
            }

            _acquired.TrySetResult(true);
            _releaseSignal.Wait();
        }
        catch (Exception ex)
        {
            _acquired.TrySetException(ex);
        }
        finally
        {
            if (acquired)
                _mutex.ReleaseMutex();

            // The public owner disposes the synchronization primitives after this
            // worker has stopped using them and Join has completed.
        }
    }
}

internal sealed class RuntimeComponentStagingException(Exception applyError, Exception rollbackError)
    : IOException("Could not restore the staged runtime component files.", new AggregateException(applyError, rollbackError));

internal static class RuntimeComponentStore
{
    const int PromotionAttempts = 3;
    internal static readonly TimeSpan StagingRetention = TimeSpan.FromDays(1);

    public static void RecoverInterruptedPromotion()
    {
        if (Directory.Exists(RuntimeComponentPaths.CurrentFolder) || !Directory.Exists(RuntimeComponentPaths.PreviousFolder))
            return;

        Directory.Move(RuntimeComponentPaths.PreviousFolder, RuntimeComponentPaths.CurrentFolder);
        Log.Debug("Recovered the previous runtime component generation after an interrupted promotion.");
    }

    public static string CreateStagingDirectory()
    {
        string staging = Path.Combine(RuntimeComponentPaths.TempFolder, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        return staging;
    }

    public static string CreateStagingSnapshot(CancellationToken cancellationToken)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        string staging = CreateStagingDirectory();

        try
        {
            string source = Directory.Exists(RuntimeComponentPaths.CurrentFolder)
                ? RuntimeComponentPaths.CurrentFolder
                : RuntimeComponentPaths.ComponentsFolder;
            foreach (string file in Directory.EnumerateFiles(source))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string target = Path.Combine(staging, Path.GetFileName(file));
                File.Copy(file, target, overwrite: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            Log.Debug($"Runtime component staging snapshot completed. elapsedSeconds={elapsed.Elapsed.TotalSeconds:0.0}");
            return staging;
        }
        catch
        {
            RuntimeComponentFileSystem.DeleteIfExists(staging);
            throw;
        }
    }

    internal static void ApplyPreparedFiles(
        string preparedDirectory, string stagingDirectory, IReadOnlyList<string> names,
        CancellationToken cancellationToken)
    {
        string backupDirectory = Path.Combine(preparedDirectory, "backup");
        Directory.CreateDirectory(backupDirectory);
        List<string> backedUp = [];
        List<string> installed = [];
        try
        {
            foreach (string name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string target = Path.Combine(stagingDirectory, name);
                if (File.Exists(target))
                {
                    File.Move(target, Path.Combine(backupDirectory, name));
                    backedUp.Add(name);
                }

                File.Move(Path.Combine(preparedDirectory, name), target);
                installed.Add(name);
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception applyError)
        {
            try
            {
                foreach (string name in installed)
                    File.Delete(Path.Combine(stagingDirectory, name));
                foreach (string name in backedUp)
                    File.Move(Path.Combine(backupDirectory, name), Path.Combine(stagingDirectory, name));
            }
            catch (Exception rollbackError)
            {
                throw new RuntimeComponentStagingException(applyError, rollbackError);
            }

            throw;
        }
    }

    public static async Task PromoteAsync(string stagingDirectory, CancellationToken cancellationToken)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Promote(stagingDirectory);
                Log.Debug($"Runtime component activation completed. elapsedSeconds={elapsed.Elapsed.TotalSeconds:0.0}, attempts={attempt}");
                return;
            }
            catch (IOException) when (attempt < PromotionAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt), cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException) when (attempt < PromotionAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static void CleanupStaleStaging()
    {
        if (!Directory.Exists(RuntimeComponentPaths.TempFolder))
            return;

        CleanupStaleStaging(RuntimeComponentPaths.TempFolder, DateTimeOffset.UtcNow);
    }

    internal static void CleanupStaleStaging(DateTimeOffset now) =>
        CleanupStaleStaging(RuntimeComponentPaths.TempFolder, now);

    internal static int CleanupStaleStaging(string tempFolder, DateTimeOffset now)
    {
        if (!Directory.Exists(tempFolder))
            return 0;

        int removed = 0;
        foreach (string directory in Directory.GetDirectories(
                     tempFolder, "*", SearchOption.TopDirectoryOnly))
        {
            try
            {
                DirectoryInfo info = new(directory);
                Guid stagingId;
                if (!Guid.TryParse(info.Name, out stagingId) ||
                    (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    !IsStaleStaging(new DateTimeOffset(info.LastWriteTimeUtc), now))
                    continue;

                RuntimeComponentFileSystem.DeleteIfExists(directory);
                if (!Directory.Exists(directory))
                    removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Debug($"Skipped runtime component staging directory. path='{Log.SafeValue(directory)}', error='{Log.SafeValue(ex.Message)}'");
            }
        }

        Log.Debug($"Cleaned stale runtime component staging directories. removed={removed}, cutoffUtc={now - StagingRetention:O}");
        return removed;
    }

    internal static bool IsStaleStaging(DateTimeOffset lastWriteUtc, DateTimeOffset now) =>
        lastWriteUtc <= now - StagingRetention;

    static void Promote(string stagingDirectory)
    {
        if (!Directory.Exists(stagingDirectory))
            throw new DirectoryNotFoundException($"Runtime component staging directory was not found: {stagingDirectory}");

        RuntimeComponentFileSystem.DeleteIfExists(RuntimeComponentPaths.PreviousFolder);
        bool movedCurrent = false;
        try
        {
            if (Directory.Exists(RuntimeComponentPaths.CurrentFolder))
            {
                Directory.Move(RuntimeComponentPaths.CurrentFolder, RuntimeComponentPaths.PreviousFolder);
                movedCurrent = true;
            }

            Directory.Move(stagingDirectory, RuntimeComponentPaths.CurrentFolder);
            RuntimeComponentFileSystem.DeleteIfExists(RuntimeComponentPaths.PreviousFolder);
            Log.Debug($"Runtime component generation promoted from staging. path='{Log.SafeValue(RuntimeComponentPaths.CurrentFolder)}'");
        }
        catch
        {
            if (movedCurrent && !Directory.Exists(RuntimeComponentPaths.CurrentFolder) &&
                Directory.Exists(RuntimeComponentPaths.PreviousFolder))
            {
                Directory.Move(RuntimeComponentPaths.PreviousFolder, RuntimeComponentPaths.CurrentFolder);
            }

            throw;
        }
    }
}
