
using MpvNet.Help;

namespace MpvNet;

public class Command
{
    Dictionary<string, Action<IList<string>>>? _commands;

    public static Command Current { get; } = new();

    public Dictionary<string, Action<IList<string>>> Commands => _commands ??= new()
    {
        ["open-conf-folder"] = args => ProcessHelp.ShellExecute(Player.ConfigFolder),
        ["play-pause"] = PlayPause,
        ["shell-execute"] = args => ProcessHelp.ShellExecute(args[0]),
        ["show-text"] = args => ShowText(args[0], Convert.ToInt32(args[1]), Convert.ToInt32(args[2])),
        ["cycle-audio"] = args => CycleTrack(Player, false),
        ["cycle-subtitles"] = args => CycleTrack(Player, true),
        ["playlist-first"] = args => PlaylistFirst(),
        ["playlist-last"] = args => PlaylistLast(),


        // deprecated
        ["playlist-add"] = args => PlaylistAdd(Convert.ToInt32(args[0])), // deprecated
        ["show-progress"] = args => Player.Command("show-progress"), // deprecated
        ["playlist-random"] = args => PlaylistRandom(), // deprecated
    };

    void PlayPause(IList<string> args)
    {
        int count = Player.GetPropertyInt("playlist-count");

        if (count > 0)
            Player.Command("cycle pause");
        else if (App.Settings.RecentFiles.Count > 0)
        {
            foreach (string i in App.Settings.RecentFiles)
            {
                if (i.Contains("://") || File.Exists(i))
                {
                    Player.LoadFiles([i], true, false, source: MediaInputSource.RecentFiles);
                    break;
                }
            }
        }
    }

    public static void ShowText(string text, int duration = 0, int fontSize = 0)
    {
        if (string.IsNullOrEmpty(text))
            return;

        if (duration == 0)
            duration = Player.GetPropertyInt("osd-duration");

        if (fontSize == 0)
            fontSize = Player.GetPropertyInt("osd-font-size");

        Player.Command("show-text \"${osd-ass-cc/0}{\\\\fs" + fontSize +
            "}${osd-ass-cc/1}" + text + "\" " + duration);
    }

    internal static int NextTrackIndex(TrackItem[] tracks, int current, bool subtitles)
    {
        if (tracks.Length == 0)
            return -1;

        int next = Array.FindIndex(tracks, track => track.ID == current) + 1;
        return next < tracks.Length ? next : subtitles ? -1 : 0;
    }

    internal static void CycleTrack(MainPlayer player, bool subtitles)
    {
        var snapshot = player.GetTrackSnapshot();
        string type = subtitles ? "s" : "a";
        string property = subtitles ? "sid" : "aid";
        TrackItem[] tracks = snapshot.Tracks.Where(track => track.Type == type).ToArray();
        if (tracks.Length == 0)
        {
            player.CommandV("show-text", subtitles ? _("No subtitles") : _("No audio tracks"));
            return;
        }

        int current = player.GetPropertyInt(property);
        int next = NextTrackIndex(tracks, current, subtitles);
        int id = next < 0 ? 0 : tracks[next].ID;
        if (id != current && !player.TrySelectTrack(snapshot, property, id))
            return;

        if (next < 0)
            player.CommandV("show-text", _("No subtitle"));
        else
            player.CommandV("show-text", $"{next + 1}/{tracks.Length}: {tracks[next].Description}", "5000");
    }

    // deprecated
    void PlaylistAdd(int value)
    {
        int pos = Player.PlaylistPos;
        int count = Player.GetPropertyInt("playlist-count");

        if (count < 2)
            return;

        pos += value;

        if (pos < 0)
            pos = count - 1;

        if (pos > count - 1)
            pos = 0;

        Player.SetPropertyInt("playlist-pos", pos);
    }

    void PlaylistFirst()
    {
        if (Player.PlaylistPos != 0)
            Player.SetPropertyInt("playlist-pos", 0);
    }

    void PlaylistLast()
    {
        int count = Player.GetPropertyInt("playlist-count");

        if (Player.PlaylistPos < count - 1)
            Player.SetPropertyInt("playlist-pos", count - 1);
    }

    // deprecated
    void PlaylistRandom()
    {
        int count = Player.GetPropertyInt("playlist-count");
        Player.SetPropertyInt("playlist-pos", new Random().Next(count));
    }

}
