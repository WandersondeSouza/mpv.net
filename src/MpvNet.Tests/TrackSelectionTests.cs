using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Xunit;

using static MpvNet.Tests.NativePlaylistTitleTests;

namespace MpvNet.Tests;

public sealed class TrackSelectionTests
{
    [Theory]
    [InlineData(false, 0, 0)]
    [InlineData(false, 2, 1)]
    [InlineData(false, 5, 0)]
    [InlineData(false, 8, 0)]
    [InlineData(true, 0, 0)]
    [InlineData(true, 2, 1)]
    [InlineData(true, 5, -1)]
    [InlineData(true, 8, 0)]
    public void CycleUsesNativeOrderNotIdArithmetic(bool subtitles, int current, int expectedIndex)
    {
        TrackItem[] tracks = [new("a", 2, "A: English"), new("a", 5, "X")];
        Assert.Equal(expectedIndex, Command.NextTrackIndex(tracks, current, subtitles));
        Assert.Equal(-1, Command.NextTrackIndex([], current, subtitles));
        Assert.Equal("English", tracks[0].Description);
        Assert.Equal("X", tracks[1].Description);
        Assert.Empty(new TrackItem("s", 1, "").Description);
    }

    [Fact]
    public void MediaInfoOnlyEnrichesMatchingInternalTracksAndNeverSuppliesIds()
    {
        MediaTrack[] info = [new() { Type = "g", Text = "General" },
            new() { Type = "a", ID = 1, Text = "Details" },
            new() { Type = "s", ID = 1, Text = "Absent" }];
        List<MediaTrack> tracks = [
            new() { Type = "a", ID = 5, Text = "Native" },
            new() { Type = "a", ID = 2, External = true, Text = "External" },
            new() { Type = "e", ID = 0, Text = "Edition" }];
        MainPlayer.ApplyTrackDescriptions(tracks, info);
        Assert.Equal([5, 2, 0], tracks.Select(t => t.ID));
        Assert.Equal(["Details", "External", "Edition"], tracks.Select(t => t.Text));
        Assert.Equal(1, info[1].ID);
    }

    [Fact]
    public void MatchingLabelsSkipTranslationAndPreserveNativeOrderAndLanguage()
    {
        ITranslator? previous = TranslationProvider.Current;
        var translator = new CountingTranslator();
        try
        {
            TranslationProvider.Current = translator;
            MediaTrack[] info = [
                new() { Type = "a", ID = 1, Text = "First" },
                new() { Type = "v", ID = 1, Text = "Picture" },
                new() { Type = "a", ID = 2, Text = "Second" }];
            List<MpvClient.NativeTrack> sources = [
                new() { Type = "audio", Id = 5, Language = "eng", Default = true },
                new() { Type = "video", Id = 3, Default = true },
                new() { Type = "audio", Id = 2, Language = "por", Forced = true }];

            var tracks = MainPlayer.BuildTracks(sources, info, "clip");
            Assert.Equal(0, translator.Calls);
            Assert.Equal([5, 3, 2], tracks.Select(t => t.ID));
            Assert.Equal(["First", "Picture", "Second"], tracks.Select(t => t.Text));
            Assert.Equal(["eng", "", "por"], tracks.Select(t => t.Language));

            tracks[0].Text = "Modified by extension";
            Assert.Equal("First", MainPlayer.BuildTracks(sources, info, "clip")[0].Text);
            Assert.Equal(0, translator.Calls);

            var fallback = MainPlayer.BuildTracks(sources, [], "clip");
            Assert.Equal(3, translator.Calls);
            Assert.Contains("Default", fallback[0].Text);
            Assert.Contains("Forced", fallback[2].Text);
        }
        finally
        {
            TranslationProvider.Current = previous;
        }
    }

    sealed class CountingTranslator : ITranslator
    {
        public int Calls { get; private set; }
        public string Gettext(string messageId)
        {
            Calls++;
            return messageId;
        }

        public string GetParticularString(string context, string text) => Gettext(text);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void MismatchFallsBackOnlyForThatTypeAndNeverEnrichesExternalTracks(int details)
    {
        MediaTrack[] info = [new() { Type = "s", Text = "Subtitle" },
            .. Enumerable.Range(1, details).Select(_ => new MediaTrack { Type = "a", Text = "Wrong" })];
        var tracks = MainPlayer.BuildTracks([
            new() { Type = "audio", Id = 3, Codec = "aac" },
            new() { Type = "sub", Id = 7, External = true, Title = "clip.external" },
            new() { Type = "sub", Id = 9 },
            new() { Type = "audio", Id = 8, Codec = "flac" }], info, "clip");

        Assert.Contains("AAC", tracks[0].Text);
        Assert.True(tracks[1].External);
        Assert.Contains("external", tracks[1].Text);
        Assert.DoesNotContain("clip", tracks[1].Text);
        Assert.Equal("Subtitle", tracks[2].Text);
        Assert.Contains("FLAC", tracks[3].Text);
    }

    [Fact]
    public async Task GeneralMetadataSurvivesRefreshAndIsSeparateFromPublishedTracks()
    {
        using TestDirectory folder = new();
        using MainPlayer player = CreateNativePlayer();
        string path = WriteWave(folder.Path, "general.wav");
        player.CommandV("loadfile", path);
        await WaitUntil(() => player.GetPropertyBool("seekable", false));
        player.UpdateTracks();
        var original = player.GetTrackSnapshot();
        Assert.Equal("g", original.Tracks[0].Type);
        Assert.StartsWith("G: ", original.Tracks[0].Text);
        lock (player.MediaTracksLock)
            player.MediaTracks[0].Text = "Modified by extension";
        Assert.Equal(original.Tracks[0], player.GetTrackSnapshot().Tracks[0]);
        Assert.Empty(player.GetTracks(includeInternal: false, includeExternal: false));
    }

