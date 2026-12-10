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
            MaxResponseContentBufferSize = 2 * 1024 * 1024
        };

        internal readonly record struct Result(ModRow Row, string Repository, string Method, List<DllPackage.Asset> Assets, string Error = null);
        internal readonly record struct Entry(string Repository, string File, string Name, string Version, string Game, string Loader, bool Eligible, bool Blocked, string Author, string[] Dependencies, bool SingleDll, string Status, string Tag = null, bool RequiresMultipleFiles = false, bool LatestAsset = false);
        internal readonly record struct Report(Result[] Releases, List<Entry> Catalog);
        internal readonly record struct SourceOptions(string Repository, string Asset, string TagPrefix, bool Prereleases, string AliasTag = null);
        private static readonly object RegistryLock = new();

        internal static async Task<Report> ReadAsync(List<ModRow> rows, CancellationToken token)
        {
            var entries = await ReadCatalog(token).ConfigureAwait(false);
            var jobs = new List<Task<Result>>();
            foreach (var row in rows)
                if ((DllPackage.Supports(row) || DllPackage.OwnedArchive(row) != null) && Parse(row.Version) != null) jobs.Add(Resolve(row, entries, token));
            return new Report(await Task.WhenAll(jobs).ConfigureAwait(false), entries);
        }

        internal static async Task<List<Entry>> ReadCatalog(CancellationToken token)
        {
            var entries = new List<Entry>();
            try
            {
                using var index = JsonDocument.Parse(await Http.GetStringAsync(Index, token).ConfigureAwait(false));
                var jobs = new List<Task<List<Entry>>>();
                using var slots = new SemaphoreSlim(8);
                foreach (var item in index.RootElement.GetProperty("lists").EnumerateArray())
                {
                    if (jobs.Count == 100) break;
                    if (Uri.TryCreate(item.GetString(), UriKind.Absolute, out var url) && IsGithubUri(url) &&
                        url.IdnHost is "raw.githubusercontent.com" or "gist.githubusercontent.com")
                        jobs.Add(ReadList(url, slots, token));
                }
                foreach (var list in await Task.WhenAll(jobs).ConfigureAwait(false)) entries.AddRange(list);
            }
            catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException) { }
            return entries;
        }

        private static async Task<List<Entry>> ReadList(Uri url, SemaphoreSlim slots, CancellationToken token)
        {
            var entries = new List<Entry>();
            await slots.WaitAsync(token).ConfigureAwait(false);
            try
            {
                using var document = JsonDocument.Parse(await Http.GetStringAsync(url, token).ConfigureAwait(false));
                string listAuthor = Text(document.RootElement, "author");
                foreach (var item in document.RootElement.GetProperty("mods").EnumerateArray())
                {
                    var address = ParseReleaseAddress(Text(item, "modURL"));
                    var source = address.Repository;
                    string tag = address.Tag;
                    bool latestAsset = false;
                    var updaterFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    bool unsupportedUpdater = false;
                    if (item.TryGetProperty("updater", out var updater) && updater.ValueKind == JsonValueKind.Object &&
                        updater.TryGetProperty("downloads", out var files) && files.ValueKind == JsonValueKind.Array)
                        foreach (var listed in files.EnumerateArray())
                        {
                            if (listed.ValueKind == JsonValueKind.String) updaterFiles.Add(listed.GetString());
                            else unsupportedUpdater = true;
                        }
                    string downloadAddress = Text(item, "downloadURL");
                    if (updaterFiles.Count == 1)
                        foreach (string updaterUrl in updaterFiles)
                            if (Uri.TryCreate(updaterUrl, UriKind.Absolute, out var updaterUri) && IsGithubUri(updaterUri) &&
                                updaterUri.IdnHost == "github.com" && updaterUri.AbsolutePath.Contains("/releases/", StringComparison.Ordinal))
                                downloadAddress = updaterUrl;
                    bool multiple = unsupportedUpdater || updaterFiles.Count > 1;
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
                        file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && Text(item, "type") == "mod";
                    single &= !multiple;
                    var dependencyNames = new List<string>();
                    if (item.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array)
                        foreach (var dep in deps.EnumerateArray())
                            if (dep.ValueKind == JsonValueKind.String) dependencyNames.Add(dep.GetString());
                            else single = false;
                    string author = Text(item, "author");
                    if (string.IsNullOrWhiteSpace(author)) author = listAuthor;
                    item.TryGetProperty("testedon", out var tested);
                    item.TryGetProperty("status", out var status);
                    bool? working = Flag(status, "working");
                    bool beta = Flag(status, "beta") == true;
                    string version = Text(item, "version"), game = Text(tested, "tldversion"), loader = Text(tested, "mlversion");
                    string catalogStatus = Classify(working, game);
                    bool eligible = working == true && !beta;
                    bool blocked = catalogStatus == "Not Working";
                    entries.Add(new Entry(source, file, Text(item, "name"), version, game, loader, eligible, blocked, author, dependencyNames.ToArray(), single, catalogStatus, tag, multiple, latestAsset));
                    entries.Add(new Entry(source, file, Text(item, "displayName"), version, game, loader, eligible, blocked, author, dependencyNames.ToArray(), single, catalogStatus, tag, multiple, latestAsset));
                }
            }
            catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException) { }
            finally { slots.Release(); }
            return entries;
        }

        private static bool? Flag(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
                ? value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

        internal static string Classify(bool? working, string testedGame)
        {
            if (Parse(testedGame) is not Version tested || tested != Parse(GameVersion)) return "Not Tested";
            return working switch { true => "Working", false => "Not Working", _ => "Not Tested" };

        }

        internal static bool TestedHere(Entry entry) =>
            Parse(entry.Game) is Version game && game == Parse(GameVersion) &&
            Parse(entry.Loader) is Version loader && loader == Parse(LoaderVersion);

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
                if (Parse(entry.Version) is Version version && version == Parse(row.Version)) score += 8;
                if (score <= bestScore) continue;
                best = entry;
                bestScore = score;
            }
            return best;
        }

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
            HttpRequestException request when (int?)request.StatusCode == 503 => "GitHub returned HTTP 503. Refresh to retry.",
            HttpRequestException request when (int?)request.StatusCode == 429 => "GitHub rate limit reached (HTTP 429). Try again later.",
            HttpRequestException request when (int?)request.StatusCode == 403 => "GitHub denied access (HTTP 403). Access restrictions or a rate limit may apply.",
            HttpRequestException request when (int?)request.StatusCode == 404 => "GitHub could not find this repository or release (HTTP 404).",
            HttpRequestException request => request.StatusCode == null ? "Could not connect to GitHub." : $"GitHub request failed (HTTP {(int)request.StatusCode}).",
            OperationCanceledException => "GitHub request timed out or was canceled.",
            JsonException => "GitHub returned unreadable release metadata.",
            _ => error.Message
        };

        private static async Task<Result> Verify(ModRow row, string repo, string method, List<Entry> entries, CancellationToken token, SourceOptions? proposed = null)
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
            if (!assets.Exists(asset => Parse(asset.Version) == Parse(row.Version) && asset.Digest == verifiedHash))
            {
                string reason = assets.Count == 0
                    ? "No verifiable assets match. Check the DLL name, tag prefix, and Include pre-releases."
                    : !assets.Exists(asset => Parse(asset.Version) == Parse(row.Version))
                        ? $"No matching release for installed version {row.Version}. Check the selected asset and tag prefix."
                        : "SHA-256 mismatch. Select the matching asset or reinstall the official DLL for this version.";
                return new Result(row, null, reason, new List<DllPackage.Asset>());
            }
            if (IsManagerRow(row))
                assets.RemoveAll(asset => asset.Prerelease &&
                    (Parse(asset.Version) != Parse(row.Version) || asset.Digest != verifiedHash));
            assets = SelectUniqueVersions(assets);
            SaveBinding(row, repo, row.State == ModState.Enabled ? current : null, options, proposed.HasValue);
            for (int i = 0; i < assets.Count; i++)
            {
                var asset = assets[i];
                bool compatible = entries.Exists(entry => entry.SingleDll && entry.Eligible && string.Equals(entry.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                    entry.File.Equals(row.File, StringComparison.OrdinalIgnoreCase) && Parse(entry.Version) == Parse(asset.Version) &&
                    TestedHere(entry));
                bool blocked = entries.Exists(entry => entry.Blocked && string.Equals(entry.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                    entry.File.Equals(row.File, StringComparison.OrdinalIgnoreCase) && Parse(entry.Version) == Parse(asset.Version));
                assets[i] = asset with { CatalogCompatible = compatible && !blocked, CatalogBlocked = blocked,
                    MatchesInstalled = Parse(asset.Version) == Parse(row.Version) && asset.Digest == verifiedHash };
            }
            WriteVerifiedCache(row, options, current, assets);
            return new Result(row, repo, method, assets);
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

        private static List<DllPackage.Asset> SelectUniqueVersions(List<DllPackage.Asset> assets)
        {
            var ordered = new Dictionary<Version, DllPackage.Asset>();
            var ambiguous = new HashSet<Version>();
            foreach (var asset in assets)
            {
                var version = Parse(asset.Version);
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

        internal static async Task<Result> Connect(ModRow row, string input, string asset, string prefix, bool prereleases, CancellationToken token)
        {
            if (!DllPackage.Supports(row)) throw new IOException("This installation cannot be managed as a single Mods DLL.");
            var (repo, tag) = ParseReleaseAddress(input);
            if (repo == null) throw new IOException("Enter a GitHub repository or release URL.");
            var options = new SourceOptions(repo, asset.Trim(), prefix.Trim(), prereleases, DllPackage.IsLatestAlias(tag) ? tag : null);
            if (!options.Asset.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || options.Asset != Path.GetFileName(options.Asset) ||
                options.Asset.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException("Enter the exact DLL asset name.");
            var result = await Verify(row, repo, "Manual GitHub connection + installed SHA-256", new List<Entry>(), token, options).ConfigureAwait(false);
            if (result.Repository == null) throw new IOException(result.Method);
            return result;
        }

        private static string LoadKey(ModRow row, string repo, string digest) =>
            Key(row) + "|loaded|" + repo + "|" + GameVersion + "|" + LoaderVersion + "|" + digest;

        private static bool WasLoadedHere(ModRow row, string repo, string digest)
        {
            lock (RegistryLock) return ReadRegistry().ContainsKey(LoadKey(row, repo, digest));
        }

        private static void SaveBinding(ModRow row, string repo, string loadedDigest, SourceOptions options, bool manual)
        {
            lock (RegistryLock)
            {
                var bindings = ReadRegistry();
                string key = Key(row);
                string evidence = loadedDigest == null ? null : LoadKey(row, repo, loadedDigest);
                if (!manual && bindings.TryGetValue(key, out var disconnected) && disconnected == "") return;
                if (!manual && bindings.TryGetValue(key, out string previous) && previous == repo &&
                    bindings.ContainsKey(key + "|asset") && (evidence == null || bindings.ContainsKey(evidence))) return;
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

        private static bool IsDisconnected(ModRow row)
        {
            lock (RegistryLock) return ReadRegistry().TryGetValue(Key(row), out var value) && value == "";
        }

        internal static void Disconnect(ModRow row)
        {
            lock (RegistryLock)
            {
                var data = ReadRegistry();
                string key = Key(row);
                data[key] = "";
                data.Remove(key + "|asset");
                data.Remove(key + "|prefix");
                data.Remove(key + "|prereleases");
                data.Remove(key + "|alias");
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


