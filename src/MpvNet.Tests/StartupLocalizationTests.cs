using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MpvNet.Tests;

public sealed class StartupLocalizationTests
{
    public static TheoryData<string, string> InterfaceLanguages
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (LanguageDefinition language in LanguageCatalog.InterfaceLanguages)
                data.Add(language.MpvNetName, language.CultureName);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(InterfaceLanguages))]
    public async Task CommandLineLanguageAppliesToTheInitialNativeMessage(string name, string culture)
    {
        var catalog = new NGettext.Catalog("mpvnet", AppPaths.Locale, new CultureInfo(culture));
        string expected = "${?playlist-playing-pos==-1:" + catalog.GetString("Drop files or URLs to play here.") + "}";
        string actual = await ReadStartupMessage("language=portuguese-brazil\n", "", "--language=" + name);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(LocalizationExpansionTests.NewLanguages), MemberType = typeof(LocalizationExpansionTests))]
    public async Task SavedLanguageIsUsedWhenNoCommandLineOverrideExists(string name, string culture, string native)
    {
        Assert.NotEmpty(native);
        var catalog = new NGettext.Catalog("mpvnet", AppPaths.Locale, new CultureInfo(culture));
        string expected = "${?playlist-playing-pos==-1:" + catalog.GetString("Drop files or URLs to play here.") + "}";
        Assert.Equal(expected, await ReadStartupMessage("language=" + name + "\n", ""));
    }

    [Theory]
    [InlineData("id-ID", "id-ID")]
    [InlineData("not-a-supported-language", "en")]
    public async Task LastLanguageArgumentRetainsAliasesAndFallback(string value, string culture)
    {
        var catalog = new NGettext.Catalog("mpvnet", AppPaths.Locale, new CultureInfo(culture));
        string expected = "${?playlist-playing-pos==-1:" + catalog.GetString("Drop files or URLs to play here.") + "}";
        Assert.Equal(expected, await ReadStartupMessage("language=portuguese-brazil\n", "",
            "--language=arabic", "--language=" + value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitNativeIdleMessageKeepsPrecedenceOverTheLocalizedDefault(bool commandLine)
    {
        string actual = await ReadStartupMessage("language=portuguese-brazil\n",
            commandLine ? "" : "osd-msg1=Custom idle message\n",
            "--language=indonesian", commandLine ? "--osd-msg1=Custom idle message" : "--pause=yes");
        Assert.Equal("Custom idle message", actual);
    }

    [Theory]
    [MemberData(nameof(LocalizationExpansionTests.NewLanguages), MemberType = typeof(LocalizationExpansionTests))]
    public async Task OscReceivesTheActiveCatalogMessages(string name, string culture, string native)
    {
        Assert.NotEmpty(native);
        var catalog = new NGettext.Catalog("mpvnet", AppPaths.Locale, new CultureInfo(culture));
        foreach (var (property, message) in new[] {
            ("user-data/mpvnet-osc-cache-label", "Cache"),
            ("user-data/mpvnet-osc-idle-message", "Drop files or URLs to play here.") })
            Assert.Equal(catalog.GetString(message), await ReadStartupProperty(property,
                "language=portuguese-brazil\n", "", "--language=" + name));
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    public async Task OscReceivesTheSameNormalizedWindowTitleWithOrWithoutBorders(string border)
    {
        using TestDirectory mediaDirectory = new();
        string media = NativePlaylistTitleTests.WriteWave(mediaDirectory.Path, "fixture.wav");
        const string expected = "Título De Teste Final";
        string actual = await ReadStartupProperty("user-data/mpvnet/window-title",
            "language=portuguese-brazil\n", "", [
                "--border=" + border, "--pause=yes", "--title=título.de_teste-final.mp4 - mpv", media
            ], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("", "--keep-open=yes", "Faixa De Estreia")]
    [InlineData("", "--title=${filename} - mpv.net", "Arquivo Local")]
    [InlineData("osd-playing-msg=Mensagem do arquivo\n", "--title=${media-title}", "Mensagem do arquivo")]
    [InlineData("osd-playing-msg=Mensagem do arquivo\n", "--osd-playing-msg=Mensagem da linha de comando", "Mensagem da linha de comando")]
    [InlineData("", "--osd-playing-msg=", "")]
    public async Task InitialPlaybackMessageUsesTheWindowTitleAndRespectsOverrides(
        string mpvConfig, string argument, string expected)
    {
        using TestDirectory mediaDirectory = new();
        string media = NativePlaylistTitleTests.WriteWave(mediaDirectory.Path, "arquivo_local.wav", "faixa de \"estreia\"");
        const string probe = """
            -- Lua subtracts 50 from its priority before registering the native hook.
            mp.add_hook("on_loaded", 150, function()
                local message = mp.get_property("osd-playing-msg", "")
                mp.set_property("user-data/test-playing-message", mp.command_native({"expand-text", message}))
            end)
            """;
        string actual = await ReadStartupProperty("user-data/test-playing-message",
            "auto-load-folder=no\n", mpvConfig, ["--pause=yes", argument, media], expected: null, script: probe);
        Assert.Equal(expected, actual);
    }

    static Task<string> ReadStartupMessage(string frontendConfig, string mpvConfig, params string[] arguments) =>
        ReadStartupProperty("osd-msg1", frontendConfig, mpvConfig, arguments);

    static Task<string> ReadStartupProperty(string property, string frontendConfig, string mpvConfig, params string[] arguments) =>
        ReadStartupProperty(property, frontendConfig, mpvConfig, arguments, expected: null);

    static async Task<string> ReadStartupProperty(string property, string frontendConfig, string mpvConfig,
        string[] arguments, string? expected, string? script = null)
    {
        using TestDirectory directory = new();
        File.WriteAllText(Path.Combine(directory.Path, "mpvnet.conf"), frontendConfig);
        File.WriteAllText(Path.Combine(directory.Path, "mpv.conf"), mpvConfig);
        if (script != null)
        {
            string scripts = Path.Combine(directory.Path, "scripts");
            Directory.CreateDirectory(scripts);
            File.WriteAllText(Path.Combine(scripts, "probe.lua"), script);
        }
        string pipeName = "mpvnet-startup-test-" + Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "mpvnet.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        foreach (string argument in new[] { "--config-dir=" + directory.Path,
            "--process-instance=multi", "--input-ipc-server=\\\\.\\pipe\\" + pipeName,
            "--vo=null", "--ao=null", "--idle=yes" })
            start.ArgumentList.Add(argument);
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["MPVNET_LOCAL_APPDATA"] = Path.Combine(directory.Path, "data");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using Process process = Process.Start(start)!;
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeout.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
            int nextRequestId = 0;
            async Task<string> ReadPropertyAsync(string name, string? requiredValue)
            {
                int requestId = ++nextRequestId;
                string query = JsonSerializer.Serialize(new { command = new[] { "get_property", name }, request_id = requestId });
                while (!timeout.IsCancellationRequested)
                {
                    await writer.WriteLineAsync(query.AsMemory(), timeout.Token);
                    while (await reader.ReadLineAsync(timeout.Token) is { } line)
                    {
                        using JsonDocument response = JsonDocument.Parse(line);
                        if (!response.RootElement.TryGetProperty("request_id", out JsonElement request) ||
                            request.GetInt32() != requestId)
                            continue;
                        if (response.RootElement.GetProperty("error").GetString() == "success")
                        {
                            string actual = response.RootElement.GetProperty("data").GetString()!;
                            if (requiredValue == null || actual == requiredValue)
                                return actual;
                        }
                        break;
                    }
                    await Task.Delay(20, timeout.Token);
                }
                throw new IOException($"The player did not return '{name}' before the startup timeout.");
            }

            string result = await ReadPropertyAsync(property, expected);
            // libmpv can answer IPC before the frontend's own client exists.
            await ReadPropertyAsync("user-data/frontend/name", "mpv.net");
            await writer.WriteLineAsync("""{"command":["quit"]}""".AsMemory(), timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return result;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
