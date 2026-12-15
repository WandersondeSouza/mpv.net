using System.Threading;
using System.Threading.Tasks;

using MpvNet.Windows.Services.MediaTransport;

namespace MpvNet.Windows.WinForms;

public partial class MainForm
{
    readonly AudioArtworkCache _audioArtworkCache;
    OnlineAudioArtwork? _onlineAudioArtwork;
    AudioArtworkRequest? _audioArtworkRequest;
    (CancellationTokenSource Cancellation, Task Work)? _audioArtworkOperation;
    readonly List<Task> _audioArtworkRetirements = [];
    readonly List<(long Generation, string Path, Task Command)> _nativeArtworkFiles = [];
    string? _audioArtworkPath;
    byte[]? _audioArtworkPng;
    bool _audioArtworkPlaybackReady;
    HashSet<string>? _artworkExplicitOptions;

    void ResetAudioArtwork(long generation)
    {
        _audioArtworkPlaybackReady = false;
        CancelAudioArtwork();
        _audioArtworkPath = null;
        _audioArtworkPng = null;
        _audioArtworkRequest = null;
        foreach (var artwork in _nativeArtworkFiles.Where(item => item.Generation < generation))
            RetireNativeArtwork(artwork.Path, artwork.Command);
        _nativeArtworkFiles.RemoveAll(item => item.Generation < generation);
        Player.SetPropertyString("user-data/mpvnet/audio-artwork-source", "none");
    }

    void RetireNativeArtwork(string path, Task command)
    {
        // A late UI callback leaves its staged file to the session cleanup in App.Dispose.
        if (_closingInput || _managedResourcesDisposed)
            return;

        _audioArtworkRetirements.RemoveAll(task => task.IsCompletedSuccessfully);
        _audioArtworkRetirements.Add(DeleteAfterCommandAsync(path, command, _lifetimeCancellation.Token));
    }