    [Fact]
    public async Task VideoTrackRetainsNativeDimensionsAndHonorsInternalFilter()
    {
        using MainPlayer player = CreateNativePlayer();
        player.CommandV("loadfile", "av://lavfi:testsrc=size=320x180:rate=5");
        await WaitUntil(() => player.GetPropertyInt("track-list/count") > 0);
        var video = Assert.Single(player.GetTracks(includeExternal: false), item => item.Type == "v");
        Assert.Equal(player.GetPropertyInt("track-list/0/id"), video.ID);
        Assert.Contains("320x180", video.Text);
        Assert.Contains("5 FPS", video.Text);
        Assert.Empty(player.GetTracks(includeInternal: false));
        var snapshot = player.GetTrackSnapshot();
        Assert.True(player.TrySelectTrack(snapshot, "vid", video.ID));
        Assert.False(player.TrySelectTrack(snapshot, "aid", video.ID));
    }

    [Fact]
    public async Task ChangingMediaInvalidatesMenuEvenWhenPathAndIdsRepeat()
    {
        using TestDirectory folder = new();
        using MainPlayer player = CreateNativePlayer();
        string path = WriteWave(folder.Path, "repeat.wav");
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.FileLoaded += () => loaded.TrySetResult();
        player.CommandV("loadfile", path);
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var original = player.GetTrackSnapshot();
        var audio = Assert.Single(original.Tracks, item => item.Type == "a");
        loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.CommandV("loadfile", path);
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var current = player.GetTrackSnapshot();
        Assert.NotEqual(original.Generation, current.Generation);
        Assert.False(player.TrySelectTrack(original, "aid", audio.ID));
        Assert.True(player.TrySelectTrack(current, "aid", audio.ID));
        Assert.False(player.TrySelectTrack(current, "aid", 999));
        Assert.False(player.TrySelectTrack(current, "edition", -1));
        Assert.False(player.TrySelectTrack(current, "vid", 0));
        player.Destroy();
        Assert.Empty(player.ReadTrackList());
        Assert.False(player.TrySelectTrack(current, "aid", audio.ID));
    }

    [Fact]
    public async Task SingleAudioAndReplacedExternalSubtitlesUseCurrentNativeIds()
    {
        using TestDirectory folder = new();
        using MainPlayer player = CreateNativePlayer();
        Command.CycleTrack(player, false);
        Command.CycleTrack(player, true);
        string media = WriteWave(folder.Path, "first.wav");
        string next = WriteWave(folder.Path, "next.wav");
        player.CommandV("loadfile", media);
        await WaitUntil(() => player.GetPropertyBool("seekable", false));
        var audio = Assert.Single(player.GetTracks(), track => track.Type == "a");
        Assert.Contains("PCM", audio.Text);
        Assert.Contains("1 ch", audio.Text);
        Assert.True(audio.ID > 0);
        player.SetPropertyString("aid", "no");
        Assert.Equal("no", player.GetPropertyString("aid"));
        Command.CycleTrack(player, false);
        Assert.Equal("1", player.GetPropertyString("aid"));
        Command.CycleTrack(player, false);
        Assert.Equal("1", player.GetPropertyString("aid"));

        void AddSubtitle(string name)
        {
            string path = Path.Combine(folder.Path, name + ".srt");
            File.WriteAllText(path, "1\n00:00:00,000 --> 00:00:02,000\nTest\n");
            player.CommandV("sub-add", path, "select", name);
        }

        AddSubtitle("old");
        var original = player.GetTrackSnapshot();
        TrackItem old = Assert.Single(original.Tracks, track => track.Type == "s");
        Assert.Contains("old", old.Text);
        Command.CycleTrack(player, true);
        Assert.Equal("no", player.GetPropertyString("sid"));
        Command.CycleTrack(player, true);
        Assert.Equal(old.ID, player.GetPropertyInt("sid"));
        player.CommandV("sub-remove", old.ID.ToString());
        AddSubtitle("new");
        var updated = player.GetTrackSnapshot();
        TrackItem replacement = Assert.Single(updated.Tracks, track => track.Type == "s");
        Assert.Contains("new", replacement.Text);
        Assert.Contains("old", old.Text);
        if (replacement.ID != old.ID)
            Assert.False(player.TrySelectTrack(original, "sid", old.ID));
        AddSubtitle("second");
        AddSubtitle("third");
        var three = player.GetTrackSnapshot().Tracks.Where(t => t.Type == "s").ToArray();
        Assert.Equal(3, three.Length);
        player.CommandV("sub-remove", three[1].ID.ToString());
        player.SetPropertyInt("sid", three[0].ID);
        Command.CycleTrack(player, true);
        Assert.Equal(three[2].ID, player.GetPropertyInt("sid"));
        Command.CycleTrack(player, true);
        Assert.Equal("no", player.GetPropertyString("sid"));

        player.CommandV("loadfile", next);
        await WaitUntil(() => player.GetPropertyString("path") == next && player.GetPropertyBool("seekable", false));
        Assert.False(player.TrySelectTrack(updated, "aid", 1));
        Assert.DoesNotContain(player.GetTrackSnapshot().Tracks, track => track.Type == "s");
        Command.CycleTrack(player, true);
    }
}
