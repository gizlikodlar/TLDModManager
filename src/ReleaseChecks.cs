using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static partial class ReleaseChecks
    {
        private const string Index = "https://raw.githubusercontent.com/TLD-Mods/ModLists/master/SiteData.json";
        private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 8 * 1024 * 1024
        };

        internal readonly record struct Result(ModRow Row, string Repository, string Method, List<DllPackage.Asset> Assets, string Error = null)
        {
            internal long? Revision { get; init; } = null;
            internal string InstalledDigest { get; init; } = null;
            internal object ObservedFile { get; init; } = null;
            internal string CatalogVersion { get; init; } = null;
            internal string VersionSource { get; init; } = null;
            internal bool InstalledPrereleaseOnly { get; init; } = false;
            internal bool GitHubConfirmsCurrent { get; init; } = false;
            internal Entry? CatalogIdentity { get; init; } = null;
            internal Entry? CatalogDiscovery { get; init; } = null;
            internal Entry? UnifiedPackage { get; init; } = null;
        }
        internal readonly record struct Entry(string Repository, string File, string Name, string Version, string Game, string Loader, bool Eligible, bool Blocked, string Author, string[] Dependencies, bool SingleDll, string Status, string Tag = null, bool RequiresMultipleFiles = false, bool LatestAsset = false, string CatalogError = null, DateTime? Updated = null, string[] Categories = null, bool HasCatalogError = false, bool Beta = false, string Description = null, bool Custom = false, string GitHubStable = null, string GitHubAsset = null, bool Plugin = false, string Website = null)
        {
            internal bool Experimental => Beta || UnifiedReleaseAsset.Prerelease || ModVersion.Parse(Version)?.IsPrerelease == true;
            internal bool BrokenOverride { get; init; } = false;
            internal string CatalogGame { get; init; } = null;
            internal string[] IdentityAliases { get; init; } = null;
            internal string[] CatalogAliases { get; init; } = null;
            internal string[] VerifiedContentMembers { get; init; } = null;
            internal bool MatchesCatalogName(string name, bool trimBang = false)
            {
                string Key(string value) => trimBang ? value?.Trim().TrimEnd('!') : value?.Trim();
                string key = Key(name);
                if (string.IsNullOrEmpty(key)) return false;
                if (string.Equals(Key(Name), key, StringComparison.OrdinalIgnoreCase)) return true;
                if (CatalogAliases != null)
                    foreach (var alias in CatalogAliases)
                        if (string.Equals(Key(alias), key, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            internal bool MatchesNormalizedCatalogName(string normalized)
            {
                if (string.IsNullOrEmpty(normalized)) return false;
                if (ManagerMod.NormalizeCatalogName(Name ?? "") == normalized) return true;
                if (CatalogAliases != null)
                    foreach (var alias in CatalogAliases)
                        if (ManagerMod.NormalizeCatalogName(alias) == normalized) return true;
                return false;
            }
            internal string UnifiedId { get; init; } = null;
            internal string BrowseCanonicalId { get; init; } = null;
            internal string UnifiedAssembly { get; init; } = null;
            internal string InspectedAssetAssembly { get; init; } = null;
            internal DllPackage.Asset UnifiedReleaseAsset { get; init; } = default;
            internal DllPackage.Asset? ArchiveAlternative { get; init; } = null;
            internal string PackageMembership { get; init; } = null;
            internal bool RequiresDlc { get; init; } = false;
            internal string MinimumGame { get; init; } = null;
            internal string MaximumGame { get; init; } = null;
            internal string ResourceRoot { get; init; } = null;
            internal GamePackageVariant[] GameVariants { get; init; } = null;
            internal string PackagePlanError { get; init; } = null;
            internal string[] OptionalDependencies { get; init; } = null;
            internal string UnifiedSelector { get; init; } = null;
            internal VerifiedPredecessor[] VerifiedPredecessors { get; init; } = null;
            internal ModVersion StableFallbackFor { get; init; } = null;
            internal ModVersion VerifiedTagVersion { get; init; } = null;
            internal string UnverifiedRelease { get; init; } = null;
            internal string GitHubDigest { get; init; } = null;
            internal string GitHubTag { get; init; } = null;
            internal string BuiltWithLoader { get; init; } = null;
            internal string RecordedTestStatus { get; init; } = null;
            internal string LoaderReference { get; init; } = null;
            internal Version InspectedAssemblyVersion { get; init; } = null;
            internal string InspectedAssetHash { get; init; } = null;
            internal Dictionary<string, Version> RequiredAssemblyVersions { get; init; } = null;
            internal LoaderVersionRequirement[] LoaderRequirements { get; init; } = null;
            internal bool UnsupportedLoaderRequirement { get; init; } = false;
        }
        internal readonly record struct VerifiedPredecessor(string File, string Tag, string Version, string Digest,
            long ReleaseId, long AssetId, bool StandaloneDll);
        internal readonly record struct GamePackageVariant(string File, string MinimumGame, string MaximumGame,
            DllPackage.Asset Asset, bool ManualOnly, JsonElement Evidence);
        internal readonly record struct Report(Result[] Releases, List<Entry> Catalog, DllPackage.MetadataStatistics Metadata, CatalogStatistics CatalogHttp);
        internal readonly record struct SourceOptions(string Repository, string Asset, string TagPrefix, bool Prereleases, string AliasTag = null, bool Component = false)
        {
            internal string PublishedTag { get; init; } = null;
            internal DllPackage.PackageSourceReceipt PackageSource { get; init; } = null;
            internal string PreviousRepository { get; init; } = null;
            internal bool CatalogOnly { get; init; } = false;
        }
        private static readonly object RegistryLock = new();

        internal static Task<Report> ReadAsync(List<ModRow> rows, CancellationToken token, bool extended = false,
            Action<bool> catalogLoading = null) =>
            CheckAsync(rows, true, false, token, extended, catalogLoading: catalogLoading, refreshCatalog: true);

        internal static Task<Report> ReadAutomaticAsync(List<ModRow> rows, bool includeDisabled, CancellationToken token,
            bool extended = false, Action<bool> catalogLoading = null) =>
            CheckAsync(rows, includeDisabled, true, token, extended, catalogLoading: catalogLoading);

        internal const string CheckDeferred = "Check deferred by update settings.";
        internal const string ChecksOff = "Automatic update checks are off.";
        internal const string DisabledCheck = "Automatic checks exclude disabled mods.";
        internal const string QuotaDeferredPrefix = "GitHub rate limit reached";

        internal static Task<Report> ReadChangedAsync(List<ModRow> rows, bool automatic, bool includeDisabled,
            AutomaticCheckInterval interval, CancellationToken token, Action<bool> catalogLoading = null) =>
            CheckAsync(rows, true, false, token, extended: true, targeted: true,
                allowAutomatic: automatic, includeDisabledAutomatic: includeDisabled, interval: interval, catalogLoading: catalogLoading);

        private readonly record struct ScheduledRow(ModRow Row, string Repository, string Method, long Revision, DiscoveredSource? Discovery = null);

        private static async Task<Report> CheckAsync(List<ModRow> rows, bool includeDisabled, bool automatic, CancellationToken token, bool extended,
            bool targeted = false, bool allowAutomatic = true, bool includeDisabledAutomatic = true,
            AutomaticCheckInterval interval = AutomaticCheckInterval.EveryMenu, Action<bool> catalogLoading = null,
            bool refreshCatalog = false)
        {
            var history = UpdateCheckHistory.Session;
            token.ThrowIfCancellationRequested();
            RefreshRegistry();
            bool due = !targeted || history.IsDue(interval, DateTimeOffset.UtcNow);
            if (automatic) history.StartAutomatic(DateTimeOffset.UtcNow);
            CatalogReport snapshot;
            catalogLoading?.Invoke(true);
            try { snapshot = await ManagerMod.ReadUnifiedCatalogReport(token, refreshCatalog).ConfigureAwait(false); }
            finally { catalogLoading?.Invoke(false); }
            var results = new List<Result>(rows.Count);
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                if (row.State == ModState.PendingRestart || (row.ContentOnly && row.Content == null)) continue;
                string defer = !includeDisabled && row.State == ModState.Disabled ? DisabledCheck :
                    !targeted ? null : !allowAutomatic ? ChecksOff :
                    row.State == ModState.Disabled && !includeDisabledAutomatic ? DisabledCheck : !due ? CheckDeferred : null;
                results.Add(ResolveUnified(row, snapshot, defer));
            }
            if (automatic) history.Save();
            return new(results.ToArray(), snapshot.Entries, new DllPackage.MetadataStatistics(), snapshot.Statistics);
        }

        private static void SaveCheckHistory(UpdateCheckHistory history, DllPackage.MetadataStatistics stats)
        {
            const string prefix = "https://api.github.com/repos/";
            var repositories = new Dictionary<string, UpdateCheckHistory.RepositoryVisit>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in stats.Visits)
            {
                int ownerEnd = item.Key.IndexOf('/', prefix.Length);
                if (ownerEnd < 0) continue;
                int endpoint = item.Key.IndexOf('/', ownerEnd + 1);
                if (endpoint < 0) continue;
                string repo = item.Key.Substring(prefix.Length, endpoint - prefix.Length);
                repositories.TryGetValue(repo, out var previous);
                var visit = item.Value;
                repositories[repo] = new(
                    visit.Attempt > previous.LastAttempt ? visit.Attempt : previous.LastAttempt,
                    visit.Success > previous.LastSuccess ? visit.Success : previous.LastSuccess,
                    previous.Pending || visit.Failure != null);
            }
            foreach (var item in repositories)
                history.Record(item.Key, item.Value.LastAttempt, item.Value.LastSuccess, item.Value.Pending);
            history.Save();
        }

        internal static async Task<List<Entry>> ReadCatalog(CancellationToken token) =>
            (await ReadCatalogReport(token).ConfigureAwait(false)).Entries;

        private static async Task<List<Entry>> FreshEntries(Task<CatalogReport> task)
        {
            var report = await task.ConfigureAwait(false);
            return report.Statistics.Stale ? new() : report.Entries;
        }

        private static async Task<List<Entry>> CatalogEntries(Task<CatalogReport> catalog) =>
            (await catalog.ConfigureAwait(false)).Entries;

        private static async Task<List<Entry>> FetchCatalog(CatalogStatistics statistics)
        {
            var metadataTask = ReadJson(Index, statistics, true);
            var catalogTask = ReadJson("https://tldmods.net/api.json?details", statistics, false);
            try
            {
                await Task.WhenAll(metadataTask, catalogTask).ConfigureAwait(false);
                var metadata = metadataTask.Result;
                var catalog = catalogTask.Result;
                if (catalog.RootElement.ValueKind != JsonValueKind.Array || metadata.RootElement.ValueKind != JsonValueKind.Object)
                    throw new IOException("The community catalog or compatibility policy returned an unexpected format.");
                return ReadEntries(catalog.RootElement, metadata.RootElement);
            }
            finally
            {
                if (metadataTask.IsCompletedSuccessfully) metadataTask.Result.Dispose();
                if (catalogTask.IsCompletedSuccessfully) catalogTask.Result.Dispose();
            }
        }

        private static async Task<JsonDocument> ReadJson(string url, CatalogStatistics statistics, bool policy)
        {
            try
            {
                long started = Stopwatch.GetTimestamp();
                string response;
                try { response = await Http.GetStringAsync(url).ConfigureAwait(false); }
                finally { statistics.MarkRequest(policy, started); }
                return JsonDocument.Parse(response);
            }
            catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException or NotSupportedException)
            {
                throw new IOException("The community catalog could not be read from " + url + ".", error);
            }
        }

        internal static List<Entry> ReadEntries(JsonElement items, JsonElement policy)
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
                var target = ParseCatalogDownloadAddress(downloadAddress);
                string file = download != null && download.IdnHost != "github.com"
                    ? Uri.UnescapeDataString(Path.GetFileName(download.AbsolutePath)) : "";
                if (target.Repository != null && (source == null || UnifiedEquals(source, target.Repository)))
                {
                    source ??= target.Repository;
                    tag = target.Tag ?? tag;
                    file = target.Asset ?? "";
                    latestAsset = target.Latest && target.Asset != null;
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
                string version = Text(item, "Version"), game = Text(tested, "tld"), loader = Text(tested, "ml");
                bool beta = Flag(status, "beta") == true || ModVersion.Parse(version)?.IsPrerelease == true ||
                    DllPackage.PrereleaseLabel(tag) || DllPackage.PrereleaseLabel(file);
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
                    Updated: CatalogFilters.ParseUpdated(Text(item, "Updated")), Categories: categories.ToArray(),
                    HasCatalogError: !string.IsNullOrWhiteSpace(Text(item, "Error")), Beta: beta, Plugin: Text(item, "Type") == "plugin", Website: PublisherWebsite(Text(item, "ModUrl")))
                    { BrokenOverride = catalogBroken, CatalogGame = catalogGame,
                        RecordedTestStatus = working == true ? "Working" : working == false ? "Not Working" : null };
                if (item.TryGetProperty("Aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Array)
                {
                    var names = new List<string>();
                    foreach (var alias in aliases.EnumerateArray())
                        if (alias.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(alias.GetString()))
                            names.Add(alias.GetString().Trim());
                    entry = entry with { IdentityAliases = names.ToArray() };
                }
                string displayName = Text(item, "DisplayName");
                if (!string.IsNullOrWhiteSpace(displayName) && !string.Equals(displayName, name, StringComparison.OrdinalIgnoreCase))
                    entry = entry with { Name = displayName, CatalogAliases = new[] { name } };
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
            CatalogCompatibility.SameTestedLoaderRelease(entry.Loader, LoaderVersion);

        internal static Entry FindCatalogEntry(List<Entry> entries, ModRow row, string repository)
        {
            Entry best = default;
            int bestScore = 0;
            foreach (var entry in entries)
            {
                bool sameName = entry.MatchesCatalogName(row.Name, trimBang: true);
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

        internal static HashSet<string> CatalogPluginDependencies(List<Entry> catalog, ModRow row)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var version = ModVersion.Parse(row.Version);
            if (version == null) return result;
            SourceOptions? packageSource = null;
            foreach (var entry in catalog)
            {
                if (entry.Custom || entry.Dependencies == null || ModVersion.Parse(entry.Version) != version ||
                    !entry.MatchesCatalogName(row.Name)) continue;
                if (!string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase))
                {
                    if (!DllPackage.IsPackageArchive(entry.File) ||
                        (!row.ManagedFlatPackage && DllPackage.OwnedArchive(row) == null)) continue;
                    packageSource ??= Options(row);
                    if (packageSource.Value.Repository == null ||
                        !string.Equals(entry.Repository, packageSource.Value.Repository, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(entry.File, packageSource.Value.Asset, StringComparison.OrdinalIgnoreCase)) continue;
                }
                foreach (string dependency in entry.Dependencies)
                    if (catalog.Exists(candidate => candidate.Plugin &&
                        (candidate.MatchesCatalogName(dependency) ||
                         string.Equals(Path.GetFileNameWithoutExtension(candidate.File), dependency, StringComparison.OrdinalIgnoreCase))))
                        result.Add(dependency);
            }
            return result;
        }

        internal static IEnumerable<string> CatalogRequirements(List<Entry> catalog, ModRow row)
        {
            if (catalog.Count == 0) return null;
            var matched = MatchUnified(row, row.PreparedSource ?? Options(row), catalog, installedVersionOnly: true);
            return matched.UnifiedId != null ? CatalogRequiredNames(matched) : CatalogPluginDependencies(catalog, row);
        }

        internal static IEnumerable<string> CatalogRequiredNames(Entry entry)
        {
            foreach (string name in entry.Dependencies ?? Array.Empty<string>())
                if (entry.OptionalDependencies == null || !Array.Exists(entry.OptionalDependencies,
                    optional => string.Equals(name, optional, StringComparison.OrdinalIgnoreCase)))
                    yield return name;
        }

        internal static Dictionary<string, Version> RequiredDependencies(List<Entry> catalog, ModRow row,
            Inventory.DependencyMetadata metadata)
        {
            var required = metadata.Required;
            var supplemental = CatalogRequirements(catalog, row);
            if (supplemental != null)
            {
                foreach (string dependency in supplemental)
                    if (!string.IsNullOrWhiteSpace(dependency) && !metadata.Optional.Contains(dependency) &&
                        !required.ContainsKey(dependency))
                    {
                        if (ReferenceEquals(required, metadata.Required))
                            required = new Dictionary<string, Version>(required, StringComparer.OrdinalIgnoreCase);
                        required.Add(dependency, null);
                    }
            }
            return required;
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

        internal static string PublisherWebsite(string address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || !IsGithubUri(uri) ||
                uri.HostNameType != UriHostNameType.Dns || !uri.IdnHost.Contains('.') ||
                uri.IsLoopback || uri.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                uri.IdnHost == "github.com" || uri.IdnHost == "raw.githubusercontent.com")
                return null;
            if (uri.IdnHost is "nexusmods.com" or "www.nexusmods.com" &&
                !System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath, @"^/thelongdark/mods/[0-9]+/?$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return null;
            return uri.AbsoluteUri;
        }

        internal static bool MatchesManualPackage(Entry entry, ModRow row, string verifiedRepository, bool recheckOwnership = false) =>
            entry.RequiresMultipleFiles && !string.IsNullOrEmpty(verifiedRepository) &&
            !(IsManagerRow(row) && string.Equals(verifiedRepository, "gizlikodlar/TLDModManager", StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(entry.Repository, verifiedRepository, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
            entry.MatchesCatalogName(row.Name) && !OwnsReviewedStandalone(entry, row, recheckOwnership);

        internal static bool OwnsReviewedStandalone(Entry entry, ModRow row, bool recheckOwnership = false) =>
            entry.ArchiveAlternative.HasValue && ModVersion.Parse(row.Version) == ModVersion.Parse(entry.Version) &&
            (recheckOwnership
                ? DllPackage.RecheckStandaloneOwnership(DllPackage.PackageDirectories.Current, row, entry.UnifiedReleaseAsset.Size)
                : row.PackageIntegrity) is
                { State: DllPackage.PackageIntegrityState.Verified } integrity &&
            !integrity.Package.Plugin && !integrity.Package.Layout.SplitRelease && integrity.Package.Members.Count == 1 &&
            integrity.Package.Layout.Content == null && integrity.Package.Layout.PublishedTag == entry.Tag &&
            ModVersion.Parse(integrity.Package.Version) == ModVersion.Parse(entry.Version) &&
            string.Equals(integrity.Package.EntryPoint, entry.File, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(integrity.Package.Members[0].Hash, entry.UnifiedReleaseAsset.Digest, StringComparison.OrdinalIgnoreCase);

        private static string Text(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var field) &&
            field.ValueKind == JsonValueKind.String ? field.GetString() : null;

        private static async Task<Result> Resolve(ScheduledRow scheduled, Task<CatalogReport> snapshot,
            Task<List<Entry>> catalog, Task<List<Entry>> custom, Task<List<Entry>> extended, CancellationToken token,
            bool targeted = false, string defer = null)
        {
            var row = scheduled.Row;
            var observed = row.FileStamp;
            if (scheduled.Discovery is DiscoveredSource discovery)
            {
                var current = await snapshot.ConfigureAwait(false);
                if (!current.Statistics.Stale && await RecoverArchiveSource(row, current.Entries, scheduled.Revision,
                    allowNetwork: !targeted && defer == null, token).ConfigureAwait(false) is Result recovered)
                    return recovered with { ObservedFile = observed };
                // A warm release entry can promote a catalog match to the existing verified connection.
                // Discovery never schedules GitHub requests or downloads release payloads.
                var found = discovery.Entry;
                if (discovery.Error == null && DllPackage.Supports(row) && found.SingleDll &&
                    !found.RequiresMultipleFiles &&
                    string.Equals(found.File, row.File, StringComparison.OrdinalIgnoreCase))
                {
                    bool previous = DllPackage.CachedMetadataOnly.Value;
                    DllPackage.CachedMetadataOnly.Value = true;
                    try
                    {
                        string alias = DllPackage.IsLatestAlias(found.Tag) ? found.Tag : null;
                        var assets = DllPackage.CanUseCatalogComponentRelease(found)
                            ? new List<DllPackage.Asset> { await DllPackage.CatalogComponentRelease(found, token).ConfigureAwait(false) }
                            : await DllPackage.History(found.Repository, found.File, token,
                                exactTag: alias, catalogAliasVersion: found.Version).ConfigureAwait(false);
                        if (assets.Exists(asset => ModVersion.Parse(asset.Version) == ModVersion.Parse(row.Version)))
                        {
                            var verified = await Verify(row, found.Repository, "Catalog + installed SHA-256", catalog,
                                token, revision: scheduled.Revision, inferCatalogAlias: true).ConfigureAwait(false);
                            if (verified.Repository != null && verified.Assets.Count > 0)
                                return verified with { ObservedFile = observed, CatalogVersion = discovery.Version,
                                    VersionSource = discovery.VersionSource };
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
                        JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException)
                    { token.ThrowIfCancellationRequested(); }
                    finally { DllPackage.CachedMetadataOnly.Value = previous; }
                }
                return new Result(row, found.Repository, "Catalog identity match", new(), discovery.Error)
                    { Revision = scheduled.Revision, ObservedFile = observed, CatalogVersion = discovery.Version,
                        VersionSource = discovery.VersionSource, CatalogDiscovery = found.Repository == null ? null : found };
            }
            if (scheduled.Method is DisabledCheck or InstalledVersionUnsupported ||
                scheduled.Repository != null && !DllPackage.Supports(row) && DllPackage.OwnedArchive(row) == null &&
                !DllPackage.HasFlatOwnership(row) && !row.HasGeneratedComponents)
                return new Result(row, scheduled.Repository, scheduled.Method, new(),
                    scheduled.Method is DisabledCheck or InstalledVersionUnsupported ? scheduled.Method : DiscoveryPackageUnsupported)
                    { Revision = scheduled.Revision, ObservedFile = observed };
            Result result;
            if (scheduled.Repository != null && !IsManagerRow(row) && GetBinding(row) != null &&
                ExtendedCatalogVersion(row, Options(row, scheduled.Repository), await extended.ConfigureAwait(false)) is string stable)
                result = new Result(row, scheduled.Repository, "Community Catalog", new List<DllPackage.Asset>())
                    { CatalogVersion = stable, VersionSource = "Community Mods / GitHub stable metadata" };
            else if (scheduled.Repository != null && !IsManagerRow(row) && (!targeted || GetBinding(row) != null) &&
                CatalogVersionFor(row, Options(row, scheduled.Repository), await snapshot.ConfigureAwait(false)) is string version)
                result = new Result(row, scheduled.Repository, "Community catalog", new List<DllPackage.Asset>())
                    { CatalogVersion = version, VersionSource = "Community Mods / tldmods.net version" };
            else if (scheduled.Repository != null && !IsManagerRow(row) &&
                GetBinding(row) != null && CustomCatalogVersion(row, Options(row, scheduled.Repository),
                    await custom.ConfigureAwait(false)) is string customVersion)
                result = new Result(row, scheduled.Repository, "Custom catalog", new List<DllPackage.Asset>())
                    { CatalogVersion = customVersion, VersionSource = "gizlikodlar's collection" };
            else
            {
                bool previous = DllPackage.CachedMetadataOnly.Value;
                DllPackage.CachedMetadataOnly.Value = defer != null;
                try
                {
                    result = targeted && scheduled.Repository == null && scheduled.Method == "Unknown" &&
                        (await snapshot.ConfigureAwait(false)).Statistics.Stale
                        ? new Result(row, null, scheduled.Method, new List<DllPackage.Asset>(), defer ?? CheckDeferred)
                        : await ResolveSource(scheduled, catalog, token, defer, freshOnly: targeted).ConfigureAwait(false);
                }
                finally { DllPackage.CachedMetadataOnly.Value = previous; }
            }
            if (result.Error == null && ModVersion.Parse(row.Version) is ModVersion installed &&
                ModVersion.Parse(result.CatalogVersion) is ModVersion listed && listed < installed &&
                result.Repository != null && GetBinding(row) != null)
                result = result with { GitHubConfirmsCurrent = await CachedGitHubConfirmsInstalled(row,
                    Options(row, result.Repository), installed, await extended.ConfigureAwait(false), token).ConfigureAwait(false) };
            return result with { Revision = scheduled.Revision, ObservedFile = observed };
        }

        private static async Task<bool> CachedGitHubConfirmsInstalled(ModRow row, SourceOptions options,
            ModVersion installed, List<Entry> extended, CancellationToken token)
        {
            if (options.Prereleases || options.Component || installed.IsPrerelease ||
                !string.Equals(options.Asset, row.File, StringComparison.OrdinalIgnoreCase) ||
                !DllPackage.Supports(row) || row.ManagedFlatPackage || DllPackage.OwnedArchive(row) != null)
                return false;

            try
            {
                string digest = DllPackage.DiscoveryDigest(row.Path);
                string stableTag = null;
                foreach (var entry in extended)
                {
                    if (entry.GitHubTag == null || entry.Custom || entry.Blocked || entry.Beta ||
                        entry.RequiresMultipleFiles || entry.HasCatalogError || entry.CatalogError != null ||
                        !string.Equals(entry.Repository, options.Repository, StringComparison.OrdinalIgnoreCase) ||
                        !entry.MatchesCatalogName(row.Name) ||
                        !string.Equals(entry.File, options.Asset, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(entry.GitHubAsset, options.Asset, StringComparison.OrdinalIgnoreCase) ||
                        !ManagerMod.MatchesCatalogAuthor(entry.Author, row.RepositoryIdentity?.Author)) continue;
                    if (ModVersion.Parse(entry.GitHubStable) != installed ||
                        !string.Equals(entry.GitHubDigest, digest, StringComparison.OrdinalIgnoreCase) ||
                        (options.AliasTag != null && options.AliasTag != entry.GitHubTag) ||
                        !entry.GitHubTag.StartsWith(options.TagPrefix ?? "", StringComparison.Ordinal) ||
                        (stableTag != null && stableTag != entry.GitHubTag))
                        return false;
                    stableTag = entry.GitHubTag;
                }

                bool previous = DllPackage.CachedMetadataOnly.Value;
                DllPackage.CachedMetadataOnly.Value = true;
                try
                {
                    var releases = await DllPackage.History(options.Repository, options.Asset, token,
                        options.TagPrefix).ConfigureAwait(false);
                    return !releases.Exists(asset => ModVersion.Parse(asset.Version) > installed) &&
                        releases.Exists(asset => !asset.SharedRepository && !asset.HasCompanionAssets &&
                            !asset.MissingPublishedChecksum && asset.Digest == digest &&
                            ModVersion.Parse(asset.Version) == installed &&
                            (options.AliasTag == null || options.AliasTag ==
                                Uri.UnescapeDataString(asset.Url.Segments[^2].TrimEnd('/'))));
                }
                catch (DllPackage.ReleaseMetadataUnavailable) { return stableTag != null; }
                finally { DllPackage.CachedMetadataOnly.Value = previous; }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or JsonException)
            { return false; }
        }

        internal static string ExtendedCatalogVersion(ModRow row, SourceOptions options, List<Entry> entries)
        {
            if (options.Component || options.Repository == null || options.Prereleases || options.AliasTag != null) return null;
            if (DllPackage.IsPackageArchive(options.Asset))
                return CatalogArchiveVersion(row, options, entries, extended: true);
            if (!string.IsNullOrEmpty(options.TagPrefix)) return null;
            string candidate = null;
            foreach (var entry in entries)
            {
                if (!string.Equals(entry.Repository, options.Repository, StringComparison.OrdinalIgnoreCase) ||
                    !entry.MatchesCatalogName(row.Name)) continue;
                if (DllPackage.HasSeparateCatalogVersion(entry) &&
                    (string.Equals(entry.File, options.Asset, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(entry.GitHubAsset, options.Asset, StringComparison.OrdinalIgnoreCase))) return null;
                if (entry.GitHubStable == null || entry.Blocked || entry.RequiresMultipleFiles || entry.HasCatalogError ||
                    !string.Equals(entry.GitHubAsset, options.Asset, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(entry.GitHubAsset, row.File, StringComparison.OrdinalIgnoreCase)) continue;
                if (candidate != null && ModVersion.Parse(candidate) != ModVersion.Parse(entry.GitHubStable)) return null;
                candidate = entry.GitHubStable;
            }
            return candidate;
        }

        internal static string CustomCatalogVersion(ModRow row, SourceOptions options, List<Entry> entries)
        {
            if (options.Component || options.Repository == null || options.Prereleases || options.AliasTag != null ||
                !string.IsNullOrEmpty(options.TagPrefix)) return null;
            if (DllPackage.IsPackageArchive(options.Asset))
                return CatalogArchiveVersion(row, options, entries, extended: false);
            if (!string.Equals(options.Asset, row.File, StringComparison.OrdinalIgnoreCase)) return null;
            string version = null;
            foreach (var entry in entries)
            {
                if (entry.Beta || !entry.SingleDll || !string.Equals(entry.Repository, options.Repository, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) ||
                    !entry.MatchesCatalogName(row.Name)) continue;
                if (version != null && ModVersion.Parse(version) != ModVersion.Parse(entry.Version)) return null;
                version = entry.Version;
            }
            return version;
        }

        internal static Entry ImportCatalogEntry(ModRow row, List<Entry> entries)
        {
            Entry match = default;
            foreach (var entry in entries)
            {
                if (entry.Repository == null || entry.File == null || entry.RequiresMultipleFiles || entry.HasCatalogError ||
                    entry.CatalogError != null || entry.Beta || entry.Tag == null ||
                    ModVersion.Parse(entry.Tag) == null || ModVersion.Parse(entry.Tag) != ModVersion.Parse(entry.Version) ||
                    !entry.MatchesCatalogName(row.Name) ||
                    !string.Equals(entry.File, Path.GetFileNameWithoutExtension(row.File) + "-v" + entry.Version + ".zip",
                        StringComparison.OrdinalIgnoreCase)) continue;
                if (match.Repository != null && (match.Repository != entry.Repository || match.File != entry.File))
                    return default;
                match = entry;
            }
            return match;
        }
        internal static string CatalogVersionFor(ModRow row, SourceOptions options, CatalogReport catalog)
        {
            if (options.Component || catalog.Statistics.Stale || options.Repository == null || options.Prereleases)
                return null;
            if (DllPackage.IsPackageArchive(options.Asset))
                return options.AliasTag == null ? CatalogArchiveVersion(row, options, catalog.Entries, extended: false) : null;
            if (!string.IsNullOrEmpty(options.TagPrefix)) return null;

            if (CatalogComponentFor(row, options, catalog.Entries) is Entry component)
                return component.Version;
            if (!string.Equals(options.Asset, row.File, StringComparison.OrdinalIgnoreCase)) return null;
            string version = null;
            foreach (var entry in catalog.Entries)
            {
                if (!string.Equals(entry.Repository, options.Repository, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) ||
                    !entry.MatchesCatalogName(row.Name))
                    continue;
                var parsed = ModVersion.Parse(entry.Version);
                if ((options.AliasTag != null && !string.Equals(options.AliasTag, entry.Tag, StringComparison.Ordinal)) ||
                    (!entry.SingleDll && !entry.LatestAsset && !DllPackage.IsLatestAlias(entry.Tag)) ||
                    entry.RequiresMultipleFiles || entry.HasCatalogError || entry.CatalogError != null || entry.Beta ||
                    parsed == null || parsed.IsPrerelease ||
                    (entry.Tag != null && !DllPackage.IsLatestAlias(entry.Tag) && ModVersion.Parse(entry.Tag) != parsed) ||
                    (version != null && ModVersion.Parse(version) != parsed))
                    return null;
                version = entry.Version;
            }
            return version;
        }

        private static string CatalogArchiveVersion(ModRow row, SourceOptions options, List<Entry> entries, bool extended)
        {
            DllPackage.ArchiveLayout package;
            try { package = DllPackage.OwnedArchive(row) ?? DllPackage.ReadInstalledFlat(row); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
            return CatalogArchiveVersion(row, options, entries, extended, package);
        }

        internal static string CatalogArchiveVersion(ModRow row, SourceOptions options, List<Entry> entries, bool extended,
            DllPackage.ArchiveLayout package)
        {
            var installed = ModVersion.Parse(row.Version);
            if (installed == null || installed.IsPrerelease || package?.ArchiveHash?.Length != 64 ||
                !Array.TrueForAll(package.ArchiveHash.ToCharArray(), Uri.IsHexDigit) || package.Version != row.Version ||
                !string.Equals(package.Main, row.File, StringComparison.OrdinalIgnoreCase) ||
                (package.PublishedTag != null && ArchiveTagVersion(package.PublishedTag) != installed) ||
                (package.Flat && package.PublishedTag == null) ||
                (!string.IsNullOrEmpty(options.TagPrefix) &&
                    (options.TagPrefix != "v." || package.PublishedTag?.StartsWith("v.", StringComparison.OrdinalIgnoreCase) != true)))
                return null;

            string candidate = null;
            foreach (var entry in entries)
            {
                if (!string.Equals(entry.Repository, options.Repository, StringComparison.OrdinalIgnoreCase) ||
                    !MatchesOwnedArchiveIdentity(row, entry)) continue;
                string versionText = extended ? entry.GitHubStable : entry.Version;
                string asset = extended ? entry.GitHubAsset : entry.File;
                var version = ModVersion.Parse(versionText);
                bool sameAsset = string.Equals(asset, options.Asset, StringComparison.OrdinalIgnoreCase);
                // The legacy folder layout also supports the original <DLL>-v<version>.zip convention.
                bool versionedAsset = !package.Flat && version != null &&
                    string.Equals(options.Asset, $"{Path.GetFileNameWithoutExtension(row.File)}-v{package.Version}.zip",
                        StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(asset, $"{Path.GetFileNameWithoutExtension(row.File)}-v{versionText}.zip",
                        StringComparison.OrdinalIgnoreCase);
                if (!sameAsset && !versionedAsset) continue;
                if (version == null || version.IsPrerelease || entry.Beta || entry.Blocked ||
                    entry.RequiresMultipleFiles || entry.HasCatalogError || entry.CatalogError != null ||
                    DllPackage.HasSeparateCatalogVersion(entry) ||
                    (!extended && !entry.Custom && (ArchiveTagVersion(entry.Tag) != version ||
                        (!string.IsNullOrEmpty(options.TagPrefix) && entry.Tag?.StartsWith(options.TagPrefix, StringComparison.OrdinalIgnoreCase) != true))) ||
                    (package.PublishedTag == null && !versionedAsset) ||
                    (candidate != null && ModVersion.Parse(candidate) != version))
                    return null;
                candidate = versionText;
            }
            return candidate;
        }

        private static Entry? CatalogComponentFor(ModRow row, SourceOptions options, List<Entry> entries)
        {
            if (options.Prereleases || !string.IsNullOrEmpty(options.TagPrefix) ||
                DllPackage.IsLatestAlias(options.AliasTag) || row.RepositoryIdentity == null ||
                !string.Equals(options.Asset, row.RepositoryIdentity.Assembly + ".dll", StringComparison.OrdinalIgnoreCase))
                return null;

            Entry? match = null;
            foreach (var entry in entries)
            {
                if (!string.Equals(entry.Repository, options.Repository, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(entry.File, options.Asset, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(entry.Name) ||
                    !entry.MatchesNormalizedCatalogName(ManagerMod.NormalizeCatalogName(row.Name)))
                    continue;
                if (!DllPackage.CanUseCatalogComponentRelease(entry) ||
                    !ManagerMod.MatchesCatalogAuthor(entry.Author, row.RepositoryIdentity.Author) ||
                    match is Entry previous && (previous.Tag != entry.Tag || ModVersion.Parse(previous.Version) != ModVersion.Parse(entry.Version)))
                    return null;
                match = entry;
            }
            return match;
        }

        internal static Task<Result> VerifyOnDemand(ModRow row, string repository, List<Entry> catalog,
            long revision, CancellationToken token) =>
            ResolveSource(new ScheduledRow(row, repository, "Saved GitHub connection", revision),
                Task.FromResult(catalog), token);

        private static async Task<Result> ResolveSource(ScheduledRow scheduled, Task<List<Entry>> catalog, CancellationToken token, string defer = null, bool freshOnly = false)
        {
            var row = scheduled.Row;
            string repository = scheduled.Repository;
            if (repository == null) return new Result(row, null, scheduled.Method, new List<DllPackage.Asset>());
            try
            {
                var result = await Verify(row, repository, scheduled.Method, catalog, token, revision: scheduled.Revision)
                    .ConfigureAwait(false);
                if (result.Repository == null && scheduled.Method == "Saved GitHub connection")
                    return new Result(row, repository, scheduled.Method, new List<DllPackage.Asset>(), result.Method);
                return result;
            }
            catch (DllPackage.ReleaseMetadataUnavailable)
            {
                return new Result(row, repository, scheduled.Method, new List<DllPackage.Asset>(), defer ?? CheckDeferred);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
                JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException)
            {
                token.ThrowIfCancellationRequested();
                return freshOnly
                    ? new Result(row, repository, scheduled.Method, new List<DllPackage.Asset>(), SourceError(error))
                    : ReadVerifiedCache(row, repository, SourceError(error));
            }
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

        private static async Task<Result> Verify(ModRow row, string repo, string method, Task<List<Entry>> catalog,
            CancellationToken token, SourceOptions? proposed = null, Action<ConnectionReview> review = null, long? revision = null,
            bool inferCatalogAlias = false)
        {
            if (row.Content != null)
            {
                if (!string.Equals(row.Content.Repository, repo, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The repository does not match the managed ModComponent publisher.");
                string hash = DllPackage.Digest(row.Path);
                var owned = DllPackage.ReadInstalledFlat(row);
                if (owned?.Files.Find(file => file.Relative == row.File).Hash != hash)
                    throw new IOException("The installed ModComponent differs from its ownership record.");
                string publishedHash = row.Content.ArchiveAsset == null ? hash : owned.ArchiveHash;
                var releases = await DllPackage.History(repo, row.Content.ArchiveAsset ?? row.File, token, reviewMissingChecksum: false);
                var contentEntries = await catalog.ConfigureAwait(false);
                for (int i = 0; i < releases.Count; i++)
                {
                    var asset = releases[i];
                    var published = contentEntries.Find(entry => string.Equals(entry.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
                        ModVersion.Parse(entry.Version) == ModVersion.Parse(asset.Version));
                    releases[i] = asset with
                    {
                        MatchesInstalled = asset.Digest == publishedHash && ModVersion.Parse(asset.Version) == ModVersion.Parse(row.Version),
                        CatalogBlocked = published.Blocked, CatalogCompatible = !published.Blocked && TestedHere(published),
                        TestedLoader = published.Loader
                    };
                }
                return new Result(row, repo, method, releases) { InstalledDigest = hash, Revision = revision ?? SourceRevision(row) };
            }
            var options = proposed ?? Options(row, repo);
            string aliasVersion = null;
            Entry? component = null;
            if ((proposed.HasValue || inferCatalogAlias || options.AliasTag != null) && !IsManagerRow(row) &&
                !options.Prereleases && string.IsNullOrEmpty(options.TagPrefix))
            {
                var catalogEntries = await catalog.ConfigureAwait(false);
                component = CatalogComponentFor(row, options, catalogEntries);
                var candidates = catalogEntries.FindAll(entry => entry.MatchesCatalogName(row.Name, trimBang: true));
                var match = DiscoverCatalogSource(row, IndexDiscoveryEntries(candidates, new()));
                var publisher = match.Entry;
                if (match.Error == null && DllPackage.IsLatestAlias(publisher.Tag) &&
                    string.Equals(publisher.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(publisher.File, options.Asset, StringComparison.OrdinalIgnoreCase) &&
                    (options.AliasTag == null || options.AliasTag == publisher.Tag))
                {
                    options = options with { AliasTag = publisher.Tag };
                    aliasVersion = publisher.Version;
                }
            }
            else if (!IsManagerRow(row) && catalog.IsCompletedSuccessfully)
                component = CatalogComponentFor(row, options, catalog.Result);
            if (component is Entry componentEntry) options = options with { AliasTag = componentEntry.Tag };
            else if (DllPackage.IsStableReleaseTag(options.AliasTag))
                return new Result(row, repo, method, new(), "The catalog no longer gives an unambiguous version for this release asset.");
            var package = DllPackage.OwnedArchive(row) ?? DllPackage.ReadInstalledFlat(row);
            string current = proposed.HasValue ? DllPackage.Digest(row.Path) : DllPackage.DiscoveryDigest(row.Path);
            string verifiedHash = current;
            if (package != null)
            {
                var dll = package.Files.Find(file => file.Relative == package.Main);
                if (dll.Hash != current || package.ArchiveHash == null)
                    return new Result(row, null, "The installed package could not be matched to its release.", new List<DllPackage.Asset>());
                verifiedHash = package.ArchiveHash;
            }
            string rejectedAsset = null;
            var installed = ModVersion.Parse(row.Version);
            bool verifyInstalledPreview = !IsManagerRow(row) && installed?.IsPrerelease == true;
            var assets = component is Entry selected
                ? new List<DllPackage.Asset> { await DllPackage.CatalogComponentRelease(selected, token).ConfigureAwait(false) }
                : await DllPackage.History(repo, options.Asset, token, options.TagPrefix, options.Prereleases || verifyInstalledPreview,
                    exactTag: options.AliasTag, catalogAliasVersion: aliasVersion ?? row.Version, archiveVersion: package?.Version,
                    rejectedAsset: reason => rejectedAsset ??= reason, reviewMissingChecksum: !IsManagerRow(row) && !proposed.HasValue).ConfigureAwait(false);
            if (package != null)
            {
                if (package.Flat) assets.RemoveAll(asset => asset.MissingPublishedChecksum);
                if (package.SplitRelease) assets.RemoveAll(asset => asset.Companion == null);
                string pinnedTag = package.PublishedTag;
                if (pinnedTag == null && !assets.Exists(asset => asset.PackageDigest == verifiedHash))
                {
                    var matching = FindOwnedArchiveSource(row, package, await catalog.ConfigureAwait(false));
                    if (string.Equals(matching.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(matching.File, options.Asset, StringComparison.OrdinalIgnoreCase))
                        pinnedTag = matching.Tag;
                }
                if (pinnedTag != null && !assets.Exists(asset => asset.PackageDigest == verifiedHash))
                {
                    var pinned = await DllPackage.History(repo, options.Asset, token, options.TagPrefix, prereleases: true,
                        exactTag: pinnedTag).ConfigureAwait(false);
                    assets.AddRange(pinned.FindAll(asset => (!package.SplitRelease || asset.Companion.HasValue) && asset.PackageDigest == verifiedHash)
                        .ConvertAll(asset => asset with { Version = row.Version }));
                }
            }
            if (!IsManagerRow(row) && package == null && component == null &&
                (options.Component || proposed.HasValue || (GetBinding(row) != null &&
                 (assets.Exists(asset => asset.SharedRepository || (asset.Digest == verifiedHash &&
                      ModVersion.Parse(asset.Version) != ModVersion.Parse(row.Version))) ||
                  !string.Equals(options.Asset, row.File, StringComparison.OrdinalIgnoreCase)))))
            {
                options = options with { Component = true };
                assets = await ResolveComponentVersions(row, verifiedHash, assets, token).ConfigureAwait(false);
            }
            if (verifyInstalledPreview)
            {
                var exactPreview = MatchUnified(row, options, await catalog.ConfigureAwait(false), installedPreviewOnly: true);
                if (HasUnifiedPackagePlan(exactPreview) && exactPreview.UnifiedReleaseAsset.PackageDigest == verifiedHash &&
                    !assets.Exists(asset => asset.PackageDigest == verifiedHash && ModVersion.Parse(asset.Version) == installed))
                    assets.Add(exactPreview.UnifiedReleaseAsset);
            }
            if (!options.Prereleases)
                assets.RemoveAll(asset => (asset.Prerelease || ModVersion.Parse(asset.Version)?.IsPrerelease == true) &&
                    (!verifyInstalledPreview || asset.PackageDigest != verifiedHash || ModVersion.Parse(asset.Version) != installed));
            if (!IsManagerRow(row))
                for (int i = 0; i < assets.Count; i++)
                {
                    var asset = assets[i];
                    if (asset.PackageDigest == verifiedHash &&
                        IsReviewedVersion(row, current, repo, options.Asset, asset.Version))
                        assets[i] = asset with { Version = row.Version };
                }
            bool exact = assets.Exists(asset => ModVersion.Parse(asset.Version) == installed && asset.PackageDigest == verifiedHash);
            bool sameVersion = assets.Exists(asset => ModVersion.Parse(asset.Version) == installed);
            bool manager = IsManagerRow(row);
            if (!exact) assets.RemoveAll(asset => asset.MissingPublishedChecksum);
            if (exact && options.Component)
                assets.RemoveAll(asset => asset.Digest != verifiedHash && ModVersion.Parse(asset.Version) == installed);
            if (manager) assets = SelectManagerReleaseChannel(assets, installed, verifiedHash);
            assets = SelectUniqueVersions(assets);
            // Fetch known Releases data while an expired catalog is being refreshed.
            // Publish and persist only after compatibility and package policy have been applied.
            var entries = await catalog.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var candidate = default(DllPackage.Asset);
            if (!exact)
            {
                bool singleDll = !manager && package == null && DllPackage.Supports(row) &&
                    !entries.Exists(entry => entry.RequiresMultipleFiles &&
                        string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
                        entry.MatchesCatalogName(row.Name));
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
                        ? rejectedAsset ?? "No verifiable assets match. Check the asset name and tag prefix."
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
                    (entry.File.Equals(row.File, StringComparison.OrdinalIgnoreCase) || (package != null &&
                    string.Equals(entry.File, options.Asset.Replace(package.Version, asset.Version, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase))) &&
                    ModVersion.Parse(entry.Version) == ModVersion.Parse(asset.Version));
                var published = entries.Find(entry => string.Equals(entry.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
                    ModVersion.Parse(entry.Version) == ModVersion.Parse(asset.Version));
                assets[i] = asset with { TestedLoader = published.Loader ?? "", CatalogCompatible = compatible && !blocked, CatalogBlocked = blocked,
                    MatchesInstalled = ModVersion.Parse(asset.Version) == ModVersion.Parse(row.Version) && asset.PackageDigest == verifiedHash };
            }
            if (!exact) assets.RemoveAll(asset => asset.Digest != candidate.Digest ||
                ModVersion.Parse(asset.Version) != ModVersion.Parse(candidate.Version));

            var result = new Result(row, repo, exact ? method : "User-approved GitHub connection", assets)
                { InstalledDigest = current };
            if (!exact && review != null)
            {
                review(new ConnectionReview(result with { Revision = revision }, options, current, candidate));
                return result;
            }

            bool saved;
            lock (RegistryLock)
            {
                saved = SaveBinding(row, repo, exact && row.State == ModState.Enabled ? current : null, options,
                    proposed.HasValue, expectedRevision: revision);
                if (saved) result = result with { Revision = SourceRevision(row) };
            }
            if (saved) WriteVerifiedCache(row, options, current, assets);
            else if (proposed.HasValue) throw new IOException("The GitHub connection changed during verification. Verify again.");
            return result;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Installed, string Asset), string>
            ComponentVersions = new();

        internal static async Task<List<DllPackage.Asset>> ResolveComponentVersions(ModRow row, string installedHash,
            List<DllPackage.Asset> assets, CancellationToken token)
        {
            var result = new List<DllPackage.Asset>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            assets.Sort((left, right) => Comparer<ModVersion>.Default.Compare(ModVersion.Parse(right.Version), ModVersion.Parse(left.Version)));
            bool inspected = false;
            foreach (var asset in assets)
            {
                if (asset.Digest == null || !seen.Add(asset.Digest)) continue;
                string version;
                var key = (installedHash, asset.Digest);
                if (asset.Digest == installedHash) version = row.Version;
                else if (!ComponentVersions.TryGetValue(key, out version))
                {
                    if (inspected || DllPackage.CachedMetadataOnly.Value) continue;
                    inspected = true;
                    version = await DllPackage.ReadVerifiedComponentVersion(row, asset, token).ConfigureAwait(false);
                    if (ComponentVersions.Count < 512) ComponentVersions.TryAdd(key, version);
                }
                inspected = true;
                if (!string.IsNullOrEmpty(version))
                    result.Add(asset with { Version = version,
                        Prerelease = asset.Prerelease || ModVersion.Parse(version)?.IsPrerelease == true });
            }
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
            long revision;
            lock (RegistryLock)
            {
                if (!SaveBinding(row, review.Options.Repository, null, review.Options, true,
                    ApprovalPrefix(review.Options, review.InstalledHash) + review.Candidate.Digest, review.Result.Revision))
                    throw new IOException("The GitHub connection changed during verification. Verify again.");
                revision = SourceRevision(row);
            }
            WriteVerifiedCache(row, review.Options, review.InstalledHash, review.Result.Assets);
            return review.Result with { Revision = revision };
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

        private static readonly object VerifiedCacheLock = new();
        private static readonly Dictionary<string, VerifiedCache> persistedCaches = new();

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
                string key = Key(row);
                string fingerprint = CacheFingerprint(options);
                lock (VerifiedCacheLock)
                {
                    bool seen = persistedCaches.TryGetValue(key, out var saved);
                    if (seen && saved.Fingerprint == fingerprint && saved.InstalledDigest == hash &&
                        SameAssets(saved.Assets, assets)) return;
                    string path = CachePath(row);
                    var updated = new VerifiedCache
                        { Fingerprint = fingerprint, InstalledDigest = hash, Assets = new(assets) };
                    string json = JsonSerializer.Serialize(updated);
                    if (seen || !File.Exists(path) || File.ReadAllText(path) != json)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        string temporary = path + "." + Guid.NewGuid().ToString("N");
                        try
                        {
                            File.WriteAllText(temporary, json);
                            File.Move(temporary, path, true);
                        }
                        finally { File.Delete(temporary); }
                    }
                    if (persistedCaches.Count >= 2048 && !seen) persistedCaches.Clear();
                    persistedCaches[key] = updated;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        private static bool SameAssets(List<DllPackage.Asset> left, List<DllPackage.Asset> right)
        {
            if (left.Count != right.Count) return false;
            for (int i = 0; i < left.Count; i++)
                if (left[i] != right[i]) return false;
            return true;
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
                else if (previous.Prerelease == asset.Prerelease && (previous.PackageDigest != asset.PackageDigest || asset.MissingPublishedChecksum && previous.Url != asset.Url))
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
            RefreshRegistry();
            string extension = DllPackage.ConnectionAssetExtension(row) ??
                throw new IOException("This installation has no verifiable publisher asset.");
            var (repo, tag) = ParseReleaseAddress(input);
            if (repo == null) throw new IOException("Enter a GitHub repository or release URL.");
            var options = new SourceOptions(repo, asset.Trim(), prefix.Trim(), prereleases, DllPackage.IsLatestAlias(tag) ? tag : null);
            if (!options.Asset.EndsWith(extension, StringComparison.OrdinalIgnoreCase) || options.Asset != Path.GetFileName(options.Asset) ||
                options.Asset.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new IOException($"Enter the exact {extension} release asset name.");
            if (row.ContentOnly)
                return await ConnectContent(row, options, tag, token).ConfigureAwait(false);
            var next = MatchUnified(row, options with { Prereleases = false }, entries);
            if (HasUnifiedPackagePlan(next) && next.VerifiedPredecessors != null &&
                ModVersion.Parse(next.Version) > ModVersion.Parse(row.Version))
                return ConnectVerifiedSuccessor(row, options, next, token);
            if (next.UnifiedReleaseAsset.Digest == null)
            {
                var recorded = MatchRecordedCatalogSource(row, options, entries, next);
                if (recorded.UnifiedId != null && recorded.UnifiedReleaseAsset.Digest == null)
                {
                    long revision = SourceRevision(row);
                    token.ThrowIfCancellationRequested();
                    if (!Equals(row.FileStamp, DllPackage.ReadFileStamp(row.Path)) ||
                        !SaveBinding(row, recorded.Repository, null, options with { CatalogOnly = true },
                            true, expectedRevision: revision))
                        throw new IOException("The installed package or its connection changed. Verify again.");
                    return ResolveUnified(row, new CatalogReport(entries, new()), null);
                }
            }
            var result = await Verify(row, repo, "Manual GitHub connection + installed SHA-256", Task.FromResult(entries),
                token, options, review, SourceRevision(row)).ConfigureAwait(false);
            if (result.Repository == null) throw new IOException(result.Method);
            return result;
        }

        private static Result ConnectVerifiedSuccessor(ModRow row, SourceOptions options, Entry next, CancellationToken token)
        {
            long revision = SourceRevision(row);
            var package = DllPackage.OwnedArchive(row) ?? DllPackage.ReadInstalledFlat(row);
            var stamp = DllPackage.ReadFileStamp(row.Path);
            string installedDigest = DllPackage.Digest(row.Path);
            string packageDigest = package == null ? installedDigest : package.ArchiveHash;
            var predecessor = Array.Find(next.VerifiedPredecessors, previous =>
                ModVersion.Parse(previous.Version) == ModVersion.Parse(row.Version) &&
                UnifiedEquals(previous.Digest, packageDigest) &&
                (package?.PublishedTag == null || package.PublishedTag == previous.Tag));
            if (predecessor.Digest == null)
                throw new IOException($"Verified release {next.Version} is available, but the installed {row.Version} package " +
                    "could not be matched to a verified previous release.");
            if (package != null && (package.SplitRelease || !DllPackage.VerifyOwnedArchiveMembers(row, package, token)))
                throw new IOException("The installed package files do not match the recorded release. Verify or repair the package first.");
            token.ThrowIfCancellationRequested();
            if (!Equals(stamp, DllPackage.ReadFileStamp(row.Path)) ||
                !SaveBinding(row, options.Repository, installedDigest, options with { Asset = predecessor.File, AliasTag = null },
                    true, expectedRevision: revision))
                throw new IOException("The installed package or its connection changed during verification. Verify again.");
            return new Result(row, options.Repository, "Verified installed release and catalog update", new() { next.UnifiedReleaseAsset })
            {
                InstalledDigest = installedDigest, Revision = SourceRevision(row), ObservedFile = stamp,
                CatalogVersion = next.Version, VersionSource = "Unified Catalog / GitHub release", UnifiedPackage = next
            };
        }

        private static async Task<Result> ConnectContent(ModRow row, SourceOptions options, string tag, CancellationToken token)
        {
            long revision = SourceRevision(row);
            string observed = DllPackage.Digest(row.Path);
            var releases = await DllPackage.History(options.Repository, options.Asset, token,
                options.TagPrefix, options.Prereleases, exactTag: tag).ConfigureAwait(false);
            if (!releases.Exists(asset => asset.Digest == observed))
                throw new IOException("No published SHA-256 for the selected asset matches the installed ModComponent file.");
            await DllPackage.VerifyExistingComponent(row.Path, token).ConfigureAwait(false);
            if (DllPackage.Digest(row.Path) != observed)
                throw new IOException("The installed ModComponent file changed during verification.");
            if (!SaveBinding(row, options.Repository, null, options, true, expectedRevision: revision))
                throw new IOException("The repository settings changed during verification. Try again.");
            // A publisher connection does not adopt a content-only file or grant package operations.
            return new Result(row, options.Repository, "Verified ModComponent source", new()) { Revision = SourceRevision(row) };
        }

        internal static void RememberReviewedVersion(string file, string name, string digest, string repository,
            string asset, string expected, string actual)
        {
            if (digest == null || string.IsNullOrEmpty(repository) || string.IsNullOrEmpty(asset)) return;
            lock (RegistryLock)
            {
                RefreshRegistry();
                var values = new Dictionary<string, string>(ReadRegistry())
                {
                    [file + "|" + name + "|reviewed-version|" + digest] = string.Join("|", repository, asset, expected, actual)
                };
                WriteRegistry(values);
            }
        }

        internal static bool IsReviewedVersion(ModRow row, string digest, string repository, string asset, string expected)
        {
            if (digest == null || repository == null || asset == null || expected == null) return false;
            lock (RegistryLock)
            {
                return ReadRegistry().TryGetValue(Key(row) + "|reviewed-version|" + digest, out var approval) &&
                    string.Equals(approval, string.Join("|", repository, asset, expected, row.Version),
                        StringComparison.OrdinalIgnoreCase);
            }
        }

        private static string LoadKey(ModRow row, string repo, string digest) =>
            Key(row) + "|loaded|" + repo + "|" + GameVersion + "|" + LoaderVersion + "|" + digest;

        private static bool SaveBinding(ModRow row, string repo, string loadedDigest, SourceOptions options, bool manual,
            string approval = null, long? expectedRevision = null)
        {
            lock (RegistryLock)
            {
                if (manual) RefreshRegistry();
                var bindings = ReadRegistry();
                string key = Key(row);
                if (expectedRevision.HasValue && expectedRevision.Value != SourceRevision(row)) return false;
                string evidence = loadedDigest == null ? null : LoadKey(row, repo, loadedDigest);
                if (!manual && bindings.TryGetValue(key, out var disconnected) && disconnected == "") return false;
                if (!manual && bindings.TryGetValue(key, out string previous) && previous == repo &&
                    bindings.ContainsKey(key + "|asset") &&
                    (!options.Component || bindings.ContainsKey(key + "|component")) && (evidence == null || bindings.ContainsKey(evidence))) return true;
                if (!manual && registryStamp != GetRegistryStamp())
                {
                    RefreshRegistry();
                    return false;
                }
                var updated = new Dictionary<string, string>(bindings);
                if (approval != null) updated[key + "|approval"] = approval;
                else if (manual) updated.Remove(key + "|approval");
                updated[key] = repo;
                updated[key + "|asset"] = options.Asset;
                if (options.CatalogOnly) updated[key + "|catalog-only"] = "true";
                else updated.Remove(key + "|catalog-only");
                if (options.Component) updated[key + "|component"] = "true";
                else updated.Remove(key + "|component");
                updated[key + "|prefix"] = options.TagPrefix;
                updated[key + "|prereleases"] = options.Prereleases ? "true" : "false";
                if (options.AliasTag == null) updated.Remove(key + "|alias");
                else updated[key + "|alias"] = options.AliasTag;
                if (evidence != null) updated[evidence] = repo;
                if (WriteRegistry(updated) && manual) sourceRevisions[key] = ++revisionCounter;
                return true;
            }
        }

        private static bool WriteRegistry(Dictionary<string, string> bindings)
        {
            if (bindings.Count == registry.Count)
            {
                bool unchanged = true;
                foreach (var item in bindings)
                    if (!registry.TryGetValue(item.Key, out string value) || value != item.Value)
                    {
                        unchanged = false;
                        break;
                    }
                if (unchanged) return false;
            }
            Directory.CreateDirectory(DllPackage.Root);
            string temp = RegistryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(bindings));
                File.Move(temp, RegistryPath, true);
                registry = bindings;
                registryStamp = GetRegistryStamp();
                return true;
            }
            finally { File.Delete(temp); }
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
                return new SourceOptions(connected, asset ?? row.File, prefix ?? "", prereleases == "true", alias, data.ContainsKey(key + "|component"))
                    { CatalogOnly = data.ContainsKey(key + "|catalog-only") };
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
                RefreshRegistry();
                var data = new Dictionary<string, string>(ReadRegistry());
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
                data.Remove(key + "|catalog-only");
                if (WriteRegistry(data)) sourceRevisions[key] = ++revisionCounter;
            }
        }

        private static string RegistryPath => Path.Combine(DllPackage.Root, "Sources.json");
        private static string Key(ModRow row) => row.File + "|" + row.Name;
        private static Dictionary<string, string> registry;
        private static (bool Exists, long Size, DateTime Created, DateTime Written) registryStamp;
        private static readonly Dictionary<string, long> sourceRevisions = new();
        private static long revisionCounter;
        private static long registryReloadRevision;

        private static (bool, long, DateTime, DateTime) GetRegistryStamp()
        {
            string path = RegistryPath;
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
                    throw new IOException("The local source registry path is a directory.");
                var info = new FileInfo(path);
                return (true, info.Length, info.CreationTimeUtc, info.LastWriteTimeUtc);
            }
            catch (FileNotFoundException) { return default; }
            catch (DirectoryNotFoundException) { return default; }
        }

        internal static void RefreshRegistry()
        {
            lock (RegistryLock)
            {
                var stamp = GetRegistryStamp();
                if (registry != null && stamp == registryStamp) return;
                registry = stamp.Item1 ? LoadRegistryFile() : new();
                registryStamp = stamp;
                registryReloadRevision = ++revisionCounter;
                sourceRevisions.Clear();
            }
        }

        private static Dictionary<string, string> LoadRegistryFile() =>
            JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(RegistryPath)) ?? new();

        private static Dictionary<string, string> ReadRegistry()
        {
            if (registry == null) RefreshRegistry();
            return registry;
        }

        internal static long SourceRevision(ModRow row)
        {
            lock (RegistryLock)
            {
                ReadRegistry();
                return sourceRevisions.TryGetValue(Key(row), out var version) ? version : registryReloadRevision;
            }
        }

        internal static bool IsCurrent(Result result) =>
            !result.Revision.HasValue || result.Revision.Value == SourceRevision(result.Row);
        private static bool TryGetConfiguredBinding(ModRow row, out string repository)
        {
            lock (RegistryLock)
            {
                bool configured = ReadRegistry().TryGetValue(Key(row), out string repo);
                repository = configured ? Repository("https://github.com/" + repo) : null;
                return configured;
            }
        }

        private static string GetBinding(ModRow row) => TryGetConfiguredBinding(row, out string repository)
            ? repository : InstallReceipt(row).Repository;

        private static bool HasVerifiedInstalledBinding(ModRow row, SourceOptions options)
        {
            if (options.Repository == null || options.CatalogOnly || string.IsNullOrEmpty(row.Path)) return false;
            try
            {
                string digest = DllPackage.DiscoveryDigest(row.Path);
                lock (RegistryLock)
                    return ReadRegistry().TryGetValue(LoadKey(row, options.Repository, digest), out string repository) &&
                        UnifiedEquals(repository, options.Repository);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }

        internal static SourceOptions InstallReceipt(ModRow row, string expectedDigest = null)
        {
            try
            {
                string folder = Path.Combine(DllPackage.Root, "InstallSources");
                if (!Directory.Exists(folder) || string.IsNullOrEmpty(row.Path)) return default;
                string digest = expectedDigest ?? DllPackage.DiscoveryDigest(row.Path);
                if (digest.Length != 64 || !Array.TrueForAll(digest.ToCharArray(), Uri.IsHexDigit)) return default;
                string receipt = Path.Combine(folder, digest + ".txt");
                if (!File.Exists(receipt)) return default;
                if (expectedDigest != null && (new FileInfo(receipt).Length > 4096 ||
                    (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(receipt) & FileAttributes.ReparsePoint) != 0)) return default;
                string[] lines = File.ReadAllLines(receipt);
                if (lines.Length == 0) return default;
                string repository = Repository("https://github.com/" + lines[0].Trim());
                return new SourceOptions(repository, lines.Length > 1 ? lines[1] : row.File,
                    lines.Length > 2 ? lines[2] : "", lines.Length > 3 && lines[3] == "True",
                    lines.Length > 4 && (DllPackage.IsLatestAlias(lines[4]) || DllPackage.IsStableReleaseTag(lines[4])) ? lines[4] : null)
                    { PublishedTag = lines.Length > 5 && lines[5].Length > 0 ? lines[5] : null };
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
            var address = ParseCatalogDownloadAddress(input);
            return (address.Repository, address.Tag);
        }

        internal static (string Repository, string Tag, string Asset, bool Latest) ParseCatalogDownloadAddress(string input)
        {
            var repository = Repository(input);
            if (repository != null) return (repository, null, null, false);
            if (!Uri.TryCreate(input?.Trim(), UriKind.Absolute, out var uri) || !IsGithubUri(uri) ||
                uri.IdnHost != "github.com" || uri.Query.Length != 0 || uri.Fragment.Length != 0) return default;
            var parts = uri.AbsolutePath.Trim('/').Split('/');
            if (parts.Length < 3 || parts[2] != "releases") return default;
            repository = Repository("https://github.com/" + parts[0] + "/" + parts[1]);
            if (repository == null) return default;
            if (parts.Length == 3) return (repository, null, null, false);
            if (parts[3] == "latest")
            {
                if (parts.Length == 4) return (repository, null, null, true);
                if (parts.Length == 6 && parts[4] == "download")
                    return (repository, null, DecodeAsset(parts[5]), true);
                return default;
            }
            if (parts[3] == "tag" && parts.Length >= 5)
                return (repository, Uri.UnescapeDataString(string.Join("/", parts, 4, parts.Length - 4)), null, false);
            if (parts[3] == "download" && parts.Length == 6)
                return (repository, Uri.UnescapeDataString(parts[4]), DecodeAsset(parts[5]), false);
            return default;

            static string DecodeAsset(string segment)
            {
                string name = Uri.UnescapeDataString(segment);
                return name.IndexOfAny(new[] { '/', '\\' }) < 0 && name is not ("" or "." or "..") ? name : null;
            }
        }

        internal static Version Parse(string value)
        {
            if (!Version.TryParse(value?.TrimStart('v', 'V'), out var version)) return null;
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
        }
    }
}


