using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using MpvNet.Extensions;
using MpvNet.Help;
using MpvNet.Native;

using static MpvNet.Native.LibMpv;

namespace MpvNet;

public partial class MainPlayer
{
    const ulong PlayingTitleHookUserData = 8;
    const string PlayingTitleProperty = "user-data/mpvnet/playing-title";
    const string DefaultPlayingMessage = "${" + PlayingTitleProperty + ":${media-title}}";

    public string? ExpandWindowTitle(string? template)
    {
        if (template == "${filename}" && GetPropertyString("path").Contains("://", StringComparison.Ordinal))
            template = "${media-title}";

        string title = Expand(template);
        return title == "(unavailable)" || GetPropertyInt("playlist-pos") == -1 ? null : title;
    }

    void PublishPlayingTitle()
    {
        // mpv expands osd-playing-msg on the first playback restart, which can
        // precede the frontend's file-loaded and title change callbacks.
        string template = TitleHelp.TrimWindowTitleTemplate(GetPropertyString("title"));
        string? title = ExpandWindowTitle(template);
        SetPropertyString(PlayingTitleProperty, TitleHelp.FormatWindowTitle(title));
    }

    internal const ulong PlaylistTitleHookUserData = 2;
    public const string LoadfileOptionsInsertionIndex = "-1";
    // Legacy constant retained for binary/source consumers. The automatic policy
    // is now applied only by the per-item hook, not by loadfile arguments.
    public const string AutomaticStreamingLoadOptions = NetworkCachePolicy.BalancedHttpOptions;

    public void SetBluRayTitle(int id) => LoadFiles(new[] { @"bd://" + id }, false, false, source: MediaInputSource.InternalCommand);

    public DateTime LastLoad;

