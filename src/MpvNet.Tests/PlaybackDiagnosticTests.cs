using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using Xunit;

using static MpvNet.Native.LibMpv;

namespace MpvNet.Tests;

public sealed class PlaybackDiagnosticTests
{
    const string CopyCommand = "script-message-to mpvnet copy-playback-diagnostics";

    [Theory]
    [InlineData("")]
    [InlineData("F8 playlist #menu: Playlist")]
    [InlineData("F8 playlist #menu: Playlist\nF9 script-message-to mpvnet copy-playback-diagnostics")]
    public void DefaultAndCustomMenusExposeTheCopyCommand(string content)
    {
        var config = new InputConf("") { Content = content };
        var (menu, _) = config.GetBindings();
        Assert.Single(menu, binding => binding.IsMenu && binding.Command == CopyCommand);
    }

    [Theory]
    [InlineData("curl", "Failed receiving data from the peer", StreamingFailureCategory.NetworkTransport)]
    [InlineData("ffmpeg/video", "vp9: Invalid frame marker", StreamingFailureCategory.Decoder)]
    public void ReportCarriesErrorCategoryWithoutRawDetails(string component, string message, StreamingFailureCategory expected)
    {
        const string url = "https://fake-user:fake-pass@example.invalid/private.mkv?token=fake-token";
        StreamingFailureDiagnostic? failure = StreamingFailureDiagnostics.Classify(component,
            $"{message} {url} C:\\private-folder\\private-title.mkv");
        Assert.NotNull(failure);
        Assert.Equal(expected, failure.Category);
        string report = PlaybackDiagnostic.Format(new Version(1, 2, 3), true,
            new(PlaybackDiagnostic.ClassifySource(url), PlaybackDiagnosticState.Failed,
                VideoCodec: "C:\\private-folder\\private-title.mkv", Failure: failure.Category, IsLast: true));

        Assert.Contains(Global._("Last playback"), report);
        Assert.Contains(Global._("HTTP stream"), report);
        Assert.Contains(expected.ToString(), report);
        foreach (string secret in new[] { message, "fake-user", "fake-pass", "example.invalid", "fake-token", "private-folder", "private-title" })
            Assert.DoesNotContain(secret, report, StringComparison.Ordinal);
    }

    [Fact]
    public void BufferingAndUnavailableRateDoNotInventAnErrorOrAZeroRate()
    {
        var waiting = new PlaybackDiagnostic(PlaybackDiagnosticSource.Live, PlaybackDiagnosticState.Waiting,
            Buffering: true, BufferedSeconds: 0);
        string report = PlaybackDiagnostic.Format(new Version(1, 2), false, waiting);
        Assert.Contains($"{Global._("Buffering")}: {Global._("Yes")}", report);
        Assert.Contains($"{Global._("Buffered")}: 0 s", report);
        Assert.Contains($"{Global._("Input rate")}: {Global._("Unavailable")}", report);
        Assert.Contains(Global._("No error reported"), report);
        Assert.DoesNotContain("0 B/s", report);
        Assert.Contains("0 B/s", PlaybackDiagnostic.Format(new Version(1, 2), false, waiting with { InputBytesPerSecond = 0 }));
    }

