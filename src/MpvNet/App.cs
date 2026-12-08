
using CommunityToolkit.Mvvm.Messaging;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;

using MpvNet.Extensions;
using MpvNet.Help;
using MpvNet.MVVM;

namespace MpvNet;

public class AppClass : IDisposable
{
    const int SelectMenuVersion = 6;
    const string DonationPortalUrl = "https://www.gestaodesistemas.com.br/mpvnet";
    const string OfficialWebsiteUrl = "https://www.gestaodesistemas.com.br/mpvnet";

    public List<string> TempFiles { get; } = new ();

    public string TempFolder => TemporaryFileCleanup.DefaultTempFolder + Path.DirectorySeparatorChar;
    internal string SessionTempFolder => _temporarySession.GetDirectory();
    public string ConfPath { get => Player.ConfigFolder + "mpvnet.conf"; }
    public string ProcessInstance { get; set; } = "single";
    public string DarkMode { get; set; } = "always";
    public string DarkTheme { get; set; } = "dark";
    public string LightTheme { get; set; } = "light";
    public string StartSize { get; set; } = "height-session";
    public string Language { get; set; } = LocalizationService.ResolveStartupLanguage();
    public string CommandLine { get; set; } = Environment.CommandLine;
    public string MenuSyntax { get; set; } = "#menu:";

    public bool AutoLoadFolder { get; set; }
    public bool AutomaticNetworkCache { get; set; } = true;
    public bool AudioArtworkCacheEnabled { get; set; } = true;
    public bool AudioArtworkOnline { get; set; } = true;
    public bool AudioArtworkPreferOnline { get; set; }
#if ENABLE_FILE_LOGGING
    public bool DebugMode { get; set; } = true;
#else
    public bool DebugMode { get; set; }
#endif
    public bool Exit { get; set; }
    public bool IsTerminalAttached { get; } = Environment.GetEnvironmentVariable("_started_from_console") == "yes";
    public bool MediaInfo { get; set; } = true;
    public bool Queue { get; set; }
    public bool RememberAudioDevice { get; set; } = true;
    public bool RememberVolume { get; set; } = true;
    public bool RememberWindowPosition { get; set; }
    public bool SaveNetworkUrlsInRecent { get; set; }

    public int RecentCount { get; set; } = 15;

    // Compatibility alias for existing extensions/CLI. The policy only reads the toggle.
    public string NetworkCacheProfile {
        get => AutomaticNetworkCache ? "resilient" : "off";
        set => AutomaticNetworkCache = NetworkCachePolicy.NormalizeProfile(value) != "off";
    }

    public float AutofitAudio { get; set; } = 0.7f;
    public float AutofitImage { get; set; } = 0.8f;
    public float MinimumAspectRatio { get; set; }
    public float MinimumAspectRatioAudio { get; set; }

    readonly ExtensionService _extensionService = new();
    readonly object _lifecycleLock = new();
    readonly TemporarySession _temporarySession = new(AppPaths.Temp);

    AppSettings? _settings;
    TextWriterTraceListener? _debugTraceListener;
    bool _previousTraceAutoFlush;
    bool _initialized;
    bool _disposed;

    public AppClass()
    {
        _extensionService.UnhandledException += ExtensionService_UnhandledException;
        StrongReferenceMessenger.Default.Register<MainWindowIsLoadedMessage>(this, OnMainWindowIsLoaded);
    }

    public AppSettings Settings => _settings ??= SettingsStore.Load();