    public void LoadFiles(
        string[]? files,
        bool loadFolder,
        bool append,
        string? fallbackInput = null,
        MediaInputSource source = MediaInputSource.Unknown)
    {
        IReadOnlyList<MediaLoadRequest> requests = MediaInputNormalizer.NormalizeMany(files, source, append);
        if (requests.Count == 0)
        {
            Log.Debug($"LoadFiles skipped because no files were supplied. loadFolder={loadFolder}, append={append}");
            return;
        }

        bool replaceRequested = !append;

        if ((DateTime.Now - LastLoad).TotalMilliseconds < 1000)
        {
            Log.Debug("LoadFiles called within 1000 ms of previous load; forcing append mode.");
            append = true;
        }

        if (replaceRequested)
            BeginNewMediaLoad();

        LastLoad = DateTime.Now;
        Log.Debug($"Loading media inputs. count={requests.Count}, source={source}, loadFolder={loadFolder}, append={append}, fallback='{Log.SafeValue(fallbackInput)}', inputs={Log.SafeValues(requests.Select(request => request.Input))}");

        ArmAutoLoadFolder(loadFolder && !append);

        // A multiselection of ordinary media files can enter mpv as one titled
        // collection. Keep special inputs (ISO, subtitles, scripts, URLs) below.
        if (requests.All(request => CanLoadAsTitledFile(request.Input)))
        {
            List<PlaylistFileItem> items = PlaylistFile.PrepareForPlayback(requests.Select(request =>
                new PlaylistFileItem(ConvertFilePath(request.Input), request.Title ?? "")));
            SendPreparedPlaylistItems(items, append, PlayerCancellationToken);
            return;
        }

        for (int i = 0; i < requests.Count; i++)
        {
            MediaLoadRequest request = requests[i];
            string file = request.Input;

            string originalFile = file;
            file = ConvertFilePath(file);
            Log.Debug($"Prepared media input at index {i}: original='{Log.SafeValue(originalFile)}', converted='{Log.SafeValue(file)}'");

            string ext = file.Ext();
            Log.Debug($"Media input extension classified. index={i}, extension='{ext}', path='{Log.SafeValue(file)}'");

            if (OperatingSystem.IsWindows())
            {
                switch (ext)
                {
                    case "avs":
                        Log.Debug("Loading AviSynth support for .avs input.");
                        LoadAviSynth();
                        break;
                    case "lnk":
                        string shortcutTarget = GetShortcutTarget(file);
                        Log.Debug($"Resolved shortcut target. shortcut='{Log.SafeValue(file)}', target='{Log.SafeValue(shortcutTarget)}'");
                        file = shortcutTarget;
                        break;
                }
            }

            if (FileTypes.IsPlaylist(ext) && File.Exists(file))
            {
                bool appendPlaylist = append || i > 0 || !string.IsNullOrEmpty(GetPropertyString("path"));

                try
                {
                    var playlistItems = PlaylistFile.Read(file);
                    List<PlaylistFileItem> itemsToLoad = [];
                    Log.Debug($"Playlist file expanded. path='{Log.SafeValue(file)}', parsedItems={playlistItems.Count}, appendPlaylist={appendPlaylist}");

                    foreach (var item in playlistItems)
                    {
                        if (PlaylistContainsPath(item.Path))
                        {
                            Log.Debug($"Skipping playlist duplicate item: '{Log.SafeValue(item.Path)}'");
                            continue;
                        }

                        itemsToLoad.Add(item);
                    }

                    if (itemsToLoad.Count > 0)
                    {
                        Log.Debug($"Loading playlist items. playlist='{Log.SafeValue(file)}', count={itemsToLoad.Count}, append={appendPlaylist}");
                        LoadPlaylistItems(itemsToLoad, appendPlaylist);
                    }
                    else
                    {
                        Log.Debug($"Playlist file did not add new items. path='{Log.SafeValue(file)}'");

                        if (string.IsNullOrEmpty(GetPropertyString("path")))
                            TryLoadFallbackDirect(fallbackInput, file, appendPlaylist, "empty playlist expansion");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, $"Playlist expansion failed; playback fallback will be attempted. playlist='{Log.SafeValue(file)}', fallback='{Log.SafeValue(fallbackInput)}'");

                    if (!TryLoadFallbackDirect(fallbackInput, file, appendPlaylist, "playlist expansion failure"))
                    {
                        Log.Debug($"Falling back to raw playlist file through mpv. playlist='{Log.SafeValue(file)}'");
                        SendLoadfile(file, i, append);
                    }
                }
            }
            else if (ext == "iso")
            {
                Log.Debug($"Loading ISO media input: '{Log.SafeValue(file)}'");
                LoadISO(file);
            }
            else if(FileTypes.Subtitle.Contains(ext))
            {
                Log.Debug($"Adding subtitle from media input: '{Log.SafeValue(file)}'");
                CommandV("sub-add", file);
            }
            else
            {
                if (CanLoadAsTitledFile(file))
                    SendPreparedPlaylistItems(PlaylistFile.PrepareForPlayback([new(file, request.Title ?? "")]),
                        append || i > 0, PlayerCancellationToken);
                else
                    SendLoadfile(file, i, append, request.Title);
            }
        }

        if (string.IsNullOrEmpty(GetPropertyString("path")))
        {
            Log.Debug("mpv path property is empty after LoadFiles; setting playlist-pos to 0.");
            SetPropertyInt("playlist-pos", 0);
        }
    }

    static bool CanLoadAsTitledFile(string file)
    {
        string extension = file.Ext();
        return File.Exists(file) && extension is not ("avs" or "iso" or "lnk") &&
            !FileTypes.IsPlaylist(extension) && !FileTypes.Subtitle.Contains(extension) &&
            (FileTypes.IsAudio(extension) || FileTypes.IsVideo(extension));
    }

    void BeginNewMediaLoad()
    {
        ResetPreparedPlaylistState();

        lock (_mediaLoadStateLock)
        {
            _mediaLoadGeneration++;
            _liveReconnectAttempts = 0;
            _scheduledLiveReconnectGeneration = 0;
        }
    }

    public void CancelLiveStreamRecovery()
    {
        lock (_mediaLoadStateLock)
        {
            _mediaLoadGeneration++;
            _liveReconnectAttempts = 0;
            _scheduledLiveReconnectGeneration = 0;
        }
    }

    void LoadPlaylistItems(List<PlaylistFileItem> items, bool append)
    {
        List<PlaylistFileItem> preparedItems = PlaylistFile.PrepareForPlayback(items);
        if (preparedItems.Count == 0)
            return;

        Log.Debug($"Queueing prepared playlist items. sourceCount={items.Count}, preparedCount={preparedItems.Count}, mode={(append ? "append" : "replace")}");
        SchedulePlayerTask(cancellationToken => SendPreparedPlaylistItems(preparedItems, append, cancellationToken));
    }

