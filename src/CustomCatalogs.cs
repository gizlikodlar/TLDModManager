using System;
using System.Collections.Generic;
using System.IO;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private const string CommunitySource = "Community Mods";
        private const string UnifiedCatalogUrl = "https://raw.githubusercontent.com/gizlikodlar/TLDModCatalog/main/unified-catalog.json";
        private static readonly BrowseSource UnifiedCatalog = new("Unified Catalog", UnifiedCatalogUrl, true);
        private const string CollectionUrl = "https://raw.githubusercontent.com/gizlikodlar/TLDModCatalog/main/catalog.json";
        private const string ExtendedCommunityUrl =
            "https://raw.githubusercontent.com/gizlikodlar/TLDModCatalog/main/extended-community.json";
        private static readonly BrowseSource ExtendedCommunity = new(CommunitySource, ExtendedCommunityUrl, true);
        private static readonly BrowseSource Collection = new("gizlikodlar's collection", CollectionUrl, true);
        private readonly record struct BrowseSource(string Name, string Url, bool Enabled);
        private readonly record struct CatalogSync(DateTimeOffset? LastUpdate, DateTimeOffset? NextScheduled);
        private readonly record struct SourceResult(List<ReleaseChecks.Entry> Entries, DateTimeOffset RetryAt, bool Failed,
            string Origin = "network", int RawRequests = 1, List<ReleaseChecks.UnifiedMod> Identities = null,
            List<ReleaseChecks.Entry> BrowseEntries = null, CatalogSync Sync = default, BrowseLists EmbeddedBrowse = null,
            string RequestIssue = null, string CacheIssue = null);
        private sealed class BrowseLists
        {
            internal readonly List<ReleaseChecks.Entry> Community, Collection;

            internal BrowseLists(List<ReleaseChecks.Entry> community, List<ReleaseChecks.Entry> collection)
            {
                Community = community;
                Collection = collection;
            }
        }

        private static CatalogSync ReadCatalogSync(JsonElement root)
        {
            if (!root.TryGetProperty("sync", out var sync) || sync.ValueKind != JsonValueKind.Object) return default;
            return new(Read("lastSuccessfulUpdate"), Read("nextScheduledSync"));

            DateTimeOffset? Read(string name) => sync.TryGetProperty(name, out var field) &&
                field.ValueKind == JsonValueKind.String && field.TryGetDateTimeOffset(out var value) ? value : null;
        }
        private static readonly HttpClient CatalogHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly ConcurrentDictionary<string, Lazy<Task<SourceResult>>> CatalogRequests = new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, SourceResult> CatalogMemory = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SourceResult> sourceResults = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LoadingState> loadingSources = new(StringComparer.Ordinal);
        private List<ReleaseChecks.Entry> dependencyUnifiedEntries, dependencyLegacyEntries, combinedDependencyEntries;
        private List<ReleaseChecks.Entry> DependencyEntries
        {
            get
            {
                if (!CatalogMemory.TryGetValue(UnifiedCatalogUrl, out var unified) || unified.Entries.Count == 0)
                    return compatibilityEntries;
                // Use the projections from the same published snapshot. An older
                // Browse or release-check list must not reintroduce superseded providers.
                var legacy = compatibilityEntriesSource == UnifiedCatalogUrl ? unified.Entries :
                    compatibilityEntriesSource == ExtendedCommunityUrl && unified.EmbeddedBrowse != null
                        ? unified.EmbeddedBrowse.Community : compatibilityEntries;
                if (!ReferenceEquals(dependencyUnifiedEntries, unified.Entries) ||
                    !ReferenceEquals(dependencyLegacyEntries, legacy))
                {
                    dependencyUnifiedEntries = unified.Entries;
                    dependencyLegacyEntries = legacy;
                    combinedDependencyEntries = ReleaseChecks.SameDependencyCatalog(legacy, unified.Entries)
                        ? unified.Entries : CombineDependencyEntries(legacy, unified.Entries);
                    InvalidateDependencyDetails();
                }
                return combinedDependencyEntries;
            }
        }

        private static List<ReleaseChecks.Entry> CombineDependencyEntries(List<ReleaseChecks.Entry> legacy)
        {
            return CatalogMemory.TryGetValue(UnifiedCatalogUrl, out var unified)
                ? CombineDependencyEntries(legacy, unified.Entries) : legacy;
        }

        private static List<ReleaseChecks.Entry> CombineDependencyEntries(List<ReleaseChecks.Entry> legacy,
            List<ReleaseChecks.Entry> unified)
        {
            if (unified.Count == 0 || ReferenceEquals(legacy, unified)) return legacy;
            var entries = new List<ReleaseChecks.Entry>(unified);
            entries.AddRange(legacy);
            return entries;
        }
        private string selectedSource = ExtendedCommunityUrl;
        private ReleaseChecks.Entry PublisherCompatibility(ModRow row, string repository, string version)
        {
            var requested = ModVersion.Parse(version);
            if (requested == null || repository == null ||
                !sourceResults.TryGetValue(CollectionUrl, out var collection)) return default;
            return collection.Entries.Find(entry =>
                string.Equals(entry.Repository, repository, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
                entry.MatchesCatalogName(row.Name) &&
                ModVersion.Parse(entry.Version) == requested &&
                CatalogCompatibility.ParseVersion(entry.Game) != null);
        }
        private void SelectBrowseSource(string key)
        {
            if (selectedSource != key)
            {
                browseSourceViews[selectedSource] = (catalogSearch, catalogScroll);
                (catalogSearch, catalogScroll) = browseSourceViews.TryGetValue(key, out var view)
                    ? view : ("", Vector2.zero);
                wheelMotion[(int)ScrollSurface.Browse] = default;
            }
            selectedSource = key;
            if (key == ExtendedCommunityUrl && sourceResults.TryGetValue(key, out var current))
            {
                compatibilityEntries = current.Entries;
                compatibilityEntriesSource = key;
            }
            LoadBrowseSource(key == CollectionUrl ? Collection : ExtendedCommunity);
            RebuildBrowseSources();
        }

        private void LoadBrowseSource(BrowseSource source, bool refresh = false)
        {
            if (sourceResults.TryGetValue(source.Url, out var cached) && !refresh && cached.RetryAt > DateTimeOffset.UtcNow &&
                (!CatalogMemory.TryGetValue(UnifiedCatalogUrl, out var current) || current.EmbeddedBrowse == null ||
                    ReferenceEquals(cached.EmbeddedBrowse, current.EmbeddedBrowse) && cached.Failed == current.Failed &&
                    cached.RequestIssue == current.RequestIssue && cached.CacheIssue == current.CacheIssue)) return;
            if (!loadingSources.TryAdd(source.Url, LoadingState.Begin())) return;
            var token = shutdown.Token;
            long activityId = StartLauncherActivity(CatalogActivity);
            _ = Task.Run(async () =>
            {
                SourceResult result;
                try
                {
                    var unified = await ReadCurrentBrowseSource(UnifiedCatalog, refresh, token).ConfigureAwait(false);
                    if (unified.EmbeddedBrowse is BrowseLists lists)
                    {
                        var entries = source == Collection ? lists.Collection : lists.Community;
                        result = unified with { Entries = entries, BrowseEntries = entries };
                    }
                    else if (unified.Failed)
                        result = unified with { Entries = cached.Entries ?? new(), BrowseEntries = cached.BrowseEntries };
                    else
                    {
                        result = await SharedBrowseSource(source).WaitAsync(token).ConfigureAwait(false);
                        if (!unified.Failed)
                            result = result with { BrowseEntries = ProjectBrowseEntries(result.Entries,
                                unified.Entries, unified.Identities),
                                RawRequests = result.RawRequests + unified.RawRequests };
                    }
                }
                catch (OperationCanceledException)
                {
                    operationEvents.Enqueue(() => { loadingSources.Remove(source.Url); FinishLauncherActivity(activityId, false); });
                    return;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or HttpRequestException)
                {
                    result = new SourceResult(cached.Entries ?? new(), DateTimeOffset.UtcNow.AddMinutes(1), true,
                        RequestIssue: CatalogRequestIssue(error));
                }
                operationEvents.Enqueue(() =>
                {
                    loadingSources.Remove(source.Url);
                    sourceResults[source.Url] = result;
                    FinishLauncherActivity(activityId, !result.Failed);
                    if (result.Failed) ReportLauncherMessage(result.RequestIssue, MessageKind.Warning);
                    if (selectedSource == ExtendedCommunityUrl && source.Url == ExtendedCommunityUrl)
                    {
                        compatibilityEntries = result.Entries;
                        compatibilityEntriesSource = source.Url;
                        InvalidateDependencyDetails();
                    }
                    var browse = CanonicalBrowseEntries(result.BrowseEntries ?? result.Entries);
                    int aliases = 0, unresolved = 0;
                    foreach (var entry in browse)
                    {
                        aliases += entry.CatalogAliases?.Length ?? 0;
                        if (entry.UnifiedId == null && entry.BrowseCanonicalId == null) unresolved++;
                    }
                    LoggerInstance.Msg($"Browse source {source.Name}: {browse.Count} mod rows from {result.Entries.Count} source records, " +
                        $"{aliases} alternate names, {unresolved} without a verified catalog ID, {result.Origin}, " +
                        $"{result.RawRequests} direct JSON requests, 0 GitHub REST requests in the catalog reader.");
                    if (selectedSource == source.Url) RebuildBrowseSources();
                });
            });
        }

        internal static List<ReleaseChecks.Entry> ProjectBrowseEntries(List<ReleaseChecks.Entry> rows,
            List<ReleaseChecks.Entry> published, List<ReleaseChecks.UnifiedMod> identities) =>
            rows.ConvertAll(entry => SelectBrowseRelease(LinkBrowseIdentity(entry, identities), published, preferStable: true));

        internal static ReleaseChecks.Entry LinkBrowseIdentity(ReleaseChecks.Entry entry, List<ReleaseChecks.UnifiedMod> identities)
        {
            if (entry.UnifiedId != null || identities == null || string.IsNullOrEmpty(entry.Repository) ||
                string.IsNullOrEmpty(entry.File)) return entry;
            ReleaseChecks.UnifiedMod matched = default;
            foreach (var identity in identities)
            {
                if (!SameName(identity.Repository, entry.Repository) || !SameName(identity.Asset, entry.File) ||
                    !entry.MatchesCatalogName(identity.Name)) continue;
                if (matched.Id != null) return entry;
                matched = identity;
            }
            return matched.Id == null ? entry : entry with
            {
                BrowseCanonicalId = matched.Id,
                UnverifiedRelease = matched.UnverifiedStable,
                CatalogAliases = MergeCatalogAliases(entry.Name, entry.CatalogAliases, matched.Aliases)
            };
        }

        internal static ReleaseChecks.Entry SelectBrowseRelease(ReleaseChecks.Entry entry, List<ReleaseChecks.Entry> published,
            bool preferStable = false)
        {
            var current = ModVersion.Parse(entry.Version);
            if (current == null || entry.HasCatalogError || entry.CatalogError != null) return entry;
            ReleaseChecks.Entry best = default;
            foreach (var candidate in published)
            {
                if (candidate.UnifiedId == null || (!preferStable && candidate.Beta != entry.Beta) ||
                    !SameName(candidate.Repository, entry.Repository) ||
                    !((entry.UnifiedId ?? entry.BrowseCanonicalId) is string id ? candidate.UnifiedId == id :
                        entry.MatchesCatalogName(candidate.Name) &&
                        (!string.IsNullOrEmpty(entry.File)
                            ? SameName(candidate.File, entry.File) || SameName(candidate.UnifiedSelector, entry.File)
                            : entry.Tag != null && string.Equals(candidate.Tag, entry.Tag, StringComparison.Ordinal))) ||
                    ModVersion.Parse(candidate.Version) is not ModVersion version ||
                    (version < current && (!preferStable || candidate.Beta == entry.Beta) &&
                        !PinsBrowseVersion(entry, candidate, current))) continue;
                if (best.UnifiedId != null && best.UnifiedId != candidate.UnifiedId) return entry;
                if (best.UnifiedId == null || (preferStable && best.Beta && !candidate.Beta) ||
                    best.Beta == candidate.Beta && version > ModVersion.Parse(best.Version)) best = candidate;
                else if (best.Beta != candidate.Beta) continue;
                else if (version == ModVersion.Parse(best.Version) && best != candidate) return entry;
            }
            if (best.UnifiedId == null) return entry;
            bool changed = ModVersion.Parse(best.Version) != current;
            bool hasTest = best.Game != null || best.Status is "Working" or "Not Working" or "Not Tested" or "Still Working";
            bool verifiedPackage = ReleaseChecks.HasUnifiedPackagePlan(best);
            string status = entry.Blocked && entry.BrokenOverride ? "Not Working" :
                hasTest ? best.Status : !changed && entry.Status is "Working" or "Not Working" or "Still Working" ? entry.Status :
                CatalogCompatibility.ParseVersion(ReleaseChecks.GameVersion) == null ? "Unknown" : "Not Tested";
            return entry with
            {
                Version = best.Version, File = best.File, Tag = best.Tag, GitHubTag = best.GitHubTag,
                GitHubAsset = best.GitHubAsset, GitHubStable = best.GitHubStable, GitHubDigest = best.GitHubDigest,
                UnifiedId = best.UnifiedId, LatestAsset = false, Status = status,
                CatalogAliases = MergeCatalogAliases(entry.Name, entry.CatalogAliases, best.CatalogAliases, best.IdentityAliases),
                Game = hasTest || changed ? best.Game : entry.Game,
                Loader = hasTest || changed ? best.Loader : entry.Loader,
                RecordedTestStatus = hasTest || changed ? best.RecordedTestStatus : entry.RecordedTestStatus,
                Blocked = status == "Not Working",
                Eligible = best.Eligible && (entry.Eligible || verifiedPackage && !entry.Plugin && (entry.Custom || entry.Beta || changed)),
                Beta = best.Beta, Dependencies = best.Dependencies,
                SingleDll = best.SingleDll && (verifiedPackage || !entry.RequiresMultipleFiles),
                RequiresMultipleFiles = verifiedPackage ? best.RequiresMultipleFiles :
                    entry.RequiresMultipleFiles || best.RequiresMultipleFiles,
                PackageMembership = best.PackageMembership, UnifiedReleaseAsset = best.UnifiedReleaseAsset,
                ArchiveAlternative = best.ArchiveAlternative,
                UnifiedAssembly = best.UnifiedAssembly, InspectedAssetAssembly = best.InspectedAssetAssembly,
                VerifiedContentMembers = best.VerifiedContentMembers,
                IdentityAliases = best.IdentityAliases, RequiresDlc = best.RequiresDlc,
                Author = verifiedPackage ? best.Author ?? entry.Author : entry.Author,
                MinimumGame = best.MinimumGame, MaximumGame = best.MaximumGame,
                ResourceRoot = best.ResourceRoot,
                GameVariants = best.GameVariants,
                PackagePlanError = best.PackagePlanError,
                UnverifiedRelease = best.UnverifiedRelease ?? (!best.Beta ? entry.UnverifiedRelease : null),
                VerifiedPredecessors = best.VerifiedPredecessors,
                StableFallbackFor = best.StableFallbackFor,
                VerifiedTagVersion = best.VerifiedTagVersion,
                OptionalDependencies = best.OptionalDependencies,
                BuiltWithLoader = best.BuiltWithLoader, LoaderReference = best.LoaderReference,
                InspectedAssetHash = best.InspectedAssetHash, InspectedAssemblyVersion = best.InspectedAssemblyVersion,
                RequiredAssemblyVersions = best.RequiredAssemblyVersions, LoaderRequirements = best.LoaderRequirements,
                UnsupportedLoaderRequirement = best.UnsupportedLoaderRequirement
            };
        }

        private static bool PinsBrowseVersion(ReleaseChecks.Entry entry, ReleaseChecks.Entry candidate, ModVersion current) =>
            ReleaseChecks.HasUnifiedPackagePlan(candidate) && candidate.InspectedAssetAssembly != null &&
            (candidate.Tag == entry.Tag || ModVersion.Parse(candidate.Tag) == current || candidate.StableFallbackFor == current);

        private static Task<SourceResult> SharedBrowseSource(BrowseSource source, bool refresh = false)
        {
            if (CatalogRequests.TryGetValue(source.Url, out var active)) return active.Value;
            if (!refresh && CatalogMemory.TryGetValue(source.Url, out var recent) && recent.RetryAt > DateTimeOffset.UtcNow)
                return Task.FromResult(recent with { Origin = recent.Failed ? "stale memory cache" : "memory cache", RawRequests = 0 });
            return CatalogRequests.GetOrAdd(source.Url, _ => new Lazy<Task<SourceResult>>(
                () => RefreshBrowseSource(source, refresh))).Value;
        }

        private static async Task<SourceResult> ReadCurrentBrowseSource(BrowseSource source, bool refresh, CancellationToken token)
        {
            var result = await SharedBrowseSource(source, refresh).WaitAsync(token).ConfigureAwait(false);
            // A refresh can join a normal read while it is still opening the disk cache.
            return refresh && result.RawRequests == 0
                ? await SharedBrowseSource(source, true).WaitAsync(token).ConfigureAwait(false) : result;
        }

        private const int MaxCatalogBytes = 512 * 1024;

        private static string BrowseCachePath(BrowseSource source) =>
            Path.Combine(DllPackage.Root, "CustomCatalogCache",
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.Url))) + ".json");

        private static SourceResult? ReadBrowseDiskCache(BrowseSource source, out List<ReleaseChecks.Entry> last,
            out List<ReleaseChecks.UnifiedMod> identities, out CatalogSync sync, out BrowseLists embedded, out string issue)
        {
            last = null;
            identities = null;
            sync = default;
            embedded = null;
            issue = null;
            try
            {
                string path = BrowseCachePath(source);
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (file.Length > CatalogSizeLimit(source))
                {
                    issue = "The catalog cache exceeds its size limit.";
                    return null;
                }
                using var reader = new StreamReader(file);
                using var cached = JsonDocument.Parse(reader.ReadToEnd());
                var entries = ReadBrowseEntries(source, cached.RootElement, out var parsedIdentities);
                if (source == UnifiedCatalog)
                {
                    sync = ReadCatalogSync(cached.RootElement);
                    embedded = ReadEmbeddedBrowse(cached.RootElement, entries, parsedIdentities);
                }
                var expires = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).AddMinutes(5);
                var now = DateTimeOffset.UtcNow;
                if (expires > now.AddMinutes(5))
                {
                    issue = "The catalog cache has an invalid timestamp.";
                    return null;
                }
                last = entries;
                identities = parsedIdentities;
                if (expires > now)
                    return new(last, expires, false, "disk cache", 0, identities, Sync: sync, EmbeddedBrowse: embedded);
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                issue = error is JsonException or InvalidDataException
                    ? "The catalog cache is corrupt or uses an unsupported format."
                    : FileAccessIssue(error, "catalog cache", "read");
            }
            return null;
        }

        private static string FileAccessIssue(Exception error, string resource, string action) => error switch
        {
            JsonException or InvalidDataException => $"The {resource} is corrupt or uses an unsupported format.",
            UnauthorizedAccessException => $"Access to the {resource} was denied.",
            IOException when (error.HResult & 0xffff) is 32 or 33 => $"The {resource} is locked by another process.",
            _ => $"Could not {action} the {resource}."
        };

        private static string CatalogRequestIssue(Exception error) => error switch
        {
            HttpRequestException { StatusCode: { } code } => $"The catalog server returned HTTP {(int)code}.",
            OperationCanceledException => "The catalog request timed out.",
            JsonException or InvalidDataException => "The catalog server returned invalid data.",
            UnauthorizedAccessException => FileAccessIssue(error, "catalog", "read"),
            _ => "Could not connect to the catalog server."
        };

        private static SourceResult ReadFreshBrowseCache(BrowseSource source)
        {
            if (CatalogMemory.TryGetValue(source.Url, out var current) && !current.Failed &&
                current.RetryAt > DateTimeOffset.UtcNow) return current;
            if (ReadBrowseDiskCache(source, out _, out _, out _, out _, out _) is SourceResult saved)
            {
                CatalogMemory.TryAdd(source.Url, saved);
                return saved;
            }
            return new(new(), default, true, "cache unavailable", 0);
        }

        internal static Task<ReleaseChecks.CatalogReport> ReadUnifiedCatalog(CancellationToken token) =>
            ReadUnifiedCatalogReport(token, false);

        internal static async Task<ReleaseChecks.CatalogReport> ReadUnifiedCatalogReport(CancellationToken token, bool refresh)
        {
            var result = await ReadCurrentBrowseSource(UnifiedCatalog, refresh, token).ConfigureAwait(false);
            return new(result.Entries, new ReleaseChecks.CatalogStatistics
                { Unified = true, CacheHit = result.RawRequests == 0, Stale = result.Failed,
                    ExtendedRequests = result.RawRequests, RequestIssue = result.RequestIssue, CacheIssue = result.CacheIssue });
        }
        internal static ReleaseChecks.CatalogReport ReadCachedExtendedCatalog()
        {
            var cached = ReadFreshBrowseCache(ExtendedCommunity);
            return new(cached.Entries, new ReleaseChecks.CatalogStatistics
                { Extended = true, CacheHit = !cached.Failed, Stale = cached.Failed });
        }

        internal static List<ReleaseChecks.Entry> ReadCachedCollection() => ReadFreshBrowseCache(Collection).Entries;

        private static List<ReleaseChecks.Entry> ReadCachedUnifiedCatalog() => ReadFreshBrowseCache(UnifiedCatalog).Entries;

        private static async Task<SourceResult> RefreshBrowseSource(BrowseSource source, bool refresh)
        {
            string path = BrowseCachePath(source);
            CatalogMemory.TryGetValue(source.Url, out var recent);
            var last = recent.Entries;
            var lastIdentities = recent.Identities;
            var lastSync = recent.Sync;
            var lastBrowse = recent.EmbeddedBrowse;
            SourceResult? trusted = recent.Entries != null && !recent.Failed && recent.RetryAt > DateTimeOffset.UtcNow
                ? recent : null;
            string cacheIssue = null;
            try
            {
                if (ReadBrowseDiskCache(source, out var diskEntries, out var diskIdentities, out var diskSync,
                    out var diskBrowse, out cacheIssue) is SourceResult cached)
                {
                    if (!refresh) return CatalogMemory[source.Url] = cached;
                    trusted ??= cached;
                }
                if (last == null && diskEntries != null)
                {
                    last = diskEntries;
                    lastIdentities = diskIdentities;
                    lastSync = diskSync;
                    lastBrowse = diskBrowse;
                }
                var (entries, json, identities, sync, embedded) = await FetchBrowseSource(source, last, refresh).ConfigureAwait(false);
                try { UpdatePreferences.WriteAtomically(path, json); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { cacheIssue = FileAccessIssue(error, "catalog cache", "write"); }
                return CatalogMemory[source.Url] = new(entries, DateTimeOffset.UtcNow.AddMinutes(5), false, Identities: identities,
                    Sync: sync, EmbeddedBrowse: embedded, CacheIssue: cacheIssue);
            }
            catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException or JsonException or InvalidDataException)
            {
                string issue = CatalogRequestIssue(error);
                if (trusted is SourceResult valid && valid.RetryAt > DateTimeOffset.UtcNow)
                    return CatalogMemory[source.Url] = valid with { Origin = "refresh failed, fresh cache", RawRequests = 1,
                        RequestIssue = issue, CacheIssue = cacheIssue };
                return CatalogMemory[source.Url] = new(last ?? new(), DateTimeOffset.UtcNow.AddMinutes(1), true,
                    last == null ? "request failed" : "stale cache", Identities: lastIdentities, Sync: lastSync, EmbeddedBrowse: lastBrowse,
                    RequestIssue: issue, CacheIssue: cacheIssue);
            }
            finally { CatalogRequests.TryRemove(source.Url, out _); }
        }

        internal static async Task<List<ReleaseChecks.Entry>> CustomUpdateEntries(CancellationToken token)
        {
            var result = await SharedBrowseSource(Collection).WaitAsync(token).ConfigureAwait(false);
            return result.Entries;
        }

        internal static async Task<List<ReleaseChecks.Entry>> ExtendedUpdateEntries(CancellationToken token)
        {
            var result = await SharedBrowseSource(ExtendedCommunity).WaitAsync(token).ConfigureAwait(false);
            return result.Failed ? new() : result.Entries;
        }

        private static Task<ReleaseChecks.CatalogReport> ReadSelectedCatalogReport(bool extended, CancellationToken token) =>
            extended ? ReadExtendedCatalogReport(token) : ReleaseChecks.ReadCatalogReport(token);

        internal static async Task<ReleaseChecks.CatalogReport> ReadExtendedCatalogReport(CancellationToken token)
        {
            var unified = await SharedBrowseSource(UnifiedCatalog).WaitAsync(token).ConfigureAwait(false);
            if (unified.EmbeddedBrowse is BrowseLists lists)
                return new(lists.Community, new ReleaseChecks.CatalogStatistics
                {
                    CacheHit = unified.RawRequests == 0, Stale = unified.Failed, Unified = true,
                    ExtendedRequests = unified.RawRequests
                });
            var result = await SharedBrowseSource(ExtendedCommunity).WaitAsync(token).ConfigureAwait(false);
            return new(result.Entries, new ReleaseChecks.CatalogStatistics
            {
                CacheHit = result.RawRequests == 0,
                Stale = result.Failed,
                Extended = true,
                ExtendedRequests = result.RawRequests
            });
        }

        private static async Task<List<ReleaseChecks.Entry>> DependencyCatalogEntries(
            List<ReleaseChecks.Entry> community, CancellationToken token, bool extended)
        {
            var unified = await SharedBrowseSource(UnifiedCatalog).WaitAsync(token).ConfigureAwait(false);
            if (unified.Failed)
                throw new IOException((unified.RequestIssue ?? "The unified catalog is unavailable.") +
                    " Retry before installing a package.");
            if (unified.EmbeddedBrowse is BrowseLists lists)
            {
                var projected = new List<ReleaseChecks.Entry>(lists.Community);
                foreach (var entry in lists.Collection)
                    if (entry.UnifiedId == null || !projected.Exists(existing => existing.UnifiedId == entry.UnifiedId))
                        projected.Add(entry);
                return projected;
            }
            var custom = CustomUpdateEntries(token);
            if (extended || !community.Exists(entry => entry.CatalogError == null))
            {
                var report = await ReadSelectedCatalogReport(extended, token).ConfigureAwait(false);
                if (extended && report.Statistics.Stale)
                    throw new IOException("Extended catalog is unavailable. Retry before installing a catalog package.");
                community = report.Entries;
            }
            var entries = new List<ReleaseChecks.Entry>(community);
            entries.AddRange(await custom.ConfigureAwait(false));
            return entries;
        }

        private static int CatalogSizeLimit(BrowseSource source) =>
            source.Url == UnifiedCatalogUrl ? 8 * 1024 * 1024 :
            source.Url == ExtendedCommunityUrl ? 2 * 1024 * 1024 : MaxCatalogBytes;

        private static List<ReleaseChecks.Entry> ReadBrowseEntries(BrowseSource source, JsonElement root,
            out List<ReleaseChecks.UnifiedMod> identities)
        {
            identities = null;
            if (source.Url == UnifiedCatalogUrl)
            {
                var rows = new List<ReleaseChecks.UnifiedMod>();
                var entries = ReleaseChecks.ReadUnifiedSnapshot(root, rows);
                identities = rows;
                return entries;
            }
            return source.Url == ExtendedCommunityUrl ? ReadExtendedCommunity(root) : ReadCustomEntries(root);
        }

        internal static List<ReleaseChecks.Entry> ReadExtendedCommunity(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var schema) ||
                schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version != 1 ||
                !root.TryGetProperty("community", out var items) || items.ValueKind != JsonValueKind.Array ||
                items.GetArrayLength() is 0 or > 5000 ||
                !root.TryGetProperty("policy", out var policy) || policy.ValueKind != JsonValueKind.Object ||
                !policy.TryGetProperty("currentVersion", out var gameVersion) || gameVersion.ValueKind != JsonValueKind.String ||
                CatalogCompatibility.ParseVersion(gameVersion.GetString()) == null)
                throw new IOException("Invalid extended community catalog.");
            var entries = ReleaseChecks.ReadEntries(items, policy);
            if (!root.TryGetProperty("releaseMetadata", out var releases) || releases.ValueKind != JsonValueKind.Object)
                return entries;
            var matched = new Dictionary<(string, string, string), (string Version, string Asset, string Digest, string Tag)>();
            var conflicts = new HashSet<(string, string, string)>();
            foreach (var item in items.EnumerateArray())
            {
                string download = Field(item, "Download"), upstream = Field(item, "Version");
                if (download == null || upstream == null ||
                    !releases.TryGetProperty(download + "|" + upstream, out var release)) continue;
                string repository = Field(release, "repository"), file = Field(release, "asset");
                string versionText = Field(release, "version"), digest = Field(release, "sha256");
                string tag = Field(release, "tag");
                var stable = ModVersion.Parse(versionText);
                if (stable == null || stable.IsPrerelease || ModVersion.Parse(tag) != stable ||
                    digest == null || digest.Length != 64 || !Array.TrueForAll(digest.ToCharArray(), Uri.IsHexDigit) ||
                    !Uri.TryCreate(download, UriKind.Absolute, out var address) ||
                    address.Scheme != "https" || address.IdnHost != "github.com" || !address.IsDefaultPort ||
                    address.UserInfo.Length != 0 || string.IsNullOrEmpty(repository) || string.IsNullOrEmpty(file) ||
                    !address.AbsolutePath.StartsWith("/" + repository + "/releases/", StringComparison.OrdinalIgnoreCase))
                    continue;
                var previous = ReleaseChecks.ParseCatalogDownloadAddress(download);
                string previousAsset = previous.Asset ?? "";
                foreach (string name in new[] { Field(item, "Name"), Field(item, "DisplayName") })
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var key = Key(repository, previousAsset, name, previous.Tag);
                    var candidate = (versionText, file, digest.ToUpperInvariant(), tag);
                    if (matched.TryGetValue(key, out var existing) && existing != candidate) conflicts.Add(key);
                    else matched[key] = candidate;
                }
            }
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var key = Key(entry.Repository, entry.File, entry.Name, entry.Tag);
                if (!conflicts.Contains(key) && matched.TryGetValue(key, out var stable))
                    entries[i] = entry with { GitHubStable = stable.Version, GitHubAsset = stable.Asset,
                        GitHubDigest = stable.Digest, GitHubTag = stable.Tag };
            }
            return entries;

            static (string, string, string) Key(string repo, string file, string name, string tag) =>
                (repo?.ToUpperInvariant(), string.IsNullOrEmpty(file) ? tag ?? "" : file.ToUpperInvariant(),
                    name?.ToUpperInvariant());

            static string Field(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object &&
                value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        }

        private static BrowseLists ReadEmbeddedBrowse(JsonElement root, List<ReleaseChecks.Entry> entries,
            List<ReleaseChecks.UnifiedMod> identities)
        {
            if (!root.TryGetProperty("browse", out var browse)) return null;
            if (browse.ValueKind != JsonValueKind.Object || !browse.TryGetProperty("community", out var community) ||
                community.ValueKind != JsonValueKind.Array || community.GetArrayLength() is 0 or > 5000 ||
                !browse.TryGetProperty("policy", out var policy) || policy.ValueKind != JsonValueKind.Object ||
                !policy.TryGetProperty("currentVersion", out var version) || version.ValueKind != JsonValueKind.String ||
                CatalogCompatibility.ParseVersion(version.GetString()) == null ||
                !browse.TryGetProperty("collection", out var collection))
                throw new IOException("Invalid browse data in the unified catalog.");
            return new(ProjectBrowseEntries(ReleaseChecks.ReadEntries(community, policy), entries, identities),
                ProjectBrowseEntries(ReadCustomEntries(collection), entries, identities));
        }

        private static async Task<(List<ReleaseChecks.Entry>, string, List<ReleaseChecks.UnifiedMod>, CatalogSync, BrowseLists)> FetchBrowseSource(
            BrowseSource source, List<ReleaseChecks.Entry> previous, bool refresh)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
            if (refresh) request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            using var response = await CatalogHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token)) != 0)
            {
                if (bytes.Length + count > CatalogSizeLimit(source)) throw new InvalidDataException("Catalog is too large.");
                bytes.Write(buffer, 0, count);
            }
            bytes.Position = 0;
            using var document = JsonDocument.Parse(bytes);
            var entries = ReadBrowseEntries(source, document.RootElement, out var identities);
            string json = document.RootElement.GetRawText();
            if (source == UnifiedCatalog)
                json = ReleaseChecks.PreserveUnifiedPackageRestrictions(json, entries, previous);
            return (entries, json, identities,
                source == UnifiedCatalog ? ReadCatalogSync(document.RootElement) : default,
                source == UnifiedCatalog ? ReadEmbeddedBrowse(document.RootElement, entries, identities) : null);
        }

        internal static List<ReleaseChecks.Entry> ReadCustomEntries(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var schema) ||
                schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int schemaVersion) || schemaVersion != 1 ||
                !root.TryGetProperty("mods", out var mods) ||
                mods.ValueKind != JsonValueKind.Array || mods.GetArrayLength() > 500)
                throw new InvalidDataException("Invalid custom catalog.");
            var entries = new List<ReleaseChecks.Entry>();
            ReadRows(mods, preview: false);
            if (root.TryGetProperty("prereleaseMods", out var previews))
            {
                if (previews.ValueKind != JsonValueKind.Array || previews.GetArrayLength() > 500)
                    throw new InvalidDataException("Invalid custom prerelease catalog.");
                ReadRows(previews, preview: true);
            }
            return entries;

            void ReadRows(JsonElement rows, bool preview)
            {
                foreach (var item in rows.EnumerateArray())
                    ReadEntry(item, preview);
            }

            void ReadEntry(JsonElement item, bool preview)
            {
                string name = Field("name"), version = Field("version"), file = Field("asset");
                string repository = ReleaseChecks.Repository(Field("repository"));
                var parsed = ModVersion.Parse(version);
                string tag = preview ? Field("tag") : null, digest = preview ? Field("sha256") : null;
                string id = preview ? Field("id") : null;
                if (name.Length == 0 || repository == null || parsed == null || !preview && parsed.IsPrerelease ||
                    preview && (!Guid.TryParse(id, out _) ||
                        !System.Text.RegularExpressions.Regex.IsMatch(tag, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,119}\z") ||
                        !System.Text.RegularExpressions.Regex.IsMatch(digest, @"\A[0-9A-Fa-f]{64}\z")) ||
                    !System.Text.RegularExpressions.Regex.IsMatch(file, @"\A[A-Za-z0-9][A-Za-z0-9._ -]{0,125}\.(dll|zip)\z",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase)) throw new IOException("Invalid custom catalog entry.");
                var dependencies = new List<string>();
                if (item.TryGetProperty("dependencies", out var list))
                {
                    if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 32)
                        throw new IOException("Invalid custom catalog dependencies.");
                    foreach (var dependency in list.EnumerateArray())
                    {
                        if (dependency.ValueKind != JsonValueKind.String || dependency.GetString() is not string text ||
                            text.Length is 0 or > 80) throw new IOException("Invalid custom catalog dependency.");
                        dependencies.Add(text);
                    }
                }
                var testedVersion = ModVersion.Parse(Field("testedVersion"));
                string testedGame = testedVersion == null ? "" : Field("testedGame");
                string testedLoader = testedVersion == null ? "" : Field("testedLoader");
                string currentGame = ReleaseChecks.GameVersion;
                bool? working = testedVersion == null ? null : Field("testedStatus") switch
                {
                    "" or "Working" => true,
                    "Not Working" => false,
                    _ => null
                };
                string status = CatalogCompatibility.Classify(working,
                    testedGame, false, null, currentGame);
                if (testedVersion != null && CatalogCompatibility.ParseVersion(currentGame) != null &&
                    CatalogCompatibility.ParseVersion(testedGame) != null &&
                    (testedVersion != parsed || Field("testedStatus") == "Not Tested"))
                    status = "Not Tested";
                entries.Add(new(repository, file, name, version, testedGame, testedLoader, false, preview && status == "Not Working",
                    Field("author"), dependencies.ToArray(), file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase), status, Tag: tag,
                    Categories: Field("category") is string category && category.Length > 0 ? new[] { category } : null,
                    Description: Field("description"), Beta: preview, Custom: true)
                    { UnifiedId = id, GitHubDigest = digest,
                        RecordedTestStatus = testedVersion == parsed ? Field("testedStatus") : null });

                string Field(string key) => item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
                    value.GetString() is string text && text.Length <= 240 ? text.Trim() : "";
            }
        }

        private void RebuildBrowseSources()
        {
            var source = selectedSource == CollectionUrl ? Collection : ExtendedCommunity;
            SetFilteredBrowseCatalog(sourceResults.TryGetValue(source.Url, out var result)
                ? CanonicalBrowseEntries(result.BrowseEntries ?? result.Entries) : new());
        }

        internal static List<ReleaseChecks.Entry> CanonicalBrowseEntries(List<ReleaseChecks.Entry> source)
        {
            var entries = new List<ReleaseChecks.Entry>(source.Count);
            var byId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in source)
            {
                string id = entry.UnifiedId ?? entry.BrowseCanonicalId;
                if (id != null)
                {
                    if (byId.TryGetValue(id, out int index))
                    {
                        var current = entries[index];
                        var chosen = current.Beta && !entry.Beta ? entry : current;
                        var other = current.Beta && !entry.Beta ? current : entry;
                        entries[index] = chosen with
                        {
                            CatalogAliases = MergeCatalogAliases(chosen.Name, chosen.CatalogAliases,
                                new[] { other.Name }, other.CatalogAliases),
                            Categories = MergeCatalogAliases(null, chosen.Categories, other.Categories)
                        };
                        continue;
                    }
                    byId.Add(id, entries.Count);
                }
                entries.Add(entry);
            }
            return entries;
        }

        internal static string[] MergeCatalogAliases(string name, params string[][] groups)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
            var aliases = new List<string>();
            foreach (var group in groups)
                if (group != null)
                    foreach (var alias in group)
                        if (!string.IsNullOrWhiteSpace(alias) && seen.Add(alias)) aliases.Add(alias);
            return aliases.Count == 0 ? null : aliases.ToArray();
        }

        private float DrawCatalogSources(float x, float y, float width)
        {
            float tabWidth = (width - 8) / 2;
            DrawCatalogTab(new Rect(x, y, tabWidth, 38), ExtendedCommunity);
            DrawCatalogTab(new Rect(x + tabWidth + 8, y, tabWidth, 38), Collection);
            y += 45;

            if (sourceResults.TryGetValue(selectedSource, out var result) &&
                (result.Failed || result.RequestIssue != null || result.CacheIssue != null))
            {
                Text(new Rect(x, y, width - 90, 28), result.RequestIssue ?? result.CacheIssue ??
                    "The catalog is unavailable.", 16, Pending);
                if (!loadingSources.ContainsKey(selectedSource) &&
                    Control(new Rect(x + width - 78, y, 78, 28), "Retry", Green, size: 15))
                    LoadBrowseSource(selectedSource == CollectionUrl ? Collection : ExtendedCommunity, refresh: true);
                y += 34;
                string detail = result.Entries.Count == 0 ? null : result.Failed
                    ? "Showing cached results. Installation requires a current catalog."
                    : result.RequestIssue != null ? "Using the last verified catalog while its cache is current." : null;
                if (result.RequestIssue != null && result.CacheIssue != null)
                {
                    Text(new Rect(x, y, width, 24), result.CacheIssue, 15, Muted);
                    y += 25;
                }
                if (detail != null)
                {
                    Text(new Rect(x, y, width, 24), detail, 15, Muted);
                    y += 25;
                }
            }
            return y;

            void DrawCatalogTab(Rect area, BrowseSource source)
            {
                bool selected = selectedSource == source.Url;
                if (Control(area, source.Name, selected ? Ink : Muted, size: 18,
                    primary: selected, selected: selected) && !selected)
                {
                    repositoryField = 0;
                    SelectBrowseSource(source.Url);
                }
            }
        }
    }
}
