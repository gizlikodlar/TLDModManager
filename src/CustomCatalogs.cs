using System;
using System.Collections.Generic;
using System.IO;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private const string CommunitySource = "Community Mods";
        private const string CollectionUrl = "https://raw.githubusercontent.com/gizlikodlar/TLDModCatalog/main/catalog.json";
        private const string ExtendedCommunityUrl =
            "https://raw.githubusercontent.com/gizlikodlar/TLDModCatalog/main/extended-community.json";
        private static readonly BrowseSource ExtendedCommunity = new(CommunitySource, ExtendedCommunityUrl, true);
        private static readonly BrowseSource Collection = new("gizlikodlar's collection", CollectionUrl, true);
        private readonly record struct BrowseSource(string Name, string Url, bool Enabled);
        private readonly record struct SourceResult(List<ReleaseChecks.Entry> Entries, DateTimeOffset RetryAt, bool Failed,
            string Origin = "network", int RawRequests = 1);
        private static readonly HttpClient CatalogHttp = new(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly ConcurrentDictionary<string, Lazy<Task<SourceResult>>> CatalogRequests = new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, SourceResult> CatalogMemory = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SourceResult> sourceResults = new(StringComparer.Ordinal);
        private readonly HashSet<string> loadingSources = new(StringComparer.Ordinal);
        private string selectedSource = ExtendedCommunityUrl;
        private ReleaseChecks.Entry PublisherCompatibility(ModRow row, string repository, string version)
        {
            var requested = ModVersion.Parse(version);
            if (requested == null || repository == null ||
                !sourceResults.TryGetValue(CollectionUrl, out var collection)) return default;
            return collection.Entries.Find(entry =>
                string.Equals(entry.Repository, repository, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.Name, row.Name, StringComparison.OrdinalIgnoreCase) &&
                ModVersion.Parse(entry.Version) == requested &&
                CatalogCompatibility.ParseVersion(entry.Game) != null);
        }
        private void SelectBrowseSource(string key)
        {
            if (selectedSource != key) catalogSearch = "";
            selectedSource = key;
            if (key == ExtendedCommunityUrl && sourceResults.TryGetValue(key, out var current))
                compatibilityEntries = current.Entries;
            catalogScroll = Vector2.zero;
            LoadBrowseSource(key == CollectionUrl ? Collection : ExtendedCommunity);
            RebuildBrowseSources();
        }

        private void LoadBrowseSource(BrowseSource source)
        {
            if (sourceResults.TryGetValue(source.Url, out var cached) && cached.RetryAt > DateTimeOffset.UtcNow) return;
            if (!loadingSources.Add(source.Url)) return;
            var token = shutdown.Token;
            _ = Task.Run(async () =>
            {
                SourceResult result;
                try { result = await SharedBrowseSource(source).WaitAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                operationEvents.Enqueue(() =>
                {
                    loadingSources.Remove(source.Url);
                    sourceResults[source.Url] = result;
                    if (selectedSource == ExtendedCommunityUrl && source.Url == ExtendedCommunityUrl)
                    {
                        compatibilityEntries = result.Entries;
                        dependencyGraph = null;
                    }
                    LoggerInstance.Msg($"Browse source {source.Name}: {result.Entries.Count} mods, {result.Origin}, " +
                        $"{result.RawRequests} direct JSON requests, 0 GitHub REST requests in the catalog reader.");
                    if (selectedSource == source.Url) RebuildBrowseSources();
                });
            });
        }

        private static Task<SourceResult> SharedBrowseSource(BrowseSource source)
        {
            if (CatalogMemory.TryGetValue(source.Url, out var recent) && recent.RetryAt > DateTimeOffset.UtcNow)
                return Task.FromResult(recent with { Origin = recent.Failed ? "stale memory cache" : "memory cache", RawRequests = 0 });
            return CatalogRequests.GetOrAdd(source.Url, _ => new Lazy<Task<SourceResult>>(
                () => RefreshBrowseSource(source))).Value;
        }

        private const int MaxCatalogBytes = 512 * 1024;

        private static string BrowseCachePath(BrowseSource source) =>
            Path.Combine(DllPackage.Root, "CustomCatalogCache",
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.Url))) + ".json");

        private static SourceResult? ReadBrowseDiskCache(BrowseSource source, out List<ReleaseChecks.Entry> last)
        {
            last = null;
            try
            {
                var file = new FileInfo(BrowseCachePath(source));
                if (!file.Exists || file.Length > CatalogSizeLimit(source)) return null;
                using var cached = JsonDocument.Parse(File.ReadAllText(file.FullName));
                last = ReadBrowseEntries(source, cached.RootElement);
                var expires = new DateTimeOffset(file.LastWriteTimeUtc).AddMinutes(5);
                if (expires > DateTimeOffset.UtcNow && expires <= DateTimeOffset.UtcNow.AddMinutes(5))
                    return new(last, expires, false, "disk cache", 0);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            return null;
        }

        private static SourceResult ReadFreshBrowseCache(BrowseSource source)
        {
            if (CatalogMemory.TryGetValue(source.Url, out var current) && !current.Failed &&
                current.RetryAt > DateTimeOffset.UtcNow) return current;
            if (ReadBrowseDiskCache(source, out _) is SourceResult saved)
            {
                CatalogMemory.TryAdd(source.Url, saved);
                return saved;
            }
            return new(new(), default, true, "cache unavailable", 0);
        }

        internal static ReleaseChecks.CatalogReport ReadCachedExtendedCatalog()
        {
            var cached = ReadFreshBrowseCache(ExtendedCommunity);
            return new(cached.Entries, new ReleaseChecks.CatalogStatistics
                { Extended = true, CacheHit = !cached.Failed, Stale = cached.Failed });
        }

        internal static List<ReleaseChecks.Entry> ReadCachedCollection() => ReadFreshBrowseCache(Collection).Entries;

        private static async Task<SourceResult> RefreshBrowseSource(BrowseSource source)
        {
            string path = BrowseCachePath(source);
            List<ReleaseChecks.Entry> last = CatalogMemory.TryGetValue(source.Url, out var recent) ? recent.Entries : null;
            try
            {
                if (ReadBrowseDiskCache(source, out var diskEntries) is SourceResult cached)
                    return CatalogMemory[source.Url] = cached;
                last = diskEntries ?? last;
                var (entries, json) = await FetchBrowseSource(source).ConfigureAwait(false);
                try { UpdatePreferences.WriteAtomically(path, json); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                return CatalogMemory[source.Url] = new(entries, DateTimeOffset.UtcNow.AddMinutes(5), false);
            }
            catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException or JsonException)
            { return CatalogMemory[source.Url] = new(last ?? new(), DateTimeOffset.UtcNow.AddMinutes(1), true,
                last == null ? "request failed" : "stale cache"); }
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
            source.Url == ExtendedCommunityUrl ? 2 * 1024 * 1024 : MaxCatalogBytes;

        private static List<ReleaseChecks.Entry> ReadBrowseEntries(BrowseSource source, JsonElement root) =>
            source.Url == ExtendedCommunityUrl ? ReadExtendedCommunity(root) : ReadCustomEntries(root);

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
            var matched = new Dictionary<(string, string, string), (string Version, string Asset)>();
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
                string previousAsset = Uri.UnescapeDataString(address.Segments[^1]);
                foreach (string name in new[] { Field(item, "Name"), Field(item, "DisplayName") })
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var key = Key(repository, previousAsset, name);
                    var candidate = (versionText, file);
                    if (matched.TryGetValue(key, out var existing) && existing != candidate) conflicts.Add(key);
                    else matched[key] = candidate;
                }
            }
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var key = Key(entry.Repository, entry.File, entry.Name);
                if (!conflicts.Contains(key) && matched.TryGetValue(key, out var stable))
                    entries[i] = entry with { GitHubStable = stable.Version, GitHubAsset = stable.Asset };
            }
            return entries;

            static (string, string, string) Key(string repo, string file, string name) =>
                (repo?.ToUpperInvariant(), file?.ToUpperInvariant(), name?.ToUpperInvariant());

            static string Field(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object &&
                value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        }

        private static async Task<(List<ReleaseChecks.Entry>, string)> FetchBrowseSource(BrowseSource source)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await CatalogHttp.GetAsync(source.Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            response.EnsureSuccessStatusCode();
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token)) != 0)
            {
                if (bytes.Length + count > CatalogSizeLimit(source)) throw new IOException("Catalog is too large.");
                bytes.Write(buffer, 0, count);
            }
            bytes.Position = 0;
            using var document = JsonDocument.Parse(bytes);
            return (ReadBrowseEntries(source, document.RootElement), document.RootElement.GetRawText());
        }

        internal static List<ReleaseChecks.Entry> ReadCustomEntries(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var schema) ||
                schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int schemaVersion) || schemaVersion != 1 ||
                !root.TryGetProperty("mods", out var mods) ||
                mods.ValueKind != JsonValueKind.Array || mods.GetArrayLength() > 500)
                throw new IOException("Invalid custom catalog.");
            var entries = new List<ReleaseChecks.Entry>();
            foreach (var item in mods.EnumerateArray())
            {
                string name = Field("name"), version = Field("version"), file = Field("asset");
                string repository = ReleaseChecks.Repository(Field("repository"));
                var parsed = ModVersion.Parse(version);
                if (name.Length == 0 || repository == null || parsed == null || parsed.IsPrerelease ||
                    !System.Text.RegularExpressions.Regex.IsMatch(file, @"\A[A-Za-z0-9][A-Za-z0-9._ -]{0,125}\.(dll|zip)\z",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase)) continue;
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
                entries.Add(new(repository, file, name, version, testedGame, testedLoader, false, false,
                    Field("author"), dependencies.ToArray(), file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase), status,
                    Categories: Field("category") is string category && category.Length > 0 ? new[] { category } : null,
                    Description: Field("description"), Custom: true));

                string Field(string key) => item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
                    value.GetString() is string text && text.Length <= 240 ? text.Trim() : "";
            }
            if (entries.Count != mods.GetArrayLength()) throw new IOException("Invalid custom catalog entry.");
            return entries;
        }

        private void RebuildBrowseSources()
        {
            var entries = new List<ReleaseChecks.Entry>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var source = selectedSource == CollectionUrl ? Collection : ExtendedCommunity;
            if (sourceResults.TryGetValue(source.Url, out var result))
                foreach (var entry in result.Entries) Add(entry);
            SetFilteredBrowseCatalog(entries);

            void Add(ReleaseChecks.Entry entry)
            {
                string key = entry.Repository != null && !string.IsNullOrEmpty(entry.File)
                    ? entry.Repository + "|" + entry.File : CatalogKey(entry) + "|" + entry.Name;
                if (!keys.Add(key)) return;
                entries.Add(entry);
            }
        }

        private float DrawCatalogSources(float x, float y, float width)
        {
            float tabWidth = (width - 8) / 2;
            DrawCatalogTab(new Rect(x, y, tabWidth, 38), ExtendedCommunity);
            DrawCatalogTab(new Rect(x + tabWidth + 8, y, tabWidth, 38), Collection);
            y += 45;

            if (loadingSources.Contains(selectedSource))
            {
                Text(new Rect(x, y, width, 28), "Loading catalog...", 16, Muted);
                y += 34;
            }
            else if (sourceResults.TryGetValue(selectedSource, out var result) && result.Failed)
            {
                Text(new Rect(x, y, width - 90, 28), "Catalog unavailable. Cached results are shown when available.", 16, Muted);
                if (Control(new Rect(x + width - 78, y, 78, 28), "Retry", Green, size: 15))
                    SelectBrowseSource(selectedSource);
                y += 34;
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
