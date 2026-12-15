using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using static MpvNet.Native.LibMpv;

namespace MpvNet;

public partial class MainPlayer
{
    readonly TaskCompletionSource _shutdownReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Task? _shutdownTask;
    Task? _destroyTask;

    internal Task ShutdownAsync(TimeSpan timeout, Action<string>? reportDelay = null)
    {
        lock (_destroyLock)
            return _shutdownTask ??= ShutdownCoreAsync(timeout, reportDelay ?? ReportShutdownDelay);
    }

    static void ReportShutdownDelay(string message)
    {
        Log.Error(message);
        Terminal.WriteError(message);
    }

    async Task ShutdownCoreAsync(TimeSpan timeout, Action<string> reportDelay)
    {
        try
        {
            bool waitForEvent = LifecycleState == PlayerLifecycleState.Shutdown ||
                (LifecycleState == PlayerLifecycleState.Running && (!IsQuitNeeded || TryQueueCommand("quit")));
            if (waitForEvent)
            {
                try
                {
                    await _shutdownReceived.Task.WaitAsync(timeout).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    reportDelay("Timed out waiting for the libmpv shutdown event.");
                }
            }
        }
        finally
        {
            Task destroy = DestroyAsync();
            try
            {
                await destroy.WaitAsync(timeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                if (!destroy.IsCompleted)
                    reportDelay("Player shutdown is still waiting for pending work or native disposal.");
                await destroy.ConfigureAwait(false);
            }
        }
    }

    public void Destroy()
    {
        Task destroy;
        lock (_destroyLock)
        {
            // A cancellation callback can re-enter Destroy. Never wait on its own task.
            if (_isDestroyed)
                return;

            destroy = DestroyAsync();
        }
        destroy.GetAwaiter().GetResult();
    }

    internal Task DestroyAsync()
    {
        lock (_destroyLock)
        {
            if (_destroyTask != null)
                return _destroyTask;

            _isDestroyed = true;
            LifecycleState = PlayerLifecycleState.Destroyed;
            BeginShutdown();
            foreach (MpvClient client in Clients)
                client.BeginShutdown();

            // Native destruction may block even if all event loops have already exited.
            return _destroyTask = Task.Run(DestroyCoreAsync);
        }
    }

    async Task DestroyCoreAsync()
    {
        Log.Debug("Destroying mpv player.");

        try
        {
            await _playerCancellation.CancelAsync().ConfigureAwait(false);
        }
        catch (AggregateException ex)
        {
            Log.Error(ex, "Player cancellation callback failed.");
        }
        CancelPlaybackDiagnosticRefresh();
        Task[] playerTasks;
        lock (_playerTasksLock)
            playerTasks = [.. _playerTasks];
        lock (_eventTasksLock)
            playerTasks = [.. playerTasks, .. _eventTasks];

        try
        {
            await Task.WhenAll(playerTasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_playerCancellation.IsCancellationRequested)
        {
            // Cancellation is the expected shutdown path for event loops and delayed work.
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Player background tasks did not finish during shutdown.");
        }

        try
        {
            foreach (MpvClient client in Clients)
            {
                try
                {
                    client.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "A secondary libmpv client could not be destroyed cleanly.");
                }
            }

            Clients.Clear();
            nint mainHandle = MainHandle;
            try
            {
                base.DestroyHandle(borrowedHandle: mainHandle);
            }
            finally
            {
                try
                {
                    DestroyMainHandle(mainHandle);
                }
                finally
                {
                    MainHandle = IntPtr.Zero;
                }
            }
        }
        finally
        {
            CompleteArtworkCommands();
            ResetNetworkCacheSession();
            lock (_playerTasksLock)
                _playerTasks.Clear();
            lock (_eventTasksLock)
                _eventTasks.Clear();

            Initialized = null;
            Pause = null;
            PlaylistPosChanged = null;
            VideoSizeChanged = null;

            CancellationTokenSource? playlistDebounce;
            lock (_playlistNormalizationStateLock)
            {
                playlistDebounce = _playlistNormalizationDebounce;
                _playlistNormalizationDebounce = null;
            }
            playlistDebounce?.Dispose();

            _playerTaskGate.Dispose();
            _playerCancellation.Dispose();
            ShutdownAutoResetEvent.Dispose();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Destroy();
            // A concurrent or reentrant Dispose must not release a borrowed
            // handle before the owner has finished draining its event loops.
            if (_destroyTask is { IsCompleted: false })
                return;
        }

        base.Dispose(disposing);
    }

    void DestroyMainHandle(nint handle)
    {
        if (handle == IntPtr.Zero)
            return;

        if (_mpvInitialized)
            mpv_terminate_destroy(handle);
        else
            mpv_destroy(handle);
    }

    public void MainEventLoop(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && TryEnterNativeOperation(out IDisposable? operation))
        {
            bool queueOverflow = false;
            using (operation)
            {
                nint handle = MainHandle;
                if (handle == IntPtr.Zero)
                    return;

                nint eventPointer = mpv_wait_event(handle, 0.1);
                if (eventPointer != IntPtr.Zero)
                {
                    mpv_event_id eventId = (mpv_event_id)Marshal.ReadInt32(eventPointer);
                    queueOverflow = eventId == mpv_event_id.MPV_EVENT_QUEUE_OVERFLOW;
                }
            }

            if (queueOverflow)
                OnQueueOverflow();
        }
    }

    protected override void OnShutdown()
    {
        Log.Debug($"mpv shutdown event received. path='{Log.SafeValue(GetPropertyString("path"))}', playlistPos={GetPropertyInt("playlist-pos")}, playlistCount={GetPropertyInt("playlist-count")}, isQuitNeeded={IsQuitNeeded}");
        lock (_destroyLock)
        {
            IsQuitNeeded = false;
            if (!_isDestroyed)
                LifecycleState = PlayerLifecycleState.Shutdown;
        }
        try
        {
            base.OnShutdown();
        }
        finally
        {
            _shutdownReceived.TrySetResult();
            ShutdownAutoResetEvent.Set();
        }
    }
}
