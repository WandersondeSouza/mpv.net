using System.Threading;

namespace MpvNet;

internal readonly record struct TrackItem(string Type, int ID, string Text)
{
    public string Description => Text.Length >= 3 && Text[1] == ':' && Text[2] == ' ' ? Text[3..] : Text;
}

internal sealed record TrackSnapshot(long Generation, string Path, TrackItem[] Tracks);

public partial class MainPlayer
{
    long _trackGeneration;
    MediaTrack[] _trackDescriptions = [];
    string _descriptionPath = "";

    void InvalidateTracks()
    {
        lock (MediaTracksLock)
        {
            Interlocked.Increment(ref _trackGeneration);
            _trackDescriptions = [];
            _descriptionPath = "";
            MediaTracks = [];
        }
    }

    public void UpdateTracks()
    {
        long generation = Interlocked.Read(ref _trackGeneration);
        string path = GetPropertyString("path");

        if (!path.StartsWith("bd://", StringComparison.OrdinalIgnoreCase))
            lock (BluRayTitles)
                BluRayTitles.Clear();

        // MediaInfo can perform disk I/O. Its sequential IDs are never used for selection.
        MediaTrack[] descriptions = [.. TryGetMediaInfoTracks(path) ?? []];
        if (path != GetPropertyString("path"))
            return;

        lock (MediaTracksLock)
        {
            if (generation != _trackGeneration)
                return;

            _descriptionPath = path;
            _trackDescriptions = descriptions;
        }

        UpdateExternalTracks();
    }

    public void UpdateExternalTracks() => RefreshTracks(capture: false);

    internal TrackSnapshot GetTrackSnapshot() => RefreshTracks(capture: true);

    TrackSnapshot RefreshTracks(bool capture)
    {
        long generation = Interlocked.Read(ref _trackGeneration);
        string path = GetPropertyString("path");
        MediaTrack[] descriptions;
        lock (MediaTracksLock)
        {
            descriptions = _descriptionPath == path ? _trackDescriptions : [];
        }

        // Count alone cannot detect a replaced external subtitle. Read the current
        // list outside the lock and publish only if the source is still current.
        var tracks = GetSafeMpvTracks(descriptions);
        if (descriptions.Length > 0 && descriptions[0].Type == "g")
            tracks.Insert(0, new MediaTrack { Type = "g", Text = descriptions[0].Text });

        if (path != GetPropertyString("path"))
            return new(generation, path, []);

        TrackItem[] items = capture ? [.. tracks.Select(t => new TrackItem(t.Type, t.ID, t.Text))] : [];

        lock (MediaTracksLock)
        {
            if (generation != _trackGeneration)
                return new(generation, path, []);

            MediaTracks = tracks;
        }
        return new(generation, path, items);
    }

    internal static void ApplyTrackDescriptions(List<MediaTrack> tracks, MediaTrack[] descriptions)
    {
        if (descriptions.Length == 0)
            return;

        Apply("v");
        Apply("a");
        Apply("s");

        void Apply(string type)
        {
            int count = 0;
            foreach (var detail in descriptions)
                if (detail.Type == type)
                    count++;

            if (count == 0)
                return;

            foreach (var track in tracks)
                if (!track.External && track.Type == type)
                    count--;

            if (count != 0)
                return;

            int index = 0;
            foreach (var track in tracks)
            {
                if (track.External || track.Type != type)
                    continue;

                while (descriptions[index].Type != type)
                    index++;

                track.Text = descriptions[index++].Text;
            }
        }
    }

    internal bool TrySelectTrack(TrackSnapshot source, string property, int id)
    {
        if (source.Generation != Interlocked.Read(ref _trackGeneration) || source.Path != GetPropertyString("path"))
            return false;

        if (property == "edition")
        {
            if (id < 0 || id >= GetPropertyInt("edition-list/count"))
                return false;
        }
        else if (property != "sid" || id != 0)
        {
            string type = property switch { "aid" => "audio", "vid" => "video", "sid" => "sub", _ => "" };
            if (id <= 0 || type.Length == 0)
                return false;

            if (!ReadTrackList().Any(track => track.Type == type && track.Id == id))
                return false;
        }

        if (source.Generation != Interlocked.Read(ref _trackGeneration) || source.Path != GetPropertyString("path"))
            return false;

        CommandV("set", property, property == "sid" && id == 0 ? "no" : id.ToString());
        return true;
    }
}
