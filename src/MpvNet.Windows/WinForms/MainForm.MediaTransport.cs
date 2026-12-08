using System.Globalization;
using System.Threading;

using MpvNet;
using MpvNet.Native;
using MpvNet.Windows.Services.MediaTransport;

namespace MpvNet.Windows.WinForms;

public partial class MainForm
{
    [Flags]
    enum MediaTransportChange
    {
        None = 0,
        Metadata = 1,
        Artwork = 2,
        Navigation = 4,
        Timeline = 8,
        Position = 16,
        Chapters = 32,
        All = Metadata | Artwork | Navigation | Timeline | Position | Chapters
    }

    long _mediaTransportGeneration;
    long _mediaTransportLoadedGeneration = -1;
    bool _mediaTransportMediaLoaded =>
        Interlocked.Read(ref _mediaTransportLoadedGeneration) == Interlocked.Read(ref _mediaTransportGeneration);

    long _mediaTransportStateGeneration = -1;
    MediaTransportSnapshot _mediaTransportState = MediaTransportSnapshot.Disabled;
    MediaTransportMetadata? _mediaTransportMetadata;
    int _mediaTransportChapterCount;

    void Player_StartFile() => InvalidateMediaTransport();

    void Player_EndFile(LibMpv.mpv_end_file_reason reason) => InvalidateMediaTransport();

    void InvalidateMediaTransport()
    {
        _videoClick.Invalidate();
        Interlocked.Increment(ref _mediaTransportGeneration);
        UpdateMediaTransport();
    }

    void Player_Seek() => UpdateMediaTransport(MediaTransportChange.Position);

    void Player_PlaybackRestart()
    {
        long generation = Interlocked.Read(ref _mediaTransportGeneration);
        RunOnUiThread(() =>
        {
            if (!IsCurrentMediaTransportGeneration(generation) || !_mediaTransportMediaLoaded)
                return;

            MediaTransportChange change = MediaTransportChange.Position;
            if (!_audioArtworkPlaybackReady)
                change |= MediaTransportChange.Artwork;
            _audioArtworkPlaybackReady = true;
            RefreshMediaTransport(generation, change);
        });
    }

    void MediaTransportTimer_Tick(object? sender, EventArgs e)
    {
        long generation = _mediaTransportStateGeneration;
        if (!IsCurrentMediaTransportGeneration(generation) || !_mediaTransportMediaLoaded ||
            _mediaTransportState.PlaybackStatus != MediaTransportPlaybackStatus.Playing || !_mediaTransportState.CanSeek)
            return;

        MediaTransportSnapshot snapshot = _mediaTransportState with { Position = ReadMediaTransportPosition() };
        if (!IsCurrentMediaTransportGeneration(generation) || !_mediaTransportMediaLoaded)
            return;

        _mediaTransportState = snapshot;
        _mediaTransport?.Publish(snapshot);
    }

    void HandleMediaTransportCommand(MediaTransportCommandEventArgs args)
    {
        if (InvokeRequired)
        {
            long generation = Interlocked.Read(ref _mediaTransportGeneration);
            RunOnUiThread(() =>
            {
                if (generation == Interlocked.Read(ref _mediaTransportGeneration))
                    HandleMediaTransportCommand(args);
            });
            return;
        }

        long currentGeneration = _mediaTransportStateGeneration;
        if (!IsCurrentMediaTransportGeneration(currentGeneration) || !_mediaTransportMediaLoaded)
            return;

        Log.Debug($"Media transport command: {args.Command}");

        switch (args.Command)
        {
            case MediaTransportCommand.Play:
                Player.CommandV("set", "pause", "no");
                break;
            case MediaTransportCommand.Pause:
                Player.CommandV("set", "pause", "yes");
                break;
            case MediaTransportCommand.Stop:
                Player.CancelLiveStreamRecovery();
                Player.CommandV("stop");
                break;
            case MediaTransportCommand.Next:
                Player.CommandV("playlist-next", "force");
                break;
            case MediaTransportCommand.Previous:
                Player.CommandV("playlist-prev", "force");
                break;
            case MediaTransportCommand.Seek:
            case MediaTransportCommand.FastForward:
            case MediaTransportCommand.Rewind:
                MediaTransportSnapshot seekState = _mediaTransportState;
                if (seekState.CanSeek && args.Command is MediaTransportCommand.FastForward or MediaTransportCommand.Rewind)
                    seekState = seekState with { Position = ReadMediaTransportPosition() };
                if (MediaTransportController.GetSeekPosition(seekState, args) is not TimeSpan position ||
                    !IsCurrentMediaTransportGeneration(currentGeneration) || !_mediaTransportMediaLoaded)
                    break;

                // PlaybackRestart publishes the actual seek result.
                Player.CommandV(
                    "seek",
                    position.TotalSeconds.ToString(CultureInfo.InvariantCulture),
                    "absolute+exact");
                break;
        }
    }