    public void Init()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_initialized)
                return;

            _initialized = true;
        }

        try
        {
            Log.Debug("Initializing application configuration.");
            Task.Run(() => TemporaryFileCleanup.Cleanup(AppPaths.Temp, DateTime.UtcNow));
            string resolvedConfigFolder = Player.ConfigFolder;
            EnsureInitialMpvConf();
            Dictionary<string, string> loadedPlayerConfiguration = Player.Conf;
            Log.Debug(
                $"Player configuration initialized. folder='{Log.SafeValue(resolvedConfigFolder)}', " +
                $"propertyCount={loadedPlayerConfiguration.Count}");

            foreach (var i in Conf)
                ProcessProperty(i.Key, i.Value, true);

            // These settings are needed before Player.Init creates the native player.
            foreach (var argument in MpvNet.CommandLine.Arguments.Where(pair =>
                pair.Name is "language" or "audio-artwork-cache"))
                ProcessProperty(argument.Name, argument.Value);

            SanitizeRecentFiles();

            EnsureInitialSelectMenuConf();

            if (DebugMode)
                InitializeDebugTraceListener(Player.ConfigFolder + "MpvNet-debug.log");

            Player.Shutdown += Player_Shutdown;
            Player.Initialized += Player_Initialized;
            Log.Debug($"Application configuration initialized. debugMode={DebugMode}.");
        }
        catch
        {
            lock (_lifecycleLock)
                _initialized = false;
            DisposeDebugTraceListener();
            throw;
        }
    }

    void ExtensionService_UnhandledException(Exception exception)
    {
        Log.Error(exception, "Extension failed with an unhandled exception.");
        Terminal.WriteError(exception);
    }

    void OnMainWindowIsLoaded(object recipient, MainWindowIsLoadedMessage message) =>
        BackgroundTaskRunner.Run(() => _extensionService.LoadFolder(Player.ConfigFolder + "extensions"));

    internal void InitializeDebugTraceListener(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!Log.DiagnosticFileLoggingEnabled)
            return;

        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_debugTraceListener != null)
                return;

            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            if (File.Exists(filePath))
                File.Delete(filePath);

            _previousTraceAutoFlush = Trace.AutoFlush;
            _debugTraceListener = new TextWriterTraceListener(filePath, "mpv.net debug file");
            Trace.Listeners.Add(_debugTraceListener);
            Trace.AutoFlush = true;
        }
    }

    internal void DisposeDebugTraceListener()
    {
        lock (_lifecycleLock)
        {
            if (_debugTraceListener == null)
                return;

            _debugTraceListener.Flush();
            Trace.Listeners.Remove(_debugTraceListener);
            _debugTraceListener.Dispose();
            _debugTraceListener = null;
            Trace.AutoFlush = _previousTraceAutoFlush;
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
            return;

        lock (_lifecycleLock)
        {
            if (_disposed)
                return;

            _disposed = true;
        }

        if (_initialized)
        {
            Player.Shutdown -= Player_Shutdown;
            Player.Initialized -= Player_Initialized;
        }

        StrongReferenceMessenger.Default.UnregisterAll(this);
        _extensionService.UnhandledException -= ExtensionService_UnhandledException;
        try
        {
            string[] files;
            lock (TempFiles)
            {
                files = [.. TempFiles];
                TempFiles.Clear();
            }

            foreach (string file in files)
                FileHelp.Delete(file);
        }
        finally
        {
            _temporarySession.Dispose();
            DisposeDebugTraceListener();
        }
    }

    public static string About => "MPV.NET Media Player\n" +
        "Repository: https://github.com/WandersondeSouza/mpv.net\n" +
        "Maintainer: Wanderson Estanislau de Souza Rodrigues\n" +
        "Based on the original mpv.net project by Frank Skare / stax76\n" +
        $"{_("Tip: installing Codec Guide can improve codec support and playback.")}\n" +
        "Copyright (C) 2000-2024 mpv.net/mpv/mplayer\n" +
        $"{AppInfo.Product} v{AppInfo.Version}" + GetLastWriteTime(Environment.ProcessPath!) + "\n" +
        $"{Player.GetPropertyString("mpv-version")}" + GetLastWriteTime(RuntimeComponents.ResolveComponentPath("libmpv-2.dll")) + "\n" +
        $"ffmpeg {Player.GetPropertyString("ffmpeg-version")}\n" +
        $"MediaInfo v{FileVersionInfo.GetVersionInfo(RuntimeComponents.ResolveComponentPath("MediaInfo.dll")).FileVersion}" +
        $"{GetLastWriteTime(RuntimeComponents.ResolveComponentPath("MediaInfo.dll"))}" + "\n" + "GPL v2 License";

    public static string CodecGuideTip => _("Tip: installing Codec Guide can improve codec support and playback.");
    public static string DonationLinkTitle => _("Make a donation to help maintain the project.");
    public static string DonationLinkDescription => _("Your donation helps keep MPV.NET Media Player in development, with improvements, fixes, and ongoing project support.");
    public string DonationUrl => GetDonationUrl(Language);

    public static string GetOfficialWebsiteUrl(string? language)
    {
        LanguageDefinition? definition = LanguageCatalog.FindInterfaceLanguage(language);

        if (definition == null)
            return $"{OfficialWebsiteUrl}?language=pt-BR";

        CultureInfo culture = CultureInfo.GetCultureInfo(definition.NormalizedCultureName);
        string publicLanguage = culture.IsNeutralCulture
            ? CultureInfo.CreateSpecificCulture(culture.Name).Name
            : culture.Name;

        return $"{OfficialWebsiteUrl}?language={Uri.EscapeDataString(publicLanguage)}";
    }

    public static string GetDonationUrl(string? language)
    {
        string resolved = LocalizationService.ResolveMpvNetLanguage(language);
        string publicLanguage = resolved.ToLowerInvariant() switch
        {
            "portuguese-brazil" => "pt-BR",
            "portuguese-portugal" => "pt-PT",
            "chinese-china" => "zh-CN",
            "chinese-taiwan" => "zh-TW",
            "chinese-hongkong" => "zh-HK",
            "hindi" => "hi-IN",
            "arabic" => "ar-SA",
            "ukrainian" => "uk-UA",
            "indonesian" => "id-ID",
            "bulgarian" => "bg",
            "german" => "de",
            "spanish" => "es",
            "french" => "fr",
            "italian" => "it",
            "japanese" => "ja",
            "korean" => "ko",
            "polish" => "pl",
            "russian" => "ru",
            "turkish" => "tr",
            _ => "en"
        };
        return $"{DonationPortalUrl}?language={Uri.EscapeDataString(publicLanguage)}";
    }

    static string GetLastWriteTime(string path) => $" ({File.GetLastWriteTime(path).ToShortDateString()})";

    void EnsureInitialMpvConf()
    {
        string defaultConfigFolder = AppPaths.WithTrailingSeparator(AppPaths.DefaultConfig);

        if (!StringComparer.OrdinalIgnoreCase.Equals(Player.ConfigFolder, defaultConfigFolder))
            return;

        if (File.Exists(Player.ConfPath))
            return;

        FileHelp.WriteAllTextAtomic(Player.ConfPath,
            "# Initial mpv/mpv.net configuration." + BR +
            "# This file is created only when no user mpv.conf exists." + BR +
            BR +
            "# Streaming URLs may receive the conservative network-cache policy configured in mpvnet.conf." + BR);
    }

    public void EnsureInitialSelectMenuConf()
    {
        string path = Player.ConfigFolder + "menu.conf";
        string culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
        string header = $"# mpv.net autogenerated select.lua menu; culture={culture}; version={SelectMenuVersion}";

        if (File.Exists(path))
        {
            string content = File.ReadAllText(path);

            if (content.StartsWith(header, StringComparison.Ordinal))
                return;

            if (!content.StartsWith("# mpv.net autogenerated select.lua menu", StringComparison.Ordinal))
                return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FileHelp.WriteAllTextAtomic(path, BuildSelectMenuConf(culture), new UTF8Encoding(false));
    }

    string BuildSelectMenuConf(string culture)
    {
        StringBuilder sb = new();

        sb.AppendLine($"# mpv.net autogenerated select.lua menu; culture={culture}; version={SelectMenuVersion}");
        sb.AppendLine("# Delete this file to regenerate the default localized menu.");
        sb.AppendLine();

        AddMenuItem("Subtitle Tracks", "script-binding select/select-sid");
        AddMenuItem("Secondary Subtitle", "script-binding select/select-secondary-sid");
        AddMenuItem("Subtitle Lines", "script-binding select/select-subtitle-line");
        AddMenuItem("Audio Tracks", "script-binding select/select-aid");
        AddMenuItem("Video Tracks", "script-binding select/select-vid");
        AddMenuItem("Playlist", "script-binding select/select-playlist");
        AddMenuItem("Chapters", "script-binding select/select-chapter");
        AddMenuItem("Editions", "script-binding select/select-edition");
        AddMenuItem("Audio Devices", "script-binding select/select-audio-device");
        AddMenuItem("Key bindings", "script-binding select/select-binding");
        AddMenuItem("Watch History", "script-binding select/select-watch-history");
        AddMenuItem("Watch Later", "script-binding select/select-watch-later");
        AddMenuItem("Playback statistics", "script-binding stats/display-page-1-toggle");
        AddMenuItem("File information", "script-binding stats/display-page-5-toggle");
        AddMenuItem("Edit config file", "script-binding select/edit-config-file");
        AddMenuItem("Edit key bindings", "script-binding select/edit-input-conf");
        AddMenuItem("Help", "script-binding stats/display-page-4-toggle");
        AddMenuItem("Copy playback diagnostics", "script-message-to mpvnet copy-playback-diagnostics");
        AddMenuItem("Online documentation", "script-binding select/open-docs");
        AddMenuItem("Support", "-");
        AddMenuItem("Help the player", $"script-message-to mpvnet shell-execute {DonationUrl}");

        AddMenuItem("E-mail support", "script-message-to mpvnet shell-execute mailto:wanderson_souza@hotmail.com");

        return sb.ToString();

        void AddMenuItem(string label, string command) =>
            sb.AppendLine($"{_(label)}\t{command}");
    }

    void Player_Initialized()
    {
        Log.Debug("Player initialized.");

        if (RememberVolume)
        {
            Player.SetPropertyInt("volume", Settings.Volume);
            Player.SetPropertyString("mute", Settings.Mute);
        }

        if (RememberAudioDevice && Settings.AudioDevice != "")
            Player.SetPropertyString("audio-device", Settings.AudioDevice);

        EnsureInitialSelectMenuConf();
    }

    void Player_Shutdown()
    {
        Log.Debug("Player shutting down.");
        Settings.Volume = Player.GetPropertyInt("volume");
        Settings.Mute = Player.GetPropertyString("mute");

        SanitizeRecentFiles();
        SettingsStore.Save(Settings);
    }

    Dictionary<string, string>? _Conf;

    public Dictionary<string, string> Conf {
        get {
            if (_Conf == null)
            {
                _Conf = File.Exists(ConfPath)
                    ? ConfigFileParser.ParseKeyValueLines(NetworkCacheConfiguration.Migrate(File.ReadAllLines(ConfPath)))
                    : [];
            }

            return _Conf;
        }
    }

    public bool ProcessProperty(string name, string value, bool writeError = false)
    {
        switch (name)
        {
            case "auto-load-folder": AutoLoadFolder = value == "yes"; return true;
            case "automatic-network-cache": AutomaticNetworkCache = value == "yes"; return true;
            case "audio-artwork-cache": AudioArtworkCacheEnabled = value == "yes"; return true;
            case "audio-artwork-online": AudioArtworkOnline = value == "yes"; return true;
            case "audio-artwork-prefer-online": AudioArtworkPreferOnline = value == "yes"; return true;
            case "autofit-audio": AutofitAudio = value.Trim('%').ToInt(70) / 100f; return true;
            case "autofit-image": AutofitImage = value.Trim('%').ToInt(80) / 100f; return true;
            case "dark-mode": DarkMode = value; return true;
            case "dark-theme": DarkTheme = value.Trim('\'', '"'); return true;
            case "debug-mode": DebugMode = value == "yes"; return true;
            case "language":
                Language = string.Equals(value, "system", StringComparison.OrdinalIgnoreCase)
                    ? LocalizationService.ResolveStartupLanguage()
                    : LocalizationService.ResolveMpvNetLanguage(value);
                return true;
            case "light-theme": LightTheme = value.Trim('\'', '"'); return true;
            case "media-info": MediaInfo = value == "yes"; return true;
            case "menu-syntax": MenuSyntax = value; return true;
            case "minimum-aspect-ratio-audio": MinimumAspectRatioAudio = value.ToFloat(); return true;
            case "minimum-aspect-ratio": MinimumAspectRatio = value.ToFloat(); return true;
            case "process-instance": ProcessInstance = value; return true;
            case "queue": Queue = value == "yes"; return true;
            case "recent-count": RecentCount = value.ToInt(15); return true;
            case "save-network-urls-in-recent": SaveNetworkUrlsInRecent = value == "yes"; return true;
            case "network-cache-profile": NetworkCacheProfile = NetworkCachePolicy.NormalizeProfile(value); return true;
            case "remember-audio-device": RememberAudioDevice = value == "yes"; return true;
            case "remember-volume": RememberVolume = value == "yes"; return true;
            case "remember-window-position": RememberWindowPosition = value == "yes"; return true;
            case "start-size": StartSize = value; return true;

            default:
                if (writeError)
                {
                    Log.Debug($"Unknown mpv.net configuration property: {name}");
                    Terminal.WriteError($"unknown MpvNet.conf property: {name}");
                }

                return false;
        }
    }

    public static (string Title, string Path) GetTitleAndPath(string input)
    {
        if (input.Contains('|'))
        {
            var a = input.Split('|');
            return (a[1], a[0]);
        }

        return (input, input);
    }

    void SanitizeRecentFiles()
    {
        AppSettings settings = Settings;
        bool recentFilesWasNull = settings.RecentFiles is null;
        List<string> recentFiles = settings.RecentFiles ?? [];
        List<string> safeRecentFiles = RecentMediaPolicy.FilterEntries(recentFiles, SaveNetworkUrlsInRecent);

        if (!recentFilesWasNull && recentFiles.SequenceEqual(safeRecentFiles, StringComparer.Ordinal))
            return;

        settings.RecentFiles = safeRecentFiles;
        SettingsStore.Save(settings);
    }

    InputConf? _inputConf;

    public InputConf InputConf => _inputConf ??= new InputConf(Player.ConfigFolder + "input.conf");

    public void ApplyShowMenuFix()
    {
        if (Settings.ShowMenuFixApplied)
            return;

        if (File.Exists(InputConf.Path))
        {
            string content = File.ReadAllText(InputConf.Path);

            if (!content.Contains("script-message mpvnet show-menu") &&
                !content.Contains("script-message-to mpvnet show-menu"))
            {
                File.Copy(InputConf.Path, InputConf.Path + ".backup", true);
                FileHelp.WriteAllTextAtomic(InputConf.Path, BR + content.Trim() + BR +
                    "MBTN_Right script-message-to mpvnet show-menu" + BR);
            }
        }

        Settings.ShowMenuFixApplied = true;
    }

    public void ApplyInputDefaultBindingsFix()
    {
        if (Settings.InputDefaultBindingsFixApplied)
            return;

        if (File.Exists(Player.ConfPath))
        {
            string content = File.ReadAllText(Player.ConfPath);
            string updatedContent = content
                .Replace("input-default-bindings = no", "")
                .Replace("input-default-bindings=no", "");

            if (updatedContent != content)
            {
                File.Copy(Player.ConfPath, Player.ConfPath + ".backup", true);
                FileHelp.WriteAllTextAtomic(Player.ConfPath, updatedContent);
            }
        }

        Settings.InputDefaultBindingsFixApplied = true;
    }
}