    [Fact]
    public async Task NativeDiagnosticKeepsLastItemAndResetsFailureForTheNextOne()
    {
        using TestDirectory directory = new();
        using var player = NativePlaylistTitleTests.CreateNativePlayer();
        Assert.True(player.RegisterHook("on_unload", MainPlayer.PlaybackDiagnosticUnloadHook, 50));
        Assert.Contains(Global._("No playback information available."), player.GetPlaybackDiagnosticText());
        string path = NativePlaylistTitleTests.WriteWave(directory.Path, "private-file.wav", seconds: 5);
        player.CommandV("loadfile", System.IO.Path.Combine(directory.Path, "missing-private-file.wav"));
        await NativePlaylistTitleTests.WaitUntil(() => player.GetPlaybackDiagnosticText().Contains(Global._("Unknown cause")));
        string failed = player.GetPlaybackDiagnosticText();
        Assert.Contains(Global._("Last playback"), failed);
        Assert.DoesNotContain("missing-private-file", failed);

        player.SetPropertyString("force-media-title", "private-title");
        player.CommandV("loadfile", path);
        await NativePlaylistTitleTests.WaitUntil(() => player.GetPlaybackDiagnosticText().Contains("pcm_s16le"));
        string loaded = player.GetPlaybackDiagnosticText();
        Assert.Contains(Global._("Current playback"), loaded);
        Assert.Contains(Global._("No error reported"), loaded);
        Assert.DoesNotContain("private-title", loaded);
        Assert.DoesNotContain("private-file", loaded);

        string picture = Path.Combine(directory.Path, "fixture.ppm");
        await File.WriteAllTextAsync(picture, "P3\n2 2\n255\n255 0 0  255 0 0  255 0 0  255 0 0\n",
            TestContext.Current.CancellationToken);
        player.CommandV("video-add", picture, "select");
        await NativePlaylistTitleTests.WaitUntil(() => player.GetPropertyString("current-tracks/video/codec") == "ppm");
        Assert.Contains("ppm", await Refresh(player));

        player.SetPropertyString("aid", "no");
        player.SetPropertyString("vid", "no");
        string disabled = await Refresh(player);
        string unavailable = Global._("Unavailable");
        Assert.Contains($"{Global._("Audio")}: {unavailable} | {Global._("Video")}: {unavailable}", disabled);

        player.SetPropertyString("aid", "auto");
        Assert.Contains("pcm_s16le", await Refresh(player));
        string next = NativePlaylistTitleTests.WriteWave(directory.Path, "second.wav", seconds: 6);
        player.CommandV("loadfile", next);
        await NativePlaylistTitleTests.WaitUntil(() => player.GetPlaybackDiagnosticText().Contains("6 s"));
        Assert.DoesNotContain("ppm", await Refresh(player));

        var ended = new TaskCompletionSource<mpv_end_file_reason>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.EndFile += reason => ended.TrySetResult(reason);
        player.CommandV("stop");
        Assert.Equal(mpv_end_file_reason.MPV_END_FILE_REASON_STOP,
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        string stopped = player.GetPlaybackDiagnosticText();
        Assert.Contains(Global._("Last playback"), stopped);
        Assert.Contains("pcm_s16le", stopped);
        Assert.Contains($"{Global._("Duration")}: 6 s", stopped);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NativeResolverClassifiesOnlyItsCurrentItemRegardlessOfAutomaticCache(bool automatic)
    {
        using TestDirectory directory = new();
        string media = NativePlaylistTitleTests.WriteWave(directory.Path, "fixture.wav", seconds: 5);
        await using var server = new NetworkCacheNativeTests.LocalMediaServer(
            await File.ReadAllBytesAsync(media, TestContext.Current.CancellationToken));
        bool previous = Global.App.AutomaticNetworkCache;
        try
        {
            Global.App.AutomaticNetworkCache = automatic;
            using var player = (DiagnosticReplyPlayer)NativePlaylistTitleTests.CreateNativePlayer(new DiagnosticReplyPlayer());
            Assert.True(player.RegisterHook("on_load", DiagnosticReplyPlayer.ResolverHook, 10));
            Assert.True(player.RegisterHook("on_unload", MainPlayer.PlaybackDiagnosticUnloadHook, 50));

            await Load(server.Url + "?live", Global._("Live stream"));
            await Load(server.Url + "?direct", Global._("HTTP stream"));
            await Load(server.Url + "?vod", "yt-dlp");
            await Load(media, Global._("Local file"));
            Assert.DoesNotContain(Global._("Buffering"), player.GetPlaybackDiagnosticText());

            async Task Load(string path, string source)
            {
                player.CommandV("loadfile", path);
                await NativePlaylistTitleTests.WaitUntil(() => player.GetPlaybackDiagnosticText().Contains(
                    $"{Global._("Current playback")}: {source} |") &&
                    player.GetPlaybackDiagnosticText().Contains("pcm_s16le"));
                Assert.Contains(source, await Refresh(player));
            }
        }
        finally
        {
            Global.App.AutomaticNetworkCache = previous;
        }
    }

    [Fact]
    public async Task NativeReplyFromPreviousItemIsIgnoredAndDestroyReleasesPendingRefresh()
    {
        using TestDirectory directory = new();
        string first = NativePlaylistTitleTests.WriteWave(directory.Path, "first.wav", seconds: 5);
        string second = NativePlaylistTitleTests.WriteWave(directory.Path, "second.wav", seconds: 6);
        using var player = (DiagnosticReplyPlayer)NativePlaylistTitleTests.CreateNativePlayer(
            new DiagnosticReplyPlayer { HoldReplies = true });
        player.CommandV("loadfile", first);
        await NativePlaylistTitleTests.WaitUntil(() => player.GetPlaybackDiagnosticText().Contains("5 s"));
        Task<bool> oldRefresh = player.RefreshPlaybackDiagnosticAsync();
        Assert.Same(oldRefresh, player.RefreshPlaybackDiagnosticAsync());
        await NativePlaylistTitleTests.WaitUntil(() => player.HasHeldReply);

        player.CommandV("loadfile", second);
        Assert.False(await oldRefresh.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Contains($"{Global._("Duration")}: 6 s", player.GetPlaybackDiagnosticText());

        Task<bool> pending = player.RefreshPlaybackDiagnosticAsync();
        await NativePlaylistTitleTests.WaitUntil(() => player.HasHeldReply);
        player.Dispose();
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(await player.RefreshPlaybackDiagnosticAsync());
        Assert.False(player.TryQueueCommand("show-text", "fixture"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyUsesAvailableSampleOnRefreshFailureOrTimeout(bool delay)
    {
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> refresh = delay ? pending.Task : Task.FromResult(false);
        var sample = new PlaybackDiagnostic(PlaybackDiagnosticSource.LocalFile, Position: 3);
        string? copied = null;
        bool? confirmed = null;
        Task copy = GuiCommand.CopyPlaybackDiagnosticsAsync(() => refresh,
            reused => PlaybackDiagnostic.Format(new Version(1, 2), false, sample, reused),
            text => copied = text, refreshed => confirmed = refreshed,
            () => Assert.Fail("Unexpected clipboard warning"), TestContext.Current.CancellationToken);

        if (delay)
        {
            Assert.False(copy.IsCompleted);
            Assert.Null(copied);
        }
        await copy;
        Assert.Contains(Global._("Last available sample"), copied);
        Assert.False(confirmed);
        pending.TrySetResult(true);
    }

    [Fact]
    public async Task ClipboardFailureSuppressesConfirmation()
    {
        bool warned = false;
        await GuiCommand.CopyPlaybackDiagnosticsAsync(() => Task.FromResult(true), _ => "fixture",
            _ => throw new ExternalException("Clipboard busy"),
            _ => Assert.Fail("Confirmation requires a successful clipboard write"), () => warned = true,
            TestContext.Current.CancellationToken);
        Assert.True(warned);
    }

    [Fact]
    public async Task ClosingCancelsCopyEvenWhenRefreshLaterCompletes()
    {
        using var closing = new CancellationTokenSource();
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task copy = GuiCommand.CopyPlaybackDiagnosticsAsync(() => pending.Task,
            _ => throw new InvalidOperationException("Form is closing"),
            _ => Assert.Fail("Unexpected clipboard write"), _ => Assert.Fail("Unexpected confirmation"),
            () => Assert.Fail("Unexpected clipboard warning"), closing.Token);
        await closing.CancelAsync();
        await copy;
        pending.SetResult(true);
    }

    static async Task<string> Refresh(MainPlayer player)
    {
        Assert.True(await player.RefreshPlaybackDiagnosticAsync()
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        return player.GetPlaybackDiagnosticText();
    }

    sealed class DiagnosticReplyPlayer : MainPlayer
    {
        internal const ulong ResolverHook = 30;
        const string ResolverResult = "user-data/mpv/ytdl/json-subprocess-result";
        volatile MpvEventSnapshot? _heldReply;
        internal bool HoldReplies { get; init; }
        internal bool HasHeldReply => _heldReply is not null;

        internal override void OnHook(MpvEventSnapshot snapshot)
        {
            if (snapshot.ReplyUserData == ResolverHook)
            {
                if (TryGetPropertyString(ResolverResult + "/stdout", out string _))
                    CommandV("del", ResolverResult);
                string path = GetPropertyString("path");
                if (path.EndsWith("?live", StringComparison.Ordinal))
                    SetPropertyString(ResolverResult + "/stdout", """{"is_live":true,"protocol":"m3u8_native"}""");
                else if (path.EndsWith("?vod", StringComparison.Ordinal))
                    SetPropertyString(ResolverResult + "/stdout", """{"is_live":false,"protocol":"https"}""");
            }
            base.OnHook(snapshot);
        }

        internal override void OnCommandReply(MpvEventSnapshot data)
        {
            if (HoldReplies && data.ReplyUserData != 0)
                _heldReply = data;
            else
                base.OnCommandReply(data);
        }

        protected override void OnFileLoaded()
        {
            base.OnFileLoaded();
            if (_heldReply is { } reply)
            {
                _heldReply = null;
                base.OnCommandReply(reply);
            }
        }
    }
}