    bool IsCurrentMediaTransportGeneration(long generation) =>
        !_managedResourcesDisposed && !_closingInput &&
        generation == Interlocked.Read(ref _mediaTransportGeneration);

    void UpdateMediaTransport(MediaTransportChange change = MediaTransportChange.None)
    {
        if (_mediaTransport == null || _managedResourcesDisposed || _closingInput)
            return;

        long generation = Interlocked.Read(ref _mediaTransportGeneration);
        RunOnUiThread(() => RefreshMediaTransport(generation, change));
    }

    void RefreshMediaTransport(long generation, MediaTransportChange change)
    {
        if (_mediaTransport == null || !IsCurrentMediaTransportGeneration(generation))
            return;

        if (_mediaTransportStateGeneration != generation)
        {
            _mediaTransportStateGeneration = generation;
            _mediaTransportState = MediaTransportSnapshot.Disabled;
            _mediaTransportMetadata = null;
            _mediaTransportChapterCount = 0;
            ResetAudioArtwork(generation);
        }

        bool loaded = _mediaTransportMediaLoaded;
        MediaTransportSnapshot snapshot = loaded
            ? RefreshLoadedMediaTransport(_mediaTransportState, change, generation)
            : MediaTransportSnapshot.Disabled;
        if (!IsCurrentMediaTransportGeneration(generation) || loaded != _mediaTransportMediaLoaded)
            return;

        _mediaTransportState = snapshot;
        _mediaTransport.Publish(snapshot);
        UpdateTaskbarThumbnail(snapshot);

        if (_mediaTransport.IsAvailable && snapshot.CanSeek && snapshot.PlaybackStatus == MediaTransportPlaybackStatus.Playing)
            _mediaTransportTimer?.Start();
        else
            _mediaTransportTimer?.Stop();
    }

