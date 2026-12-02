using System;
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

        var ended = new TaskCompletionSource<mpv_end_file_reason>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.EndFile += reason => ended.TrySetResult(reason);
        player.CommandV("stop");
        Assert.Equal(mpv_end_file_reason.MPV_END_FILE_REASON_STOP,
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        string stopped = player.GetPlaybackDiagnosticText();
        Assert.Contains(Global._("Last playback"), stopped);
        Assert.Contains("pcm_s16le", stopped);
        Assert.Contains($"{Global._("Duration")}: 5 s", stopped);
    }
}
