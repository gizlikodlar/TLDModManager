using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static class ReleaseChecks
    {
        private const string Index = "https://raw.githubusercontent.com/TLD-Mods/ModLists/master/SiteData.json";
        private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 8 * 1024 * 1024
        };

        internal readonly record struct Result(ModRow Row, string Repository, string Method, List<DllPackage.Asset> Assets, string Error = null);
        internal readonly record struct Entry(string Repository, string File, string Name, string Version, string Game, string Loader, bool Eligible, bool Blocked, string Author, string[] Dependencies, bool SingleDll, string Status, string Tag = null, bool RequiresMultipleFiles = false, bool LatestAsset = false, string CatalogError = null, DateTime? Updated = null, string[] Categories = null);
        internal readonly record struct Report(Result[] Releases, List<Entry> Catalog, DllPackage.MetadataStatistics Metadata);
        internal readonly record struct SourceOptions(string Repository, string Asset, string TagPrefix, bool Prereleases, string AliasTag = null);
        private static readonly object RegistryLock = new();

        internal static async Task<Report> ReadAsync(List<ModRow> rows, CancellationToken token)
        {
            var stats = new DllPackage.MetadataStatistics();
            DllPackage.CurrentMetadataStatistics.Value = stats;
            var entries = await ReadCatalog(token).ConfigureAwait(false);
            var jobs = new List<Task<Result>>();
            foreach (var row in rows)
                if ((DllPackage.Supports(row) || DllPackage.OwnedArchive(row) != null) && ModVersion.Parse(row.Version) != null) jobs.Add(Resolve(row, entries, token));
            return new Report(await Task.WhenAll(jobs).ConfigureAwait(false), entries, stats);
        }

        internal static async Task<List<Entry>> ReadCatalog(CancellationToken token)
        {
            JsonDocument metadata = null;
            try
            {
                var metadataTask = ReadJson(Index, token);
                var catalogTask = ReadJson("https://tldmods.net/api.json?details", token);
                await Task.WhenAll(metadataTask, catalogTask).ConfigureAwait(false);
                metadata = await metadataTask.ConfigureAwait(false);
                using var catalog = await catalogTask.ConfigureAwait(false);
                if (catalog?.RootElement.ValueKind != JsonValueKind.Array) return new();
                var policy = metadata?.RootElement ?? default;
                return ReadEntries(catalog.RootElement, policy);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or UriFormatException or IOException)
            {
                return new()
                {
                    new Entry(null, "", "Community catalog unavailable", "", "", "", false, false, "",
                        Array.Empty<string>(), false, "Unknown", CatalogError: error.Message)
                };
            }
            finally { metadata?.Dispose(); }
        }

        private static async Task<JsonDocument> ReadJson(string url, CancellationToken token)
        {
            try { return JsonDocument.Parse(await Http.GetStringAsync(url, token).ConfigureAwait(false)); }
            catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException or NotSupportedException)
            {
                throw new IOException("The community catalog could not be read from " + url + ".", error);
            }
        }

        private static List<Entry> ReadEntries(JsonElement items, JsonElement policy)
        {
            var entries = new List<Entry>();
            string catalogGame = Text(policy, "currentVersion");
            JsonElement overrides = default;
            if (policy.ValueKind == JsonValueKind.Object) policy.TryGetProperty("overrides", out overrides);
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string name = Text(item, "Name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var address = ParseReleaseAddress(Text(item, "ModUrl"));
                var source = address.Repository;
                string tag = address.Tag;
                bool latestAsset = false;
                var updaterFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool unsupportedUpdater = false;
                if (item.TryGetProperty("Downloads", out var files) && files.ValueKind == JsonValueKind.Array)
                    foreach (var listed in files.EnumerateArray())
                    {
                        if (listed.ValueKind == JsonValueKind.String) updaterFiles.Add(listed.GetString());
                        else unsupportedUpdater = true;
                    }
                string downloadAddress = Text(item, "Download");
                if (updaterFiles.Count == 1)
                    foreach (string updaterUrl in updaterFiles)
                        if (Uri.TryCreate(updaterUrl, UriKind.Absolute, out var updaterUri) && IsGithubUri(updaterUri) &&
                            updaterUri.IdnHost == "github.com" && updaterUri.AbsolutePath.Contains("/releases/", StringComparison.Ordinal))
                            downloadAddress = updaterUrl;
                bool multiple = unsupportedUpdater || HasDistinctDownloadFiles(updaterFiles);
                Uri.TryCreate(downloadAddress, UriKind.Absolute, out var download);
                string file = download == null ? "" : Uri.UnescapeDataString(Path.GetFileName(download.AbsolutePath));
                if (download != null && IsGithubUri(download) && download.IdnHost == "github.com")
                {
                    var parts = download.AbsolutePath.Trim('/').Split('/');
                    if (parts.Length == 6 && parts[2] == "releases" &&
                        (parts[3] == "download" || (parts[3] == "latest" && parts[4] == "download")))
                    {
                        var downloadSource = Repository("https://github.com/" + parts[0] + "/" + parts[1]);
                        if (source == null) source = downloadSource;
                        if (string.Equals(source, downloadSource, StringComparison.OrdinalIgnoreCase))
                        {
                            if (parts[3] == "download") tag = Uri.UnescapeDataString(parts[4]);
                            else latestAsset = true;
                        }
                    }
                }
                bool single = source != null && download != null && IsGithubUri(download) && download.IdnHost == "github.com" &&
                    download.AbsolutePath.StartsWith("/" + source + "/releases/download/", StringComparison.OrdinalIgnoreCase) &&
                    file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && Text(item, "Type") == "mod";
                single &= !multiple;
                var dependencyNames = new List<string>();
                if (item.TryGetProperty("Dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array)
                    foreach (var dep in deps.EnumerateArray())
                        if (dep.ValueKind == JsonValueKind.String) dependencyNames.Add(dep.GetString());
                        else single = false;
                string author = Text(item, "Author");
                item.TryGetProperty("TestedOn", out var tested);
                item.TryGetProperty("Status", out var status);
                bool? working = Flag(status, "working");
                bool beta = Flag(status, "beta") == true;
                string version = Text(item, "Version"), game = Text(tested, "tld"), loader = Text(tested, "ml");
                bool catalogBroken = overrides.ValueKind == JsonValueKind.Object &&
                    overrides.TryGetProperty(name, out var entryOverride) && Flag(entryOverride, "broken") == true;
                string catalogStatus = Classify(working, game, catalogBroken, catalogGame, GameVersion);
                bool eligible = working == true && !beta;
                bool blocked = catalogStatus == "Not Working";
                var categories = new List<string>();
                if (item.TryGetProperty("Categories", out var categoryList) && categoryList.ValueKind == JsonValueKind.Array)
                    foreach (var category in categoryList.EnumerateArray())
                        if (category.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(category.GetString()))
                            categories.Add(category.GetString().Trim());
                var entry = new Entry(source, file, name, version, game, loader, eligible, blocked, author,
                    dependencyNames.ToArray(), single, catalogStatus, tag, multiple, latestAsset,
                    Updated: CatalogFilters.ParseUpdated(Text(item, "Updated")), Categories: categories.ToArray());
                string displayName = Text(item, "DisplayName");
                if (!string.IsNullOrWhiteSpace(displayName) && !string.Equals(displayName, name, StringComparison.OrdinalIgnoreCase))
                    entries.Add(entry with { Name = displayName });
                entries.Add(entry);
            }
            return entries;
        }

        private static bool? Flag(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
                ? value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

        internal static string Classify(bool? working, string testedGame, bool catalogBroken,
            string catalogGame, string currentGame = null) =>
            CatalogCompatibility.Classify(working, testedGame, catalogBroken, catalogGame, currentGame ?? GameVersion);

        internal static bool TestedHere(Entry entry) =>
            Parse(entry.Game) is Version game && game == Parse(GameVersion) &&
            CatalogCompatibility.SameLoaderVersion(entry.Loader, LoaderVersion);

        internal static Entry FindCatalogEntry(List<Entry> entries, ModRow row, string repository)
        {
            Entry best = default;
            int bestScore = 0;
            foreach (var entry in entries)
            {
                bool sameName = string.Equals(entry.Name?.Trim().TrimEnd('!'), row.Name?.Trim().TrimEnd('!'), StringComparison.OrdinalIgnoreCase);
                bool sameFile = !string.IsNullOrWhiteSpace(entry.File) &&
                    string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase);
                bool sameRepo = repository != null && string.Equals(entry.Repository, repository, StringComparison.OrdinalIgnoreCase);
                if (repository != null && entry.Repository != null && !sameRepo) continue;
                if (!sameFile && !sameName) continue;
                int score = (sameFile ? 4 : 0) + (sameName ? 2 : 0) + (sameRepo ? 1 : 0);
                if (ModVersion.Parse(entry.Version) is ModVersion version && version == ModVersion.Parse(row.Version)) score += 8;
                if (score <= bestScore) continue;
                best = entry;
                bestScore = score;
            }
            return best;
        }

        private static bool HasDistinctDownloadFiles(IEnumerable<string> urls)
        {
            var files = new HashSet<string>(StringComparer.Ordinal);
            foreach (var url in urls)
            {
                string identity = url;
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsGithubUri(uri) &&
                    uri.IdnHost == "github.com" && uri.Query.Length == 0 && uri.Fragment.Length == 0)
                {
                    var parts = uri.AbsolutePath.Trim('/').Split('/');
                    if (parts.Length == 6 && parts[2] == "releases" &&
                        (parts[3] == "download" || parts[3] == "latest" && parts[4] == "download"))
                        identity = parts[0].ToLowerInvariant() + "/" + parts[1].ToLowerInvariant() + "/" + parts[5];
                }
                files.Add(identity);
                if (files.Count > 1) return true;
            }
            return false;
        }

        internal static string PublisherReleases(Entry entry)
        {
            var repo = Repository("https://github.com/" + entry.Repository);
            return repo == null ? null : "https://github.com/" + repo + "/releases";
        }

        internal static bool MatchesManualPackage(Entry entry, ModRow row, string verifiedRepository) =>
            entry.RequiresMultipleFiles && !string.IsNullOrEmpty(verifiedRepository) &&
            string.Equals(entry.Repository, verifiedRepository, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Name?.Trim(), row.Name?.Trim(), StringComparison.OrdinalIgnoreCase);

        private static string Text(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var field) &&
            field.ValueKind == JsonValueKind.String ? field.GetString() : null;

        private static async Task<Result> Resolve(ModRow row, List<Entry> entries, CancellationToken token)
        {
            string saved = null;
            try
            {
                if (IsManagerRow(row))
                {
                    saved = "gizlikodlar/TLDModManager";
                    return await Verify(row, saved, "Official Mod Manager repository", entries, token)
                        .ConfigureAwait(false);
                }
                if (IsDisconnected(row)) return new Result(row, null, "Local Mod", new List<DllPackage.Asset>());
                saved = GetBinding(row);
                if (saved != null)
                {
                    var known = await Verify(row, saved, "Saved GitHub connection", entries, token).ConfigureAwait(false);
                    if (known.Repository != null) return known;
                    return
                        new Result(row, saved, "Saved GitHub connection", new List<DllPackage.Asset>(), known.Method);
                }
                var repositories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries)
                    if (entry.SingleDll && string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(entry.Name?.Trim().TrimEnd('!'), row.Name?.Trim().TrimEnd('!'), StringComparison.OrdinalIgnoreCase))
                        repositories.Add(entry.Repository);
                if (repositories.Count == 1)
                    foreach (var repository in repositories)
                        return await Verify(row, repository, "ModLists + installed SHA-256", entries, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
                JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException)
            {
                if (saved != null)
                    return ReadVerifiedCache(row, saved, SourceError(error));
            }
            try
            {
                string repo = GetBinding(row);
                if (repo != null && WasLoadedHere(row, repo, DllPackage.Digest(row.Path)))
                    return new Result(row, repo, "Local verified source (release check unavailable)", new List<DllPackage.Asset>());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            return new Result(row, null, "Unknown", new List<DllPackage.Asset>());
        }

        private static string SourceError(Exception error) => error switch
        {
            DllPackage.GitHubRateLimitException limit => limit.Message,
            HttpRequestException request when (int?)request.StatusCode == 503 => "GitHub returned HTTP 503. Refresh to retry.",
            HttpRequestException request when (int?)request.StatusCode == 429 => "GitHub rate limit reached (HTTP 429). Try again later.",
            HttpRequestException request when (int?)request.StatusCode == 403 => "GitHub denied access (HTTP 403). Access restrictions or a rate limit may apply.",
            HttpRequestException request when (int?)request.StatusCode == 404 => "GitHub could not find this repository or release (HTTP 404).",
            HttpRequestException request => request.StatusCode == null ? "Could not connect to GitHub." : $"GitHub request failed (HTTP {(int)request.StatusCode}).",
            OperationCanceledException => "GitHub request timed out or was canceled.",
            JsonException => "GitHub returned unreadable release metadata.",
            _ => error.Message
        };

        internal readonly record struct ConnectionReview(Result Result, SourceOptions Options, string InstalledHash, DllPackage.Asset Candidate);

        private static async Task<Result> Verify(ModRow row, string repo, string method, List<Entry> entries, CancellationToken token, SourceOptions? proposed = null, Action<ConnectionReview> review = null)
        {
            var options = proposed ?? Options(row, repo);
            var package = DllPackage.OwnedArchive(row);
            string current = DllPackage.Digest(row.Path);
            string verifiedHash = current;
            if (package != null)
            {
                var dll = package.Files.Find(file => file.Relative == package.Main);
                if (dll.Hash != current || package.ArchiveHash == null)
                    return new Result(row, null, "The installed package could not be matched to its release.", new List<DllPackage.Asset>());
                verifiedHash = package.ArchiveHash;
            }
            var assets = await DllPackage.History(repo, options.Asset, token, options.TagPrefix, options.Prereleases,
                exactTag: options.AliasTag, catalogAliasVersion: row.Version, archiveVersion: package?.Version).ConfigureAwait(false);
            var installed = ModVersion.Parse(row.Version);
            bool exact = assets.Exists(asset => ModVersion.Parse(asset.Version) == installed && asset.Digest == verifiedHash);
            bool sameVersion = assets.Exists(asset => ModVersion.Parse(asset.Version) == installed);
            bool manager = IsManagerRow(row);
            if (manager) assets = SelectManagerReleaseChannel(assets, installed, verifiedHash);
            assets = SelectUniqueVersions(assets);
            var candidate = default(DllPackage.Asset);
            if (!exact)
            {
                bool singleDll = !manager && package == null && DllPackage.Supports(row) &&
                    !entries.Exists(entry => entry.RequiresMultipleFiles &&
                        string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(entry.Name?.Trim(), row.Name?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (CanReviewConnection(singleDll, sameVersion, installed) && review != null)
                {
                    candidate = SelectConnectionCandidate(assets);
                    if (candidate.Digest != null)
                        await DllPackage.VerifyPublisherCandidate(row, candidate, token).ConfigureAwait(false);
                }
                else if (CanReviewConnection(singleDll, sameVersion, installed) && !proposed.HasValue &&
                    TryReadApproval(row, options, current, out var approvedHash))
                {
                    candidate = assets.Find(asset => asset.Digest == approvedHash);
                }

                if (candidate.Digest == null)
                {
                    string reason = assets.Count == 0
                        ? "No verifiable assets match. Check the DLL name, tag prefix, and Include pre-releases."
                        : sameVersion
                            ? "SHA-256 mismatch. Select the matching asset or reinstall the official DLL for this version."
                            : $"No verified release for installed version {row.Version}. Check the selected asset and tag prefix.";
                    return new Result(row, null, reason, new List<DllPackage.Asset>());
                }
            }
            for (int i = 0; i < assets.Count; i++)
            {
                var asset = assets[i];
                bool compatible = entries.Exists(entry => entry.SingleDll && entry.Eligible && string.Equals(entry.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                    entry.File.Equals(row.File, StringComparison.OrdinalIgnoreCase) && ModVersion.Parse(entry.Version) == ModVersion.Parse(asset.Version) &&
                    TestedHere(entry));
                bool blocked = entries.Exists(entry => entry.Blocked && string.Equals(entry.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                    entry.File.Equals(row.File, StringComparison.OrdinalIgnoreCase) && ModVersion.Parse(entry.Version) == ModVersion.Parse(asset.Version));
                assets[i] = asset with { CatalogCompatible = compatible && !blocked, CatalogBlocked = blocked,
                    MatchesInstalled = ModVersion.Parse(asset.Version) == ModVersion.Parse(row.Version) && asset.Digest == verifiedHash };
            }
            if (!exact) assets.RemoveAll(asset => asset.Digest != candidate.Digest ||
                ModVersion.Parse(asset.Version) != ModVersion.Parse(candidate.Version));

            var result = new Result(row, repo, exact ? method : "User-approved GitHub connection", assets);
            if (!exact && review != null)
            {
                review(new ConnectionReview(result, options, current, candidate));
                return result;
            }

            SaveBinding(row, repo, exact && row.State == ModState.Enabled ? current : null, options, proposed.HasValue);
            WriteVerifiedCache(row, options, current, assets);
            return result;
        }

        internal static bool CanReviewConnection(bool singleDll, bool sameVersion, ModVersion installed) =>
            singleDll && !sameVersion && installed != null;

        internal static DllPackage.Asset SelectConnectionCandidate(List<DllPackage.Asset> assets)
        {
            var selected = default(DllPackage.Asset);
            foreach (var asset in assets)
                if (asset.Url != null && !string.IsNullOrEmpty(asset.Digest) &&
                    ModVersion.Parse(asset.Version) > ModVersion.Parse(selected.Version))
                    selected = asset;
            return selected;
        }

        internal static Result ApproveConnection(ConnectionReview review)
        {
            var row = review.Result.Row;
            if (DllPackage.Digest(row.Path) != review.InstalledHash)
                throw new IOException("The installed DLL changed during verification. Verify the repository again.");
            SaveBinding(row, review.Options.Repository, null, review.Options, true,
                ApprovalPrefix(review.Options, review.InstalledHash) + review.Candidate.Digest);
            WriteVerifiedCache(row, review.Options, review.InstalledHash, review.Result.Assets);
            return review.Result;
        }

        private static string ApprovalPrefix(SourceOptions options, string installedHash) =>
            CacheFingerprint(options) + "|" + installedHash + "|";

        private static bool TryReadApproval(ModRow row, SourceOptions options, string installedHash, out string digest)
        {
            string prefix = ApprovalPrefix(options, installedHash);
            lock (RegistryLock)
            {
                if (ReadRegistry().TryGetValue(Key(row) + "|approval", out var approval) &&
                    approval.StartsWith(prefix, StringComparison.Ordinal))
                {
                    digest = approval.Substring(prefix.Length);
                    return true;
                }
            }
            digest = null;
            return false;
        }

        private sealed class VerifiedCache
        {
            public string Fingerprint { get; set; }
            public string InstalledDigest { get; set; }
            public List<DllPackage.Asset> Assets { get; set; }
        }

        private static string CachePath(ModRow row) =>
            Path.Combine(DllPackage.Root, "ReleaseCache", Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Key(row)))) + ".json");

        private static string CacheFingerprint(SourceOptions options) =>
            string.Join("|", options.Repository, options.Asset, options.TagPrefix, options.Prereleases.ToString(),
                options.AliasTag, GameVersion, LoaderVersion);

        private static void WriteVerifiedCache(ModRow row, SourceOptions options, string hash, List<DllPackage.Asset> assets)
        {
            try
            {
                string path = CachePath(row);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temporary = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllText(temporary, JsonSerializer.Serialize(new VerifiedCache
                    { Fingerprint = CacheFingerprint(options), InstalledDigest = hash, Assets = assets }));
                    File.Move(temporary, path, true);
                }
                finally { File.Delete(temporary); }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        private static Result ReadVerifiedCache(ModRow row, string repository, string error)
        {
            try
            {
                var cache = JsonSerializer.Deserialize<VerifiedCache>(File.ReadAllText(CachePath(row)));
                if (cache?.Assets != null && cache.Fingerprint == CacheFingerprint(Options(row, repository)) &&
                    cache.InstalledDigest == DllPackage.Digest(row.Path))
                    return new Result(row, repository, "Cached release metadata", cache.Assets, error);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException) { }
            return new Result(row, repository, "Saved GitHub connection", new List<DllPackage.Asset>(), error);
        }

        private static List<DllPackage.Asset> SelectManagerReleaseChannel(
            List<DllPackage.Asset> assets, ModVersion installed, string digest) =>
            assets.FindAll(asset => !asset.Prerelease ||
                (ModVersion.Parse(asset.Version) == installed && asset.Digest == digest));

        private static List<DllPackage.Asset> SelectUniqueVersions(List<DllPackage.Asset> assets)
        {
            var ordered = new Dictionary<ModVersion, DllPackage.Asset>();
            var ambiguous = new HashSet<ModVersion>();
            foreach (var asset in assets)
            {
                var version = ModVersion.Parse(asset.Version);
                if (!ordered.TryGetValue(version, out var previous) || (previous.Prerelease && !asset.Prerelease))
                {
                    ordered[version] = asset;
                    ambiguous.Remove(version);
                }
                else if (previous.Prerelease == asset.Prerelease && previous.Digest != asset.Digest)
                    ambiguous.Add(version);
            }
            foreach (var version in ambiguous) ordered.Remove(version);
            return new List<DllPackage.Asset>(ordered.Values);
        }

        internal static string GameVersion;
        internal static string LoaderVersion;

        internal static async Task<Result> Connect(ModRow row, string input, string asset, string prefix, bool prereleases,
            List<Entry> entries, Action<ConnectionReview> review, CancellationToken token)
        {
            if (!DllPackage.Supports(row)) throw new IOException("This installation cannot be managed as a single Mods DLL.");
            var (repo, tag) = ParseReleaseAddress(input);
            if (repo == null) throw new IOException("Enter a GitHub repository or release URL.");
            var options = new SourceOptions(repo, asset.Trim(), prefix.Trim(), prereleases, DllPackage.IsLatestAlias(tag) ? tag : null);
            if (!options.Asset.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || options.Asset != Path.GetFileName(options.Asset) ||
                options.Asset.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException("Enter the exact DLL asset name.");
            var result = await Verify(row, repo, "Manual GitHub connection + installed SHA-256", entries, token, options, review).ConfigureAwait(false);
            if (result.Repository == null) throw new IOException(result.Method);
            return result;
        }

        private static string LoadKey(ModRow row, string repo, string digest) =>
            Key(row) + "|loaded|" + repo + "|" + GameVersion + "|" + LoaderVersion + "|" + digest;

        private static bool WasLoadedHere(ModRow row, string repo, string digest)
        {
            lock (RegistryLock) return ReadRegistry().ContainsKey(LoadKey(row, repo, digest));
        }

        private static void SaveBinding(ModRow row, string repo, string loadedDigest, SourceOptions options, bool manual, string approval = null)
        {
            lock (RegistryLock)
            {
                var bindings = ReadRegistry();
                string key = Key(row);
                string evidence = loadedDigest == null ? null : LoadKey(row, repo, loadedDigest);
                if (!manual && bindings.TryGetValue(key, out var disconnected) && disconnected == "") return;
                if (!manual && bindings.TryGetValue(key, out string previous) && previous == repo &&
                    bindings.ContainsKey(key + "|asset") && (evidence == null || bindings.ContainsKey(evidence))) return;
                if (approval != null) bindings[key + "|approval"] = approval;
                else if (manual) bindings.Remove(key + "|approval");
                bindings[key] = repo;
                bindings[key + "|asset"] = options.Asset;
                bindings[key + "|prefix"] = options.TagPrefix;
                bindings[key + "|prereleases"] = options.Prereleases ? "true" : "false";
                if (options.AliasTag == null) bindings.Remove(key + "|alias");
                else bindings[key + "|alias"] = options.AliasTag;
                if (evidence != null) bindings[evidence] = repo;
                WriteRegistry(bindings);
            }
        }

        private static void WriteRegistry(Dictionary<string, string> bindings)
        {
            Directory.CreateDirectory(DllPackage.Root);
            string temp = RegistryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(bindings));
            File.Move(temp, RegistryPath, true);
        }

        private static bool IsManagerRow(ModRow row) =>
            string.Equals(row.File, "TldModManager.dll", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(row.Name, "TLD Mod Manager", StringComparison.Ordinal);

        internal static SourceOptions Options(ModRow row, string repo = null)
        {
            if (IsManagerRow(row) && string.Equals(repo, "gizlikodlar/TLDModManager", StringComparison.OrdinalIgnoreCase))
                return new SourceOptions(repo, "TldModManager.dll", "", true);
            lock (RegistryLock)
            {
                var data = ReadRegistry();
                string key = Key(row);
                data.TryGetValue(key, out var connected);
                if (connected == "") return new SourceOptions(null, row.File, "", false);
                if (string.IsNullOrEmpty(connected) || (repo != null && !repo.Equals(connected, StringComparison.OrdinalIgnoreCase)))
                {
                    var receipt = InstallReceipt(row);
                    if (receipt.Repository != null && (repo == null || string.Equals(repo, receipt.Repository, StringComparison.OrdinalIgnoreCase)))
                        return receipt;
                    return new SourceOptions(repo, row.File, "", false);
                }
                data.TryGetValue(key + "|asset", out var asset);
                data.TryGetValue(key + "|prefix", out var prefix);
                data.TryGetValue(key + "|prereleases", out var prereleases);
                data.TryGetValue(key + "|alias", out var alias);
                if (asset == null)
                {
                    var receipt = InstallReceipt(row);
                    if (receipt.Repository == connected) return receipt;
                }
                return new SourceOptions(connected, asset ?? row.File, prefix ?? "", prereleases == "true", alias);
            }
        }

        internal static bool IsDisconnected(ModRow row)
        {
            lock (RegistryLock) return ReadRegistry().TryGetValue(Key(row), out var value) && value == "";
        }

        internal static SourceOptions RememberedOptions(ModRow row)
        {
            lock (RegistryLock)
            {
                var data = ReadRegistry();
                string key = Key(row) + "|remembered|";
                data.TryGetValue(key + "repository", out string repository);
                data.TryGetValue(key + "asset", out string asset);
                data.TryGetValue(key + "prefix", out string prefix);
                data.TryGetValue(key + "prereleases", out string prereleases);
                data.TryGetValue(key + "alias", out string alias);
                return new SourceOptions(repository, asset ?? row.File, prefix ?? "", prereleases == "true", alias);
            }
        }

        internal static void Disconnect(ModRow row, SourceOptions displayed)
        {
            lock (RegistryLock)
            {
                var data = ReadRegistry();
                string key = Key(row);
                var previous = Options(row);
                if (previous.Repository == null && !data.ContainsKey(key)) previous = displayed;
                if (previous.Repository != null)
                {
                    string remembered = key + "|remembered|";
                    data[remembered + "repository"] = previous.Repository;
                    data[remembered + "asset"] = previous.Asset ?? row.File;
                    data[remembered + "prefix"] = previous.TagPrefix ?? "";
                    data[remembered + "prereleases"] = previous.Prereleases ? "true" : "false";
                    if (previous.AliasTag == null) data.Remove(remembered + "alias");
                    else data[remembered + "alias"] = previous.AliasTag;
                }
                data[key] = "";
                data.Remove(key + "|asset");
                data.Remove(key + "|prefix");
                data.Remove(key + "|prereleases");
                data.Remove(key + "|alias");
                data.Remove(key + "|approval");
                WriteRegistry(data);
            }
        }

        private static string RegistryPath => Path.Combine(DllPackage.Root, "Sources.json");
        private static string Key(ModRow row) => row.File + "|" + row.Name;
        private static Dictionary<string, string> ReadRegistry() => File.Exists(RegistryPath) ?
            JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(RegistryPath)) ?? new() : new();
        private static string GetBinding(ModRow row)
        {
            lock (RegistryLock)
                if (ReadRegistry().TryGetValue(Key(row), out string repo)) return Repository("https://github.com/" + repo);
            return InstallReceipt(row).Repository;
        }

        private static SourceOptions InstallReceipt(ModRow row)
        {
            try
            {
                string folder = Path.Combine(DllPackage.Root, "InstallSources");
                if (!Directory.Exists(folder) || string.IsNullOrEmpty(row.Path)) return default;
                string receipt = Path.Combine(folder, DllPackage.Digest(row.Path) + ".txt");
                if (!File.Exists(receipt)) return default;
                string[] lines = File.ReadAllLines(receipt);
                if (lines.Length == 0) return default;
                string repository = Repository("https://github.com/" + lines[0].Trim());
                return new SourceOptions(repository, lines.Length > 1 ? lines[1] : row.File,
                    lines.Length > 2 ? lines[2] : "", lines.Length > 3 && lines[3] == "True",
                    lines.Length > 4 && DllPackage.IsLatestAlias(lines[4]) ? lines[4] : null);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return default; }
        }

        private static bool IsGithubUri(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0;

        internal static string Repository(string address)
        {
            if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) || !IsGithubUri(uri) || uri.IdnHost != "github.com" ||
                uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
            var parts = uri.AbsolutePath.Trim('/').Split('/');
            if (parts.Length != 2) return null;
            foreach (var part in parts)
            {
                if (part.Length == 0 || part is "." or "..") return null;
                foreach (char c in part)
                    if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or '.')) return null;
            }
            return string.Join("/", parts);
        }

        internal static (string Repository, string Tag) ParseReleaseAddress(string input)
        {
            var repository = Repository(input);
            if (repository != null) return (repository, null);
            if (!Uri.TryCreate(input?.Trim(), UriKind.Absolute, out var uri) || !IsGithubUri(uri) ||
                uri.IdnHost != "github.com" || uri.Query.Length != 0 || uri.Fragment.Length != 0) return default;
            var parts = uri.AbsolutePath.Trim('/').Split(new[] { '/' }, 5);
            if (parts.Length is 3 or 4 && parts[2] == "releases" && (parts.Length == 3 || parts[3] == "latest"))
                return (Repository("https://github.com/" + parts[0] + "/" + parts[1]), null);
            if (parts.Length != 5 || parts[2] != "releases" || parts[3] != "tag") return default;
            var tag = Uri.UnescapeDataString(parts[4]);
            repository = Repository("https://github.com/" + parts[0] + "/" + parts[1]);
            return repository == null || string.IsNullOrWhiteSpace(tag) ? default : (repository, tag);
        }

        internal static Version Parse(string value)
        {
            if (!Version.TryParse(value?.TrimStart('v', 'V'), out var version)) return null;
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
        }
    }
}


