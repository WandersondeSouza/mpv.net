using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

using MpvNet.Windows.WPF.MsgBox;
using MpvNet.Windows.WPF;
using MpvNet.Windows.Services.MediaTransport;

using static MpvNet.Windows.Native.WinApi;

namespace MpvNet.Windows.WinForms;

public partial class MainForm
{
    public MainForm()
    {
        bool persistArtwork = App.AudioArtworkCacheEnabled;
        _audioArtworkCache = persistArtwork
            ? new(Path.Combine(AppPaths.LocalRoot, "Artwork"))
            : AudioArtworkCache.CreateSessionCache(AppPaths.Temp);
        _audioArtworkCacheCleanup = persistArtwork ? Task.Run(_audioArtworkCache.CleanupAsync) : Task.CompletedTask;
        InitializeComponent();

        Text = AppInfo.Product;
        UpdateDarkMode();

        try
        {
            Instance = this;

            WpfTranslator.LanguageChanged += WpfTranslator_LanguageChanged;

            Player.FileLoaded += Player_FileLoaded;
            Player.StartFile += Player_StartFile;
            Player.EndFile += Player_EndFile;
            Player.Pause += Player_Pause;
            Player.PlaylistPosChanged += Player_PlaylistPosChanged;
            Player.Seek += UpdateProgressBar;
            Player.Seek += Player_Seek;
            Player.PlaybackRestart += Player_PlaybackRestart;
            Player.Shutdown += Player_Shutdown;
            Player.VideoSizeChanged += Player_VideoSizeChanged;
            Player.ClientMessage += Player_ClientMessage;

            GuiCommand.Current.ScaleWindow += GuiCommand_ScaleWindow;
            GuiCommand.Current.MoveWindow += GuiCommand_MoveWindow;
            GuiCommand.Current.WindowScaleNet += GuiCommand_WindowScaleNet;
            GuiCommand.Current.ShowMenu += GuiCommand_ShowMenu;

            Player.Init(Handle, true);
            Player.SetPropertyString(OscWindowTitleProperty, Text);

#pragma warning disable CA2000 // Ownership is transferred to MediaTransportController, which disposes the service.
            _mediaTransport = new MediaTransportController(
                new WindowsSystemMediaTransportService(),
                HandleMediaTransportCommand);
#pragma warning restore CA2000
            if (!Player.GetPropertyBool("media-controls", false))
                _mediaTransport.Initialize(Handle);
            else
                Log.Debug("SMTC frontend skipped: native mpv media-controls explicitly enabled.");
            _mediaTransportTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            _mediaTransportTimer.Tick += MediaTransportTimer_Tick;
            UpdateMediaTransport();

            foreach (string property in new[] { "metadata", "media-title", "audio-codec", "track-list", "current-tracks/video/albumart", "current-tracks/video/external-filename" })
                Player.ObserveProperty(property, () => UpdateMediaTransport(MediaTransportChange.Metadata));

            foreach (string property in new[] { "duration", "seekable", "partially-seekable" })
                Player.ObserveProperty(property, () => UpdateMediaTransport(MediaTransportChange.Timeline));

            Player.ObserveProperty("playlist-count", () => UpdateMediaTransport(MediaTransportChange.Navigation));
            Player.ObserveProperty("eof-reached", () => UpdateMediaTransport(MediaTransportChange.Position));
            Player.ObserveProperty("chapter-list", () => UpdateMediaTransport(MediaTransportChange.Chapters));
            foreach (string property in new[] { "vid", "audio-display", "cover-art-auto", "track-auto-selection", "autoload-files" })
                Player.ObserveProperty(property, () => UpdateMediaTransport(MediaTransportChange.Artwork));

            Player.ObserveProperty("window-maximized", PropChangeWindowMaximized); // bool methods not working correctly
            Player.ObserveProperty("window-minimized", PropChangeWindowMinimized); // bool methods not working correctly
            Player.ObserveProperty("cursor-autohide", PropChangeCursorAutohide);

            Player.ObservePropertyBool("border", PropChangeBorder);
            Player.ObservePropertyBool("fullscreen", PropChangeFullscreen);
            Player.ObservePropertyBool("keepaspect-window", value => Player.KeepaspectWindow = value);
            Player.ObservePropertyBool("ontop", PropChangeOnTop);
            Player.ObservePropertyBool("title-bar", PropChangeTitleBar);

            Player.ObservePropertyString("sid", PropChangeSid);
            Player.ObservePropertyString("aid", PropChangeAid);
            Player.ObservePropertyString("vid", PropChangeVid);

            Player.ObservePropertyString("title", PropChangeTitle);
            Player.ObservePropertyInt("edition", PropChangeEdition);
            Player.ObservePropertyDouble("window-scale", PropChangeWindowScale);

            CommandLine.ProcessCommandLineArgsPostInit();
            ApplyInterfaceLanguageFromAlang();
            CommandLine.ProcessCommandLineFiles();
            CommandLine.ProcessCommandLineArgsPostFile();

            _taskbarButtonCreatedMessage = RegisterWindowMessage("TaskbarButtonCreated");

            if (Player.Screen > -1)
            {
                int targetIndex = Player.Screen;
                Screen[] screens = Screen.AllScreens;

                if (targetIndex < 0)
                    targetIndex = 0;

                if (targetIndex > screens.Length - 1)
                    targetIndex = screens.Length - 1;

                Screen screen = screens[Array.IndexOf(screens, screens[targetIndex])];
                Rectangle target = screen.Bounds;
                Left = target.X + (target.Width - Width) / 2;
                Top = target.Y + (target.Height - Height) / 2;
            }

            if (!Player.Border)
                FormBorderStyle = FormBorderStyle.None;

            Point pos = App.Settings.WindowPosition;

            if ((pos.X != 0 || pos.Y != 0) && App.RememberWindowPosition)
            {
                Left = pos.X - Width / 2;
                Top = pos.Y - Height / 2;

                Point location = App.Settings.WindowLocation;

                if (location.X == -1) Left = pos.X;
                if (location.X ==  1) Left = pos.X - Width;
                if (location.Y == -1) Top = pos.Y;
                if (location.Y ==  1) Top = pos.Y - Height;
            }

            if (Player.WindowMaximized)
            {
                SetFormPosAndSize(true);
                WindowState = FormWindowState.Maximized;
            }

            if (Player.WindowMinimized)
            {
                SetFormPosAndSize(true);
                WindowState = FormWindowState.Minimized;
            }

            Shown += (_, _) =>
            {
                if (_componentBootstrapStarted)
                    return;

                _componentBootstrapStarted = true;
                Program.StartComponentBootstrap();
            };
        }
        catch (Exception ex)
        {
            Msg.ShowException(ex);
        }
    }
}