    internal static async Task DeleteAfterCommandAsync(string path, Task command, CancellationToken token)
    {
        try
        {
            await command.WaitAsync(token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            DeleteNativeArtwork(path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The session will be removed after native destruction.
        }
        catch (Exception ex)
        {
            Log.Debug($"Temporary playback artwork cleanup failed: {ex.GetType().Name}");
        }
    }

    void CancelAudioArtwork()
    {
        _audioArtworkRetirements.RemoveAll(task => task.IsCompletedSuccessfully);
        if (_audioArtworkOperation is not { } operation)
            return;

        _audioArtworkOperation = null;
        _audioArtworkRetirements.Add(FinishAudioArtworkAsync(operation.Cancellation, operation.Work));
    }

    static async Task FinishAudioArtworkAsync(CancellationTokenSource cancellation, Task work)
    {
        using (cancellation)
        {
            try
            {
                await Task.WhenAll(cancellation.CancelAsync(), work).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Audio artwork cancellation failed.");
            }
        }
    }

    async Task FinishArtworkAsync()
    {
        try
        {
            await Task.WhenAll(_audioArtworkRetirements).ConfigureAwait(false);
        }
        finally
        {
            await _audioArtworkCache.StopMaintenanceAsync(flush: App.AudioArtworkCacheEnabled).ConfigureAwait(false);
        }
    }

    MediaTransportSnapshot ResolveAudioArtwork(MediaTransportSnapshot snapshot, long generation)
    {
        if (!_audioArtworkPlaybackReady || !IsCurrentMediaTransportGeneration(generation))
            return snapshot;
        if (snapshot.Metadata is not { MediaType: MediaTransportMediaType.Music } metadata)
        {
            CancelAudioArtwork();
            _audioArtworkPath = null;
            _audioArtworkPng = null;
            _audioArtworkRequest = null;
            return snapshot;
        }
        bool embedded = Player.GetPropertyBool("current-tracks/video/albumart", false) &&
            !Player.GetPropertyBool("current-tracks/video/external", false);
        string selectedVideo = Player.GetPropertyString("vid");
        _artworkExplicitOptions ??= MpvOptionConfiguration.GetExplicitOptions();
        bool explicitChoice = _artworkExplicitOptions.Contains("*") || new[] {
            "vid", "video", "audio-display", "cover-art-auto", "cover-art-file", "cover-art-files",
            "cover-art-files-append", "external-file", "external-files", "track-auto-selection", "autoload-files"
        }.Any(_artworkExplicitOptions.Contains);
        // vid reports "no" when audio simply has no picture. options/vid
        // distinguishes that from the user's explicit decision to disable it.
        bool canAdd = !explicitChoice && Player.GetPropertyString("options/vid") == "auto" &&
            Player.GetPropertyBool("track-auto-selection", false) && Player.GetPropertyBool("autoload-files", false) &&
            Player.GetPropertyString("cover-art-auto") != "no";
        var identity = new AudioArtworkIdentity(metadata.AlbumArtist ?? metadata.Artist, metadata.Album,
            ReadAudioArtworkTag("musicbrainz_albumid", "MusicBrainz Album Id"),
            ReadAudioArtworkTag("musicbrainz_releasegroupid", "MusicBrainz Release Group Id"));
        var request = new AudioArtworkRequest(Player.GetPropertyString("path"), true, false, embedded,
            Player.GetPropertyBool("current-tracks/video/albumart", false)
                ? Player.GetPropertyString("current-tracks/video/external-filename") : null,
            selectedVideo, Player.GetPropertyString("audio-display"), canAdd,
            App.AudioArtworkOnline, App.AudioArtworkPreferOnline, identity,
            new AudioArtistIdentity(ReadAudioArtworkTag("artist") ?? ReadAudioArtworkTag("album_artist", "albumartist"),
                ReadAudioArtworkTag("musicbrainz_artistid", "MusicBrainz Artist Id")));

        if (_audioArtworkPath != null && StringComparer.OrdinalIgnoreCase.Equals(request.SelectedCoverPath, _audioArtworkPath))
        {
            _audioArtworkRequest = request;
            return snapshot with { Metadata = metadata with { ThumbnailPng = _audioArtworkPng } };
        }

        if (request != _audioArtworkRequest)
        {
            CancelAudioArtwork();
            _audioArtworkRequest = request;
            _audioArtworkPath = null;
            _audioArtworkPng = null;
            Player.SetPropertyString("user-data/mpvnet/audio-artwork-source", "none");
            _onlineAudioArtwork ??= new(_audioArtworkCache);
            var resolver = new AudioArtworkResolver(_audioArtworkCache, _onlineAudioArtwork);
            var cancellationSource = new CancellationTokenSource();
            CancellationToken token = cancellationSource.Token;
            Task work = Task.Run(async () =>
            {
                string? stagedPath = null;
                bool posted = false;
                try
                {
                    var result = await resolver.ResolveImageAsync(request, cancellation =>
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (generation != Interlocked.Read(ref _mediaTransportGeneration))
                            return Task.FromResult<AlbumArtworkPixels?>(null);
                        AlbumArtworkPixels? pixels = Player.CaptureAlbumArtwork();
                        cancellation.ThrowIfCancellationRequested();
                        if (generation != Interlocked.Read(ref _mediaTransportGeneration) ||
                            Player.GetPropertyString("path") != request.Path || Player.GetPropertyString("vid") != request.VideoSelection)
                            return Task.FromResult<AlbumArtworkPixels?>(null);
                        return Task.FromResult(pixels);
                    }, token).ConfigureAwait(false);
                    if (result == null)
                        return;

                    if (result.AddToPlayer && request.AllowAdd)
                    {
                        try { stagedPath = await StageNativeArtworkAsync(result, token).ConfigureAwait(false); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            Log.Debug($"Temporary playback artwork unavailable: {ex.GetType().Name}");
                        }
                    }

                    token.ThrowIfCancellationRequested();
                    BeginInvoke(() =>
                    {
                        if (token.IsCancellationRequested || _closingInput || _managedResourcesDisposed ||
                            generation != Interlocked.Read(ref _mediaTransportGeneration) || request != _audioArtworkRequest ||
                            Player.GetPropertyString("path") != request.Path || Player.GetPropertyString("vid") != request.VideoSelection ||
                            Player.GetPropertyString("audio-display") != request.AudioDisplay)
                        {
                            if (stagedPath != null && result.Source != "default")
                                RetireNativeArtwork(stagedPath, Task.CompletedTask);
                            return;
                        }
                        _audioArtworkPath = stagedPath;
                        _audioArtworkPng = result.Image.Png;
                        Player.SetPropertyString("user-data/mpvnet/audio-artwork-source", result.Source);
                        if (stagedPath != null)
                        {
                            if (result.Source == "default")
                                Player.AddAlbumArtwork(stagedPath);
                            else
                                _nativeArtworkFiles.Add((generation, stagedPath, Player.AddSessionAlbumArtwork(stagedPath)));
                        }
                        UpdateMediaTransport(MediaTransportChange.Artwork);
                    });
                    posted = true;
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Debug($"Audio artwork unavailable: {ex.GetType().Name}"); }
                finally
                {
                    if (!posted && stagedPath != null && Path.GetFileName(stagedPath) != "default.png")
                        DeleteNativeArtwork(stagedPath);
                }
            });
            _audioArtworkOperation = (cancellationSource, work);
        }
        return _audioArtworkPng == null ? snapshot : snapshot with { Metadata = metadata with { ThumbnailPng = _audioArtworkPng } };
    }

    static async Task<string> StageNativeArtworkAsync(AudioArtworkResolver.Result artwork, CancellationToken token)
    {
        string directory = Path.Combine(App.SessionTempFolder, "PlaybackArtwork");
        TemporaryFileCleanup.CheckLocalPath(directory);
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, artwork.Source == "default" ? "default.png" : Guid.NewGuid().ToString("N") + ".png");
        if (!File.Exists(file))
            await AudioArtworkCache.WriteAtomicAsync(file, artwork.Image.Png, token).ConfigureAwait(false);
        return file;
    }

    static void DeleteNativeArtwork(string path)
    {
        try
        {
            TemporaryFileCleanup.CheckLocalPath(path);
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"Temporary playback artwork cleanup unavailable: {ex.GetType().Name}");
        }
    }

    string? ReadAudioArtworkTag(params string[] names)
    {
        foreach (string name in names)
        {
            string value = Player.GetPropertyString("metadata/by-key/" + name);
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return null;
    }
}
