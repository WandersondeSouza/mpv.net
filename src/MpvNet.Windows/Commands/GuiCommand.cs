
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using MpvNet.Extensions;
using MpvNet.Windows.WinForms;
using MpvNet.Windows.WPF.Views;
using MpvNet.Windows.WPF;
using MpvNet.Windows.WPF.MsgBox;
using MpvNet.Windows.Help;
using MpvNet.Help;

namespace MpvNet;

public partial class GuiCommand
{
    void MoveWindowCommand(IList<string> args)
    {
        if (!GuiCommandArgumentParser.TryGetRequired(args, "move-window", out string direction))
            return;

        MoveWindow?.Invoke(direction);
    }

    void ScaleWindowCommand(IList<string> args)
    {
        if (!GuiCommandArgumentParser.TryGetInvariantFloat(args, "scale-window", out float scale))
            return;

        ScaleWindow?.Invoke(scale);
    }

    void WindowScaleCommand(IList<string> args)
    {
        if (!GuiCommandArgumentParser.TryGetInvariantFloat(args, "window-scale", out float scale))
            return;

        WindowScaleNet?.Invoke(scale);
    }

    void ShowDialog(Type winType)
    {
        if (Activator.CreateInstance(winType) is not Window window)
            throw new InvalidOperationException($"Could not create WPF window: {winType.FullName}");

        if (MainForm.Instance is { } mainForm)
            new WindowInteropHelper(window).Owner = mainForm.Handle;

        window.ShowDialog();
    }

    void LoadSubtitle(IList<string> args)
    {
        using var dialog = new OpenFileDialog();
        string path = Player.GetPropertyString("path");

        if (File.Exists(path))
            dialog.InitialDirectory = Path.GetDirectoryName(path);

        dialog.Multiselect = true;

        if (dialog.ShowDialog() == DialogResult.OK)
            foreach (string filename in dialog.FileNames)
                Player.CommandV("sub-add", filename);
    }

    void OpenFiles(IList<string> args)
    {
        bool append = false;

        foreach (string arg in args)
            if (arg == "append")
                append = true;

        using var dialog = new OpenFileDialog()
        {
            Filter = FileTypes.GetOpenFileDialogFilter(),
            Multiselect = true
        };

        if (dialog.ShowDialog() == DialogResult.OK)
            Player.LoadFiles(dialog.FileNames, true, append, source: MediaInputSource.FileDialog);
    }

    void Open_DVD_Or_BD_Folder(IList<string> args)
    {
        using var dialog = new FolderBrowserDialog();

        if (dialog.ShowDialog() == DialogResult.OK)
            Player.LoadDiskFolder(dialog.SelectedPath);
    }

    void EditCongFile(IList<string> args)
    {
        if (!GuiCommandArgumentParser.TryGetRequired(args, "edit-conf-file", out string configFile))
            return;

        string file = Player.ConfigFolder + configFile;

        if (!File.Exists(file))
        {
            string msg = string.Format(
                _("{0} does not exist. Would you like to create it?"),
                configFile);

            if (Msg.ShowQuestion(msg) == MessageBoxResult.OK)
                FileHelp.WriteAllTextAtomic(file, "");
        }
        
        if (File.Exists(file))
            ProcessHelp.ShellExecute(WinApiHelp.GetAppPathForExtension("txt"), "\"" + file + "\"");
    }

    void ShowTextWithEditor(string name, string text)
    {
        string file = Path.Combine(AppPaths.Temp, name + ".txt");
        lock (App.TempFiles)
        {
            App.TempFiles.Add(file);
            File.WriteAllText(file, BR + text.Trim() + BR);
        }
        ProcessHelp.ShellExecute(WinApiHelp.GetAppPathForExtension("txt"), "\"" + file + "\"");
    }

    void ShowCommands()
    {
        string json = Player.GetPropertyString("command-list");
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement[] commands = document.RootElement.EnumerateArray()
            .OrderBy(it => it.GetProperty("name").GetString())
            .ToArray();
        StringBuilder sb = new StringBuilder();

        foreach (var cmd in commands)
        {
            sb.AppendLine();
            sb.AppendLine(cmd.GetProperty("name").GetString());

            foreach (var args in cmd.GetProperty("args").EnumerateArray())
            {
                string argumentName = args.GetProperty("name").GetString() ?? "";
                string argumentType = args.GetProperty("type").GetString() ?? "";
                string value = argumentName + " <" + argumentType.ToLowerInvariant() + ">";

                if (args.GetProperty("optional").GetBoolean())
                    value = "[" + value + "]";

                sb.AppendLine("    " + value);
            }
        }

        string header = BR +
            "https://mpv.io/manual/master/#list-of-input-commands" + BR;

        ShowTextWithEditor("Input Commands", header + sb.ToString());
    }

    void ShowKeys() =>
        ShowTextWithEditor("Keys", Player.GetPropertyString("input-key-list").Replace(",", BR));

    void ShowProtocols() =>
        ShowTextWithEditor("Protocols", Player.GetPropertyString("protocol-list").Replace(",", BR));

