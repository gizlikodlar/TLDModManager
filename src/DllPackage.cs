using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader.Utils;
using Mono.Cecil;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        private static bool IsZipPath(string path) =>
            path?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true;

        private static void RequireStagingSpace(string path, long bytes)
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path)));
            if (drive.AvailableFreeSpace < bytes)
                throw new IOException($"Not enough disk space to stage the package ({bytes:N0} bytes required).");
        }
        internal static string Root => Path.Combine(MelonEnvironment.UserDataDirectory, "TldModManager");
        private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(30) };

        static DllPackage() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("TldModManager/" +
            typeof(DllPackage).Assembly.GetName().Version.ToString(3));

        private static readonly SemaphoreSlim MetadataGate = new(1);
        private static readonly Dictionary<string, (DateTimeOffset Checked, DateTimeOffset Expires, string Body, JsonElement Json)>
            Metadata = new(StringComparer.Ordinal);
        internal sealed class MetadataStatistics
        {
            internal int Requests, CacheHits, CooldownSkips;
            internal TimeSpan HttpTime;
            internal readonly Dictionary<string, MetadataVisit> Visits = new(StringComparer.Ordinal);
        }
        internal readonly record struct MetadataVisit(DateTimeOffset Attempt, DateTimeOffset Success, Exception Failure);
        internal static readonly AsyncLocal<MetadataStatistics> CurrentMetadataStatistics = new();
        internal static readonly AsyncLocal<bool> CachedMetadataOnly = new();
        internal sealed class ReleaseMetadataUnavailable : IOException { }
        private sealed class GitHubQuota
        {
            internal readonly long Generation;
            internal readonly int? Remaining, Limit, Used;
            internal readonly DateTimeOffset? Reset, WaitUntil;

            internal GitHubQuota(long generation, int? remaining, int? limit, int? used, DateTimeOffset? reset, DateTimeOffset? waitUntil) =>
                (Generation, Remaining, Limit, Used, Reset, WaitUntil) = (generation, remaining, limit, used, reset, waitUntil);
        }
        private static readonly Lazy<DateTimeOffset> StartupQuotaWait = new(ReadPersistedRateLimit);
        private static volatile GitHubQuota anonymousQuota = new(0, null, null, null, null, null);
        private static volatile GitHubQuota accountQuota = new(-1, null, null, null, null, null);

        private static GitHubQuota RequestQuota(bool signedIn, long generation) =>
            !signedIn ? anonymousQuota : accountQuota.Generation == generation ? accountQuota : null;

        internal static (int? Remaining, int? Limit, DateTimeOffset? Reset, DateTimeOffset? WaitUntil, int? Used) QuotaSnapshot()
        {
            bool signedIn = GitHubSession.Login != null;
            var snapshot = RequestQuota(signedIn, GitHubSession.Generation);
            var now = DateTimeOffset.UtcNow;
            bool fresh = snapshot?.Reset > now;
            var wait = snapshot?.WaitUntil ?? (signedIn ? default : StartupQuotaWait.Value);
            return (fresh ? snapshot.Remaining : null, snapshot?.Limit, fresh ? snapshot.Reset : null,
                wait > now ? wait : null, fresh ? snapshot.Used : null);
        }

        private static readonly SemaphoreSlim AccountQuotaGate = new(1);
        private static long quotaProbeGeneration = -1;
        private static DateTimeOffset quotaProbeRetryAt;

        internal static async Task<int?> RefreshAccountQuota(CancellationToken token)
        {
            if (!await AccountQuotaGate.WaitAsync(0, token).ConfigureAwait(false)) return null;
            try
            {
                var session = await GitHubSession.ForRequest(token).ConfigureAwait(false);
                bool signedIn = session.Access != null;
                var now = DateTimeOffset.UtcNow;
                var snapshot = RequestQuota(signedIn, session.Generation);
                if (session.Generation != GitHubSession.Generation ||
                    (GitHubSession.Login != null && !signedIn) ||
                    (snapshot?.Remaining != null && snapshot.Reset > now) ||
                    RequestWait(signedIn, session.Generation) > now ||
                    (quotaProbeGeneration == session.Generation && quotaProbeRetryAt > now)) return null;
                quotaProbeGeneration = session.Generation;
                quotaProbeRetryAt = now.AddMinutes(1);
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/rate_limit");
                if (signedIn)
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", session.Access);
                using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
                if (signedIn && (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                    !GitHubSession.ObserveScopes(session, response)))
                {
                    GitHubSession.Invalidate(session);
                    return (int)response.StatusCode;
                }
                var retry = RateLimitReset(response, DateTimeOffset.UtcNow);
                if (retry > quotaProbeRetryAt) quotaProbeRetryAt = retry.Value;
                ObserveQuota(response, session.Generation, signedIn, retry);
                return (int)response.StatusCode;
            }
            finally { AccountQuotaGate.Release(); }
        }

        private static string QuotaValue(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out var values))
                foreach (string value in values) return value;
            return null;
        }

        private static int? QuotaHeader(HttpResponseMessage response, string name) =>
            int.TryParse(QuotaValue(response, name), out int number) && number >= 0 ? number : null;

        internal static void ObserveAccountQuota(long generation, HttpResponseMessage response) =>
            ObserveQuota(response, generation, true, RateLimitReset(response, DateTimeOffset.UtcNow));

        private static void ObserveQuota(HttpResponseMessage response, long epoch, bool signedIn, DateTimeOffset? waitUntil)
        {
            string resource = QuotaValue(response, "X-RateLimit-Resource");
            DateTimeOffset? reset = null;
            if (long.TryParse(QuotaValue(response, "X-RateLimit-Reset"), out long seconds) && seconds >= 0 && seconds <= 253402300799)
                reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
            GitHubSession.IfCurrent(epoch, () =>
            {
                var previous = RequestQuota(signedIn, epoch);
                bool core = resource == null || resource == "core";
                var next = new GitHubQuota(epoch,
                    (core ? QuotaHeader(response, "X-RateLimit-Remaining") : null) ?? previous?.Remaining,
                    (core ? QuotaHeader(response, "X-RateLimit-Limit") : null) ?? previous?.Limit,
                    (core ? QuotaHeader(response, "X-RateLimit-Used") : null) ?? previous?.Used,
                    (core ? reset : null) ?? previous?.Reset, waitUntil ?? previous?.WaitUntil);
                if (signedIn) accountQuota = next;
                else
                {
                    anonymousQuota = next;
                    if (waitUntil.HasValue) PersistRateLimit(waitUntil.Value);
                }
            });
        }

        private static DateTimeOffset? RequestWait(bool signedIn, long generation) =>
            RequestQuota(signedIn, generation)?.WaitUntil ?? (signedIn ? null : StartupQuotaWait.Value);
        private static string RateLimitFile => Path.Combine(Root, "github-rate-limit.txt");

        internal sealed class GitHubRateLimitException : HttpRequestException
        {
            internal GitHubRateLimitException(DateTimeOffset retryAt) :
                base($"GitHub rate limit reached. Try again after {retryAt.ToLocalTime():g} (local time).") { }
        }

        private static async Task<JsonElement> GetReleaseMetadata(string url, CancellationToken token)
        {
            await MetadataGate.WaitAsync(token).ConfigureAwait(false);
            var stats = CurrentMetadataStatistics.Value;
            DateTimeOffset attempt = default;
            try
            {
                if (stats != null && stats.Visits.TryGetValue(url, out var earlier) && earlier.Failure != null)
                    throw earlier.Failure;
                var now = DateTimeOffset.UtcNow;
                if (!Metadata.TryGetValue(url, out var cached)) cached = ReadSavedMetadata(url, now);
                if (cached.Expires > now)
                {
                    if (stats != null)
                    {
                        stats.CacheHits++;
                        stats.Visits.TryAdd(url, new MetadataVisit(default, cached.Checked, null));
                    }
                    if (cached.Body == null) throw MissingRelease();
                    return cached.Json;
                }
                if (CachedMetadataOnly.Value) throw new ReleaseMetadataUnavailable();
                var address = new Uri(url);
                var session = GitHubSession.TrustedRest(address) ? await GitHubSession.ForRequest(token).ConfigureAwait(false)
                    : new GitHubSession.RequestSession(GitHubSession.Generation, null);
                using var request = GitHubSession.ReleaseRequest(address, session);
                bool signedIn = request.Headers.Authorization != null;
                if (RequestWait(signedIn, session.Generation) is DateTimeOffset wait && wait > now)
                {
                    if (stats != null) stats.CooldownSkips++;
                    throw new GitHubRateLimitException(wait);
                }
                if (stats != null) stats.Requests++;
                attempt = now;
                long started = Stopwatch.GetTimestamp();
                HttpResponseMessage response;
                try
                {
                    response = await Http.SendAsync(request, token).ConfigureAwait(false);
                    if (signedIn && (response.StatusCode == System.Net.HttpStatusCode.Unauthorized ||
                        !GitHubSession.ObserveScopes(session, response)))
                    {
                        response.Dispose();
                        session = GitHubSession.Invalidate(session);
                        signedIn = false;
                        if (RequestWait(false, session.Generation) is DateTimeOffset anonymousWait && anonymousWait > now)
                            throw new GitHubRateLimitException(anonymousWait);
                        if (stats != null) stats.Requests++;
                        response = await Http.GetAsync(address, token).ConfigureAwait(false);
                    }
                    if (IsRedirect(response) && !RateLimitReset(response, DateTimeOffset.UtcNow).HasValue)
                    {
                        using var first = response;
                        if (signedIn) ObserveQuota(first, session.Generation, true, null);
                        var target = ValidateMetadataRedirect(address, first.Headers.Location);
                        if (stats != null) stats.Requests++;
                        response = await Http.GetAsync(target, token).ConfigureAwait(false);
                        signedIn = false;
                    }
                }
                finally
                {
                    if (stats != null)
                        stats.HttpTime += TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - started) / (double)Stopwatch.Frequency);
                }
                using var ownedResponse = response;
                var retryAt = RateLimitReset(response, DateTimeOffset.UtcNow);
                if (GitHubSession.TrustedRest(response.RequestMessage?.RequestUri))
                    ObserveQuota(response, session.Generation, signedIn, retryAt);
                if (!response.IsSuccessStatusCode && retryAt.HasValue) throw new GitHubRateLimitException(retryAt.Value);
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound &&
                    url.EndsWith("/releases/latest", StringComparison.Ordinal))
                {
                    var checkedAt = RememberMetadata(url, null, default);
                    if (stats != null) stats.Visits[url] = new MetadataVisit(attempt, checkedAt, null);
                    throw MissingRelease();
                }
                response.EnsureSuccessStatusCode();
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                JsonElement json = cached.Json;
                if (!string.Equals(body, cached.Body, StringComparison.Ordinal))
                {
                    using var document = JsonDocument.Parse(body);
                    json = document.RootElement.Clone();
                }
                var success = RememberMetadata(url, body, json);
                RememberSavedMetadata(url, body, success);
                if (stats != null) stats.Visits[url] = new MetadataVisit(attempt, success, null);
                return json;
            }
            catch (Exception error) when (stats != null && !token.IsCancellationRequested && error is not ReleaseMetadataUnavailable &&
                !(error is HttpRequestException missing && missing.StatusCode == System.Net.HttpStatusCode.NotFound &&
                    url.EndsWith("/releases/latest", StringComparison.Ordinal)))
            {
                if (attempt != default) stats.Visits[url] = new MetadataVisit(attempt, default, error);
                else stats.Visits.TryAdd(url, new MetadataVisit(default, default, error));
                throw;
            }
            finally { MetadataGate.Release(); }
        }

        private static HttpRequestException MissingRelease() =>
            new("No latest stable GitHub release was found.", null, System.Net.HttpStatusCode.NotFound);

        private static DateTimeOffset RememberMetadata(string url, string body, JsonElement json)
        {
            var now = DateTimeOffset.UtcNow;
            StoreMetadata(url, body, json, now);
            return now;
        }

        private static (DateTimeOffset Checked, DateTimeOffset Expires, string Body, JsonElement Json)
            StoreMetadata(string url, string body, JsonElement json, DateTimeOffset checkedAt)
        {
            if (Metadata.Count == 0) metadataCharacters = 0;
            int size = body?.Length ?? 0;
            if (size > MetadataCharacterBudget)
                return (checkedAt, checkedAt, body, json);
            if (Metadata.Remove(url, out var previous)) metadataCharacters -= previous.Body?.Length ?? 0;
            while (Metadata.Count >= MetadataCapacity || metadataCharacters + size > MetadataCharacterBudget)
            {
                string oldest = null;
                var expiry = DateTimeOffset.MaxValue;
                foreach (var entry in Metadata)
                    if (entry.Value.Expires < expiry)
                    {
                        oldest = entry.Key;
                        expiry = entry.Value.Expires;
                    }
                metadataCharacters -= Metadata[oldest].Body?.Length ?? 0;
                Metadata.Remove(oldest);
            }
            metadataCharacters += size;
            return Metadata[url] = (checkedAt, checkedAt.AddSeconds(body == null ? 20 : 300), body, json);
        }

        private static DateTimeOffset ReadPersistedRateLimit()
        {
            try
            {
                return DateTimeOffset.TryParse(File.ReadAllText(RateLimitFile), out var retryAt) && retryAt > DateTimeOffset.UtcNow
                    ? retryAt : default;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return default;
            }
        }

        private static void PersistRateLimit(DateTimeOffset retryAt)
        {
            try
            {
                Directory.CreateDirectory(Root);
                File.WriteAllText(RateLimitFile, retryAt.ToString("O"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Rate-limit persistence is best-effort; in-memory throttling still applies this session.
            }
        }

        private static DateTimeOffset? RateLimitReset(HttpResponseMessage response, DateTimeOffset now)
        {
            bool denied = (int)response.StatusCode is 403 or 429;
            bool exhausted = false;
            if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining))
                foreach (string value in remaining)
                    if (value == "0") exhausted = true;
            DateTimeOffset? reset = null;
            if (exhausted && response.Headers.TryGetValues("X-RateLimit-Reset", out var resets))
                foreach (string value in resets)
                    if (long.TryParse(value, out long seconds) && seconds >= 0 && seconds <= 253402300799)
                        reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
            if (denied && response.Headers.RetryAfter is { } retry)
            {
                var specified = retry.Date ?? now.Add(retry.Delta ?? TimeSpan.Zero);
                if (!reset.HasValue || specified > reset.Value) reset = specified;
            }
            if (reset > now) return reset;
            return (denied && (exhausted || (int)response.StatusCode == 429 || reset.HasValue)) ? now.AddMinutes(1) : null;
        }

        internal readonly record struct CatalogReleaseIds(long Repository, long Release, long Asset)
        {
            internal bool Complete => Repository > 0 && Release > 0 && Asset > 0;
        }

        internal readonly record struct Asset(string Version, string Digest, Uri Url, long Size, string Backup, bool CatalogCompatible = false, bool CatalogBlocked = false, bool Prerelease = false, bool MatchesInstalled = false, string ArchiveBackup = null, bool HasCompanionAssets = false, bool MissingPublishedChecksum = false, string TestedLoader = null)
        {
            internal bool HasPayload => Digest != null || (MissingPublishedChecksum && Url != null);
            internal bool GitHubPrerelease { get; init; } = false;
            internal bool SharedRepository { get; init; } = false;
            internal string VariantNotes { get; init; } = null;
            internal string HashSource { get; init; } = null;
            internal CatalogReleaseIds ReleaseIds { get; init; } = default;
            internal ReleaseCompanion? Companion { get; init; } = null;
            internal string PackageDigest => Companion?.PackageDigest ?? Digest;
        }

        internal static string Target(ModRow row, bool enabled) =>
            Path.Combine(enabled ? (row.ManagedPlugin ? MelonEnvironment.PluginsDirectory : MelonEnvironment.ModsDirectory) :
                Path.Combine(Root, "Disabled", row.ManagedPlugin ? "Plugins" : "Mods"), row.File);

        internal static bool IsPluginLocation(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string folder = Path.GetDirectoryName(path);
            return string.Equals(folder, MelonEnvironment.PluginsDirectory, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(folder, Path.Combine(Root, "Disabled", "Plugins"), StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Supports(ModRow row) =>
            SupportsStandaloneLocation(row) && !HasFlatOwnership(row) && !row.HasGeneratedComponents &&
            !row.HasUnverifiedGeneratedComponents;

        internal static bool SupportsStandaloneLocation(ModRow row) =>
            row.Path != null && row.File != null && row.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            (row.State is ModState.Enabled or ModState.Disabled or ModState.FailedToLoad) &&
            string.Equals(Path.GetFullPath(row.Path), Target(row, row.State != ModState.Disabled), StringComparison.OrdinalIgnoreCase);
        internal static string Digest(string path)
        {
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create(); return Convert.ToHexString(sha.ComputeHash(stream));
        }

        internal static async Task<List<Asset>> History(string repo, string fileName, CancellationToken token, string tagPrefix = "", bool prereleases = false, string exactTag = null, bool exactLatest = false, string catalogAliasVersion = null, string archiveVersion = null, Action<string> rejectedAsset = null, bool checkCompanionAssets = true, Action<Asset, string> rejectedCandidate = null, bool reviewMissingChecksum = false, string exactPrereleaseVersion = null, string exactPublishedVersion = null)
        {
            const int releasePageSize = 50;
            var assets = new List<Asset>();
            var dllNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool rejectedStable = false;
            string endpoint = exactTag != null ? "/tags/" + Uri.EscapeDataString(exactTag) :
                exactLatest ? "/latest" : $"?per_page={releasePageSize}";
            string root = $"https://api.github.com/repos/{repo.ToLowerInvariant()}/releases";
            var document = await GetReleaseMetadata(root + endpoint, token).ConfigureAwait(false);
            if (document.ValueKind == JsonValueKind.Array)
            {
                foreach (var release in document.EnumerateArray()) AddAssets(release);
                // A short first page already contains every release the caller can see.
                // A full page can omit an older stable release selected by /latest.
                if (document.GetArrayLength() >= releasePageSize &&
                    !assets.Exists(asset => !asset.Prerelease) && !(rejectedCandidate != null && rejectedStable))
                {
                    try
                    {
                        AddAssets(await GetReleaseMetadata(root + "/latest", token).ConfigureAwait(false));
                    }
                    catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound) { }
                }
            }
            else AddAssets(document);
            if (dllNames.Count > 1)
                for (int i = 0; i < assets.Count; i++) assets[i] = assets[i] with { SharedRepository = true };
            return assets;

            void AddAssets(JsonElement release)
            {
                bool githubPreview = release.GetProperty("prerelease").GetBoolean();
                string tag = release.GetProperty("tag_name").GetString();
                bool preview = githubPreview || PrereleaseLabel(tag) ||
                    release.TryGetProperty("name", out var title) && title.ValueKind == JsonValueKind.String &&
                    PrereleaseLabel(title.GetString());
                if (release.GetProperty("draft").GetBoolean() || (!prereleases && preview)) return;
                var releaseAssets = release.GetProperty("assets");
                foreach (var item in releaseAssets.EnumerateArray())
                {
                    string name = item.GetProperty("name").GetString();
                    if (name?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true) dllNames.Add(name);
                }
                if (exactTag != null && !string.Equals(tag, exactTag, StringComparison.Ordinal)) return;
                if (exactPrereleaseVersion != null && (!githubPreview || exactTag == null)) return;
                string version = exactPrereleaseVersion ?? (exactTag != null && !IsLatestAlias(exactTag) ? exactPublishedVersion : null) ??
                    ReleaseVersion(tag, tagPrefix);
                if (version == null && exactTag != null && IsLatestAlias(exactTag))
                    version = catalogAliasVersion;
                if (version == null) return;
                preview |= ModVersion.Parse(version)?.IsPrerelease == true;
                if (preview && !prereleases) return;
                string body = release.TryGetProperty("body", out var releaseBody) && releaseBody.ValueKind == JsonValueKind.String
                    ? releaseBody.GetString() : null;
                foreach (var asset in releaseAssets.EnumerateArray())
                {
                    string expectedName = archiveVersion == null ? fileName : fileName.Replace(archiveVersion, version, StringComparison.Ordinal);
                    string actualName = asset.GetProperty("name").GetString();
                    if (actualName != fileName && actualName != expectedName) continue;
                    bool assetPreview = preview || PrereleaseLabel(actualName);
                    if (assetPreview && !prereleases) continue;
                    bool hasCompanion = checkCompanionAssets && actualName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                        !(repo.Equals("gizlikodlar/TLDModManager", StringComparison.OrdinalIgnoreCase) &&
                        actualName.Equals("TldModManager.dll", StringComparison.OrdinalIgnoreCase)) &&
                        NeedsReleaseMembership(actualName, releaseAssets, body);
                    if (IsComponentPath(actualName))
                    {
                        bool ambiguous = HasReleaseManifest(body);
                        foreach (var other in releaseAssets.EnumerateArray())
                            if (other.GetProperty("name").GetString() != actualName && !IsReleaseDocumentation(other))
                                ambiguous = true;
                        if (ambiguous)
                        {
                            rejectedAsset?.Invoke("The ModComponent release contains additional package files or variants.");
                            continue;
                        }
                    }
                    string hash = asset.TryGetProperty("digest", out var hashNode) ? hashNode.GetString() : null;
                    long size = asset.GetProperty("size").GetInt64();
                    var url = new Uri($"https://github.com/{repo}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(actualName)}");
                    string failure = null;
                    long sizeLimit = MaxAssetBytes(actualName);
                    if (size <= 0) failure = "Invalid package size.";
                    else if (size > sizeLimit) failure = $"Package exceeds the supported file size limit ({size:N0} bytes; maximum {sizeLimit:N0} bytes).";
                    else if (string.IsNullOrWhiteSpace(hash))
                    {
                        if (reviewMissingChecksum && !repo.Equals("gizlikodlar/TLDModManager", StringComparison.OrdinalIgnoreCase))
                        {
                            assets.Add(new Asset(version, null, url, size, null, Prerelease: assetPreview,
                                HasCompanionAssets: hasCompanion, MissingPublishedChecksum: true) { GitHubPrerelease = githubPreview });
                            continue;
                        }
                        failure = "SHA-256 checksum unavailable.";
                    }
                    else if (!hash.StartsWith("sha256:", StringComparison.Ordinal) || hash.Length != 71)
                        failure = "Invalid SHA-256 checksum format.";
                    else
                    {
                        try { Convert.FromHexString(hash.Substring(7)); }
                        catch (FormatException) { failure = "Invalid SHA-256 checksum format."; }
                    }
                    if (failure != null)
                    {
                        rejectedStable |= !assetPreview;
                        rejectedAsset?.Invoke($"{actualName} ({tag}): {failure}");
                        rejectedCandidate?.Invoke(new Asset(version, null, url, size, null, Prerelease: preview), failure);
                        continue;
                    }
                    string digest = hash.Substring(7).ToUpperInvariant();
                    var companion = hasCompanion ? FindReleaseCompanion(repo, tag, actualName, digest, releaseAssets, body) : null;
                    assets.Add(new Asset(version, digest, url, size, null, Prerelease: assetPreview, HasCompanionAssets: hasCompanion)
                        { GitHubPrerelease = githubPreview, Companion = companion,
                            ReleaseIds = new(0, Id(release), Id(asset)),
                            VariantNotes = IsPackageArchive(actualName) && body?.Length <= VariantInstructionsLimit ? body : null });
                }
            }

            static long Id(JsonElement item) => item.TryGetProperty("id", out var field) &&
                field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out long id) ? id : 0;
        }

        internal static async Task<List<string>> AssetNames(string repository, string prefix, bool prereleases, CancellationToken token)
        {
            var document = await GetReleaseMetadata(
                $"https://api.github.com/repos/{repository.ToLowerInvariant()}/releases?per_page=50", token).ConfigureAwait(false);
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var release in document.EnumerateArray())
            {
                if (release.GetProperty("draft").GetBoolean() ||
                    (!prereleases && release.GetProperty("prerelease").GetBoolean()) ||
                    (ReleaseVersion(release.GetProperty("tag_name").GetString(), prefix) == null &&
                     !(string.IsNullOrEmpty(prefix) && IsLatestAlias(release.GetProperty("tag_name").GetString())))) continue;
                foreach (var item in release.GetProperty("assets").EnumerateArray())
                {
                    var name = item.GetProperty("name").GetString();
                    if (name != null && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) names.Add(name);
                }
            }
            return new List<string>(names);
        }

        internal static string ConnectionAssetExtension(ModRow row)
        {
            if (row.Path == null || row.File == null || row.State == ModState.PendingRestart) return null;
            if (HasFlatOwnership(row)) return row.Content?.ArchiveAsset != null ? Path.GetExtension(row.Content.ArchiveAsset) :
                row.ContentOnly ? ".modcomponent" : ReadInstalledFlat(row)?.SplitRelease == true ? ".dll" :
                IsPackageArchive(ReleaseChecks.Options(row).Asset) ? Path.GetExtension(ReleaseChecks.Options(row).Asset) : ".zip";
            if (OwnedArchive(row) != null) return ".zip";
            if (SupportsStandaloneLocation(row)) return ".dll";
            if (row.ContentOnly && row.File.EndsWith(".modcomponent", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFullPath(row.Path), Target(row, row.State != ModState.Disabled), StringComparison.OrdinalIgnoreCase))
                return ".modcomponent";
            return null;
        }

        internal static async Task<Dictionary<string, string>> ConnectionAssets(ModRow row, string repository,
            string prefix, bool prereleases, CancellationToken token)
        {
            var document = await GetReleaseMetadata(
                $"https://api.github.com/repos/{repository.ToLowerInvariant()}/releases?per_page=50", token).ConfigureAwait(false);
            string extension = ConnectionAssetExtension(row) ?? throw new IOException("This installation has no verifiable publisher asset.");
            var candidates = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var release in document.EnumerateArray())
            {
                if (release.GetProperty("draft").GetBoolean() ||
                    (!prereleases && release.GetProperty("prerelease").GetBoolean())) continue;
                string tag = release.GetProperty("tag_name").GetString();
                string releasePrefix = prefix;
                if (prefix.Length == 0 && ReleaseVersion(tag, prefix) == null)
                {
                    for (int i = 1; i < tag.Length; i++)
                    {
                        if (char.IsLetterOrDigit(tag[i - 1]) || ReleaseVersion(tag, tag.Substring(0, i)) == null) continue;
                        releasePrefix = tag.Substring(0, i);
                        break;
                    }
                }
                string version = ReleaseVersion(tag, releasePrefix);
                if (version == null || (!prereleases && ModVersion.Parse(version)?.IsPrerelease == true)) continue;
                foreach (var asset in release.GetProperty("assets").EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString();
                    if (name?.EndsWith(extension, StringComparison.OrdinalIgnoreCase) != true ||
                        (!prereleases && (PrereleaseLabel(tag) || PrereleaseLabel(name) ||
                            release.TryGetProperty("name", out var title) && title.ValueKind == JsonValueKind.String &&
                            PrereleaseLabel(title.GetString()))) ||
                        name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                        asset.GetProperty("size").GetInt64() is <= 0 ||
                        !IsSupportedAssetSize(name, asset.GetProperty("size").GetInt64()) ||
                        !asset.TryGetProperty("digest", out var digest) || digest.ValueKind != JsonValueKind.String ||
                        !ValidPublishedDigest(digest.GetString())) continue;
                    if (!candidates.TryGetValue(name, out var prefixes)) candidates[name] = prefixes = new();
                    prefixes.Add(releasePrefix);
                }
            }
            var choices = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var candidate in candidates)
                choices[candidate.Key] = candidate.Value.Contains(prefix) ? prefix :
                    candidate.Value.Count == 1 ? new List<string>(candidate.Value)[0] : null;
            return choices;
        }

        private static bool ValidPublishedDigest(string digest)
        {
            if (digest?.Length != 71 || !digest.StartsWith("sha256:", StringComparison.Ordinal)) return false;
            foreach (char character in digest.AsSpan(7))
                if (!Uri.IsHexDigit(character)) return false;
            return true;
        }

        internal static async Task<string> ReadVerifiedComponentVersion(ModRow row, Asset asset, CancellationToken token)
        {
            string path = await Stage(null, asset, (_, _) => { }, () => { }, token).ConfigureAwait(false);
            try
            {
                string version = ReadModVersion(path);
                if (ModVersion.Parse(version) == null) throw new IOException("The release DLL version is not supported.");
                VerifyCandidateIdentity(row, path, version, null, false);
                VerifyPublisher(row.Path, path);
                return version;
            }
            finally { File.Delete(path); }
        }
        internal readonly record struct ReleaseSuggestion(string Prefix, List<string> Assets, string Asset);

        internal static async Task<ReleaseSuggestion> SuggestRelease(ModRow row, string repository, string tag, CancellationToken token)
        {
            var release = await GetReleaseMetadata(
                $"https://api.github.com/repos/{repository.ToLowerInvariant()}/releases/tags/{Uri.EscapeDataString(tag)}", token).ConfigureAwait(false);
            if (release.GetProperty("draft").GetBoolean()) throw new IOException("This release is a draft.");
            var files = new List<string>();
            string exact = null, verified = null;
            string extension = ConnectionAssetExtension(row) ?? throw new IOException("This installation has no verifiable publisher asset.");
            string localHash = extension is ".zip" or ".rar" or ".7z"
                ? (OwnedArchive(row) ?? ReadInstalledFlat(row))?.ArchiveHash
                : Digest(row.Path);
            foreach (var item in release.GetProperty("assets").EnumerateArray())
            {
                var name = item.GetProperty("name").GetString();
                if (name == null || !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) continue;
                files.Add(name);
                if (string.Equals(row.File, name, StringComparison.OrdinalIgnoreCase)) exact = name;
                if (item.TryGetProperty("digest", out var hash) &&
                    string.Equals(hash.GetString(), "sha256:" + localHash, StringComparison.OrdinalIgnoreCase))
                    verified = name;
            }
            string prefix = "";
            for (int i = 0; i < tag.Length; i++)
                if ((i == 0 || !char.IsLetterOrDigit(tag[i - 1])) && ReleaseVersion(tag, tag.Substring(0, i)) != null)
                {
                    prefix = tag.Substring(0, i);
                    break;
                }
            return new ReleaseSuggestion(prefix, files, verified ?? exact);
        }

        internal static bool IsLatestAlias(string tag) =>
            string.Equals(tag, "latest", StringComparison.OrdinalIgnoreCase);

        private static readonly System.Text.RegularExpressions.Regex PreviewLabel = new(
            @"(?<![a-z0-9])(?:alpha|beta|pre[- ]?release|preview|nightly|experimental|rc)(?=$|[^a-z])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        internal static bool PrereleaseLabel(string label) => label != null && PreviewLabel.IsMatch(label);

        internal static bool IsStableReleaseTag(string tag) =>
            ModVersion.Parse(tag) is ModVersion version && !version.IsPrerelease;

        internal static bool HasCatalogPreviewTag(ReleaseChecks.Entry entry) =>
            entry.Custom ? entry.Beta && entry.Tag != null : ModVersion.Parse(entry.Tag)?.IsPrerelease == true;

        internal static async Task<Asset> CatalogPreviewRelease(ReleaseChecks.Entry entry, CancellationToken token)
        {
            var expected = ModVersion.Parse(entry.Version);
            var tagVersion = ModVersion.Parse(entry.Tag);
            string core = !entry.Custom && HasCatalogPreviewTag(entry) ? entry.Tag.Split('-')[0] : null;
            bool validTrack = entry.Custom
                ? entry.Beta && Guid.TryParse(entry.UnifiedId, out _) && entry.GitHubDigest != null &&
                    System.Text.RegularExpressions.Regex.IsMatch(entry.GitHubDigest, @"\A[0-9A-Fa-f]{64}\z")
                : tagVersion?.IsPrerelease == true &&
                    (expected?.IsPrerelease == true ? expected == tagVersion : expected == ModVersion.Parse(core));
            if (!validTrack || expected == null ||
                entry.RequiresMultipleFiles || entry.HasCatalogError || entry.CatalogError != null ||
                string.IsNullOrWhiteSpace(entry.Author) || string.IsNullOrWhiteSpace(entry.File) ||
                entry.File != Path.GetFileName(entry.File) ||
                !(entry.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || IsPackageArchive(entry.File)) ||
                ReleaseChecks.Repository("https://github.com/" + entry.Repository) == null)
                throw new IOException("No verified catalog pre-release mapping for the requested mod version.");
            var assets = await History(entry.Repository, entry.File, token, prereleases: true, exactTag: entry.Tag,
                checkCompanionAssets: true, exactPrereleaseVersion: entry.Custom ? entry.Version : null).ConfigureAwait(false);
            if (assets.Count != 1 || !assets[0].GitHubPrerelease || assets[0].Digest == null || assets[0].HasCompanionAssets ||
                (entry.Custom && !string.Equals(assets[0].Digest, entry.GitHubDigest, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("The exact catalog pre-release is unavailable or cannot be verified.");
            return assets[0] with { Version = entry.Version };
        }

        internal static bool HasSeparateCatalogVersion(ReleaseChecks.Entry entry) =>
            IsStableReleaseTag(entry.Tag) && IsStableReleaseTag(entry.Version) &&
            ModVersion.Parse(entry.Tag) != ModVersion.Parse(entry.Version);

        internal static bool CanUseCatalogComponentRelease(ReleaseChecks.Entry entry) =>
            HasSeparateCatalogVersion(entry) && !entry.Custom && !entry.Beta && entry.SingleDll &&
            !entry.RequiresMultipleFiles && !entry.HasCatalogError && entry.CatalogError == null &&
            !string.IsNullOrWhiteSpace(entry.Author) && entry.File?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true &&
            entry.File == Path.GetFileName(entry.File) &&
            ReleaseChecks.Repository("https://github.com/" + entry.Repository) != null;

        internal static async Task<Asset> CatalogComponentRelease(ReleaseChecks.Entry entry, CancellationToken token)
        {
            if (!CanUseCatalogComponentRelease(entry)) throw new IOException("No verified component release mapping.");
            var assets = await History(entry.Repository, entry.File, token, exactTag: entry.Tag,
                checkCompanionAssets: true).ConfigureAwait(false);
            if (assets.Count != 1 || assets[0].Prerelease || assets[0].Digest == null || assets[0].HasCompanionAssets)
                throw new IOException("The exact catalog release asset is unavailable or cannot be verified.");
            // The URL continues to identify the publisher's tag and asset. Only the expected
            // MelonInfo version comes from the catalog's explicit mapping for this component.
            return assets[0] with { Version = entry.Version };
        }

        internal static string ReleasePrefix(ReleaseChecks.Entry entry, ModVersion version)
        {
            string tag = entry.Tag;
            if (tag == null || version == null || IsLatestAlias(tag)) return "";
            var verifiedTag = ReleaseChecks.HasUnifiedPackagePlan(entry) && ModVersion.Parse(entry.Version) == version
                ? entry.VerifiedTagVersion : null;
            for (int i = 0; i < tag.Length; i++)
                if ((i == 0 || !char.IsLetterOrDigit(tag[i - 1])) &&
                    ModVersion.Parse(ReleaseVersion(tag, tag.Substring(0, i))) is ModVersion tagged &&
                    (tagged == version || tagged == verifiedTag))
                    return tag.Substring(0, i);
            string author = string.IsNullOrWhiteSpace(entry.Author) ? "" : $" by {entry.Author}";
            string asset = string.IsNullOrWhiteSpace(entry.File) ? "" : $" Asset: {entry.File}.";
            var error = new IOException($"Release version mismatch for {entry.Name}{author} ({entry.Repository}). " +
                $"The community catalog lists '{entry.Version}', but the GitHub tag is '{tag}'.{asset}");
            error.Data["Release version"] = false;
            throw error;
        }

        internal static async Task<(string File, string Path)> ExtractSingleDll(string archive, CancellationToken token)
        {
            using var zip = OpenVerifiedZip(archive);
            System.IO.Compression.ZipArchiveEntry dll = null;
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.FullName != entry.Name || (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                    throw new IOException("The ZIP has paths or links that the single-DLL installer cannot safely manage.");
                if (!entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || dll != null)
                    throw new IOException("The ZIP must contain exactly one DLL and no additional files.");
                dll = entry;
            }
            if (dll == null || !IsSupportedAssetSize(dll.Name, dll.Length))
                throw new IOException("The ZIP does not contain a supported DLL.");
            InstallTarget(dll.Name);
            string path = archive + ".dll.stage";
            RequireStagingSpace(path, dll.Length);
            bool created = false;
            try
            {
                using var input = dll.Open();
                using var output = File.Open(path, FileMode.CreateNew);
                created = true;
                var buffer = new byte[8192];
                long total = 0;
                uint crc = uint.MaxValue;
                int count;
                while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token)) != 0)
                {
                    total += count;
                    if (total > dll.Length) throw new IOException("The ZIP expands beyond its declared size.");
                    crc = UpdateZipCrc(crc, buffer, count);
                    await output.WriteAsync(buffer, 0, count, token);
                }
                if (total != dll.Length) throw new IOException("The DLL in the ZIP is incomplete.");
                if (~crc != dll.Crc32) throw new IOException("The DLL in the ZIP failed its CRC-32 integrity check.");
                return (dll.Name, path);
            }
            catch
            {
                if (created) File.Delete(path);
                throw;
            }
        }

        private static string ReleaseVersion(string tag, string prefix)
        {
            if (tag == null || !tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string version = tag.Substring(prefix.Length).TrimStart('v', 'V');
            return ModVersion.Parse(version) != null ? version : null;
        }

        internal static Asset ManualAsset(string path)
        {
            if (!File.Exists(path) || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose an existing DLL file.");
            long size = new FileInfo(path).Length;
            if (!IsSupportedAssetSize(path, size)) throw new IOException("DLL size is outside the supported range.");
            return new Asset(ReadModVersion(path), Digest(path), null, size, path);
        }

        internal static string DependencyAssemblyVersion(string path, string name)
        {
            using var assembly = ReadPackageAssembly(path);
            return ReadDependencyMetadata(assembly).Required.TryGetValue(name, out var version) ? version?.ToString() : null;
        }

        internal static void AddDeclaredModDetails(Exception error, string path)
        {
            try
            {
                long size = new FileInfo(path).Length;
                if (size < 1 || size > MaxDllBytes) return;
                using var assembly = ReadPackageAssembly(path);
                foreach (var attribute in assembly.CustomAttributes)
                {
                    if (attribute.AttributeType.FullName != "MelonLoader.MelonInfoAttribute" ||
                        attribute.AttributeType.Scope.Name != "MelonLoader" || attribute.ConstructorArguments.Count < 4)
                        continue;
                    Add("Declared mod name", attribute.ConstructorArguments[1].Value);
                    Add("Declared mod version", attribute.ConstructorArguments[2].Value);
                    Add("Declared developer", attribute.ConstructorArguments[3].Value);
                    break;
                }
            }
            catch (Exception metadataError) when (metadataError is IOException or UnauthorizedAccessException or
                BadImageFormatException or AssemblyResolutionException or InvalidOperationException or ArgumentException) { }

            void Add(string key, object value)
            {
                if (value is string text && !string.IsNullOrWhiteSpace(text) && text.Length <= 240 &&
                    text.IndexOfAny(new[] { '\r', '\n', '\t' }) < 0) error.Data[key] = text;
            }
        }

        internal static string ReadModVersion(string path) => ReadDeclaredModVersion(path, requireSemanticVersion: true);

        private static string ReadDeclaredModVersion(string path, bool requireSemanticVersion)
        {
            using var assembly = ReadPackageAssembly(path);
            foreach (var attribute in assembly.CustomAttributes)
                if (attribute.AttributeType.FullName == "MelonLoader.MelonInfoAttribute" &&
                    attribute.ConstructorArguments.Count >= 3 &&
                    attribute.ConstructorArguments[2].Value is string version &&
                    (!requireSemanticVersion || ModVersion.Parse(version) != null))
                    return version;
            throw new IOException("The selected DLL has no supported MelonInfo version.");
        }

        internal static string PickDll(bool includeZip = false, CancellationToken cancellation = default, bool zipOnly = false)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            string filter = zipOnly ? "Mod archives (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z" :
                includeZip ? "Mod packages (*.dll;*.zip;*.rar;*.7z)|*.dll;*.zip;*.rar;*.7z" : "Mod DLL (*.dll)|*.dll";
            string title = zipOnly ? "Choose a complete mod ZIP" : includeZip ? "Choose a mod file" : "Choose a mod DLL";
            string command = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; Add-Type -AssemblyName System.Windows.Forms; " +
                "$dialog = New-Object Windows.Forms.OpenFileDialog; $dialog.Title = '" + title + "'; $dialog.AutoUpgradeEnabled = $false; " +
                " $dialog.Filter = '" + filter + "'; $dialog.RestoreDirectory = $true; " +
                "try { $folder = (New-Object -ComObject Shell.Application).NameSpace('shell:Downloads'); if ($folder -and [IO.Directory]::Exists($folder.Self.Path)) { $dialog.InitialDirectory = $folder.Self.Path } } catch {} " +
                "$owner = New-Object Windows.Forms.Form; $owner.TopMost = $true; " +
                "try { if ($dialog.ShowDialog($owner) -eq 'OK') { [Console]::WriteLine($dialog.FileName) } } " +
                "finally { $dialog.Dispose(); $owner.Dispose() }";
            foreach (string arg in new[] { "-NoProfile", "-STA", "-Command", command }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("Could not open the DLL picker.");
            using var registration = cancellation.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
            });
            string selected = process.StandardOutput.ReadToEnd().TrimEnd('\r', '\n');
            process.WaitForExit();
            cancellation.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new IOException("The Windows DLL picker failed.");
            return selected;
        }

        internal static List<Asset> Backups(ModRow row)
        {
            var assets = new List<Asset>();
            var folder = Path.Combine(Root, "Backups");
            if (!Directory.Exists(folder)) return assets;
            foreach (var path in Directory.EnumerateFiles(folder, row.File + ".*.bak"))
            {
                var metadata = Path.GetFileName(path).Substring(row.File.Length + 1).Split('_');
                if (metadata.Length != 3 || !System.Text.RegularExpressions.Regex.IsMatch(metadata[0], @"\A[0-9A-Za-z][0-9A-Za-z.+-]{0,63}\z") ||
                    !System.Text.RegularExpressions.Regex.IsMatch(metadata[1], @"\A[0-9a-fA-F]{64}\z")) continue;
                assets.Add(new Asset(metadata[0], metadata[1], null, new FileInfo(path).Length, path));
            }
            return assets;
        }

        internal static Task<string> Stage(ModRow row, Asset asset, Action<long, long> progress, Action verifying, CancellationToken token, List<ModRow> inventory = null, bool reviewMissingChecksum = false)
        {
            string originalName = asset.Url == null ? asset.Backup : Uri.UnescapeDataString(asset.Url.Segments[^1]);
            long sizeLimit = row != null || asset.Backup != null &&
                string.Equals(Path.GetExtension(originalName), ".bak", StringComparison.OrdinalIgnoreCase) ? MaxDllBytes :
                MaxAssetBytes(originalName);
            return StageAsset(row, asset, progress, verifying, token, inventory, reviewMissingChecksum,
                sizeLimit, TimeSpan.FromSeconds(60 + Math.Clamp(asset.Size, 0, sizeLimit) / (1024 * 1024)));
        }

        private static async Task<string> StageAsset(ModRow row, Asset asset, Action<long, long> progress, Action verifying,
            CancellationToken token, List<ModRow> inventory, bool reviewMissingChecksum, long sizeLimit, TimeSpan timeLimit)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (asset.Size < 1 || asset.Size > sizeLimit)
                throw new IOException($"Package size is outside the supported range (maximum {sizeLimit:N0} bytes).");
            timeout.CancelAfter(timeLimit);
            token = timeout.Token;
            var folder = Path.Combine(Root, "Staging");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".stage");
            try
            {
                token.ThrowIfCancellationRequested();
                RequireStagingSpace(path, asset.Size);
                if (asset.Backup != null)
                {
                    using var input = File.OpenRead(asset.Backup);
                    if (input.Length != asset.Size) throw new IOException("Local package size changed.");
                    using var output = File.Open(path, FileMode.CreateNew);
                    await CopyPackage(input, output, asset.Size, null, token).ConfigureAwait(false);
                }
                else
                {
                    progress(0, asset.Size);
                    Uri url = asset.Url;
                    using var initial = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    Uri destination = IsRedirect(initial) ? initial.Headers.Location : null;
                    using var moved = IsGitHubRename(url, destination)
                        ? await Http.GetAsync(destination, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false)
                        : null;
                    var source = moved ?? initial;
                    using var cdn = IsRedirect(source)
                        ? await Http.GetAsync(ValidateRedirect(source.Headers.Location), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false)
                        : null;
                    var response = cdn ?? source;
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength is long length && length != asset.Size)
                        throw new IOException("Release file length does not match the published size.");
                    using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    using var output = File.Open(path, FileMode.CreateNew);
                    await CopyPackage(input, output, asset.Size, progress, token).ConfigureAwait(false);
                }
                verifying();
                token.ThrowIfCancellationRequested();
                if (asset.MissingPublishedChecksum && reviewMissingChecksum && row == null && asset.Backup == null && asset.Url != null)
                {
                    if (asset.Digest != null) throw new IOException("Invalid checksum review state.");
                }
                else if (asset.Digest == null || await PackageDigest(path, token).ConfigureAwait(false) != asset.Digest)
                    throw new IOException("SHA-256 checksum mismatch.");
                if (row != null) VerifyCandidateIdentity(row, path, asset.Version, inventory, asset.Backup != null);
                return path;
            }
            catch
            {
                File.Delete(path);
                throw;
            }
        }

        private static async Task CopyPackage(Stream input, Stream output, long size, Action<long, long> progress,
            CancellationToken token)
        {
            var buffer = new byte[64 * 1024];
            long received = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) > 0)
            {
                received += count;
                if (received > size) throw new IOException("Package exceeds its expected size.");
                await output.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                progress?.Invoke(received, size);
            }
            if (received != size) throw new IOException("Package transfer ended early.");
        }

        private static async Task<string> PackageDigest(string path, CancellationToken token)
        {
            using var stream = File.OpenRead(path);
            using var hash = SHA256.Create();
            return Convert.ToHexString(await hash.ComputeHashAsync(stream, token).ConfigureAwait(false));
        }

        internal const string WrongMod = "The selected DLL belongs to a different mod. No files have been modified. Use Add Mod to install a different mod.";
        internal static void VerifyIdentity(ModRow row, string path, string version, List<ModRow> recoveryInventory = null) =>
            VerifyCandidateIdentity(row, path, version, recoveryInventory, false);

        internal static void VerifyTransfer(ModRow row, string path, string version, List<ModRow> inventory, bool localLegacy,
            ReleaseChecks.Entry? verifiedCatalog = null) =>
            VerifyCandidateIdentity(row, path, version, inventory, localLegacy, verifiedCatalog);

        private static bool SameCandidateVersion(string actual, string expected, bool localLegacy)
        {
            var version = ModVersion.Parse(expected);
            return version != null ? ModVersion.Parse(actual) == version :
                localLegacy && !string.IsNullOrWhiteSpace(expected) && string.Equals(actual, expected, StringComparison.Ordinal);
        }

        internal static void VerifyReleaseChannel(string declaredVersion, string releaseVersion, bool prerelease)
        {
            if (!prerelease && ModVersion.Parse(declaredVersion)?.IsPrerelease == true)
                throw new IOException($"GitHub lists v{releaseVersion} as stable. The DLL declares prerelease v{declaredVersion}.");
        }

        private static void VerifyCandidateIdentity(ModRow row, string path, string version,
            List<ModRow> recoveryInventory, bool localLegacy, ReleaseChecks.Entry? verifiedCatalog = null)
        {
            using var assembly = ReadPackageAssembly(path);
            using var baseline = ReadPackageAssembly(row.Path);
            if (assembly.Name.Name != baseline.Name.Name || !MatchesMelonName(assembly, row.Name)) throw new IOException(WrongMod);
            foreach (var attribute in assembly.CustomAttributes)
                if (attribute.AttributeType.FullName == "MelonLoader.MelonInfoAttribute" && attribute.ConstructorArguments.Count >= 3 &&
                    attribute.ConstructorArguments[1].Value as string == row.Name &&
                    SameCandidateVersion(attribute.ConstructorArguments[2].Value as string, version, localLegacy || path == row.Path))
                {
                    if (recoveryInventory != null)
                    {
                        var remaining = recoveryInventory.FindAll(item => item != row &&
                            !string.Equals(item.Path, row.Path, StringComparison.OrdinalIgnoreCase));
                        InspectInstallCore(path, version, remaining, false, localLegacy, verifiedCatalog: verifiedCatalog,
                            plugin: row.ManagedPlugin);
                    }
                    else if (row.ManagedPlugin && (attribute.ConstructorArguments[0].Value is not TypeReference entry ||
                        !IsModEntry(entry.Resolve(), plugin: true)))
                        throw new IOException("The DLL does not declare a MelonPlugin entry point.");
                    return;
                }
            throw new IOException("The DLL identity or version does not match the requested package.");
        }

        internal static async Task VerifyPublisherCandidate(ModRow row, Asset asset, CancellationToken token)
        {
            string path = await Stage(row, asset, (_, _) => { }, () => { }, token).ConfigureAwait(false);
            try { VerifyPublisher(row.Path, path); }
            finally { File.Delete(path); }
        }

        internal static void VerifyPublisher(string installedPath, string candidatePath)
        {
            using var installed = ReadPackageAssembly(installedPath);
            using var candidate = ReadPackageAssembly(candidatePath);
            string author = ReadMelonAuthor(installed);
            if (string.IsNullOrWhiteSpace(author) || !string.Equals(author, ReadMelonAuthor(candidate), StringComparison.Ordinal))
                throw new IOException("The release DLL publisher does not match the installed mod.");
        }

        internal static void VerifyCatalogPublisher(string candidatePath, ReleaseChecks.Entry publisher)
        {
            using var candidate = ReadPackageAssembly(candidatePath);
            if (!string.Equals(candidate.Name.Name, publisher.InspectedAssetAssembly, StringComparison.OrdinalIgnoreCase) ||
                !MatchesMelonName(candidate, publisher.IdentityAliases?[0] ?? publisher.Name) ||
                !ManagerMod.MatchesCatalogAuthor(publisher.Author, ReadMelonAuthor(candidate)))
                throw new IOException("The release DLL does not match the verified catalog publisher and mod identity.");
        }

        private static string ReadMelonAuthor(AssemblyDefinition assembly)
        {
            foreach (var attribute in assembly.CustomAttributes)
                if (attribute.AttributeType.FullName == "MelonLoader.MelonInfoAttribute" &&
                    attribute.ConstructorArguments.Count >= 4)
                    return attribute.ConstructorArguments[3].Value as string;
            return null;
        }

        private static bool MatchesMelonName(AssemblyDefinition assembly, string name)
        {
            foreach (var attribute in assembly.CustomAttributes)
                if (attribute.AttributeType.FullName == "MelonLoader.MelonInfoAttribute" &&
                    attribute.ConstructorArguments.Count >= 3 && attribute.ConstructorArguments[1].Value as string == name)
                    return true;
            return false;
        }

        private static HashSet<string> StringAttributes(AssemblyDefinition assembly, string attributeName)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var attribute in assembly.CustomAttributes)
                if (attribute.AttributeType.Name == attributeName)
                    foreach (var argument in attribute.ConstructorArguments)
                        if (argument.Value is CustomAttributeArgument[] items)
                            foreach (var item in items)
                                if (item.Value is string name) names.Add(name);
            return names;
        }

        private static HashSet<string> Required(AssemblyDefinition assembly) =>
            new(ReadDependencyMetadata(assembly).Required.Keys, StringComparer.OrdinalIgnoreCase);

        internal static DependencyGraph ReadDependencies(List<ModRow> rows) => ReadDependencies(rows, new());

        internal static DependencyGraph ReadDependencies(List<ModRow> rows, List<ReleaseChecks.Entry> catalog,
            Func<ModRow, DependencyRequirement, ModRow> selectedProvider = null) =>
            BuildDependencyGraph(rows, catalog, selectedProvider);

        private static DependencyGraph BuildDependencyGraph(List<ModRow> rows, List<ReleaseChecks.Entry> catalog,
            Func<ModRow, DependencyRequirement, ModRow> selectedProvider = null,
            Action<ModRow, DependencyRequirement, ModRow, string> observe = null,
            CancellationToken token = default)
        {
            var graph = new DependencyGraph();
            var names = new Dictionary<string, List<ModRow>>(StringComparer.OrdinalIgnoreCase);
            var requirements = new Dictionary<ModRow, HashSet<DependencyRequirement>>();
            var resolvedProviders = new Dictionary<DependencyRequirement, List<ModRow>>();
            var runtime = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string mods = Path.TrimEndingDirectorySeparator(MelonEnvironment.ModsDirectory) + Path.DirectorySeparatorChar;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location) &&
                    !assembly.Location.StartsWith(mods, StringComparison.OrdinalIgnoreCase) &&
                    !Inventory.IsPluginPath(assembly.Location))
                    runtime.Add(assembly.GetName().Name);
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                graph.Add(row);
                if (string.IsNullOrEmpty(row.Path)) continue;
                var required = new HashSet<DependencyRequirement>();
                requirements[row] = required;
                try { required.UnionWith(InstalledComponentRequirements(row)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    // An unreadable content member must not hide the DLL's required dependencies.
                    graph.MarkMissing(row, "Unreadable content dependency metadata");
                }
                try
                {
                    if (row.ContentOnly)
                    {
                        foreach (string name in row.Content?.Dependencies ?? Array.Empty<string>())
                            if (!System.Linq.Enumerable.Any(required, item => item.MatchesContentName(name))) required.Add(new(name));
                        continue;
                    }
                    var metadata = row.Dependencies ?? Inventory.ReadDependencyMetadata(row.Path);
                    if (metadata == null)
                    {
                        graph.MarkMissing(row, "Unreadable dependency metadata");
                        continue;
                    }
                    foreach (var dependency in ReleaseChecks.RequiredDependencies(catalog, row, metadata))
                        if (dependency.Value != null || !System.Linq.Enumerable.Any(required, item => item.MatchesContentName(dependency.Key)))
                            required.Add(new(dependency.Key, dependency.Value));
                    if (row.ManagedSplitRelease) required.Add(new(SplitContentLoader));
                    foreach (var name in new[] { metadata.Name, row.Name, Path.GetFileNameWithoutExtension(row.File) })
                    {
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        if (!names.TryGetValue(name, out var matches)) names[name] = matches = new List<ModRow>();
                        if (!matches.Contains(row)) matches.Add(row);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or
                    AssemblyResolutionException or InvalidOperationException)
                {
                    graph.MarkMissing(row, "Unreadable dependency metadata");
                }
            }

            foreach (var entry in requirements)
                foreach (var requirement in entry.Value)
                {
                    token.ThrowIfCancellationRequested();
                    string name = requirement.Name;
                    var selected = selectedProvider?.Invoke(entry.Key, requirement);
                    List<ModRow> matches = null;
                    try
                    {
                        if (selected != null) matches = new() { selected };
                        else if (!resolvedProviders.TryGetValue(requirement, out matches))
                        {
                            if (requirement.ContentMember || requirement.AssemblyVersion == null)
                                matches = ReleaseChecks.ResolveDependencyProviders(catalog, rows, requirement);
                            else if (names.TryGetValue(name, out matches))
                                matches = matches.FindAll(row => string.Equals((row.Dependencies ?? Inventory.ReadDependencyMetadata(row.Path))?.Name,
                                    name, StringComparison.OrdinalIgnoreCase));
                            resolvedProviders[requirement] = matches;
                        }
                    }
                    catch (IOException)
                    {
                        string state = requirement.ContentMember ? "Ownership conflict" : "Ambiguous provider";
                        graph.MarkMissing(entry.Key, name + " (" + state.ToLowerInvariant() + ")");
                        observe?.Invoke(entry.Key, requirement, null, state);
                        continue;
                    }
                    if (matches?.Count > 0)
                    {
                        if (matches.Count > 1)
                        {
                            var active = matches.FindAll(row => row.State != ModState.Disabled);
                            if (active.Count > 0) matches = active;
                        }
                        if (matches.Count == 1)
                        {
                            if (matches[0] != entry.Key)
                            {
                                graph.Require(entry.Key, matches[0]);
                                observe?.Invoke(entry.Key, requirement, matches[0], null);
                                if (Inventory.IsPluginPath(matches[0].Path) && matches[0].State == ModState.FailedToLoad)
                                    graph.MarkMissing(entry.Key, name);
                            }
                        }
                        else
                        {
                            graph.MarkMissing(entry.Key, name + " (ambiguous)");
                            observe?.Invoke(entry.Key, requirement, null, "Ambiguous provider");
                        }
                    }
                    else if (requirement.ContentMember || !runtime.Contains(name) && !HasRuntimeAssembly(name))
                    {
                        graph.MarkMissing(entry.Key, name);
                        observe?.Invoke(entry.Key, requirement, null, MissingDependency);
                    }
                }
            return graph;
        }

        private static bool HasRuntimeAssembly(string name) =>
            name == Path.GetFileName(name) && (File.Exists(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), name + ".dll")) ||
            File.Exists(Path.Combine(MelonEnvironment.GameRootDirectory, "MelonLoader", "Il2CppAssemblies", name + ".dll")) ||
            File.Exists(Path.Combine(MelonEnvironment.GameRootDirectory, "MelonLoader", "net6", name + ".dll")));

        internal static bool CanDisable(ModRow row, List<ModRow> rows)
        {
            if (row.State == ModState.Disabled || row.ContentOnly) return true;
            using var target = ReadPackageAssembly(row.Path);
            foreach (var other in rows)
            {
                if (other == row || other.Path == row.Path || other.Path == null || other.ContentOnly || other.State != ModState.Enabled) continue;
                using var assembly = ReadPackageAssembly(other.Path);
                if (Required(assembly).Contains(target.Name.Name)) return false;
            }
            return true;
        }

        internal static bool CanEnable(ModRow row, List<ModRow> rows)
        {
            if (row.ContentOnly)
            {
                var package = ReadInstalledFlat(row);
                if (package?.Content == null) return false;
                VerifyContentDependencies(package, rows, owner: row);
                return true;
            }
            using var target = ReadPackageAssembly(row.Path);
            var required = Required(target);
            if (row.ManagedSplitRelease) required.Add(SplitContentLoader);
            var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var other in rows)
            {
                if (other == row || other.Path == null || other.ContentOnly) continue;
                using var assembly = ReadPackageAssembly(other.Path);
                if (other.State == ModState.Enabled) enabled.Add(assembly.Name.Name);
                else disabled.Add(assembly.Name.Name);
            }
            foreach (var name in required)
                if (disabled.Contains(name) && !enabled.Contains(name)) return false;
            foreach (var name in StringAttributes(target, "MelonAdditionalDependenciesAttribute"))
                if (required.Contains(name) && !enabled.Contains(name)) return false;
            return true;
        }

        private static bool IsRedirect(HttpResponseMessage response) =>
            (int)response.StatusCode is 301 or 302 or 303 or 307 or 308;

        private static bool IsTrustedRedirectHost(Uri destination, string host) =>
            destination != null && destination.IsAbsoluteUri && destination.Scheme == "https" &&
            destination.IsDefaultPort && destination.UserInfo.Length == 0 && destination.IdnHost == host &&
            destination.Fragment.Length == 0;

        internal static Uri ValidateMetadataRedirect(Uri original, Uri destination)
        {
            if (IsTrustedRedirectHost(destination, "api.github.com") &&
                destination.Query == original.Query &&
                System.Text.RegularExpressions.Regex.Match(original.AbsolutePath,
                    "^/repos/[^/]+/[^/]+(/releases(?:/.*)?)$") is { Success: true } source &&
                System.Text.RegularExpressions.Regex.Match(destination.AbsolutePath,
                    "^/(?:repositories/[0-9]+|repos/[^/]+/[^/]+)(/releases(?:/.*)?)$") is { Success: true } target &&
                source.Groups[1].Value == target.Groups[1].Value)
                return destination;
            throw new IOException("Unexpected GitHub release metadata redirect.");
        }

        internal static bool IsGitHubRename(Uri original, Uri destination) =>
            IsTrustedRedirectHost(destination, "github.com") &&
            destination.Query == original.Query &&
            System.Text.RegularExpressions.Regex.Match(original.AbsolutePath,
                "^/[^/]+/[^/]+(/releases/download/[^/]+/[^/]+)$") is { Success: true } source &&
            System.Text.RegularExpressions.Regex.Match(destination.AbsolutePath,
                "^/[^/]+/[^/]+(/releases/download/[^/]+/[^/]+)$") is { Success: true } target &&
            source.Groups[1].Value == target.Groups[1].Value;

        private static Uri ValidateRedirect(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != "https" || !uri.IsDefaultPort ||
                uri.UserInfo.Length != 0 || uri.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new IOException("Unexpected GitHub release download location.");
            return uri;
        }

        internal static object CreateOperation(ModRow row, bool current, bool target, string path, string hash, bool? positionAfterSwitch = null) =>
            CreateFileOperation(row, current, target, path, hash, positionAfterSwitch);

        internal static object CreateFileOperation(ModRow row, bool current, bool target, string path, string hash,
            bool? positionAfterSwitch, ReleaseChecks.SourceOptions? verifiedSource = null, string expectedOriginal = null)
        {
            var package = OwnedArchive(row);
            if (package != null)
            {
                if (path != null || current == target) throw new IOException("Invalid managed package activation.");
                VerifyIdentity(row, row.Path, row.Version);
                string destinationRoot = target ? MelonEnvironment.ModsDirectory : Path.Combine(Root, "Disabled", "Mods");
                string digest = Digest(row.Path);
                return new { Source = Path.GetDirectoryName(row.Path), Destination = Path.Combine(destinationRoot, package.Folder),
                    Original = digest, row.Version, Package = package, OriginalManifest = DescribeInstalled(row, row.Path, digest, package) };
            }
            if (HasFlatOwnership(row) || row.HasGeneratedComponents || row.HasUnverifiedGeneratedComponents) throw new IOException("This multi-file package requires a package-wide operation.");
            if (IsPluginLocation(row.Path) && !row.ManagedPlugin)
                throw new IOException("This plugin is managed outside Mod Manager.");
            string installed = Target(row, current);
            string source = Target(row, positionAfterSwitch ?? current);
            string destination = Target(row, target);
            VerifyIdentity(row, installed, row.Version);
            string original = Digest(installed);
            if (row.ManagedPlugin && !HasPluginHistory(row.File, original))
                throw new IOException("The installed plugin's ownership could not be verified.");
            if (row.ManagedPlugin && path != null)
                verifiedSource ??= ReleaseChecks.Options(row) with { PublishedTag = null };
            if (expectedOriginal != null && original != expectedOriginal)
                throw new IOException("The installed DLL changed after the catalog update was verified.");
            ManagedPackageManifest? manifest = path == null || row.File.Equals("TldModManager.dll", StringComparison.OrdinalIgnoreCase)
                ? null : DescribeReplacement(row, original, path, hash, ReadDeclaredModVersion(path, requireSemanticVersion: false),
                    publishedTag: verifiedSource?.PublishedTag, source: verifiedSource?.PackageSource);
            return new { Source = source, Destination = destination, Original = original, row.Version, Staged = path, Hash = hash,
                Manifest = manifest, OriginalManifest = DescribeInstalled(row, installed, original, null),
                Repository = verifiedSource?.Repository, ReleaseAsset = verifiedSource?.Asset, TagPrefix = verifiedSource?.TagPrefix,
                Prereleases = verifiedSource?.Prereleases, AliasTag = verifiedSource?.AliasTag, PublishedTag = verifiedSource?.PublishedTag };
        }

        internal enum TargetGameStatus { Match, NotDeclared, Mismatch }

        internal readonly record struct PackageIdentity(string Name, string Author, string Version, string Assembly, string[] RequiredMods, string[] RuntimeWarnings = null, TargetGameStatus TargetGame = TargetGameStatus.Match)
        {
            internal bool Plugin { get; init; } = false;
        }

        internal sealed class MissingModDependencies : IOException
        {
            internal string[] Names { get; }

            internal MissingModDependencies(string[] names)
                : base("Required mods are missing or disabled: " + string.Join(", ", names) +
                    ". Use Repair Dependencies or follow the publisher's manual installation instructions.")
            {
                Names = names;
                Data["Dependencies"] = false;
            }
        }

        private static bool HasCatalogTargetEvidence(ReleaseChecks.Entry? verifiedCatalog, PackageIdentity identity,
            AssemblyDefinition assembly, AssemblyEnvironment environment)
        {
            if (verifiedCatalog is not ReleaseChecks.Entry entry || entry.Custom || entry.Plugin ||
                !entry.MatchesCatalogName(identity.Name) ||
                !ManagerMod.MatchesCatalogAuthor(entry.Author, identity.Author)) return false;

            foreach (var reference in assembly.MainModule.AssemblyReferences)
                if (reference.Name == "Assembly-CSharp" && environment.Satisfies(reference, out _))
                    foreach (var type in assembly.MainModule.GetTypeReferences())
                        if (type.Scope is AssemblyNameReference scope && scope.FullName == reference.FullName)
                            return true;
            return false;
        }

        internal static PackageIdentity InspectInstall(string path, string version, List<ModRow> inventory, bool planning = false) =>
            InspectInstallCore(path, version, inventory, planning, false);

        internal static PackageIdentity InspectInstallForReview(string path, string version, List<ModRow> inventory, bool planning,
            ReleaseChecks.Entry? verifiedCatalog = null, bool reviewVersionMismatch = false) =>
            InspectInstallCore(path, version, inventory, planning, false, reviewRuntime: true, verifiedCatalog: verifiedCatalog, reviewVersionMismatch: reviewVersionMismatch);

        internal static PackageIdentity InspectPluginForReview(string path, string version, List<ModRow> inventory, bool planning) =>
            InspectInstallCore(path, version, inventory, planning, false, reviewRuntime: true, plugin: true);

        internal static PackageIdentity InspectCatalogInstall(string path, string version, List<ModRow> inventory,
            bool planning, ReleaseChecks.Entry? verifiedCatalog) =>
            InspectInstallCore(path, version, inventory, planning, false, reviewRuntime: true,
                verifiedCatalog: verifiedCatalog, reviewVersionMismatch: verifiedCatalog.HasValue, detectPlugin: true);

        private static PackageIdentity InspectInstallCore(string path, string version, List<ModRow> inventory,
            bool planning, bool localLegacy, bool reviewRuntime = false, ReleaseChecks.Entry? verifiedCatalog = null,
            bool reviewVersionMismatch = false, bool plugin = false, bool detectPlugin = false)
        {
            using var assembly = ReadPackageAssembly(path);
            if (detectPlugin)
            {
                plugin = DeclaresPlugin(assembly);
                if (plugin)
                {
                    verifiedCatalog = null;
                    reviewVersionMismatch = false;
                }
            }
            if (plugin)
            {
                string name = assembly.Name.Name;
                string game = MelonEnvironment.GameRootDirectory;
                if (!SafeArchiveSegment(name) || name.Equals("TldModManager", StringComparison.OrdinalIgnoreCase) ||
                    File.Exists(Path.Combine(game, name + ".dll")) ||
                    File.Exists(Path.Combine(game, "MelonLoader", "net6", name + ".dll")) ||
                    File.Exists(Path.Combine(game, "MelonLoader", "Il2CppAssemblies", name + ".dll")) ||
                    File.Exists(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), name + ".dll")))
                    throw new IOException("The plugin assembly conflicts with a protected game or loader component.");
            }
            var environment = new AssemblyEnvironment(inventory);

            var modDependencies = StringAttributes(assembly, "MelonAdditionalDependenciesAttribute");
            var incompatible = StringAttributes(assembly, "MelonIncompatibleAssembliesAttribute");
            var required = Required(assembly);
            modDependencies.IntersectWith(required);
            var runtimeWarnings = new Dictionary<string, string>();
            var checkedLoaderRevisions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var reference in assembly.MainModule.AssemblyReferences)
                if (RuntimeAssemblyReview.TryCheckLoaderRevision(assembly, reference, out bool compatible, out var installed))
                {
                    if (!compatible)
                    {
                        var error = new IOException($"The DLL's referenced MelonLoader APIs could not be verified. " +
                            $"Referenced assembly: {reference.Version}. Installed assembly: {installed}.");
                        error.Data["MelonLoader requirements"] = false;
                        throw error;
                    }
                    checkedLoaderRevisions.Add(reference.FullName);
                }
            if (reviewRuntime)
                foreach (var reference in assembly.MainModule.AssemblyReferences)
                    if (required.Contains(reference.Name) && !SatisfiesReference(reference, out _) &&
                        RuntimeAssemblyReview.Check(assembly, reference) is string warning)
                        runtimeWarnings[reference.FullName] = warning;
            if (planning)
                foreach (var reference in assembly.MainModule.AssemblyReferences)
                    if (required.Contains(reference.Name) && !runtimeWarnings.ContainsKey(reference.FullName) &&
                        !SatisfiesReference(reference, out string available))
                    {
                        if (string.Equals(reference.Name, "MelonLoader", StringComparison.OrdinalIgnoreCase) ||
                            HasRuntimeAssembly(reference.Name))
                            throw AssemblyRequirement(reference, available);
                        modDependencies.Add(reference.Name);
                    }
            foreach (var row in inventory)
            {
                if (row.Path == null || row.ContentOnly) continue;
                using var existing = ReadPackageAssembly(row.Path);
                if (existing.Name.Name.Equals(assembly.Name.Name, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("This assembly is already installed. Use Manual Update.");
                if (row.State == ModState.Enabled && (incompatible.Contains(existing.Name.Name) ||
                    StringAttributes(existing, "MelonIncompatibleAssembliesAttribute").Contains(assembly.Name.Name)))
                    throw new IOException("The DLL conflicts with enabled mod: " + row.Name);
                if (required.Contains(existing.Name.Name)) modDependencies.Add(existing.Name.Name);
            }
            var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in inventory)
                if (row.State == ModState.Enabled && row.Path != null && !row.ContentOnly)
                {
                    using var existing = ReadPackageAssembly(row.Path);
                    enabled.Add(existing.Name.Name);

                }
            if (!planning)
            {
                var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string dependency in modDependencies)
                    if (!enabled.Contains(dependency)) missing.Add(dependency);
                foreach (var reference in assembly.MainModule.AssemblyReferences)
                    if (required.Contains(reference.Name) && !SatisfiesReference(reference, out string found) &&
                        string.IsNullOrEmpty(found) && !HasRuntimeAssembly(reference.Name))
                        missing.Add(reference.Name);
                if (missing.Count != 0)
                {
                    var names = new List<string>(missing);
                    names.Sort(StringComparer.OrdinalIgnoreCase);
                    throw new MissingModDependencies(names.ToArray());
                }
            }
            foreach (var reference in assembly.MainModule.AssemblyReferences)
                if (required.Contains(reference.Name) && !runtimeWarnings.ContainsKey(reference.FullName) &&
                    !(planning && modDependencies.Contains(reference.Name)) &&
                    !SatisfiesReference(reference, out string found))
                    throw AssemblyRequirement(reference, found);

            PackageIdentity identity = default;
            bool gameMatched = false;
            var detectedGames = new List<string>();
            foreach (var attribute in assembly.CustomAttributes)
            {
                if (attribute.AttributeType.Scope.Name != "MelonLoader") continue;
                var arguments = attribute.ConstructorArguments;
                switch (attribute.AttributeType.Name)
                {
                    case "MelonInfoAttribute" when arguments.Count >= 4:
                        if (arguments[0].Value is not TypeReference entry || !IsModEntry(entry.Resolve(), plugin))
                            throw new IOException(plugin ? "The DLL must declare a MelonPlugin entry point." :
                                "The DLL must declare a MelonMod entry point.");
                        identity = new PackageIdentity(arguments[1].Value as string, arguments[3].Value as string,
                            arguments[2].Value as string, assembly.Name.Name, new List<string>(modDependencies).ToArray())
                            { Plugin = plugin };
                        break;
                    case "MelonGameAttribute" when arguments.Count >= 2:
                        string developer = arguments[0].Value as string, gameName = arguments[1].Value as string;
                        detectedGames.Add(string.IsNullOrWhiteSpace(developer) || string.IsNullOrWhiteSpace(gameName)
                            ? "Incomplete MelonGame declaration" : $"{developer} / {gameName}");
                        gameMatched |= developer == "Hinterland" && gameName == "TheLongDark";
                        break;
                    case "MelonGameAttribute":
                        detectedGames.Add("Invalid MelonGame declaration");
                        break;
                    case "MelonGameVersionAttribute" when arguments.Count == 1:
                        if (!(arguments[0].Value is string gameVersion) || ReleaseChecks.Parse(gameVersion) == null ||
                            ReleaseChecks.Parse(gameVersion) != ReleaseChecks.Parse(ReleaseChecks.GameVersion))
                            throw new IOException("The DLL declares a different game version.");
                        break;
                    case "VerifyLoaderVersionAttribute":
                        VerifyLoaderRequirement(arguments);
                        break;
                    case "MelonPlatformAttribute" when arguments.Count == 1 && arguments[0].Value is CustomAttributeArgument[] platforms:
                        int expected = Environment.Is64BitProcess
                            ? (int)MelonLoader.MelonPlatformAttribute.CompatiblePlatforms.WINDOWS_X64
                            : (int)MelonLoader.MelonPlatformAttribute.CompatiblePlatforms.WINDOWS_X86;
                        if (!Array.Exists(platforms, platform => Convert.ToInt32(platform.Value) == expected || Convert.ToInt32(platform.Value) == 0))
                            throw new IOException("The DLL does not support this Windows platform.");
                        break;
                    case "MelonPlatformDomainAttribute" when arguments.Count == 1:
                        var domain = (MelonLoader.MelonPlatformDomainAttribute.CompatibleDomains)Convert.ToInt32(arguments[0].Value);
                        if (domain != MelonLoader.MelonPlatformDomainAttribute.CompatibleDomains.IL2CPP &&
                            domain != MelonLoader.MelonPlatformDomainAttribute.CompatibleDomains.UNIVERSAL)
                            throw new IOException("The DLL does not support IL2CPP.");
                        break;
                    case "VerifyLoaderBuildAttribute":
                    case "MelonPlatformAttribute":
                    case "MelonPlatformDomainAttribute":
                        throw new IOException("The DLL declares a runtime restriction this installer cannot verify.");
                }
            }
            var targetGame = gameMatched ? TargetGameStatus.Match :
                detectedGames.Count == 0 ? TargetGameStatus.NotDeclared : TargetGameStatus.Mismatch;
            if (targetGame == TargetGameStatus.Mismatch)
                throw IdentityError("Target game mismatch. The DLL does not declare Hinterland / TheLongDark as a supported target.", dllVersionFailed: false);
            if (targetGame == TargetGameStatus.NotDeclared &&
                !HasCatalogTargetEvidence(verifiedCatalog, identity, assembly, environment))
                throw IdentityError("The DLL does not declare a target game and the verified source and assembly references do not establish The Long Dark as its target.", dllVersionFailed: false);
            if (string.IsNullOrWhiteSpace(identity.Name))
                throw new IOException("The DLL does not declare a mod name in MelonInfo.");
            if ((version == null ? ModVersion.Parse(identity.Version) == null : !SameCandidateVersion(identity.Version, version, localLegacy)) &&
                !(reviewVersionMismatch && ModVersion.Parse(identity.Version) != null))
                throw IdentityError($"DLL version mismatch. The package declares {identity.Version ?? "an unknown version"}; expected {version ?? "a supported version"}.", dllVersionFailed: true);
            foreach (var row in inventory)
                if (row.State != ModState.PendingRestart && row.Name.Equals(identity.Name, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("A mod with this identity is already installed. Use Manual Update.");
            return identity with { TargetGame = targetGame, RuntimeWarnings = runtimeWarnings.Count == 0 ? null : new List<string>(runtimeWarnings.Values).ToArray() };

            bool SatisfiesReference(AssemblyNameReference reference, out string found)
            {
                found = null;
                return checkedLoaderRevisions.Contains(reference.FullName) || environment.Satisfies(reference, out found);
            }

            IOException IdentityError(string message, bool dllVersionFailed)
            {
                var error = new IOException(message);
                error.Data["Expected target game"] = "Hinterland / TheLongDark";
                error.Data["Detected target game"] = detectedGames.Count == 0 ? "No MelonGame declaration" : string.Join(", ", detectedGames);
                error.Data["Expected DLL version"] = version ?? "A supported version";
                error.Data["Detected DLL version"] = identity.Version ?? "Unknown";
                error.Data["Target game"] = targetGame;
                if (dllVersionFailed) error.Data["DLL version"] = false;
                return error;
            }
        }

        internal sealed class AssemblyRequirementFailure : IOException
        {
            internal readonly string Name, RequiredVersion, AvailableVersion;
            internal readonly AssemblyNameReference RequiredIdentity;

            internal AssemblyRequirementFailure(AssemblyNameReference required, string available)
                : base($"Assembly requirement: {required.FullName}. Available: {available ?? "not found"}.")
            {
                RequiredIdentity = required;
                Name = required.Name;
                RequiredVersion = required.Version.ToString();
                const string marker = ", Version=";
                int start = available?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
                AvailableVersion = start < 0 ? available ?? "Not installed" :
                    available.Substring(start + marker.Length).Split(',')[0];
            }
        }

        private static IOException AssemblyRequirement(AssemblyNameReference required, string available) =>
            new AssemblyRequirementFailure(required, available);

        private static void VerifyLoaderRequirement(IList<CustomAttributeArgument> arguments)
        {
            var requirement = LoaderVersionRequirement.ReadAttribute(arguments);
            if (requirement == null)
            {
                var error = new IOException("The DLL declares an unsupported MelonLoader version restriction.");
                error.Data["MelonLoader requirements"] = false;
                throw error;
            }
            var installed = LoaderVersionRequirement.Installed;
            if (requirement.IsSatisfiedBy(installed)) return;
            var incompatible = new IOException($"The DLL requires MelonLoader {(requirement.Exact ? "exactly " : "at least ")}" +
                $"{requirement.Version}. Installed: {installed?.ToString() ?? "Unknown"}.");
            incompatible.Data["MelonLoader requirements"] = false;
            throw incompatible;
        }

        private static bool IsModEntry(TypeDefinition entry, bool plugin = false)
        {
            for (int depth = 0; entry?.BaseType != null && depth < 16; depth++)
            {
                var parent = entry.BaseType;
                if (parent.FullName == (plugin ? "MelonLoader.MelonPlugin" : "MelonLoader.MelonMod") &&
                    parent.Scope.Name == "MelonLoader") return true;
                if (parent.Scope != entry.Module) return false;
                entry = parent.Resolve();
            }
            return false;
        }

        private static bool DeclaresPlugin(AssemblyDefinition assembly)
        {
            int declarations = 0;
            bool plugin = false;
            foreach (var attribute in assembly.CustomAttributes)
            {
                if (attribute.AttributeType.Scope.Name != "MelonLoader" ||
                    attribute.AttributeType.FullName != "MelonLoader.MelonInfoAttribute") continue;
                declarations++;
                if (attribute.ConstructorArguments.Count >= 4 &&
                    attribute.ConstructorArguments[0].Value is TypeReference entry &&
                    entry.Scope == assembly.MainModule && IsModEntry(entry.Resolve(), plugin: true)) plugin = true;
            }
            if (plugin && declarations != 1)
                throw new IOException("The DLL declares ambiguous MelonLoader entry points.");
            return plugin;
        }

        internal static string InstallTarget(string file)
            => InstallTargetForKind(file, false);

        internal static void VerifyDependencyReplacementTarget(string file, ModRow installed)
        {
            if (!SupportsStandaloneLocation(installed) || !string.Equals(installed.File, file, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The release does not match the installed dependency file.");
            InstallTargetForKind(file, installed.ManagedPlugin, installed.Path);
        }

        private static string InstallTargetForKind(string file, bool plugin, string installedPath = null)
        {
            if (string.IsNullOrEmpty(file) || file != Path.GetFileName(file) ||
                file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                file.Equals("TldModManager.dll", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(file, file.Trim(), StringComparison.Ordinal))
                throw new IOException("Choose a valid single DLL filename.");
            foreach (string folder in new[] { MelonEnvironment.ModsDirectory, MelonEnvironment.PluginsDirectory,
                Path.Combine(Root, "Disabled", "Mods"), Path.Combine(Root, "Disabled", "Plugins") })
            {
                string path = Path.Combine(folder, file);
                if (File.Exists(path) && !string.Equals(path, installedPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("A DLL with this filename is already installed.");
            }
            return Path.Combine(plugin ? MelonEnvironment.PluginsDirectory : MelonEnvironment.ModsDirectory, file);
        }

        internal static bool HasAssemblyName(ModRow row, string name)
        {
            if (row.Path == null || row.ContentOnly) return false;
            using var assembly = ReadPackageAssembly(row.Path);
            return assembly.Name.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        }

        internal static string PublishedReleaseTag(Asset asset)
        {
            var url = asset.Url;
            if (url == null || url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                url.Host != "github.com") return null;
            var segments = url.Segments;
            if (segments.Length < 7 || segments[3] != "releases/" || segments[4] != "download/") return null;
            return Uri.UnescapeDataString(string.Join("", segments, 5, segments.Length - 6).TrimEnd('/'));
        }

        internal static object InstallOperation(string file, string path, string digest, string repo,
            string releaseAsset = null, string prefix = null, bool prereleases = false, ArchiveLayout package = null, string aliasTag = null,
            PackageIdentity? identity = null, string publishedTag = null, PackageSourceReceipt source = null) =>
            new { Kind = package?.Flat == true ? "InstallFlatPackage" : "Install",
                Destination = package?.Content != null && IsComponentPath(file) && SafeArchiveSegment(file) && file == package.Main
                    ? package.AdoptExistingPath ?? Path.Combine(MelonEnvironment.ModsDirectory, file) :
                    package == null || package.Flat ? InstallTargetForKind(file, identity?.Plugin == true) :
                    Path.Combine(MelonEnvironment.ModsDirectory, package.Folder),
                Staged = path, Hash = digest, Repository = repo, ReleaseAsset = releaseAsset,
                TagPrefix = prefix, Prereleases = prereleases, Package = package, AliasTag = aliasTag,
                PublishedTag = publishedTag ?? package?.PublishedTag,
                Manifest = identity is PackageIdentity mod ?
                    DescribeInstall(file, path, digest, mod, package, ReadPackageLineage(file, digest, package, mod.Plugin),
                        publishedTag, source) : (ManagedPackageManifest?)null };

        internal static object RemoveOperation(ModRow row)
        {
            if (HasFlatOwnership(row) || row.HasGeneratedComponents || row.HasUnverifiedGeneratedComponents) throw new IOException("This multi-file package requires a package-wide operation.");
            var package = OwnedArchive(row);
            if ((!Supports(row) && package == null) || row.File.Equals("TldModManager.dll", StringComparison.OrdinalIgnoreCase))
                throw new IOException("This mod cannot be uninstalled.");
            VerifyIdentity(row, row.Path, row.Version);
            string original = Digest(row.Path);
            return new { Kind = "Uninstall", Source = row.Path, Original = original, row.Version, Package = package,
                OriginalManifest = DescribeInstalled(row, row.Path, original, package) };
        }

        internal static string Schedule(List<object> operations, bool restart)
        {
            Directory.CreateDirectory(Root);
            string id = Guid.NewGuid().ToString("N");
            string plan = Path.Combine(Root, id + ".json");
            string helper = Path.Combine(Root, id + ".helper.ps1");
            using (var script = typeof(DllPackage).Assembly.GetManifestResourceStream("ApplyPackage.ps1")
                ?? throw new IOException("The transaction helper resource is missing."))
            using (var file = new FileStream(helper, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                script.CopyTo(file);
                file.Flush(flushToDisk: true);
            }
            using var game = Process.GetCurrentProcess();
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Id = id,
                GamePid = game.Id,
                Started = game.StartTime.ToUniversalTime().Ticks.ToString(),
                Operations = operations,
                Restart = restart,
                Mods = MelonEnvironment.ModsDirectory
            });
            string draft = plan + ".tmp";
            using (var file = new FileStream(draft, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(payload, 0, payload.Length);
                file.Flush(flushToDisk: true);
            }
            File.Move(draft, plan);
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
                { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", helper, "-Plan", plan })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new IOException("Could not start the restart helper.");
            return id;
        }
    }
}






