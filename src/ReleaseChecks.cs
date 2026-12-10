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

        internal readonly record struct Result(ModRow Row, string Repository, string Method, List<DllPackage.Asset> Assets);
        internal readonly record struct Entry(string Repository, string File, string Name, string Version, string Game, string Loader, bool Eligible, bool Blocked, string Author, string[] Dependencies, bool SingleDll);
        internal readonly record struct SourceOptions(string Repository, string Asset, string TagPrefix, bool Prereleases);
        private static readonly object RegistryLock = new();

        internal static async Task<Result[]> ReadAsync(List<ModRow> rows, CancellationToken token)
        {
            var entries = await ReadCatalog(token).ConfigureAwait(false);
            var jobs = new List<Task<Result>>();
            foreach (var row in rows)
                if (DllPackage.Supports(row) && Parse(row.Version) != null) jobs.Add(Resolve(row, entries, token));
            return await Task.WhenAll(jobs).ConfigureAwait(false);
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
                    var source = Repository(Text(item, "modURL"));
                    Uri.TryCreate(Text(item, "downloadURL"), UriKind.Absolute, out var download);
                    string file = download == null ? "" : Uri.UnescapeDataString(Path.GetFileName(download.AbsolutePath));
                    bool single = source != null && download != null && IsGithubUri(download) && download.IdnHost == "github.com" &&
                        download.AbsolutePath.StartsWith("/" + source + "/releases/download/", StringComparison.OrdinalIgnoreCase) &&
                        file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && Text(item, "type") == "mod";
                    if (item.TryGetProperty("updater", out var updater) && updater.ValueKind == JsonValueKind.Object &&
                        updater.TryGetProperty("downloads", out var files) && files.ValueKind == JsonValueKind.Array)
                        foreach (var listed in files.EnumerateArray())
                            if (listed.ValueKind != JsonValueKind.String || listed.GetString() != download?.AbsoluteUri) single = false;
                    var dependencyNames = new List<string>();
                    if (item.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array)
                        foreach (var dep in deps.EnumerateArray())
                            if (dep.ValueKind == JsonValueKind.String) dependencyNames.Add(dep.GetString());
                            else single = false;
                    string author = Text(item, "author");
                    if (string.IsNullOrWhiteSpace(author)) author = listAuthor;
                    item.TryGetProperty("testedon", out var tested);
                    item.TryGetProperty("status", out var status);
                    var eligible = status.ValueKind == JsonValueKind.Object &&
                        status.TryGetProperty("working", out var working) && working.ValueKind == JsonValueKind.True &&
                        (!status.TryGetProperty("beta", out var beta) || beta.ValueKind == JsonValueKind.False) &&
                        (!item.TryGetProperty("dependencies", out var dependencies) ||
                            (dependencies.ValueKind == JsonValueKind.Array && dependencies.GetArrayLength() == 0));
                    bool blocked = status.ValueKind == JsonValueKind.Object &&
                        ((status.TryGetProperty("working", out var works) && works.ValueKind == JsonValueKind.False) ||
                        (status.TryGetProperty("beta", out var isBeta) && isBeta.ValueKind == JsonValueKind.True));
                    string version = Text(item, "version"), game = Text(tested, "tldversion"), loader = Text(tested, "mlversion");
                    entries.Add(new Entry(source, file, Text(item, "name"), version, game, loader, eligible, blocked, author, dependencyNames.ToArray(), single));
                    entries.Add(new Entry(source, file, Text(item, "displayName"), version, game, loader, eligible, blocked, author, dependencyNames.ToArray(), single));
                }
            }
            catch (Exception error) when (error is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException) { }
            finally { slots.Release(); }
            return entries;
        }

        private static string Text(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var field) &&
            field.ValueKind == JsonValueKind.String ? field.GetString() : null;

        private static async Task<Result> Resolve(ModRow row, List<Entry> entries, CancellationToken token)
        {
            try
            {
                if (IsDisconnected(row)) return new Result(row, null, "Local Mod", new List<DllPackage.Asset>());
                string saved = GetBinding(row);
                if (saved != null)
                {
                    var known = await Verify(row, saved, "Saved GitHub connection", entries, token).ConfigureAwait(false);
                    if (known.Repository != null) return known;
                }
                var repositories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in entries)
                    if (entry.SingleDll && string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(entry.Name, row.Name, StringComparison.OrdinalIgnoreCase))
                        repositories.Add(entry.Repository);
                if (repositories.Count == 1)
                    foreach (var repository in repositories)
                        return await Verify(row, repository, "ModLists + installed SHA-256", entries, token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
                JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException) { }
            try
            {
                string repo = GetBinding(row);
                if (repo != null && WasLoadedHere(row, repo, DllPackage.Digest(row.Path)))
                    return new Result(row, repo, "Local verified source (release check unavailable)", new List<DllPackage.Asset>());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            return new Result(row, null, "Unknown", new List<DllPackage.Asset>());
        }

        private static async Task<Result> Verify(ModRow row, string repo, string method, List<Entry> entries, CancellationToken token, SourceOptions? proposed = null)
        {
            var options = proposed ?? Options(row, repo);
            var assets = await DllPackage.History(repo, options.Asset, token, options.TagPrefix, options.Prereleases).ConfigureAwait(false);
            string current = DllPackage.Digest(row.Path);
            if (!assets.Exists(asset => Parse(asset.Version) == Parse(row.Version) && asset.Digest == current))
                return new Result(row, null, "Installed DLL does not match the selected asset and tag settings", new List<DllPackage.Asset>());
            assets = SelectUniqueVersions(assets);
            SaveBinding(row, repo, row.State == ModState.Enabled ? current : null, proposed);
            for (int i = 0; i < assets.Count; i++)
            {
                var asset = assets[i];
                bool compatible = entries.Exists(entry => entry.SingleDll && entry.Eligible && string.Equals(entry.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                    entry.File.Equals(row.File, StringComparison.OrdinalIgnoreCase) && Parse(entry.Version) == Parse(asset.Version) &&
                    Parse(entry.Game) == Parse(GameVersion) && Parse(entry.Loader) == Parse(LoaderVersion));
                bool blocked = entries.Exists(entry => entry.Blocked && string.Equals(entry.Repository, repo, StringComparison.OrdinalIgnoreCase) &&
                    entry.File.Equals(row.File, StringComparison.OrdinalIgnoreCase) && Parse(entry.Version) == Parse(asset.Version));
                assets[i] = asset with { CatalogCompatible = (compatible || WasLoadedHere(row, repo, asset.Digest)) && !blocked, CatalogBlocked = blocked };
            }
            return new Result(row, repo, method, assets);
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
            string repo = Repository(input) ?? throw new IOException("Enter a GitHub owner/repository URL.");
            var options = new SourceOptions(repo, asset.Trim(), prefix.Trim(), prereleases);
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

        private static void SaveBinding(ModRow row, string repo, string loadedDigest, SourceOptions? options)
        {
            lock (RegistryLock)
            {
                var bindings = ReadRegistry();
                string key = Key(row);
                string evidence = loadedDigest == null ? null : LoadKey(row, repo, loadedDigest);
                if (!options.HasValue && bindings.TryGetValue(key, out var disconnected) && disconnected == "") return;
                if (!options.HasValue && bindings.TryGetValue(key, out string previous) && previous == repo &&
                    (evidence == null || bindings.ContainsKey(evidence))) return;
                bindings[key] = repo;
                if (options.HasValue)
                {
                    bindings[key + "|asset"] = options.Value.Asset;
                    bindings[key + "|prefix"] = options.Value.TagPrefix;
                    bindings[key + "|prereleases"] = options.Value.Prereleases ? "true" : "false";
                }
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

        internal static SourceOptions Options(ModRow row, string repo = null)
        {
            lock (RegistryLock)
            {
                var data = ReadRegistry();
                string key = Key(row);
                data.TryGetValue(key, out var connected);
                if (string.IsNullOrEmpty(connected) || (repo != null && !repo.Equals(connected, StringComparison.OrdinalIgnoreCase)))
                    return new SourceOptions(repo, row.File, "", false);
                data.TryGetValue(key + "|asset", out var asset);
                data.TryGetValue(key + "|prefix", out var prefix);
                data.TryGetValue(key + "|prereleases", out var prereleases);
                return new SourceOptions(connected, asset ?? row.File, prefix ?? "", prereleases == "true");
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
            string folder = Path.Combine(DllPackage.Root, "InstallSources");
            if (!Directory.Exists(folder)) return null;
            string receipt = Path.Combine(folder, DllPackage.Digest(row.Path) + ".txt");
            return File.Exists(receipt) ? Repository("https://github.com/" + File.ReadAllText(receipt).Trim()) : null;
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

        internal static Version Parse(string value)
        {
            if (!Version.TryParse(value?.TrimStart('v', 'V'), out var version)) return null;
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
        }
    }
}


