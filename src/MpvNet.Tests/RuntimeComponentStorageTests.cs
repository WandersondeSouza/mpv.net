using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using MpvNet;

using Xunit;

namespace MpvNet.Tests;

public sealed class RuntimeComponentStorageTests
{
    [Fact]
    public async Task InvalidMetadataReturnsNullWithoutDeletingTheFile()
    {
        using TestDirectory directory = new();
        string path = Path.Combine(directory.Path, "component.json");
        File.WriteAllText(path, "{ invalid metadata");

        RuntimeComponentMetadata? metadata = await RuntimeComponentMetadataStore.LoadAsync(
            path, CancellationToken.None);

        Assert.Null(metadata);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void InvalidComponentPathDoesNotEscapeTheManagedCache()
    {
        string path = RuntimeComponents.ResolveComponentPath("../outside.exe");

        Assert.Equal(string.Empty, path);
    }

    [Fact]
    public void StagingRetentionUsesOneDayCutoff()
    {
        DateTimeOffset now = new(2026, 8, 30, 12, 0, 0, TimeSpan.Zero);

        Assert.True(RuntimeComponentStore.IsStaleStaging(now - RuntimeComponentStore.StagingRetention - TimeSpan.FromMinutes(1), now));
        Assert.False(RuntimeComponentStore.IsStaleStaging(now - RuntimeComponentStore.StagingRetention + TimeSpan.FromMinutes(1), now));
    }

    [Fact]
    public void StagingCleanupRemovesOnlyOldGuidDirectories()
    {
        using TestDirectory directory = new();
        DateTimeOffset now = new(2026, 8, 30, 12, 0, 0, TimeSpan.Zero);
        string stale = Path.Combine(directory.Path, Guid.NewGuid().ToString("N"));
        string recent = Path.Combine(directory.Path, Guid.NewGuid().ToString("N"));
        string unrelated = Path.Combine(directory.Path, "keep-me");

        Directory.CreateDirectory(Path.Combine(stale, "nested"));
        Directory.CreateDirectory(recent);
        Directory.CreateDirectory(unrelated);
        Directory.SetLastWriteTimeUtc(
            stale, (now - RuntimeComponentStore.StagingRetention - TimeSpan.FromMinutes(1)).UtcDateTime);
        Directory.SetLastWriteTimeUtc(
            recent, (now - RuntimeComponentStore.StagingRetention + TimeSpan.FromMinutes(1)).UtcDateTime);

        int removed = RuntimeComponentStore.CleanupStaleStaging(directory.Path, now);

        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(recent));
        Assert.True(Directory.Exists(unrelated));
    }

    [Fact]
    public async Task UnchangedReleaseValidatesLocalBytesAndPreservesTheDownloadDate()
    {
        using TestDirectory directory = new();
        RuntimeComponentDefinition definition = new("yt-dlp.exe", "", "", RuntimeComponentDownloadKind.Direct);
        RuntimeComponentMetadata metadata = CreateMetadata(directory.Path, definition);
        DateTimeOffset downloadDate = metadata.LastCheckedUtc;

        bool reused = await RuntimeComponentService.TryReuseUnchangedAsync(
            new GitHubAsset { Digest = "sha256:" + metadata.Digest, ReleaseTag = "2026.12.07.232651" }, metadata, [definition],
            CancellationToken.None, directory.Path);
        RuntimeComponentMetadata? saved = await RuntimeComponentMetadataStore.LoadAsync(
            Path.Combine(directory.Path, "yt-dlp.exe.json"), CancellationToken.None);

        Assert.True(reused);
        Assert.Equal(downloadDate, saved!.LastCheckedUtc);
        Assert.True(saved.LastReleaseCheckUtc > downloadDate);
        Assert.Equal("2026.12.07.232651", saved.ReleaseTag);
        Assert.Null(saved.ExecutableVersion);
        Assert.True(await RuntimeComponentService.IsFreshAndValidAsync(
            saved, [definition], CancellationToken.None, componentFolder: directory.Path));
    }

    [Theory]
    [InlineData("yt-dlp.exe", 24)]
    [InlineData("deno.exe", 480)]
    [InlineData("ffmpeg.exe", 480)]
    public void ReleaseCheckUsesTheComponentIntervalAndLatestSuccessfulCheck(string file, int hours)
    {
        RuntimeComponentDefinition definition = new(file, "", "", RuntimeComponentDownloadKind.Direct);
        DateTimeOffset now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        RuntimeComponentMetadata metadata = new() { LastCheckedUtc = now.AddHours(-hours) };

        Assert.True(RuntimeComponentService.IsReleaseCheckDue(metadata, definition, now));
        metadata.LastReleaseCheckUtc = metadata.LastCheckedUtc.AddSeconds(1);
        Assert.False(RuntimeComponentService.IsReleaseCheckDue(metadata, definition, now));
    }

