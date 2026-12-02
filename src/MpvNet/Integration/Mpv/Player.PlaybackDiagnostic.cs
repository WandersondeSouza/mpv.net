using System.Globalization;
using System.Threading.Tasks;

using MpvNet.Native;

using static MpvNet.Native.LibMpv;

namespace MpvNet;

public partial class MainPlayer
{
    internal const ulong PlaybackDiagnosticUnloadHook = 7;
    const ulong PlaybackDiagnosticReply = 1;
    const string PlaybackProperties = "${=time-pos:}\n${=duration:}\n${=pause:}\n${=core-idle:}\n" +
        "${=options/aid:}\n${=current-tracks/audio/codec:}\n${=options/vid:}\n${=current-tracks/video/codec:}";
    const string NetworkProperties = "\n${=paused-for-cache:}\n${=demuxer-cache-duration:}\n${=cache-speed:}";

    // The libmpv event loop is the only writer. The UI reads an immutable snapshot.
    volatile PlaybackDiagnostic? _playbackDiagnostic;
    volatile int _diagnosticPlaylistPosition = -1;
    long _diagnosticGeneration;
    readonly object _diagnosticRequestLock = new();
    (long Generation, TaskCompletionSource<bool> Completion)? _diagnosticRequest;

    void StartPlaybackDiagnostic(string path)
    {
        _diagnosticPlaylistPosition = GetPropertyInt("playlist-playing-pos");
        _playbackDiagnostic = new(PlaybackDiagnostic.ClassifySource(path))
        {
            Generation = ++_diagnosticGeneration,
            PlaylistEntryId = ReadPlayingEntryId(_diagnosticPlaylistPosition)
        };
    }

    internal void ObservePlaybackDiagnosticPosition() =>
        ObservePropertyInt("playlist-playing-pos", position => _diagnosticPlaylistPosition = position);

    void ReadDiagnosticSource()
    {
        var sample = _playbackDiagnostic;
        bool currentNetworkItem = sample is { IsLast: false, ShowsNetworkMetrics: true, PlaylistEntryId: not null } &&
            sample.PlaylistEntryId == ReadPlayingEntryId(GetPropertyInt("playlist-playing-pos"));
        if (_networkCacheSession is not null || currentNetworkItem)
            ReadResolverCacheMetadata();
        if (!currentNetworkItem || sample is null)
            return;

        bool live = sample.Source == PlaybackDiagnosticSource.Live || _resolverCacheMetadata.Live == true ||
            PlaybackDiagnostic.ClassifySource(GetPropertyString("stream-open-filename")) == PlaybackDiagnosticSource.Live;
        bool extractor = sample.Source == PlaybackDiagnosticSource.Extractor || _resolverCacheMetadataRead ||
            TryGetPropertyString("user-data/mpv/ytdl/json-subprocess-result/status", out string _);
        _playbackDiagnostic = sample with { Source = PlaybackDiagnostic.ClassifySource(Path, live, extractor) };
    }

    void RecordPlaybackDiagnosticFailure(StreamingFailureCategory category)
    {
        if (_playbackDiagnostic is { IsLast: false } sample && sample.Failure != category)
            _playbackDiagnostic = sample with { Failure = category };
    }

    void CapturePlaybackDiagnostic()
    {
        if (_playbackDiagnostic is not { IsLast: false, PlaylistEntryId: not null } sample)
            return;

        int position = GetPropertyInt("playlist-playing-pos");
        if (position >= 0 && ParsePlaybackDiagnostic(sample,
            Expand(BuildDiagnosticExpansion(sample, position))) is { } refreshed)
            _playbackDiagnostic = refreshed;
    }

    void EndPlaybackDiagnostic(mpv_end_file_reason reason, string errorText)
    {
        if (_playbackDiagnostic is not { IsLast: false } sample)
            return;

        _playbackDiagnostic = sample with
        {
            IsLast = true,
            PlaylistEntryId = null,
            State = reason switch
            {
                mpv_end_file_reason.MPV_END_FILE_REASON_ERROR => PlaybackDiagnosticState.Failed,
                mpv_end_file_reason.MPV_END_FILE_REASON_EOF => PlaybackDiagnosticState.Ended,
                _ => PlaybackDiagnosticState.Stopped
            },
            Failure = sample.Failure ?? (reason == mpv_end_file_reason.MPV_END_FILE_REASON_ERROR
                ? StreamingFailureDiagnostics.FromMpvError(errorText).Category : null)
        };
    }

