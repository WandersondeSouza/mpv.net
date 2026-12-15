using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using MpvNet;
using MpvNet.Help;
using MpvNet.Windows.Help;

using Xunit;

namespace MpvNet.Tests;

public sealed class ResourceLifecycleTests
{
    [Fact]
    public void DebugTraceListenerReleasesItsFileAndIsIdempotent()
    {
        using TestDirectory directory = new();
        string logPath = Path.Combine(directory.Path, "MpvNet-debug.log");
        string renamedPath = Path.Combine(directory.Path, "MpvNet-debug-renamed.log");
        using AppClass app = new();

        app.InitializeDebugTraceListener(logPath);
        app.InitializeDebugTraceListener(logPath);
        Trace.WriteLine("resource lifecycle test");
        app.Dispose();
        app.Dispose();

        if (!Log.DiagnosticFileLoggingEnabled)
        {
            Assert.False(File.Exists(logPath));
            return;
        }

        using (FileStream stream = new(logPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(stream.Length > 0);

        File.Move(logPath, renamedPath);
        File.Delete(renamedPath);
        Assert.False(File.Exists(renamedPath));
    }

    [Fact]
    public void SettingsAndAtomicWritesReleaseFilesAndTemporaryPaths()
    {
        using TestDirectory directory = new();
        string settingsPath = Path.Combine(directory.Path, "settings.xml");
        string textPath = Path.Combine(directory.Path, "input.conf");

        SettingsStore.Save(settingsPath, new AppSettings { Volume = 73 });
        Assert.Equal(73, SettingsStore.Load(settingsPath).Volume);
        AssertFileIsExclusive(settingsPath);
        Assert.Empty(Directory.GetFiles(directory.Path, "settings.xml.*.tmp"));

        FileHelp.WriteAllTextAtomic(textPath, "input-default-bindings=yes", new UTF8Encoding(false));
        AssertFileIsExclusive(textPath);
        Assert.Empty(Directory.GetFiles(directory.Path, "input.conf.*.tmp"));
    }

    [Fact]
    public void AppDisposeRemovesTrackedTemporaryFilesWithoutAPlayerShutdownEvent()
    {
        using TestDirectory directory = new();
        using AppClass app = new();
        string temporaryFile = Path.Combine(directory.Path, "playlist.m3u8");
        File.WriteAllText(temporaryFile, "#EXTM3U");
        app.TempFiles.Add(temporaryFile);

        app.Dispose();

        Assert.False(File.Exists(temporaryFile));
        Assert.Empty(app.TempFiles);
    }

    [Fact]
    public void TemporaryCleanupPreservesActiveAndRecentSessionsAndRemovesAbandonedData()
    {
        using TestDirectory directory = new();
        using var first = new TemporarySession(directory.Path);
        using var second = new TemporarySession(directory.Path);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
        string active = first.GetDirectory();
        string recent = second.GetDirectory();
        Assert.NotEqual(active, recent);
        File.WriteAllText(Path.Combine(active, "media-info.txt"), "first");
        File.WriteAllText(Path.Combine(recent, "media-info.txt"), "second");

        string abandoned = Path.Combine(directory.Path, "Session-" + Guid.NewGuid().ToString("N"));
        string nested = Path.Combine(abandoned, "Artwork");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(abandoned, TemporaryFileCleanup.LeaseName), "");
        File.WriteAllText(Path.Combine(nested, "cover.png"), "image");
        string unrelated = Path.Combine(directory.Path, "user.m3u8");
        File.WriteAllText(unrelated, "#EXTM3U");
        DateTime now = DateTime.UtcNow;
        Directory.SetLastWriteTimeUtc(active, now.AddDays(-4));
        Directory.SetLastWriteTimeUtc(abandoned, now.AddDays(-4));
        File.SetLastWriteTimeUtc(unrelated, now.AddDays(-4));

        TemporaryFileCleanup.Cleanup(directory.Path, now);
        TemporaryFileCleanup.Cleanup(directory.Path, now);
        Assert.Equal("first", File.ReadAllText(Path.Combine(active, "media-info.txt")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(recent, "media-info.txt")));
        Assert.False(Directory.Exists(abandoned));
        Assert.True(File.Exists(unrelated));

        first.Dispose();
        Assert.False(Directory.Exists(active));
        Assert.True(Directory.Exists(recent));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public void ExecutableProbeCollectsBothRedirectedStreams(int exitCode)
    {
        string executable = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        ExecutableProbeResult result = OnlineMediaDiagnostics.Probe(executable, "/d", "/c",
            $"echo probe-out&echo probe-err 1>&2&exit /b {exitCode}");

        Assert.True(result.Started);
        Assert.Equal(exitCode, result.ExitCode);
        Assert.Contains("probe-out", result.Output);
        Assert.Contains("probe-err", result.Output);
        Assert.Equal(exitCode == 0, result.Succeeded);
    }

    [Theory]
    [InlineData("--profile=help", "test-profile")]
    [InlineData("--vd=help", " - ")]
    [InlineData("--ad=help", " - ")]
    [InlineData("--audio-device=help", "auto")]
    [InlineData("--input-keylist", "SPACE")]
    [InlineData("--version", "MPV.NET")]
    public void InformationalArgumentsPrintAndExitWithoutOpeningTheWindow(string argument, string expected)
    {
        using TestDirectory folder = new();
        File.WriteAllText(Path.Combine(folder.Path, "mpv.conf"), "[test-profile]\npause=yes\n");
        var result = OnlineMediaDiagnostics.Probe(Path.Combine(AppContext.BaseDirectory, "mpvnet.exe"),
            TestContext.Current.CancellationToken, "--config-dir=" + folder.Path, "--process-instance=multi", argument);
        Assert.True(result.Succeeded, result.Failure);
        Assert.Contains(expected, result.Output);
    }

    [Fact]
    public void ExecutableProbeTimesOutWithBothReadersPending()
    {
        string executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        Stopwatch elapsed = Stopwatch.StartNew();
        ExecutableProbeResult result = OnlineMediaDiagnostics.Probe(executable,
            "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30");

        Assert.True(result.Started);
        Assert.Null(result.ExitCode);
        Assert.StartsWith("probe timed out", result.Failure);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(15), $"Probe took {elapsed.Elapsed}.");
    }

    [Fact]
    public void DesktopDpiFallbackReturnsValidDpi()
    {
        Assert.True(WinApiHelp.GetDpi(IntPtr.Zero) > 0);
    }

    [Fact]
    public async Task BackgroundTaskRunnerCapturesExceptionsAndHonorsCancellation()
    {
        InvalidOperationException failure = new("expected");
        Exception? captured = null;

        await BackgroundTaskRunner.RunAsync(
            _ => Task.FromException(failure),
            TestContext.Current.CancellationToken,
            exception => captured = exception);

        Assert.Same(failure, captured);

        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        bool invoked = false;
        await BackgroundTaskRunner.RunAsync(
            _ =>
            {
                invoked = true;
                return Task.CompletedTask;
            },
            cancellation.Token);

        Assert.False(invoked);
    }

    [Fact]
    public void MpvClientDisposeIsIdempotentAndReleasesSubscriptions()
    {
        using MpvClient client = new();
        int notificationCount = 0;
        client.EventQueueOverflow += () => notificationCount++;

        client.Dispose();
        client.Dispose();
        client.OnQueueOverflow();

        Assert.Equal(0, notificationCount);
        Assert.False(client.TryEnterNativeOperation(out IDisposable? operation));
        Assert.Null(operation);
        operation?.Dispose();
    }

    [Fact]
    public void PlayerDestroyCancelsPendingWorkAndRemainsIdempotent()
    {
        using MainPlayer player = new();
        bool reachedAfterCancellation = false;

        player.SchedulePlayerTask(async cancellationToken =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            reachedAfterCancellation = true;
        });

        player.Destroy();
        player.Destroy();

        Assert.False(reachedAfterCancellation);
        Assert.Equal(PlayerLifecycleState.Destroyed, player.LifecycleState);
    }

