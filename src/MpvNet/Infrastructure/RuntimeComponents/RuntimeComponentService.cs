using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MpvNet;

internal static class RuntimeComponentService
{
    static readonly TimeSpan DefaultRefreshInterval = TimeSpan.FromDays(20);
    static readonly TimeSpan YtDlpRefreshInterval = TimeSpan.FromHours(24);

    public static async Task EnsureComponentsAsync(
        CancellationToken cancellationToken, Action? onlineComponentsReady = null)
    {
        IReadOnlyList<RuntimeComponentDefinition> definitions = RuntimeComponentCatalog.Definitions;
        using RuntimeComponentUpdateLock updateLock = await BeginUpdateAsync(cancellationToken).ConfigureAwait(false);

        await RunBootstrapPhaseAsync(
            definitions.Where(item => item.Kind != RuntimeComponentDownloadKind.GitHubZip)
                .Select(item => new[] { item }),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        onlineComponentsReady?.Invoke();

        await RunBootstrapPhaseAsync(
            definitions.Where(item => item.Kind == RuntimeComponentDownloadKind.GitHubZip)
                .GroupBy(item => (item.ReleaseApiUrl, item.AssetPattern))
                .Select(group => group.ToArray()),
            cancellationToken).ConfigureAwait(false);

        Log.Debug("Runtime component bootstrap finished.");
    }

    public static async Task<bool> UpdateYtDlpAsync(CancellationToken cancellationToken)
    {
        using RuntimeComponentUpdateLock updateLock = await BeginUpdateAsync(cancellationToken).ConfigureAwait(false);
        RuntimeComponentDefinition definition = RuntimeComponentCatalog.Definitions.Single(IsYtDlp);
        return await UpdatePhaseAsync([[definition]], forceCheck: true, cancellationToken).ConfigureAwait(false);
    }

    static async Task<RuntimeComponentUpdateLock> BeginUpdateAsync(CancellationToken cancellationToken)
    {
        RuntimeComponentUpdateLock updateLock = await RuntimeComponentUpdateLock.AcquireAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(RuntimeComponentPaths.ComponentsFolder);
            RuntimeComponentStore.RecoverInterruptedPromotion();
            RuntimeComponentStore.CleanupStaleStaging();
            RuntimeComponentDownloads.CleanupStalePartials();
            return updateLock;
        }
        catch
        {
            updateLock.Dispose();
            throw;
        }
    }