    void SendPreparedPlaylistItems(List<PlaylistFileItem> preparedItems, bool append, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Handle == IntPtr.Zero)
            return;

        // Keep the validation formerly performed by each loadfile request,
        // particularly rejection of newlines/NUL before serializing an M3U.
        preparedItems = PlaylistFile.PrepareForPlayback(preparedItems.Select(item =>
            MediaInputNormalizer.Normalize(item.Path, MediaInputSource.Playlist, append, item.Title))
            .OfType<MediaLoadRequest>().Select(request => new PlaylistFileItem(request.Input, request.Title ?? "")));
        if (preparedItems.Count == 0)
            return;

        List<PlaylistFileItem> expectedItems = append
            ? PlaylistFile.PrepareForPlayback(ReadCurrentPlaylistItems().Concat(preparedItems))
            : preparedItems;

        // EXTINF publishes every native playlist title while inserting the
        // collection, including entries that have never been played. loadfile's
        // force-media-title only becomes visible when that entry is loaded.
        // Use a short file path: mpv includes the origin in EVERY playlist entry.
        // memory:// would repeat the entire M3U when selectors read the queue.
        LoadPreparedPlaylist(preparedItems, append ? "append" : "replace", cancellationToken);

        RememberPreparedPlaylist(expectedItems);
    }

    void LoadPreparedPlaylist(IEnumerable<PlaylistFileItem> items, string mode,
        CancellationToken cancellationToken = default, string? index = null)
    {
        string playlist = PlaylistFile.WriteTempM3u(items);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (index == null)
                CommandV("loadlist", playlist, mode);
            else
                CommandV("loadlist", playlist, mode, index);
        }
        finally
        {
            // libmpv parses the M3U before returning from the synchronous command.
            PlaylistFile.DeleteTempM3u(playlist);
        }
    }

    void ApplyPlaylistEntryOptions()
    {
        string path = GetPropertyString("path");
        // loadlist carries titles in EXTINF; keep that same display title when
        // file metadata arrives. Never replace the path/URL used for playback.
        int position = GetPropertyInt("playlist-pos");
        string title = position >= 0 ? GetPropertyString($"playlist/{position}/title") : "";
        if (!string.IsNullOrWhiteSpace(title) &&
            GetPlaylistPathKey(GetPropertyString($"playlist/{position}/filename")) == GetPlaylistPathKey(path) &&
            string.IsNullOrEmpty(GetPropertyString("file-local-options/force-media-title")))
        {
            SetPropertyString("file-local-options/force-media-title", TitleHelp.NormalizeMediaTitle(title));
        }

        // Prepared collections now use loadlist. Preserve loadfile's YouTube
        // playlist option for these entries too, before ytdl resolves the URL.
        if (YouTubeMediaPolicy.ShouldEnableNativePlaylist(path))
        {
            IReadOnlySet<string> explicitOptions = MpvOptionConfiguration.GetExplicitOptions();
            if (!MpvOptionConfiguration.IsExplicit(explicitOptions, "ytdl-raw-options") &&
                !MpvOptionConfiguration.IsExplicit(explicitOptions, "ytdl-raw-options-append") &&
                GetPropertyString("option-info/ytdl-raw-options/set-locally") != "yes" &&
                GetPropertyString("option-info/ytdl-raw-options/set-from-commandline") != "yes")
            {
                CommandV("change-list", "file-local-options/ytdl-raw-options", "append", "yes-playlist=");
            }
        }
    }

    bool TryLoadFallbackDirect(string? fallbackInput, string failedInput, bool append, string reason)
    {
        if (string.IsNullOrWhiteSpace(fallbackInput))
            return false;

        if (GetPlaylistPathKey(fallbackInput) == GetPlaylistPathKey(failedInput))
            return false;

        Log.Debug($"Playback fallback activated. reason='{reason}', fallback='{Log.SafeValue(fallbackInput)}', failedInput='{Log.SafeValue(failedInput)}', append={append}");
        SendLoadfile(ConvertFilePath(fallbackInput), append ? 1 : 0, append);

        return true;
    }

    void SendLoadfile(string file, int index, bool append, string? title = null)
    {
        MediaInputClassification classification = MediaInputClassifier.Classify(file);
        IReadOnlySet<string> explicitOptions = classification.IsNetwork
            ? MpvOptionConfiguration.GetExplicitOptions()
            : MpvOptionConfiguration.EmptyOptions;
        if (index == 0 && !append)
            Log.Debug($"Sending loadfile replace to mpv: '{Log.SafeValue(file)}'");
        else
            Log.Debug($"Sending loadfile append to mpv: '{Log.SafeValue(file)}'");

        CommandV(BuildLoadfileArgs(file, index, append, title, explicitOptions));
    }

    public static bool ShouldUseAutomaticStreamingOptions(string file) =>
        NetworkCachePolicy.Resolve(file).IsEnabled;

    public static string[] BuildLoadfileArgs(string file, int index, bool append)
        => BuildLoadfileArgs(file, index, append, null);

    public static string[] BuildLoadfileArgs(string file, int index, bool append, string? title)
    {
        MediaInputClassification classification = MediaInputClassifier.Classify(file);
        IReadOnlySet<string> explicitOptions = classification.IsNetwork
            ? MpvOptionConfiguration.GetExplicitOptions()
            : MpvOptionConfiguration.EmptyOptions;
        return BuildLoadfileArgs(file, index, append, title, explicitOptions);
    }

    static string[] BuildLoadfileArgs(
        string file,
        int index,
        bool append,
        string? title,
        IReadOnlySet<string> explicitOptions)
    {
        string mode = index == 0 && !append ? "replace" : "append";
        // Cache belongs to on_load, after scripts/profiles and yt-dlp. Injecting
        // it here would mark our values explicit and prevent later refinement.
        string options = "";

        if (!string.IsNullOrWhiteSpace(title))
            options = string.IsNullOrEmpty(options)
                ? "force-media-title=" + EscapeLoadfileOption(title)
                : options + ",force-media-title=" + EscapeLoadfileOption(title);

        if (YouTubeMediaPolicy.ShouldEnableNativePlaylist(file) &&
            !MpvOptionConfiguration.IsExplicit(explicitOptions, "ytdl-raw-options") &&
            !MpvOptionConfiguration.IsExplicit(explicitOptions, "ytdl-raw-options-append"))
        {
            options = string.IsNullOrEmpty(options)
                ? YouTubeMediaPolicy.NativePlaylistLoadOption
                : options + "," + YouTubeMediaPolicy.NativePlaylistLoadOption;
        }

        if (!string.IsNullOrEmpty(options))
            return ["loadfile", file, mode, LoadfileOptionsInsertionIndex, options];

        return index == 0 && !append
            ? ["loadfile", file]
            : ["loadfile", file, mode];
    }

    static string EscapeLoadfileOption(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(",", "\\,", StringComparison.Ordinal);

    bool PlaylistContainsPath(string path)
    {
        string json = GetPropertyString("playlist");

        if (string.IsNullOrWhiteSpace(json))
            return false;

        string key = GetPlaylistPathKey(path);

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("filename", out JsonElement filenameElement))
                    continue;

                string? filename = filenameElement.GetString();

                if (!string.IsNullOrWhiteSpace(filename) && GetPlaylistPathKey(filename) == key)
                    return true;
            }
        }
        catch (Exception ex)
        {
            LogNonBlockingMetadataFailure("Playlist duplicate detection", path, ex);
        }

        return false;
    }

    static string GetPlaylistPathKey(string path) => PlaylistFile.GetAddressKey(path);

    public static string ConvertFilePath(string path)
    {
        if ((path.Contains(":/") && !path.Contains("://")) || (path.Contains(":\\") && path.Contains('/')))
            path = path.Replace("/", "\\");

        if (!path.Contains(':') && !path.StartsWith("\\\\") && File.Exists(path))
            path = System.IO.Path.GetFullPath(path);

        if (OperatingSystem.IsWindows() &&
            path.Length >= 260 &&
            !path.StartsWith(@"\\?\") &&
            !path.Contains("://") &&
            System.IO.Path.IsPathFullyQualified(path) &&
            File.Exists(path))
        {
            if (path.StartsWith(@"\\"))
                return @"\\?\UNC\" + path[2..];

            return @"\\?\" + path;
        }

        return path;
    }

    public void LoadISO(string path)
        => SchedulePlayerTask(cancellationToken => LoadISOAsync(path, cancellationToken));

    async Task LoadISOAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var mi = new MediaInfo(path);

            if (mi.GetGeneral("Format") == "ISO 9660 / DVD Video")
            {
                Command("stop");
                await Task.Delay(500, cancellationToken);
                SetPropertyString("dvd-device", path);
                LoadFiles([@"dvd://"], false, false, source: MediaInputSource.InternalCommand);
            }
            else
            {
                Command("stop");
                await Task.Delay(500, cancellationToken);
                SetPropertyString("bluray-device", path);
                LoadFiles([@"bd://"], false, false, source: MediaInputSource.InternalCommand);
            }
        }
        catch (Exception ex)
        {
            LogNonBlockingMetadataFailure("MediaInfo ISO detection", path, ex);
            CommandV("loadfile", path);
        }
    }

    public void LoadDiskFolder(string path)
        => SchedulePlayerTask(cancellationToken => LoadDiskFolderAsync(path, cancellationToken));

    async Task LoadDiskFolderAsync(string path, CancellationToken cancellationToken)
    {
        FolderMediaSelection selection = FolderMediaDiscovery.Discover(path, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        Log.Debug($"Folder discovery completed. kind={selection.Kind}, items={selection.Items.Count}, failures={selection.Failures}, skippedEntries={selection.SkippedEntries}");

        if (selection.Kind == FolderMediaKind.Collection)
        {
            if (!ApplyFolderMediaSelection(selection, cancellationToken))
                CommandV("show-text", selection.RootAccessible
                    ? _("No playable media was found in this drive or folder.")
                    : _("The selected drive or folder could not be read."), "5000");
            return;
        }

        BeginNewMediaLoad();
        ArmAutoLoadFolder(false);
        Command("stop");
        await Task.Delay(500, cancellationToken);
        bool bluRay = selection.Kind == FolderMediaKind.BluRay;
        SetPropertyString(bluRay ? "bluray-device" : "dvd-device", selection.Root);
        // Explicit opening always replaces, including within LoadFiles' append grace period.
        LastLoad = DateTime.Now;
        SendLoadfile(bluRay ? "bd://" : "dvd://", 0, false);
    }

    internal bool ApplyFolderMediaSelection(FolderMediaSelection selection, CancellationToken cancellationToken)
    {
        if (!selection.RootAccessible || selection.Items.Count == 0)
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        BeginNewMediaLoad();
        ArmAutoLoadFolder(false);
        LastLoad = DateTime.Now;
        SendPreparedPlaylistItems(selection.Items, false, cancellationToken);
        return true;
    }

    async Task LoadFolderAsync(CancellationToken cancellationToken)
    {
        if (!App.AutoLoadFolder)
            return;

        try
        {
            await Task.Delay(1000, cancellationToken);

            lock (_loadFolderLock)
            {
                string path = GetPropertyString("path");
                Log.Debug($"Auto-load folder check. currentPath='{Log.SafeValue(path)}'");

                if (_isNormalizingAutocreatedPlaylist || !File.Exists(path))
                    return;

                int playlistCount = GetPropertyInt("playlist-count");

                if (playlistCount != 1)
                {
                    NormalizeAutocreatedPlaylist();
                    return;
                }

                string dir = Environment.CurrentDirectory;

                if (path.Contains(":/") && !path.Contains("://"))
                    path = path.Replace("/", "\\");

                if (path.Contains('\\'))
                    dir = System.IO.Path.GetDirectoryName(path)!;

                List<string> files = FileTypes.GetFolderMediaFiles(Directory.GetFiles(dir), path).ToList();
                Log.Debug($"Auto-load folder found candidate files. directory='{Log.SafeValue(dir)}', count={files.Count}");

                if (OperatingSystem.IsWindows())
                    files.Sort(new StringLogicalComparer());

                List<PlaylistFileItem> playlistItems = BuildFolderPlaylistItems(files);
                int index = playlistItems.FindIndex(i => GetPlaylistPathKey(i.Path) == GetPlaylistPathKey(path));

                if (playlistItems.Count == 0)
                    return;

                playlistItems.RemoveAll(i => GetPlaylistPathKey(i.Path) == GetPlaylistPathKey(path));

                if (playlistItems.Count > 0)
                    LoadPlaylistItems(playlistItems, true);

                if (index > 0)
                    CommandV("playlist-move", "0", (index + 1).ToString());
            }
        }
        finally
        {
            FinishAutoLoadFolder();
        }
    }

    static List<PlaylistFileItem> BuildFolderPlaylistItems(IEnumerable<string> files)
    {
        List<PlaylistFileItem> ret = [];

        foreach (string file in files)
        {
            IEnumerable<PlaylistFileItem> items;

            try
            {
                items = FileTypes.IsPlaylist(file.Ext())
                    ? PlaylistFile.Read(file)
                    : [new PlaylistFileItem(file, "")];
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"Folder playlist expansion skipped because a playlist file failed. path='{Log.SafeValue(file)}'");
                continue;
            }

            foreach (var item in items)
                ret.Add(item);
        }

        return PlaylistFile.PrepareForPlayback(ret);
    }

    internal void ScheduleAutocreatedPlaylistNormalization()
    {
        CancellationTokenSource debounce = CancellationTokenSource.CreateLinkedTokenSource(PlayerCancellationToken);
        CancellationTokenSource? previous;

        lock (_playlistNormalizationStateLock)
        {
            previous = _playlistNormalizationDebounce;
            previous?.Cancel();
            _playlistNormalizationDebounce = debounce;
        }

        TrackEventTask(DebouncePlaylistNormalizationAsync(debounce));
    }

    async Task DebouncePlaylistNormalizationAsync(CancellationTokenSource debounce)
    {
        try
        {
            await Task.Delay(PlaylistNormalizationDelay, debounce.Token).ConfigureAwait(false);
            SchedulePlayerTask(_ => NormalizeAutocreatedPlaylist());
        }
        catch (OperationCanceledException) when (debounce.IsCancellationRequested)
        {
        }
        finally
        {
            lock (_playlistNormalizationStateLock)
            {
                if (ReferenceEquals(_playlistNormalizationDebounce, debounce))
                    _playlistNormalizationDebounce = null;
            }

            debounce.Dispose();
        }
    }

    void NormalizeAutocreatedPlaylist()
    {
        if (_isNormalizingAutocreatedPlaylist)
            return;

        int playlistCount = GetPropertyInt("playlist-count");
        if (!ShouldNormalizeAutocreatedPlaylist(playlistCount))
            return;

        List<PlaylistFileItem> items = ReadCurrentPlaylistItems(playlistCount);
        if (IsPreparedPlaylist(items))
            return;

        int playingPosition = GetPlayingPlaylistPosition();
        List<PlaylistFileItem> preparedItems = PlaylistFile.PrepareForPlayback(items, playingPosition);
        if (preparedItems.Count == 0)
            return;

        bool addressesChanged = !PlaylistFile.HasSameAddresses(items, PlaylistFile.GetAddressKeys(preparedItems));
        bool titlesChanged = addressesChanged || items
            .Select((item, index) => !string.Equals(item.Title, preparedItems[index].Title, StringComparison.Ordinal))
            .Any(changed => changed);

        if (!addressesChanged && !titlesChanged)
        {
            RememberPreparedPlaylist(preparedItems);
            return;
        }

        try
        {
            _isNormalizingAutocreatedPlaylist = true;
            ApplyPreparedNativePlaylist(preparedItems, items, playingPosition);
            // mpv exposes playlist titles as read-only. For a foreign playlist
            // already playing, force-media-title fixes the player text while
            // retaining that entry/ID. Cache the resulting native snapshot so
            // its original current-entry title cannot trigger a rebuild loop.
            RememberPreparedPlaylist(ReadCurrentPlaylistItems());
            Log.Debug($"Prepared native playlist once. sourceCount={items.Count}, preparedCount={preparedItems.Count}, duplicatesRemoved={items.Count - preparedItems.Count}");
        }
        finally
        {
            _isNormalizingAutocreatedPlaylist = false;
        }
    }

    void ApplyPreparedNativePlaylist(
        IReadOnlyList<PlaylistFileItem> preparedItems,
        IReadOnlyList<PlaylistFileItem> sourceItems,
        int playingPosition)
    {
        string playingKey = playingPosition >= 0 && playingPosition < sourceItems.Count
            ? GetPlaylistPathKey(sourceItems[playingPosition].Path)
            : "";
        int preparedPlayingPosition = playingKey.Length == 0
            ? -1
            : preparedItems.ToList().FindIndex(item =>
                GetPlaylistPathKey(item.Path).Equals(playingKey, StringComparison.OrdinalIgnoreCase));

        if (preparedPlayingPosition < 0)
        {
            LoadPreparedPlaylist(preparedItems, "replace");
            return;
        }

        List<PlaylistFileItem> beforePlaying = preparedItems.Take(preparedPlayingPosition).ToList();
        List<PlaylistFileItem> afterPlaying = preparedItems.Skip(preparedPlayingPosition + 1).ToList();
        PlaylistFileItem playingItem = preparedItems[preparedPlayingPosition];

        CommandV("playlist-clear");

        if (beforePlaying.Count > 0)
            LoadPreparedPlaylist(beforePlaying, "insert-at", index: "0");

        if (afterPlaying.Count > 0)
            LoadPreparedPlaylist(afterPlaying, "append");

        SetPropertyString("file-local-options/force-media-title", playingItem.Title);
    }

    int GetPlayingPlaylistPosition()
    {
        int playingPosition = GetPropertyInt("playlist-playing-pos");
        return playingPosition >= 0 ? playingPosition : GetPropertyInt("playlist-pos");
    }

    List<PlaylistFileItem> ReadCurrentPlaylistItems(int? knownCount = null)
    {
        int playlistCount = knownCount ?? GetPropertyInt("playlist-count");
        List<PlaylistFileItem> items = [];

        for (int index = 0; index < playlistCount; index++)
        {
            string title = GetPropertyString($"playlist/{index}/title");
            string filename = GetPropertyString($"playlist/{index}/filename");
            items.Add(new PlaylistFileItem(ConvertFilePath(filename), title));
        }

        return items;
    }

    bool IsPreparedPlaylist(IEnumerable<PlaylistFileItem> items)
    {
        lock (_playlistNormalizationStateLock)
            return PlaylistFile.HasSameItems(items, _preparedPlaylistSnapshot);
    }

    void RememberPreparedPlaylist(IEnumerable<PlaylistFileItem> items)
    {
        lock (_playlistNormalizationStateLock)
            _preparedPlaylistSnapshot = items.ToArray();
    }

    void ResetPreparedPlaylistState()
    {
        CancellationTokenSource? debounce;

        lock (_playlistNormalizationStateLock)
        {
            _preparedPlaylistSnapshot = [];
            debounce = _playlistNormalizationDebounce;
            debounce?.Cancel();
            _playlistNormalizationDebounce = null;
        }
    }

    [SupportedOSPlatform("windows")]
    void LoadAviSynth()
    {
        if (_aviSynthModuleHandle != IntPtr.Zero)
            return;

        string? configuredDll = Environment.GetEnvironmentVariable("AviSynthDLL");  // StaxRip sets it in portable mode
        string library = !string.IsNullOrWhiteSpace(configuredDll) && File.Exists(configuredDll)
            ? configuredDll
            : "AviSynth.dll";
        nint module = LoadLibrary(library);
        if (module == IntPtr.Zero)
        {
            var exception = new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            Log.Error(exception, $"AviSynth could not be loaded. library='{Log.SafeValue(library)}'");
            return;
        }

        // libmpv/AviSynth may execute code from this module for the rest of the process.
        // Keep the module reference deliberately; FreeLibrary during player shutdown is unsafe.
        _aviSynthModuleHandle = module;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr LoadLibrary(string path);

    [SupportedOSPlatform("windows")]
    public static string GetShortcutTarget(string path)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new PlatformNotSupportedException("WScript.Shell is unavailable.");
        object? shell = null;
        object? shortcut = null;

        try
        {
            shell = Activator.CreateInstance(shellType)
                ?? throw new InvalidOperationException("WScript.Shell could not be created.");
            dynamic dynamicShell = shell;
            shortcut = dynamicShell.CreateShortcut(path);
            dynamic dynamicShortcut = shortcut;
            return dynamicShortcut.TargetPath as string ?? "";
        }
        finally
        {
            // Both RCWs are created exclusively by this method and never escape it.
            if (shortcut != null && Marshal.IsComObject(shortcut))
                Marshal.FinalReleaseComObject(shortcut);
            if (shell != null && Marshal.IsComObject(shell))
                Marshal.FinalReleaseComObject(shell);
        }
    }
}