    void ShowDecoders() =>
        ShowTextWithEditor("Decoders", Player.GetPropertyOsdString("decoder-list").Replace(",", BR));

    void ShowDemuxers() =>
        ShowTextWithEditor("Demuxers", Player.GetPropertyOsdString("demuxer-lavf-list").Replace(",", BR));

    internal const string PlaybackDiagnosticCommand = "copy-playback-diagnostics";

    internal async void CopyPlaybackDiagnostics()
    {
        if (MainForm.Instance is not { } form)
            return;

        try
        {
            await CopyPlaybackDiagnosticsAsync(Player.RefreshPlaybackDiagnosticAsync, Player.GetPlaybackDiagnosticText,
                System.Windows.Forms.Clipboard.SetText, ConfirmCopy,
                () => Msg.ShowWarning(_("The clipboard is temporarily unavailable.")), form.InputLifetimeToken);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not copy the playback diagnostics.");
        }

        static void ConfirmCopy(bool refreshed)
        {
            string confirmation = _("Playback diagnostics copied.");
            if (!refreshed || !Player.HasCurrentPlaybackDiagnostic ||
                !Player.TryQueueCommand("show-text", confirmation, "2000"))
                Msg.ShowInfo(confirmation);
        }
    }

    internal static async Task CopyPlaybackDiagnosticsAsync(Func<Task<bool>> refresh, Func<bool, string> format,
        Action<string> setClipboard, Action<bool> confirm, Action warnClipboard, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return;

        bool refreshed;
        try
        {
            refreshed = await refresh().WaitAsync(TimeSpan.FromMilliseconds(250), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (TimeoutException)
        {
            refreshed = false;
        }

        if (cancellationToken.IsCancellationRequested)
            return;

        try
        {
            setClipboard(format(!refreshed));
        }
        catch (ExternalException)
        {
            warnClipboard();
            return;
        }

        confirm(refreshed);
    }

    void OpenFromClipboard(IList<string> args)
    {
        bool append = args.Count == 1 && args[0] == "append";
        try
        {
            IReadOnlyList<MediaLoadRequest> requests;
            if (System.Windows.Forms.Clipboard.ContainsFileDropList())
            {
                requests = ClipboardMediaParser.ParseFileDropList(
                    System.Windows.Forms.Clipboard.GetFileDropList().Cast<string>(), append);
            }
            else
            {
                requests = ClipboardMediaParser.ParseText(System.Windows.Forms.Clipboard.GetText(), append);
            }

            if (requests.Count == 0)
            {
                Terminal.WriteError(_("The clipboard does not contain a valid URL or file."));
                return;
            }

            Player.LoadFiles(requests.Select(request => request.Input).ToArray(), false, append, source: MediaInputSource.Clipboard);
            if (append)
                Player.CommandV("show-text", _("Files/URLs were added to the playlist"));
        }
        catch (ExternalException ex)
        {
            Log.Error(ex, "Clipboard could not be read.");
            Terminal.WriteError(_("The clipboard is temporarily unavailable."));
        }
    }

    void LoadAudio(IList<string> args)
    {
        using var dialog = new OpenFileDialog();
        string path = Player.GetPropertyString("path");

        if (File.Exists(path))
            dialog.InitialDirectory = Path.GetDirectoryName(path);

        dialog.Multiselect = true;

        if (dialog.ShowDialog() != DialogResult.OK)
            return;

        foreach (string i in dialog.FileNames)
        {
            Player.CommandV("audio-add", i);
        }
    }

    void RegisterFileAssociations(IList<string> args)
    {
        if (!GuiCommandArgumentParser.TryGetRequired(args, "reg-file-assoc", out string perceivedType))
            return;

        string[] extensions = Windows.FileAssociation.GetExtensionsForPerceivedType(perceivedType);

        try
        {
            int exitCode = FileAssociationRegistrar.RegisterElevated(perceivedType, extensions);

            if (exitCode == 0)
            {
                string msgRestart = _("File Explorer icons will refresh after process restart.");

                if (perceivedType == "unreg")
                    Msg.ShowInfo(_("File associations were successfully removed.") + BR2 + msgRestart);
                else
                    Msg.ShowInfo(_("File associations were successfully created.") + BR2 + msgRestart);
            }
            else
                Msg.ShowError(_("Error creating file associations."));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to register file associations.");
        }
    }

    void ShowMediaInfo(IList<string> args)
    {
        if (Player.PlaylistPos == -1)
            return;

        bool full = args.Contains("full");
        bool raw = args.Contains("raw");
        bool editor = args.Contains("editor");
        bool osd = args.Contains("osd") || args.Count == 0;
        string path = Player.GetPropertyString("path");

        if (TryShowSimpleOsdMediaInfo(path, osd) || TryShowStreamMediaInfo(path))
            return;

        string text = GetDetailedMediaInfo(path, full, raw, osd).TrimEx();
        ShowMediaInfoText(text, editor, osd);
    }

    bool TryShowSimpleOsdMediaInfo(string path, bool osd)
    {
        if (!osd || !File.Exists(path))
            return false;

        if (FileTypes.IsAudio(path.Ext()))
        {
            Player.CommandV("show-text", Player.GetPropertyOsdString("filtered-metadata"), "5000");
            return true;
        }

        if (!FileTypes.IsImage(path.Ext()))
            return false;

        long fileSize = new FileInfo(path).Length;
        string text =
            _("Width") + ": " + Player.GetPropertyInt("width") + "\n" +
            _("Height") + ": " + Player.GetPropertyInt("height") + "\n" +
            _("Size") + ": " + Convert.ToInt32(fileSize / 1024.0) + " KB\n" +
            _("Type") + ": " + path.Ext().ToUpper();

        Player.CommandV("show-text", text, "5000");
        return true;
    }

    bool TryShowStreamMediaInfo(string path)
    {
        if (!path.Contains("://"))
            return false;

        string mediaTitle = Player.GetPropertyString("media-title");
        string videoFormat = Player.GetPropertyString("video-format").ToUpper();
        string audioCodec = Player.GetPropertyString("audio-codec-name").ToUpper();
        int width = Player.GetPropertyInt("video-params/w");
        int height = Player.GetPropertyInt("video-params/h");
        TimeSpan duration = TimeSpan.FromSeconds(Player.GetPropertyDouble("duration"));
        string text =
            mediaTitle.FileName() + "\n" +
            FormatTime(duration.TotalMinutes) + ":" + FormatTime(duration.Seconds) + "\n" +
            $"{width} x {height}\n" +
            $"{videoFormat}\n{audioCodec}";

        Player.CommandV("show-text", text, "5000");
        return true;
    }

    string GetDetailedMediaInfo(string path, bool full, bool raw, bool osd)
    {
        if (App.MediaInfo && !osd && File.Exists(path) && !path.Contains(@"\\.\pipe\"))
        {
            using MediaInfo mediaInfo = new(path);
            return Regex.Replace(mediaInfo.GetSummary(full, raw), "Unique ID.+", "");
        }

        Player.UpdateExternalTracks();
        StringBuilder text = new("N: " + Player.GetPropertyString("filename") + BR);

        lock (Player.MediaTracksLock)
        {
            foreach (MediaTrack track in Player.MediaTracks)
                text.Append(track.Text).Append(BR);
        }

        return text.ToString();
    }

    void ShowMediaInfoText(string text, bool editor, bool osd)
    {
        if (editor)
            ShowTextWithEditor("media-info", text);
        else if (osd)
            Command.ShowText(text.Replace("\r", ""), 5000, 16);
        else
        {
            MessageBoxEx.SetFont("Consolas");
            Msg.ShowInfo(text);
            MessageBoxEx.SetFont("Segoe UI");
        }
    }

    string FormatTime(double value) => ((int)value).ToString("00");

    void ShowBindings() => ShowTextWithEditor(_("Bindings"),
        InputHelp.ConvertToString(InputHelp.GetRuntimeBindings(Player.GetPropertyString("input-bindings"))));

    void AddToPath()
    {
        if (UsePackagedAppSettings())
            return;
        string path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";

        if (WindowsPathEnvironment.ContainsEntry(path, AppPaths.Startup))
        {
            Msg.ShowWarning(_("mpv.net is already in the Path environment variable."));
            return;
        }

        Environment.SetEnvironmentVariable("Path",
            WindowsPathEnvironment.PrependEntries(path, AppPaths.Startup),
            EnvironmentVariableTarget.User);

        Msg.ShowInfo(_("mpv.net was successfully added to the Path environment variable."));
    }

    void RemoveFromPath()
    {
        if (UsePackagedAppSettings())
            return;
        string path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";

        if (!WindowsPathEnvironment.ContainsEntry(path, AppPaths.Startup))
        {
            Msg.ShowWarning(_("mpv.net was not found in the Path environment variable."));
            return;
        }

        path = WindowsPathEnvironment.RemoveEntry(path, AppPaths.Startup);

        Environment.SetEnvironmentVariable("Path", path, EnvironmentVariableTarget.User);

        Msg.ShowInfo(_("mpv.net was successfully removed from the Path environment variable."));
    }

    static bool UsePackagedAppSettings()
    {
        if (!AppPaths.IsPackaged)
            return false;
        ProcessHelp.ShellExecute("ms-settings:appsfeatures");
        return true;
    }

    // deprecated
    void QuickBookmark() =>
        Msg.ShowInfo(_("This feature was removed, but there are user scripts:") + BR2 +
            "https://github.com/stax76/mpv-scripts/blob/main/misc.lua");

    // deprecated
    void ShowHistory() =>
        Msg.ShowInfo(_("This feature was removed, but there are user scripts:") + BR2 +
            "https://github.com/stax76/mpv-scripts/blob/main/history.lua");

    // deprecated
    void ShowRemoved() => Msg.ShowInfo(_("This feature was removed."));
}