    [Fact]
    public async Task ManualCheckBypassesFreshnessAndStillVerifiesAnUnchangedDigest()
    {
        using TestDirectory directory = new();
        RuntimeComponentDefinition definition = new("yt-dlp.exe", "", "", RuntimeComponentDownloadKind.Direct);
        RuntimeComponentMetadata metadata = CreateMetadata(directory.Path, definition);
        metadata.LastCheckedUtc = DateTimeOffset.UtcNow;
        CancellationToken token = TestContext.Current.CancellationToken;

        Assert.True(await RuntimeComponentService.IsFreshAndValidAsync(
            metadata, [definition], token, componentFolder: directory.Path));
        Assert.False(await RuntimeComponentService.IsFreshAndValidAsync(
            metadata, [definition], token, componentFolder: directory.Path, forceCheck: true));

        string path = Path.Combine(directory.Path, definition.FileName);
        using (FileStream file = File.OpenWrite(path))
        {
            file.Position = file.Length - 1;
            file.WriteByte(255);
        }

        Assert.False(await RuntimeComponentService.TryReuseUnchangedAsync(
            new GitHubAsset { Digest = metadata.Digest }, metadata, [definition], token, directory.Path));
    }

    [Fact]
    public async Task FailedManifestReplacementRestoresOldExtractorAndStillAllowsDenoUpdate()
    {
        using TestDirectory staging = new();
        using TestDirectory newYtDlp = new();
        using TestDirectory newDeno = new();
        CancellationToken token = TestContext.Current.CancellationToken;
        const string exe = "yt-dlp.exe", manifest = "yt-dlp.exe.json";
        await WritePreparedUnitAsync(staging.Path, [exe], manifest, "old", token);
        await WritePreparedUnitAsync(newYtDlp.Path, [exe], manifest, "new", token);

        using (FileStream locked = File.Open(Path.Combine(staging.Path, manifest),
            FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception? failure = Record.Exception(() =>
                RuntimeComponentStore.ApplyPreparedFiles(newYtDlp.Path, staging.Path, [exe, manifest], token));
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        }

        await WritePreparedUnitAsync(newDeno.Path, ["deno.exe"], "deno.exe.json", "new", token);
        RuntimeComponentStore.ApplyPreparedFiles(newDeno.Path, staging.Path, ["deno.exe", "deno.exe.json"], token);
        Assert.Equal("old yt-dlp.exe", File.ReadAllText(Path.Combine(staging.Path, exe)));
        Assert.Equal("new deno.exe", File.ReadAllText(Path.Combine(staging.Path, "deno.exe")));
        await AssertUnitHashesAsync(staging.Path, manifest, token);
        await AssertUnitHashesAsync(staging.Path, "deno.exe.json", token);
    }

    [Fact]
    public async Task FailedBundleManifestLeavesTheOnlineFilesAndAllPreviousFfmpegFilesIntact()
    {
        using TestDirectory staging = new();
        using TestDirectory prepared = new();
        CancellationToken token = TestContext.Current.CancellationToken;
        string[] bundle = ["ffmpeg.exe", "ffprobe.exe", "ffplay.exe"];
        const string manifest = "ffmpeg-bundle.json";
        await WritePreparedUnitAsync(staging.Path, ["yt-dlp.exe"], "yt-dlp.exe.json", "active", token);
        await WritePreparedUnitAsync(staging.Path, bundle, manifest, "old", token);
        await WritePreparedUnitAsync(prepared.Path, bundle, manifest, "new", token);

        using (FileStream locked = File.Open(Path.Combine(staging.Path, manifest),
            FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception? failure = Record.Exception(() =>
                RuntimeComponentStore.ApplyPreparedFiles(prepared.Path, staging.Path, [.. bundle, manifest], token));
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        }

        foreach (string file in bundle)
            Assert.Equal("old " + file, File.ReadAllText(Path.Combine(staging.Path, file)));
        await AssertUnitHashesAsync(staging.Path, manifest, token);
        await AssertUnitHashesAsync(staging.Path, "yt-dlp.exe.json", token);
    }

    [Fact]
    public async Task UnwritableManifestDoesNotLeaveANewExecutableInStaging()
    {
        using TestDirectory staging = new();
        using TestDirectory prepared = new();
        CancellationToken token = TestContext.Current.CancellationToken;
        const string exe = "yt-dlp.exe", manifest = "yt-dlp.exe.json";
        Directory.CreateDirectory(Path.Combine(staging.Path, manifest));
        await WritePreparedUnitAsync(prepared.Path, [exe], manifest, "new", token);

        Exception? failure = Record.Exception(() =>
            RuntimeComponentStore.ApplyPreparedFiles(prepared.Path, staging.Path, [exe, manifest], token));

        Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        Assert.False(File.Exists(Path.Combine(staging.Path, exe)));
    }

    [Fact]
    public void UnrunnableYtDlpAndCanceledPreparationAreRejected()
    {
        using TestDirectory prepared = new();
        RuntimeComponentDefinition definition = new("yt-dlp.exe", "", "", RuntimeComponentDownloadKind.Direct);
        CreateMetadata(prepared.Path, definition);
        string executable = Path.Combine(prepared.Path, definition.FileName);
        Assert.True(RuntimeComponentValidator.Validate(definition.FileName, executable).IsValid);
        Assert.Throws<InvalidOperationException>(() =>
            RuntimeComponentService.ValidateYtDlpVersion(executable, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            RuntimeComponentService.ValidateYtDlpVersion(executable, new CancellationToken(true)));
    }

    [Fact]
    public async Task CanceledLockWaitCannotUpdateAndDoesNotPreventTheNextWriter()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using (await RuntimeComponentUpdateLock.AcquireAsync(token))
        {
            using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
            Task<RuntimeComponentUpdateLock> contender = RuntimeComponentUpdateLock.AcquireAsync(waiting.Token);
            Assert.False(contender.IsCompleted);
            waiting.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { using var ignored = await contender; });
        }

        using RuntimeComponentUpdateLock next = await RuntimeComponentUpdateLock.AcquireAsync(token);
    }

    [Fact]
    public async Task CanceledStagingApplicationKeepsTheCompletePreviousUnit()
    {
        using TestDirectory staging = new();
        using TestDirectory prepared = new();
        CancellationToken token = TestContext.Current.CancellationToken;
        const string exe = "yt-dlp.exe", manifest = "yt-dlp.exe.json";
        await WritePreparedUnitAsync(staging.Path, [exe], manifest, "old", token);
        await WritePreparedUnitAsync(prepared.Path, [exe], manifest, "new", token);

        Assert.Throws<OperationCanceledException>(() => RuntimeComponentStore.ApplyPreparedFiles(
            prepared.Path, staging.Path, [exe, manifest], new CancellationToken(true)));
        Assert.Equal("old yt-dlp.exe", File.ReadAllText(Path.Combine(staging.Path, exe)));
        await AssertUnitHashesAsync(staging.Path, manifest, token);
    }

    static async Task WritePreparedUnitAsync(
        string directory, string[] files, string manifest, string content, CancellationToken token)
    {
        Dictionary<string, string> digests = new();
        foreach (string name in files)
        {
            string file = Path.Combine(directory, name);
            File.WriteAllText(file, content + " " + name);
            digests[name] = RuntimeComponentFileSystem.GetFileDigest(file);
        }
        await RuntimeComponentMetadataStore.SaveAsync(
            Path.Combine(directory, manifest), new RuntimeComponentMetadata { FileDigests = digests }, token);
    }

    static async Task AssertUnitHashesAsync(string directory, string manifest, CancellationToken token)
    {
        RuntimeComponentMetadata? metadata = await RuntimeComponentMetadataStore.LoadAsync(
            Path.Combine(directory, manifest), token);
        Assert.NotNull(metadata?.FileDigests);
        foreach ((string name, string digest) in metadata.FileDigests)
            Assert.Equal(digest, RuntimeComponentFileSystem.GetFileDigest(Path.Combine(directory, name)));
    }

    [Fact]
    public async Task EqualFingerprintDoesNotHideChangedBytesWhenRecheckingARelease()
    {
        using TestDirectory directory = new();
        RuntimeComponentDefinition definition = new("yt-dlp.exe", "", "", RuntimeComponentDownloadKind.Direct);
        RuntimeComponentMetadata metadata = CreateMetadata(directory.Path, definition);
        string path = Path.Combine(directory.Path, definition.FileName);
        DateTime timestamp = File.GetLastWriteTimeUtc(path);
        byte[] content = File.ReadAllBytes(path);
        content[^1] ^= 1;
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, timestamp);
        Assert.Equal(metadata.FileFingerprints![definition.FileName], RuntimeComponentFileSystem.GetFileFingerprint(path));

        bool reused = await RuntimeComponentService.TryReuseUnchangedAsync(
            new GitHubAsset { Digest = metadata.Digest }, metadata, [definition],
            CancellationToken.None, directory.Path);

        Assert.False(reused);
        Assert.Null(metadata.LastReleaseCheckUtc);
    }

