using System.Globalization;

using MpvNet.Native;

using static MpvNet.Native.LibMpv;

namespace MpvNet;

public partial class MainPlayer
{
    internal const ulong PlaybackDiagnosticUnloadHook = 7;

    // The libmpv event loop is the only writer. The UI reads an immutable snapshot.
    volatile PlaybackDiagnostic? _playbackDiagnostic;

    void StartPlaybackDiagnostic(string path) => _playbackDiagnostic = new(PlaybackDiagnostic.ClassifySource(path))
    {
        PlaylistEntryId = GetPlayingEntryId()
    };

    void RecordPlaybackDiagnosticFailure(StreamingFailureCategory category)
    {
        if (_playbackDiagnostic is { IsLast: false } sample && sample.Failure != category)
            _playbackDiagnostic = sample with { Failure = category };
    }

    void CapturePlaybackDiagnostic()
    {
        if (_playbackDiagnostic is { IsLast: false } sample)
            _playbackDiagnostic = ReadPlaybackDiagnostic(sample);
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

    public string GetPlaybackDiagnosticText()
    {
        PlaybackDiagnostic? sample = _playbackDiagnostic;
        if (sample is { PlaylistEntryId: { } entryId } && entryId == GetPlayingEntryId())
        {
            PlaybackDiagnostic current = ReadPlaybackDiagnostic(sample);
            sample = entryId == GetPlayingEntryId() && ReferenceEquals(sample, _playbackDiagnostic)
                ? current : _playbackDiagnostic;
        }

        return PlaybackDiagnostic.Format(AppInfo.Version,
            LibMpvRuntime.Diagnostics.LoadedFile == LibMpvLibraryLoader.X86_64V3FileName, sample);
    }

    string? GetPlayingEntryId() =>
        TryGetPropertyString("playlist-playing-pos", out string position) &&
        int.TryParse(position, NumberStyles.None, CultureInfo.InvariantCulture, out int _) &&
        TryGetPropertyString($"playlist/{position}/id", out string id) ? id : null;

    PlaybackDiagnostic ReadPlaybackDiagnostic(PlaybackDiagnostic snapshot)
    {
        PlaybackDiagnosticSource source = snapshot.Source;
        bool online = source is PlaybackDiagnosticSource.Http or PlaybackDiagnosticSource.Network or
            PlaybackDiagnosticSource.Live or PlaybackDiagnosticSource.Extractor;
        if (online)
        {
            if (_networkCacheMedia.IsLive)
                source = PlaybackDiagnosticSource.Live;
            else if (source == PlaybackDiagnosticSource.Http &&
                TryGetPropertyString("user-data/mpv/ytdl/json-subprocess-result/status", out string _))
                source = PlaybackDiagnosticSource.Extractor;
        }

        double? position = ReadDiagnosticNumber("time-pos");
        bool? buffering = online ? ReadDiagnosticFlag("paused-for-cache") : null;
        var state = ReadDiagnosticFlag("pause") == true && position.HasValue ? PlaybackDiagnosticState.Paused
            : buffering == true || ReadDiagnosticFlag("core-idle") == true && position.HasValue
                ? PlaybackDiagnosticState.Waiting
                : position.HasValue ? PlaybackDiagnosticState.Playing : snapshot.State;
        return snapshot with
        {
            Source = source,
            State = state,
            Position = position ?? snapshot.Position,
            Duration = ReadDiagnosticNumber("duration") ?? snapshot.Duration,
            AudioCodec = ReadDiagnosticCodec("current-tracks/audio/codec") ?? snapshot.AudioCodec,
            VideoCodec = ReadDiagnosticCodec("current-tracks/video/codec") ?? snapshot.VideoCodec,
            Buffering = buffering,
            BufferedSeconds = online ? ReadDiagnosticNumber("demuxer-cache-duration") : null,
            InputBytesPerSecond = online ? ReadDiagnosticNumber("cache-speed") : null
        };
    }

    double? ReadDiagnosticNumber(string property) =>
        TryGetPropertyString(property, out string text) &&
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) &&
        double.IsFinite(value) && value >= 0 ? value : null;

    bool? ReadDiagnosticFlag(string property) =>
        TryGetPropertyString(property, out string text) ? text switch { "yes" => true, "no" => false, _ => null } : null;

    string? ReadDiagnosticCodec(string property) =>
        TryGetPropertyString(property, out string value) ? PlaybackDiagnostic.Codec(value) : null;
}