    static async Task RunBootstrapPhaseAsync(
        IEnumerable<RuntimeComponentDefinition[]> groups, CancellationToken cancellationToken)
    {
        try
        {
            await UpdatePhaseAsync(groups, forceCheck: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Log.Error(ex, "Component update phase failed before promotion; keeping the active generation.");
        }
    }

    static async Task<bool> UpdatePhaseAsync(
        IEnumerable<RuntimeComponentDefinition[]> groups, bool forceCheck, CancellationToken cancellationToken)
    {
        string? staging = null;
        bool generationChanged = false;
        try
        {
            foreach (RuntimeComponentDefinition[] definitions in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RuntimeComponentDefinition primary = definitions[0];
                try
                {
                    RuntimeComponentMetadata? metadata = await LoadMetadataAsync(primary, cancellationToken)
                        .ConfigureAwait(false);
                    if (await IsFreshAndValidAsync(metadata, definitions, cancellationToken, forceCheck: forceCheck)
                        .ConfigureAwait(false))
                    {
                        Log.Debug($"Runtime component cache is fresh and valid; skipping update. file='{primary.FileName}'");
                        continue;
                    }

                    GitHubAsset asset = await ResolveReleaseAssetAsync(primary, cancellationToken).ConfigureAwait(false);
                    if (await TryReuseUnchangedAsync(asset, metadata, definitions, cancellationToken)
                        .ConfigureAwait(false))
                    {
                        if (staging is not null)
                            await SaveReusedMetadataAsync(staging, primary, metadata!, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    string prepared = RuntimeComponentStore.CreateStagingDirectory();
                    try
                    {
                        await PrepareUnitAsync(definitions, asset, prepared, cancellationToken).ConfigureAwait(false);
                        staging ??= RuntimeComponentStore.CreateStagingSnapshot(cancellationToken);
                        string[] files = [.. definitions.Select(item => item.FileName), GetMetadataFileName(primary)];
                        RuntimeComponentStore.ApplyPreparedFiles(prepared, staging, files, cancellationToken);
                        generationChanged = true;
                    }
                    finally
                    {
                        RuntimeComponentFileSystem.DeleteIfExists(prepared);
                    }
                }
                catch (Exception ex) when (!forceCheck && ex is not RuntimeComponentStagingException &&
                    !cancellationToken.IsCancellationRequested)
                {
                    Log.Error(ex, $"Component update failed for {primary.FileName}; retaining its previous files.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (generationChanged && staging is not null)
            {
                await RuntimeComponentStore.PromoteAsync(staging, cancellationToken).ConfigureAwait(false);
                staging = null;
            }

            return generationChanged;
        }
        finally
        {
            if (staging is not null)
                RuntimeComponentFileSystem.DeleteIfExists(staging);
        }
    }

    public static string DescribeCacheStatus()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<string> lines = ["Runtime component update cache:"];
        foreach (IGrouping<string, RuntimeComponentDefinition> group in RuntimeComponentCatalog.Definitions
                     .GroupBy(item => item.Kind == RuntimeComponentDownloadKind.GitHubZip ? "ffmpeg-bundle" : item.FileName))
        {
            RuntimeComponentDefinition[] definitions = group.ToArray();
            RuntimeComponentDefinition primary = definitions[0];
            string metadataPath = RuntimeComponentPaths.GetMetadataPath(primary);
            if (!File.Exists(metadataPath))
                metadataPath = RuntimeComponentPaths.GetLegacyMetadataPath(primary);

            RuntimeComponentMetadata? metadata = null;
            string? metadataError = null;
            if (File.Exists(metadataPath))
            {
                try
                {
                    metadata = RuntimeComponentMetadataStore.LoadAsync(metadataPath, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    metadataError = ex.Message;
                }
            }

            List<string> problems = [];
            List<string> fileChecks = [];
            TimeSpan refreshInterval = GetRefreshInterval(primary);
            if (metadata is null)
                problems.Add(metadataError is null ? "successful download metadata is missing or invalid" :
                    $"metadata could not be read: {metadataError}");
            else
            {
                if (ParseSha256(metadata.Digest) is null)
                    problems.Add("published asset SHA-256 metadata is missing or invalid");
                if (IsReleaseCheckDue(metadata, primary, now))
                    problems.Add($"last successful download or unchanged-release verification reached the {refreshInterval.TotalHours:0}-hour refresh interval");
            }

            foreach (RuntimeComponentDefinition definition in definitions)
            {
                string path = RuntimeComponentPaths.GetTargetPath(definition.FileName);
                if (!File.Exists(path))
                {
                    fileChecks.Add($"{definition.FileName}=missing");
                    problems.Add($"{definition.FileName} is missing from the current cache");
                    continue;
                }

                ComponentValidationResult validation = RuntimeComponentValidator.Validate(definition.FileName, path);
                if (!validation.IsValid)
                {
                    fileChecks.Add($"{definition.FileName}=invalid ({validation.DiagnosticMessage})");
                    problems.Add($"{definition.FileName} failed validation");
                    continue;
                }

                try
                {
                    string actualDigest = RuntimeComponentFileSystem.GetFileDigest(path);
                    string? recordedDigest = null;
                    if (metadata?.FileDigests is not null)
                        metadata.FileDigests.TryGetValue(definition.FileName, out recordedDigest);

                    string expectedDigest = ParseSha256(recordedDigest) ?? "";
                    bool digestMatches = expectedDigest.Length > 0 &&
                        string.Equals(actualDigest, expectedDigest, StringComparison.OrdinalIgnoreCase);
                    fileChecks.Add(
                        $"{definition.FileName}=valid; sha256={(digestMatches ? "match" : expectedDigest.Length == 0 ? "not-recorded" : "MISMATCH")}; " +
                        $"expected={(expectedDigest.Length > 0 ? expectedDigest : "<missing>")}; actual={actualDigest}");

                    if (expectedDigest.Length == 0)
                        problems.Add($"{definition.FileName} has no valid recorded file SHA-256");
                    else if (!digestMatches)
                        problems.Add($"{definition.FileName} SHA-256 does not match the recorded download");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException)
                {
                    fileChecks.Add($"{definition.FileName}=hash-check-failed ({ex.Message})");
                    problems.Add($"{definition.FileName} SHA-256 could not be checked");
                }
            }

            string state = problems.Count == 0 ? "fresh" : "update-required";
            string lastSuccessfulDownload = metadata is not null && metadata.LastCheckedUtc > DateTimeOffset.MinValue
                ? metadata.LastCheckedUtc.ToString("O")
                : "<none>";
            string ageDays = metadata is not null && metadata.LastCheckedUtc > DateTimeOffset.MinValue
                ? Math.Max(0, (now - metadata.LastCheckedUtc).TotalDays).ToString("0.0")
                : "<unknown>";
            string assetDigest = ParseSha256(metadata?.Digest) is string digest
                ? digest
                : "<missing-or-invalid>";
            string version = metadata?.Version ?? "<unknown>";
            string reason = problems.Count == 0 ? "<none>" : string.Join("; ", problems);
            lines.Add(
                $"{group.Key}: state={state}; lastSuccessfulDownloadUtc={lastSuccessfulDownload}; ageDays={ageDays}; " +
                $"lastReleaseCheckUtc={metadata?.LastReleaseCheckUtc?.ToString("O") ?? "<none>"}; refreshHours={refreshInterval.TotalHours:0}; " +
                $"releaseTag={Log.SafeValue(metadata?.ReleaseTag)}; executableVersion={Log.SafeValue(metadata?.ExecutableVersion)}; " +
                $"asset={version}; assetSha256={assetDigest}; files=[{string.Join(" | ", fileChecks)}]; reason={reason}");
        }

        lines.Add("Cache state is based on the last successful validated download or unchanged-release verification; latest releases are checked during the normal startup bootstrap.");
        return string.Join(Environment.NewLine, lines);
    }

    static async Task PrepareUnitAsync(
        IReadOnlyList<RuntimeComponentDefinition> definitions, GitHubAsset asset,
        string preparedDirectory, CancellationToken cancellationToken)
    {
        RuntimeComponentDefinition primary = definitions[0];
        DownloadedRuntimeAsset download = await DownloadReleaseAssetAsync(
            primary, asset, preparedDirectory, cancellationToken).ConfigureAwait(false);
        ValidateDigest(primary.FileName, RuntimeComponentFileSystem.GetFileDigest(download.Path), download.Digest);

        string executable = Path.Combine(preparedDirectory, primary.FileName);
        if (primary.Kind == RuntimeComponentDownloadKind.Direct)
            File.Move(download.Path, executable);
        else
            ExtractBundle(download.Path, preparedDirectory, definitions);

        ValidateComponents(preparedDirectory, definitions);
        string? executableVersion = IsYtDlp(primary) ? ValidateYtDlpVersion(executable, cancellationToken) : null;
        await SaveMetadataAsync(preparedDirectory, primary, download, definitions, executableVersion, cancellationToken)
            .ConfigureAwait(false);
        Log.Debug($"Runtime component files and manifest are ready for staging. file='{primary.FileName}'");
    }

    internal static string ValidateYtDlpVersion(string executable, CancellationToken cancellationToken)
    {
        string? version = OnlineMediaDiagnostics.ReadYtDlpVersion(
            OnlineMediaDiagnostics.Probe(executable, cancellationToken, "--ignore-config", "--version"));
        if (version is null)
            throw new InvalidOperationException("The staged yt-dlp executable did not report a valid version.");
        return version;
    }

    static string GetMetadataFileName(RuntimeComponentDefinition definition) =>
        Path.GetFileName(RuntimeComponentPaths.GetMetadataPath(definition));

    static bool IsYtDlp(RuntimeComponentDefinition definition) =>
        definition.FileName.Equals("yt-dlp.exe", StringComparison.OrdinalIgnoreCase);

    internal static TimeSpan GetRefreshInterval(RuntimeComponentDefinition definition) =>
        IsYtDlp(definition) ? YtDlpRefreshInterval : DefaultRefreshInterval;

    static async Task<RuntimeComponentMetadata?> LoadMetadataAsync(
        RuntimeComponentDefinition definition,
        CancellationToken cancellationToken)
    {
        string currentPath = RuntimeComponentPaths.GetMetadataPath(definition);
        if (File.Exists(currentPath))
            return await RuntimeComponentMetadataStore.LoadAsync(currentPath, cancellationToken).ConfigureAwait(false);

        string legacyPath = RuntimeComponentPaths.GetLegacyMetadataPath(definition);
        return File.Exists(legacyPath)
            ? await RuntimeComponentMetadataStore.LoadAsync(legacyPath, cancellationToken).ConfigureAwait(false)
            : null;
    }

    internal static DateTimeOffset GetLastFreshnessCheck(RuntimeComponentMetadata metadata) =>
        metadata.LastReleaseCheckUtc is DateTimeOffset check && check > metadata.LastCheckedUtc
            ? check : metadata.LastCheckedUtc;

    internal static bool IsReleaseCheckDue(
        RuntimeComponentMetadata metadata, RuntimeComponentDefinition definition, DateTimeOffset now) =>
        GetLastFreshnessCheck(metadata) <= now - GetRefreshInterval(definition);

    internal static async Task<bool> TryReuseUnchangedAsync(
        GitHubAsset asset, RuntimeComponentMetadata? metadata,
        IReadOnlyList<RuntimeComponentDefinition> definitions, CancellationToken cancellationToken,
        string? componentFolder = null)
    {
        string? digest = ParseSha256(asset.Digest);
        if (metadata is null || digest is null ||
            !string.Equals(ParseSha256(metadata.Digest), digest, StringComparison.OrdinalIgnoreCase) ||
            !await IsFreshAndValidAsync(metadata, definitions, cancellationToken,
                requireFresh: false, verifyDigest: true, componentFolder).ConfigureAwait(false))
            return false;

        metadata.LastReleaseCheckUtc = DateTimeOffset.UtcNow;
        if (!string.IsNullOrWhiteSpace(asset.ReleaseTag))
            metadata.ReleaseTag = asset.ReleaseTag;
        await SaveReusedMetadataAsync(componentFolder ?? RuntimeComponentPaths.CurrentFolder,
            definitions[0], metadata, cancellationToken).ConfigureAwait(false);
        Log.Debug($"Runtime component release is unchanged; local SHA-256 verified without downloading. file='{definitions[0].FileName}', lastReleaseCheckUtc='{metadata.LastReleaseCheckUtc:O}'");
        return true;
    }

    static Task SaveReusedMetadataAsync(string directory, RuntimeComponentDefinition definition,
        RuntimeComponentMetadata metadata, CancellationToken cancellationToken) =>
        RuntimeComponentMetadataStore.SaveWithoutRefreshingTimestampAsync(
            Path.Combine(directory, Path.GetFileName(RuntimeComponentPaths.GetMetadataPath(definition))),
            metadata, cancellationToken);

    internal static async Task<bool> IsFreshAndValidAsync(
        RuntimeComponentMetadata? metadata,
        IReadOnlyList<RuntimeComponentDefinition> definitions,
        CancellationToken cancellationToken,
        bool requireFresh = true,
        bool verifyDigest = false,
        string? componentFolder = null,
        bool forceCheck = false)
    {
        if (forceCheck || metadata is null)
        {
            return false;
        }

        if (!IsMetadataFromConfiguredReleaseRepository(metadata, definitions))
        {
            Log.Debug($"Cached runtime component source changed; forcing refresh. file='{definitions[0].FileName}'");
            return false;
        }

        if ((requireFresh && IsReleaseCheckDue(metadata, definitions[0], DateTimeOffset.UtcNow)) ||
            ParseSha256(metadata.Digest) is null || metadata.FileDigests is null || metadata.FileDigests.Count == 0)
            return false;

        bool fingerprintsChanged = false;
        try
        {
            foreach (RuntimeComponentDefinition definition in definitions)
            {
                string path = Path.Combine(componentFolder ?? RuntimeComponentPaths.CurrentFolder, definition.FileName);
                string? expectedDigest = metadata.FileDigests.TryGetValue(definition.FileName, out string? storedDigest)
                    ? ParseSha256(storedDigest)
                    : null;
                if (expectedDigest is null || !RuntimeComponentValidator.Validate(definition.FileName, path).IsValid)
                {
                    Log.Debug($"Cached runtime component is invalid or changed. file='{definition.FileName}', path='{Log.SafeValue(path)}'");
                    return false;
                }

                RuntimeComponentFileFingerprint fingerprint = RuntimeComponentFileSystem.GetFileFingerprint(path);
                if (!verifyDigest && metadata.FileFingerprints?.TryGetValue(definition.FileName, out RuntimeComponentFileFingerprint? recordedFingerprint) == true &&
                    recordedFingerprint == fingerprint)
                {
                    continue;
                }

                (string actualDigest, RuntimeComponentFileFingerprint verifiedFingerprint) =
                    RuntimeComponentFileSystem.GetFileDigestAndFingerprint(path);
                if (!string.Equals(actualDigest, expectedDigest, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Debug($"Cached runtime component is invalid or changed. file='{definition.FileName}', path='{Log.SafeValue(path)}'");
                    return false;
                }

                metadata.FileFingerprints ??= new Dictionary<string, RuntimeComponentFileFingerprint>(StringComparer.OrdinalIgnoreCase);
                metadata.FileFingerprints[definition.FileName] = verifiedFingerprint;
                fingerprintsChanged = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            Log.Debug($"Cached runtime component validation failed; forcing refresh. error='{Log.SafeValue(ex.Message)}'");
            return false;
        }

        if (fingerprintsChanged)
        {
            try
            {
                await RuntimeComponentMetadataStore.SaveWithoutRefreshingTimestampAsync(
                    Path.Combine(componentFolder ?? RuntimeComponentPaths.CurrentFolder,
                        Path.GetFileName(RuntimeComponentPaths.GetMetadataPath(definitions[0]))), metadata, cancellationToken).ConfigureAwait(false);
                Log.Debug("Runtime component fingerprints updated after SHA-256 verification; download freshness timestamp was preserved.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // A failed fingerprint write only makes the next startup rehash this verified file.
                Log.Debug($"Could not persist runtime component fingerprints. error='{Log.SafeValue(ex.Message)}'");
            }
        }

        return true;
    }

    static bool IsMetadataFromConfiguredReleaseRepository(
        RuntimeComponentMetadata metadata,
        IReadOnlyList<RuntimeComponentDefinition> definitions)
    {
        if (definitions.Count == 0 ||
            !Uri.TryCreate(definitions[0].ReleaseApiUrl, UriKind.Absolute, out Uri? releaseApi) ||
            !string.Equals(releaseApi.Host, "api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            // Keep synthetic/local definitions usable by the component-storage validation paths.
            return true;
        }

        string[] segments = releaseApi.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4 ||
            !string.Equals(segments[0], "repos", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(segments[3], "releases", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Uri.TryCreate(metadata.SourceUrl, UriKind.Absolute, out Uri? source) ||
            !string.Equals(source.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(source.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string expectedPrefix = $"/{segments[1]}/{segments[2]}/releases/download/";
        return source.AbsolutePath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
    }

    static async Task<GitHubAsset> ResolveReleaseAssetAsync(
        RuntimeComponentDefinition definition,
        CancellationToken cancellationToken)
    {
        GitHubRelease release = await GitHubReleaseClient.GetReleaseAsync(
            definition.ReleaseApiUrl, cancellationToken).ConfigureAwait(false);
        GitHubAsset asset = release.Assets.FirstOrDefault(item =>
            Regex.IsMatch(item.Name ?? "", definition.AssetPattern, RegexOptions.IgnoreCase))
            ?? throw new InvalidOperationException($"Asset not found for {definition.FileName}.");
        string assetName = asset.Name ?? throw new InvalidOperationException($"Missing asset name for {definition.FileName}.");
        if (!string.Equals(Path.GetFileName(assetName), assetName, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(asset.BrowserDownloadUrl))
        {
            throw new InvalidOperationException($"Runtime component asset metadata is invalid for {definition.FileName}.");
        }

        if (ParseSha256(asset.Digest) is null)
            throw new InvalidOperationException($"A published SHA-256 digest is required for {definition.FileName}.");

        asset.ReleaseTag = release.Tag;
        return asset;
    }

    static async Task<DownloadedRuntimeAsset> DownloadReleaseAssetAsync(
        RuntimeComponentDefinition definition, GitHubAsset asset,
        string stagingDirectory, CancellationToken cancellationToken)
    {
        string assetName = asset.Name!;
        string digest = ParseSha256(asset.Digest)!;
        string partial = RuntimeComponentDownloads.GetPartialPath(asset.BrowserDownloadUrl!, digest);

        string destination = Path.Combine(stagingDirectory, assetName + "." + Guid.NewGuid().ToString("N") + ".download");
        Log.Debug($"Downloading runtime component asset. file='{definition.FileName}', asset='{Log.SafeValue(assetName)}', kind={definition.Kind}");
        long fileSize = await GitHubReleaseClient.DownloadResumableAsync(
            asset.BrowserDownloadUrl!, partial, asset.Size, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        File.Move(partial, destination);
        Log.Debug($"Runtime component asset download succeeded. file='{definition.FileName}', asset='{Log.SafeValue(assetName)}', bytes={fileSize}");
        return new DownloadedRuntimeAsset(destination, digest, asset.BrowserDownloadUrl!, fileSize, assetName, asset.ReleaseTag);
    }

    static string? ParseSha256(string? value)
    {
        string digest = value?.Trim() ?? "";
        int separator = digest.IndexOf(':');
        if (separator >= 0)
        {
            if (!digest[..separator].Equals("sha256", StringComparison.OrdinalIgnoreCase))
                return null;

            digest = digest[(separator + 1)..];
        }

        return digest.Length == 64 && digest.All(Uri.IsHexDigit) ? digest : null;
    }

    internal static void ExtractBundle(
        string archivePath,
        string stagingDirectory,
        IReadOnlyList<RuntimeComponentDefinition> definitions)
    {
        string root = Path.GetFullPath(stagingDirectory) + Path.DirectorySeparatorChar;
        HashSet<string> required = definitions.Select(item => item.ExtractedFiles.Single())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using ZipArchive archive = ZipFile.OpenRead(archivePath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string entryPath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            string candidate = Path.GetFullPath(Path.Combine(stagingDirectory, entryPath));
            if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Runtime component archive contains a path outside of the staging directory.");

            if (entry.Name.Length == 0 || !required.Contains(entry.Name))
                continue;

            if (!extracted.Add(entry.Name))
                throw new InvalidOperationException($"Runtime component archive contains a duplicate file: {entry.Name}");

            string target = Path.Combine(stagingDirectory, entry.Name);
            RuntimeComponentFileSystem.DeleteIfExists(target);
            using Stream input = entry.Open();
            using FileStream output = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }

        foreach (string file in required)
        {
            if (!extracted.Contains(file))
                throw new InvalidOperationException($"Required extracted file not found: {file}");
        }
    }

    static void ValidateComponents(string directory, IReadOnlyList<RuntimeComponentDefinition> definitions)
    {
        var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RuntimeComponentDefinition definition in definitions)
        {
            string path = Path.Combine(directory, definition.FileName);
            ComponentValidationResult validation = RuntimeComponentValidator.Validate(definition.FileName, path);
            if (!validation.IsValid)
                throw new InvalidOperationException($"Runtime component validation failed for {definition.FileName}: {validation.DiagnosticMessage}");

            Log.Debug($"Runtime component validation succeeded. file='{definition.FileName}', architecture=x64, version='{validation.Version ?? "<unknown>"}'");

            if (!string.IsNullOrWhiteSpace(validation.Version))
                versions.Add(validation.Version);
        }

        if (definitions.Count > 1 && versions.Count > 1)
            throw new InvalidOperationException("FFmpeg bundle executables have inconsistent version metadata.");
    }

    static async Task SaveMetadataAsync(
        string stagingDirectory,
        RuntimeComponentDefinition definition,
        DownloadedRuntimeAsset download,
        IReadOnlyList<RuntimeComponentDefinition> definitions,
        string? executableVersion,
        CancellationToken cancellationToken)
    {
        var digests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fingerprints = new Dictionary<string, RuntimeComponentFileFingerprint>(StringComparer.OrdinalIgnoreCase);
        foreach (RuntimeComponentDefinition item in definitions)
        {
            string path = Path.Combine(stagingDirectory, item.FileName);
            (string digest, RuntimeComponentFileFingerprint fingerprint) =
                RuntimeComponentFileSystem.GetFileDigestAndFingerprint(path);
            digests[item.FileName] = digest;
            fingerprints[item.FileName] = fingerprint;
        }

        var metadata = new RuntimeComponentMetadata
        {
            Component = definition.Kind == RuntimeComponentDownloadKind.GitHubZip ? "ffmpeg-bundle" : definition.FileName,
            Version = download.AssetName,
            ReleaseTag = download.ReleaseTag,
            ExecutableVersion = executableVersion,
            Digest = download.Digest,
            SourceUrl = download.SourceUrl,
            LastCheckedUtc = DateTimeOffset.UtcNow,
            FileSize = download.FileSize,
            Architecture = "x64",
            FileDigests = digests,
            FileFingerprints = fingerprints
        };
        await RuntimeComponentMetadataStore.SaveAsync(
            Path.Combine(stagingDirectory, GetMetadataFileName(definition)), metadata, cancellationToken).ConfigureAwait(false);
    }

    static void ValidateDigest(string fileName, string localDigest, string remoteDigest)
    {
        if (!string.Equals(localDigest, remoteDigest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"SHA-256 digest mismatch for {fileName}.");

        Log.Debug($"Runtime component checksum validated. file='{fileName}', sha256='{localDigest[..12]}'");
    }
}