    [Fact]
    public async Task ChangedPublishedDigestRequiresADownload()
    {
        using TestDirectory directory = new();
        RuntimeComponentDefinition definition = new("yt-dlp.exe", "", "", RuntimeComponentDownloadKind.Direct);
        RuntimeComponentMetadata metadata = CreateMetadata(directory.Path, definition);

        Assert.False(await RuntimeComponentService.TryReuseUnchangedAsync(
            new GitHubAsset { Digest = new string('a', 64) }, metadata, [definition],
            CancellationToken.None, directory.Path));
        Assert.Null(metadata.LastReleaseCheckUtc);
    }

    [Fact]
    public async Task UnchangedBundleWithAMissingExecutableStillRequiresADownload()
    {
        using TestDirectory directory = new();
        RuntimeComponentDefinition first = new("ffmpeg.exe", "", "", RuntimeComponentDownloadKind.GitHubZip, "ffmpeg.exe");
        RuntimeComponentDefinition missing = new("ffprobe.exe", "", "", RuntimeComponentDownloadKind.GitHubZip, "ffprobe.exe");
        RuntimeComponentMetadata metadata = CreateMetadata(directory.Path, first);

        Assert.False(await RuntimeComponentService.TryReuseUnchangedAsync(
            new GitHubAsset { Digest = metadata.Digest }, metadata, [first, missing],
            CancellationToken.None, directory.Path));
        Assert.Null(metadata.LastReleaseCheckUtc);
    }

