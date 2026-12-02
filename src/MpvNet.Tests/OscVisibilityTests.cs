using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

using MpvNet.Native;
using Xunit;

namespace MpvNet.Tests;

public sealed class OscVisibilityTests
{
    [Theory]
    [InlineData("auto")]
    [InlineData("always")]
    public async Task LoadingMediaFromIdleRestoresOnlyPermanentControlsAndTheirVideoMargin(string visibility)
    {
        using TestDirectory directory = new();
        string options = Path.Combine(directory.Path, "script-opts");
        Directory.CreateDirectory(options);
        string configuration = $"visibility={visibility}\nboxvideo=yes\nsub_margins=yes\n";
        File.WriteAllText(Path.Combine(options, "osc.conf"), configuration);
        using MainPlayer player = new();
        InitializePlayer(player, directory.Path);
        player.CommandV("load-script", Path.Combine(AppContext.BaseDirectory, "Scripts", "osc.lua"));
        string ReadVisibility()
        {
            string json = player.GetPropertyString("user-data/osc/visibility");
            return json.Length == 0 ? "" : JsonSerializer.Deserialize<string>(json)!;
        }
        await WaitFor(() => ReadVisibility() == visibility);
        // The script publishes margins during its initial tick, including in
        // headless output. This exercises the distributed Lua, not a C# model.
        await WaitFor(() => player.GetPropertyString("user-data/osc/margins") != "");
        for (int load = 0; load < 2; load++)
        {
            player.CommandV("loadfile", "av://lavfi:testsrc=size=640x360:rate=5");
            await WaitFor(() => !player.GetPropertyBool("idle-active"));
            if (visibility == "always")
                await WaitFor(() => player.GetPropertyDouble("video-margin-ratio-bottom") > 0);
            else
                Assert.Equal(0, player.GetPropertyDouble("video-margin-ratio-bottom"));
            Assert.Equal(visibility, ReadVisibility());
            player.CommandV("stop");
            await WaitFor(() => player.GetPropertyBool("idle-active"));
            await WaitFor(() => player.GetPropertyDouble("video-margin-ratio-bottom") == 0);
        }
        Assert.Equal(configuration, File.ReadAllText(Path.Combine(options, "osc.conf")));
    }

    [Theory]
    [InlineData(null, false, "Raw Fixture")]
    [InlineData("Normalized Fixture", false, "Normalized Fixture")]
    [InlineData("Normalized Fixture", true, "Custom OSC Raw Fixture")]
    public async Task PlaybackTitleFollowsTheWindowUnlessTheOscTitleIsConfigured(
        string? windowTitle, bool customTitle, string expected)
    {
        using TestDirectory directory = new();
        string options = Path.Combine(directory.Path, "script-opts");
        Directory.CreateDirectory(options);
        File.WriteAllText(Path.Combine(options, "osc.conf"), "visibility=always\nwindowcontrols=no\n" +
            (customTitle ? "title=Custom OSC ${media-title}\n" : ""));
        string osc = Path.Combine(AppContext.BaseDirectory, "Scripts", "osc.lua");
        string probe = Path.Combine(directory.Path, "osc-probe.lua");
        // Record the ASS payload submitted by the actual OSC without requiring a visible window.
        File.WriteAllText(probe, $$"""
            local create_overlay = mp.create_osd_overlay
            mp.create_osd_overlay = function(format)
                mp.create_osd_overlay = create_overlay
                local overlay = create_overlay(format)
                local update = overlay.update
                overlay.update = function(self)
                    mp.set_property("user-data/osc-test-overlay", self.data)
                    return update(self)
                end
                return overlay
            end
            dofile([=[{{osc}}]=])
            """);

        using MainPlayer player = new();
        InitializePlayer(player, directory.Path);
        if (windowTitle != null)
            player.SetPropertyString("user-data/mpvnet/window-title", windowTitle);
        player.SetPropertyString("force-media-title", "Raw Fixture");
        player.CommandV("load-script", probe);
        await WaitFor(() => player.GetPropertyString("user-data/osc/margins") != "");
        player.CommandV("loadfile", "av://lavfi:testsrc=size=640x360:rate=5");
        await WaitFor(() => !player.GetPropertyBool("idle-active") &&
            player.GetPropertyInt("track-list/count") > 0);
        player.CommandV("script-message", "osc-show");
        string ReadOverlay() => player.GetPropertyString("user-data/osc-test-overlay");
        await WaitFor(() => ReadOverlay().Contains(expected, StringComparison.Ordinal));
    }

    static void InitializePlayer(MainPlayer player, string configDirectory)
    {
        player.MainHandle = LibMpv.mpv_create();
        Assert.NotEqual(IntPtr.Zero, player.MainHandle);
        foreach (var (key, value) in new[] { ("config", "yes"), ("config-dir", configDirectory),
            ("vo", "null"), ("ao", "null"), ("idle", "yes"), ("pause", "yes"),
            ("load-scripts", "no"), ("osc", "no"), ("ytdl", "no") })
            Assert.True(LibMpv.mpv_set_option_string(player.MainHandle,
                Encoding.UTF8.GetBytes(key + "\0"), Encoding.UTF8.GetBytes(value + "\0")) >= 0, key);
        Assert.Equal(0, (int)LibMpv.mpv_initialize(player.MainHandle));
        player.SetMpvInitialized();
        player.Handle = LibMpv.mpv_create_client(player.MainHandle, "osc-tests");
        Assert.NotEqual(IntPtr.Zero, player.Handle);
    }

    static async Task WaitFor(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(condition(), "The native OSC did not reach the expected state.");
    }
}