    MediaTransportSnapshot RefreshLoadedMediaTransport(MediaTransportSnapshot snapshot, MediaTransportChange change, long generation)
    {
        bool paused = Player.Paused;
        bool ended = Player.FileEnded;
        snapshot = snapshot with
        {
            IsEnabled = true,
            IsMediaLoaded = true,
            PlaybackStatus = ended ? MediaTransportPlaybackStatus.Stopped
                : paused ? MediaTransportPlaybackStatus.Paused : MediaTransportPlaybackStatus.Playing,
            CanPlay = paused,
            CanPause = !paused && !ended,
            CanStop = !ended
        };

        if ((change & MediaTransportChange.Navigation) != 0)
        {
            int playlistCount = Player.GetPropertyInt("playlist-count");
            int playlistPosition = Player.PlaylistPos;
            if (playlistPosition < 0)
                playlistPosition = Player.GetPropertyInt("playlist-pos");
            snapshot = snapshot with
            {
                CanPrevious = playlistCount > 1 && playlistPosition > 0,
                CanNext = playlistCount > 1 && playlistPosition >= 0 && playlistPosition + 1 < playlistCount
            };
        }

        if ((change & MediaTransportChange.Timeline) != 0)
        {
            double duration = Player.GetPropertyDouble("duration", false);
            snapshot = snapshot with
            {
                Duration = MediaTransportSnapshot.FromSeconds(duration),
                CanSeek = MediaTransportSnapshot.SupportsSeeking(Player.GetPropertyBool("seekable", false),
                    Player.GetPropertyBool("partially-seekable", false), duration)
            };
        }

        if ((change & MediaTransportChange.Chapters) != 0)
            _mediaTransportChapterCount = Player.GetPropertyInt("chapter-list/count");

        if (snapshot.CanSeek && (change & (MediaTransportChange.Position | MediaTransportChange.Timeline)) != 0)
            snapshot = snapshot with { Position = ReadMediaTransportPosition() };

        if ((change & MediaTransportChange.Metadata) != 0)
            _mediaTransportMetadata = ReadMediaTransportMetadata(SetTitleInternal());

        if ((change & (MediaTransportChange.Metadata | MediaTransportChange.Artwork)) != 0)
            snapshot = ResolveAudioArtwork(snapshot with { Metadata = _mediaTransportMetadata }, generation);

        return snapshot;
    }

    TimeSpan ReadMediaTransportPosition() =>
        MediaTransportSnapshot.FromSeconds(Player.GetPropertyDouble("time-pos", false));

    MediaTransportMetadata ReadMediaTransportMetadata(string? expandedWindowTitle)
    {
        string path = Player.GetPropertyString("path");
        bool albumArt = Player.GetPropertyBool("current-tracks/video/albumart", false);
        // Containers such as OGG can hold audio or video. Inspect native
        // tracks so an audio-only OGG (or a disabled real video) is classified
        // from its contents rather than its extension or selected track.
        bool hasVideo = MediaHasRealVideo();
        bool hasAudio = FileTypes.IsAudioFile(path) || !string.IsNullOrWhiteSpace(Player.GetPropertyString("audio-codec"));
        string? trackText = Player.GetPropertyString("metadata/by-key/track");
        uint? trackNumber = uint.TryParse(trackText, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint track)
            && track > 0
                ? track
                : null;

        // Validate the original expansion before formatting can hide a path or URL.
        string mediaTitle = MediaTransportMetadataBuilder.GetSafeTitle(expandedWindowTitle) != null
            ? Text
            : Player.GetPropertyString("media-title");
        return MediaTransportMetadataBuilder.Build(new(
            Path: path,
            MediaTitle: mediaTitle,
            FileName: Player.GetPropertyString("filename/no-ext"),
            HasVideo: hasVideo,
            HasAudio: hasAudio,
            Artist: Player.GetPropertyString("metadata/by-key/artist"),
            Album: Player.GetPropertyString("metadata/by-key/album"),
            TrackNumber: trackNumber,
            Subtitle: AppInfo.Product,
            AlbumArtist: Player.GetPropertyString("metadata/by-key/album_artist") is { Length: > 0 } albumArtist
                ? albumArtist : Player.GetPropertyString("metadata/by-key/albumartist"),
            ThumbnailPath: albumArt ? Player.GetPropertyString("current-tracks/video/external-filename") : null));
    }

    void RunOnUiThread(Action action)
    {
        try
        {
            if (IsDisposed || Disposing)
                return;

            if (InvokeRequired)
                BeginInvoke(action);
            else
                action();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // The player may finish on its event thread while the form is closing.
        }
    }

    bool MediaHasRealVideo()
    {
        int count = Player.GetPropertyInt("track-list/count");
        if (count > 1024)
            return true; // An unusually large track list must not hide real video.
        for (int i = 0; i < count; i++)
            if (Player.GetPropertyString($"track-list/{i}/type") == "video" &&
                !Player.GetPropertyBool($"track-list/{i}/albumart", false))
                return true;
        return false;
    }
}