    [Fact]
    public void PlayerDestroyCancelsPlaylistNormalizationDebounce()
    {
        using MainPlayer player = new();
        player.ScheduleAutocreatedPlaylistNormalization();

        player.Destroy();

        Assert.False(player.HasPendingPlaylistNormalization);
    }

    [Fact]
    public void PlayerShutdownSignalsCompletionAndNotifiesLaterSubscribersAfterFailure()
    {
        using ShutdownProbePlayer player = new();
        bool notified = false;
        player.Shutdown += () => throw new InvalidOperationException("subscriber failed");
        player.Shutdown += () => notified = true;

        player.RaiseShutdown();

        Assert.True(notified);
        Assert.True(player.ShutdownAutoResetEvent.WaitOne(0));
        Assert.Equal(PlayerLifecycleState.Shutdown, player.LifecycleState);
    }

    [Fact]
    public async Task AsyncShutdownWaitsForOutstandingWorkEvenAfterDiagnosticTimeout()
    {
        using MainPlayer player = new();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.TrackEventTask(release.Task);
        var diagnostic = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = player.PlayerCancellationToken.Register(() => throw new InvalidOperationException());
        Task shutdown = player.ShutdownAsync(TimeSpan.FromMilliseconds(20), _ => diagnostic.TrySetResult());
        try
        {
            Assert.Same(shutdown, player.ShutdownAsync(TimeSpan.FromSeconds(1)));
            await diagnostic.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(shutdown.IsCompleted);
            Assert.False(player.TryEnterNativeOperation(out var lease));
            lease?.Dispose();
        }
        finally
        {
            release.TrySetResult();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        Assert.Equal(PlayerLifecycleState.Destroyed, player.LifecycleState);
        Assert.True(player.AddSessionAlbumArtwork("late.png").IsCompletedSuccessfully);
    }

    [Fact]
    public async Task AsyncShutdownAfterNativeEventPreservesLegacySignalAndHandlesFailedLoop()
    {
        using ShutdownProbePlayer player = new();
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.TrackEventTask(failed.Task);
        player.RaiseShutdown();
        Assert.True(player.ShutdownAutoResetEvent.WaitOne(0));
        Task shutdown = player.ShutdownAsync(TimeSpan.FromSeconds(1));
        failed.SetException(new IOException());
        await shutdown.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(PlayerLifecycleState.Destroyed, player.LifecycleState);
    }

    [Fact]
    public async Task ReentrantDestroyDuringCancellationCannotWaitOnItself()
    {
        using MainPlayer player = new();
        using var registration = player.PlayerCancellationToken.Register(player.Destroy);
        await player.DestroyAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(PlayerLifecycleState.Destroyed, player.LifecycleState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ArtworkDeletionWaitsForCommandOrLeavesFileToSessionCleanup(bool cancel)
    {
        using TestDirectory folder = new();
        using TemporarySession session = new(folder.Path);
        string file = Path.Combine(session.GetDirectory(), "cover.png");
        File.WriteAllText(file, "test");
        var command = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        Task cleanup = Windows.WinForms.MainForm.DeleteAfterCommandAsync(file, command.Task, cancellation.Token);
        Assert.True(File.Exists(file));
        Assert.False(cleanup.IsCompleted);
        if (cancel)
            await cancellation.CancelAsync();
        else
            command.SetResult();
        await cleanup.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(cancel, File.Exists(file));
        session.Dispose();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task FailedArtworkCommandLeavesFileForSessionCleanup()
    {
        using TestDirectory folder = new();
        using TemporarySession session = new(folder.Path);
        string file = Path.Combine(session.GetDirectory(), "failed.png");
        File.WriteAllText(file, "test");
        await Windows.WinForms.MainForm.DeleteAfterCommandAsync(file, Task.FromException(new IOException()),
            TestContext.Current.CancellationToken);
        Assert.True(File.Exists(file));
        session.Dispose();
        Assert.False(File.Exists(file));
    }

    sealed class ShutdownProbePlayer : MainPlayer
    {
        public void RaiseShutdown() => OnShutdown();
    }

    static void AssertFileIsExclusive(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(stream.CanRead);
        Assert.True(stream.CanWrite);
    }
}
