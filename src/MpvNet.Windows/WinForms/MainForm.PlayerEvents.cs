using System.Drawing;
using System.Threading;
using System.Windows.Forms;

using MpvNet.Help;

namespace MpvNet.Windows.WinForms;

public partial class MainForm
{
    void Player_ClientMessage(string[] args)
    {
        if (args.Length == 2 && args[0] == "video-click" && long.TryParse(args[1], out long generation))
        {
            RunOnUiThread(() => ScheduleVideoClick(generation));
            return;
        }

        if (Command.Current.Commands.ContainsKey(args[0]))
            Command.Current.Commands[args[0]].Invoke(new ArraySegment<string>(args, 1, args.Length - 1));
        else if (GuiCommand.Current.Commands.ContainsKey(args[0]))
            BeginInvoke(() => GuiCommand.Current.Commands[args[0]].Invoke(new ArraySegment<string>(args, 1, args.Length - 1)));
    }

    void Player_PlaylistPosChanged(int pos)
    {
        if (pos == -1)
            SetTitle();

        UpdateMediaTransport(MediaTransportChange.Navigation);
    }

    void PropChangeWindowScale(double scale)
    {
        if (!WasShown)
            return;

        BeginInvoke(() => {
            SetSize(
                (int)(Player.VideoSize.Width * scale),
                (int)Math.Floor(Player.VideoSize.Height * scale),
                Screen.FromControl(this), false);
        });
    }

    void Player_Shutdown()
    {
        _videoClick.Invalidate();
        Interlocked.Increment(ref _mediaTransportGeneration);
        Interlocked.Exchange(ref _mediaTransportLoadedGeneration, -1);
        RunOnUiThread(() =>
        {
            if (!_closingInput)
                Close();
        });
    }

    void Player_VideoSizeChanged(Size value) => BeginInvoke(() =>
    {
        if (!KeepSize())
            SetFormPosAndSize();
    });

    void Player_FileLoaded()
    {
        long generation = Interlocked.Read(ref _mediaTransportGeneration);
        NormalizeLoadedMediaTitle();
        RunOnUiThread(() => {
            if (!IsCurrentMediaTransportGeneration(generation))
                return;

            Interlocked.Exchange(ref _mediaTransportLoadedGeneration, generation);
            int interval = (int)(Player.Duration.TotalMilliseconds / 100);

            if (interval < 100)
                interval = 100;

            if (interval > 1000)
                interval = 1000;

            ProgressTimer.Interval = interval;
            UpdateProgressBar();
            RefreshMediaTransport(generation, MediaTransportChange.All);
        });

        string path = Player.GetPropertyString("path");

        path = MainPlayer.ConvertFilePath(path);

        if (!string.IsNullOrEmpty(path) && path != "-" && path != @"bd://" && path != @"dvd://" &&
            RecentMediaPolicy.ShouldPersist(path, App.SaveNetworkUrlsInRecent))
        {
            string recentEntry = path;

            if (path.Contains("://"))
            {
                string title = Player.GetPropertyString("media-title");

                if (!string.IsNullOrEmpty(title) && path != title)
                    recentEntry = path + "|" + title;
            }

            if (App.Settings.RecentFiles.Contains(recentEntry))
                App.Settings.RecentFiles.Remove(recentEntry);

            App.Settings.RecentFiles.Insert(0, recentEntry);

            while (App.Settings.RecentFiles.Count > App.RecentCount)
                App.Settings.RecentFiles.RemoveAt(App.RecentCount);
        }
    }

    void Player_Pause()
    {
        if (_taskbar != null && Player.TaskbarProgress)
            _taskbar.SetState(Player.Paused ? TaskbarStates.Paused : TaskbarStates.Normal);

        UpdateMediaTransport(MediaTransportChange.Position);
    }
}