    public Task<bool> RefreshPlaybackDiagnosticAsync()
    {
        if (_playbackDiagnostic is not { IsLast: false } sample)
            return Task.FromResult(true);

        int position = _diagnosticPlaylistPosition;
        if (position < 0 || sample.PlaylistEntryId is null)
            return Task.FromResult(false);

        lock (_diagnosticRequestLock)
        {
            // Keep at most one native request outstanding when the core or event loop is delayed.
            if (_diagnosticRequest is { } pending)
                return pending.Generation == sample.Generation ? pending.Completion.Task : Task.FromResult(false);

            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!TryQueueCommand(PlaybackDiagnosticReply, "expand-text", BuildDiagnosticExpansion(sample, position)))
                return Task.FromResult(false);

            _diagnosticRequest = (sample.Generation, completion);
            return completion.Task;
        }
    }

    internal void CancelPlaybackDiagnosticRefresh()
    {
        lock (_diagnosticRequestLock)
        {
            _diagnosticRequest?.Completion.TrySetResult(false);
            _diagnosticRequest = null;
        }
    }

    internal override void OnCommandReply(MpvEventSnapshot data)
    {
        if (data.ReplyUserData != PlaybackDiagnosticReply)
        {
            base.OnCommandReply(data);
            return;
        }

        lock (_diagnosticRequestLock)
        {
            if (_diagnosticRequest is not { } request)
                return;

            bool updated = false;
            if (_playbackDiagnostic is { IsLast: false } sample && sample.Generation == request.Generation &&
                ParsePlaybackDiagnostic(sample, data.CommandResult) is { } refreshed)
            {
                _playbackDiagnostic = refreshed;
                updated = true;
            }

            _diagnosticRequest = null;
            request.Completion.TrySetResult(updated);
        }
    }

    public bool HasCurrentPlaybackDiagnostic => _playbackDiagnostic is { IsLast: false };

    public string GetPlaybackDiagnosticText() => GetPlaybackDiagnosticText(reused: false);

    public string GetPlaybackDiagnosticText(bool reused) => PlaybackDiagnostic.Format(AppInfo.Version,
        LibMpvRuntime.Diagnostics.LoadedFile == LibMpvLibraryLoader.X86_64V3FileName, _playbackDiagnostic, reused);

    string? ReadPlayingEntryId(int position) => position >= 0 &&
        TryGetPropertyString($"playlist/{position}/id", out string id) ? id : null;

    static string BuildDiagnosticExpansion(PlaybackDiagnostic sample, int position) =>
        string.Create(CultureInfo.InvariantCulture, $"${{?=playlist-playing-pos=={position}:${{=playlist/{position}/id:}}}}\n") +
        PlaybackProperties + (sample.ShowsNetworkMetrics ? NetworkProperties : "");

    static PlaybackDiagnostic? ParsePlaybackDiagnostic(PlaybackDiagnostic snapshot, string? result)
    {
        bool online = snapshot.ShowsNetworkMetrics;
        string[]? values = result?.Split('\n');
        if (values is not [var entryId, var time, var duration, var paused, var idle,
            var audioSelection, var audioCodec, var videoSelection, var videoCodec, ..] ||
            values.Length != (online ? 12 : 9) || entryId != snapshot.PlaylistEntryId)
            return null;

        double? position = ReadDiagnosticNumber(time);
        bool? buffering = online ? ReadDiagnosticFlag(values[9]) : null;
        var state = paused == "yes" && position.HasValue ? PlaybackDiagnosticState.Paused
            : buffering == true || idle == "yes" && position.HasValue
                ? PlaybackDiagnosticState.Waiting
                : position.HasValue ? PlaybackDiagnosticState.Playing : snapshot.State;
        return snapshot with
        {
            State = state,
            Position = position ?? snapshot.Position,
            Duration = ReadDiagnosticNumber(duration) ?? snapshot.Duration,
            AudioCodec = audioSelection == "no" ? null : PlaybackDiagnostic.Codec(audioCodec) ?? snapshot.AudioCodec,
            VideoCodec = videoSelection == "no" ? null : PlaybackDiagnostic.Codec(videoCodec) ?? snapshot.VideoCodec,
            Buffering = buffering,
            BufferedSeconds = online ? ReadDiagnosticNumber(values[10]) : null,
            InputBytesPerSecond = online ? ReadDiagnosticNumber(values[11]) : null
        };
    }

    static double? ReadDiagnosticNumber(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
        double.IsFinite(value) && value >= 0 ? value : null;

    static bool? ReadDiagnosticFlag(string text) =>
        text switch { "yes" => true, "no" => false, _ => null };
}
