using System.Globalization;

namespace MpvNet;

internal enum PlaybackDiagnosticSource { Unknown, LocalFile, Http, Network, Live, Extractor }
internal enum PlaybackDiagnosticState { Loading, Playing, Paused, Waiting, Stopped, Ended, Failed }

// Only these fields can be copied. Source names, titles and raw errors never enter the snapshot.
internal sealed record PlaybackDiagnostic(
    PlaybackDiagnosticSource Source,
    PlaybackDiagnosticState State = PlaybackDiagnosticState.Loading,
    double? Position = null,
    double? Duration = null,
    string? AudioCodec = null,
    string? VideoCodec = null,
    bool? Buffering = null,
    double? BufferedSeconds = null,
    double? InputBytesPerSecond = null,
    StreamingFailureCategory? Failure = null,
    bool IsLast = false)
{
    internal string? PlaylistEntryId { get; init; }
    internal long Generation { get; init; }
    internal bool ShowsNetworkMetrics => Source is PlaybackDiagnosticSource.Http or PlaybackDiagnosticSource.Network or
        PlaybackDiagnosticSource.Live or PlaybackDiagnosticSource.Extractor;

    internal static PlaybackDiagnosticSource ClassifySource(string path, bool live = false, bool extractor = false)
    {
        MediaInputClassification input = MediaInputClassifier.Classify(path);
        if (input.IsNetwork)
        {
            if (live || input.NetworkKind is NetworkMediaKind.Rtsp or NetworkMediaKind.Rtmp or NetworkMediaKind.DatagramLive)
                return PlaybackDiagnosticSource.Live;
            if (input.Scheme == "ytdl" || extractor && input.Scheme is "http" or "https")
                return PlaybackDiagnosticSource.Extractor;
            return input.Scheme is "http" or "https" ? PlaybackDiagnosticSource.Http : PlaybackDiagnosticSource.Network;
        }

        return !string.IsNullOrWhiteSpace(path) && path != "-" && input.Scheme is "" or "file" && input.IsValid
            ? PlaybackDiagnosticSource.LocalFile : PlaybackDiagnosticSource.Unknown;
    }

    internal static string Format(Version version, bool usesV3, PlaybackDiagnostic? sample, bool reused = false)
    {
        string header = $"MPV.NET Media Player {version} | libmpv: {(usesV3 ? "x86_64-v3" : "x86_64")}";
        if (sample is null)
            return header + BR + _("No playback information available.");

        string unavailable = _("Unavailable");
        string scope = sample.IsLast ? _("Last playback") : _("Current playback");
        if (reused && !sample.IsLast)
            scope += $" ({_("Last available sample")})";
        string source = sample.Source switch
        {
            PlaybackDiagnosticSource.LocalFile => _("Local file"),
            PlaybackDiagnosticSource.Http => _("HTTP stream"),
            PlaybackDiagnosticSource.Network => _("Network stream"),
            PlaybackDiagnosticSource.Live => _("Live stream"),
            PlaybackDiagnosticSource.Extractor => "yt-dlp",
            _ => unavailable
        };
        string state = sample.State switch
        {
            PlaybackDiagnosticState.Loading => _("Loading"),
            PlaybackDiagnosticState.Playing => _("Playing"),
            PlaybackDiagnosticState.Paused => _("Paused"),
            PlaybackDiagnosticState.Waiting => _("Waiting"),
            PlaybackDiagnosticState.Ended => _("Ended"),
            PlaybackDiagnosticState.Failed => _("Failed"),
            _ => _("Stopped")
        };
        string failure = sample.Failure switch
        {
            null => _("No error reported"),
            StreamingFailureCategory.Unknown => _("Unknown cause"),
            { } category => category.ToString()
        };
        List<string> lines =
        [
            header,
            $"{scope}: {source} | {state}",
            $"{_("Position")}: {Number(sample.Position, "s")} | {_("Duration")}: {Number(sample.Duration, "s")}",
            $"{_("Audio")}: {Codec(sample.AudioCodec) ?? unavailable} | {_("Video")}: {Codec(sample.VideoCodec) ?? unavailable}"
        ];
        if (sample.ShowsNetworkMetrics)
        {
            string buffering = sample.Buffering is bool active ? (active ? _("Yes") : _("No")) : unavailable;
            lines.Add($"{_("Buffering")}: {buffering} | {_("Buffered")}: {Number(sample.BufferedSeconds, "s")} | {_("Input rate")}: {Number(sample.InputBytesPerSecond, "B/s")}");
        }
        lines.Add($"{_("Last reported error")}: {failure}");
        return string.Join(BR, lines);

        string Number(double? number, string unit) => number is double value && double.IsFinite(value) && value >= 0
            ? value.ToString("0.##", CultureInfo.CurrentCulture) + " " + unit : unavailable;
    }

    // mpv's track codec field is a canonical decoder identifier. Reject anything
    // outside that syntax even when a user-supplied native library returns it.
    internal static string? Codec(string? value) =>
        value is { Length: > 0 and <= 48 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
            ? value : null;
}