    [Fact]
    public async Task OldMetadataStillUsesTheDownloadTimestampUntilTheReleaseIsRechecked()
    {
        using TestDirectory directory = new();
        RuntimeComponentDefinition definition = new("yt-dlp.exe", "", "", RuntimeComponentDownloadKind.Direct);
        RuntimeComponentMetadata metadata = CreateMetadata(directory.Path, definition);

        Assert.Equal(metadata.LastCheckedUtc, RuntimeComponentService.GetLastFreshnessCheck(metadata));
        Assert.False(await RuntimeComponentService.IsFreshAndValidAsync(
            metadata, [definition], CancellationToken.None, componentFolder: directory.Path));
    }

    [Fact]
    public void PartialIdentityChangesWithTheAssetUrlOrPublishedDigest()
    {
        string original = RuntimeComponentDownloads.GetPartialFileName("https://github.com/tool", new string('a', 64));

        Assert.Equal(original, RuntimeComponentDownloads.GetPartialFileName("https://github.com/tool", new string('A', 64)));
        Assert.NotEqual(original, RuntimeComponentDownloads.GetPartialFileName("https://github.com/tool", new string('b', 64)));
        Assert.NotEqual(original, RuntimeComponentDownloads.GetPartialFileName("https://github.com/other", new string('a', 64)));
        Assert.Equal(72, original.Length);
    }

    [Fact]
    public void PartialCleanupPreservesRecentTransfersAndUnrelatedFiles()
    {
        using TestDirectory directory = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string old = Path.Combine(directory.Path, new string('a', 64) + ".partial");
        string recent = Path.Combine(directory.Path, new string('b', 64) + ".partial");
        string unrelated = Path.Combine(directory.Path, "keep.partial");
        foreach (string path in new[] { old, recent, unrelated })
            File.WriteAllText(path, "partial");
        File.SetLastWriteTimeUtc(old, (now - TimeSpan.FromDays(8)).UtcDateTime);
        File.SetLastWriteTimeUtc(unrelated, (now - TimeSpan.FromDays(8)).UtcDateTime);

        RuntimeComponentDownloads.CleanupStalePartials(directory.Path, now);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(unrelated));
    }

    static RuntimeComponentMetadata CreateMetadata(string directory, RuntimeComponentDefinition definition)
    {
        string path = Path.Combine(directory, definition.FileName);
        byte[] content = new byte[256];
        content[0] = (byte)'M';
        content[1] = (byte)'Z';
        BitConverter.GetBytes(64).CopyTo(content, 60);
        content[64] = (byte)'P';
        content[65] = (byte)'E';
        BitConverter.GetBytes((ushort)0x8664).CopyTo(content, 68);
        File.WriteAllBytes(path, content);
        (string digest, RuntimeComponentFileFingerprint fingerprint) = RuntimeComponentFileSystem.GetFileDigestAndFingerprint(path);
        return new RuntimeComponentMetadata
        {
            Digest = digest,
            LastCheckedUtc = DateTimeOffset.UtcNow - TimeSpan.FromDays(21),
            FileDigests = new Dictionary<string, string> { [definition.FileName] = digest },
            FileFingerprints = new Dictionary<string, RuntimeComponentFileFingerprint> { [definition.FileName] = fingerprint }
        };
    }
}
