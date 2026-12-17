using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal readonly record struct DeveloperRelease(long Id, string Tag, string Asset, bool Prerelease);

        internal static async Task<List<DeveloperRelease>> ReadDeveloperReleases(
            ReleaseChecks.UnifiedMod mod, CancellationToken token)
        {
            if (!GitHubSession.CanManageRepository(mod.Repository))
                throw new IOException("This repository does not belong to the signed-in account.");
            var result = new List<DeveloperRelease>();
            if (string.IsNullOrEmpty(mod.Asset)) return result;
            var document = await GetReleaseMetadata(
                $"https://api.github.com/repos/{mod.Repository.ToLowerInvariant()}/releases?per_page=50", token).ConfigureAwait(false);
            foreach (var release in document.EnumerateArray())
            {
                if (release.GetProperty("draft").GetBoolean()) continue;
                foreach (var item in release.GetProperty("assets").EnumerateArray())
                {
                    if (!string.Equals(item.GetProperty("name").GetString(), mod.Asset, StringComparison.OrdinalIgnoreCase) ||
                        item.GetProperty("state").GetString() != "uploaded") continue;
                    string tag = release.GetProperty("tag_name").GetString();
                    long id = release.GetProperty("id").GetInt64();
                    if (id > 0 && !string.IsNullOrWhiteSpace(tag))
                        result.Add(new(id, tag, mod.Asset, release.GetProperty("prerelease").GetBoolean() ||
                            ModVersion.Parse(tag)?.IsPrerelease == true));
                    break;
                }
            }
            return result;
        }
    }

    internal static class DeveloperRepository
    {
        internal const string CollectionPublisher = "gizlikodlar";
        internal const string CollectionPublisherSource =
            "https://raw.githubusercontent.com/" + CollectionPublisher + "/TLDModCatalog/main/modlist.json";
        internal readonly record struct Metadata(string Name, string Status, string Game, string Loader);
        internal readonly record struct Snapshot(string Branch, string Sha, Metadata? Values, bool CanSave = false,
            string CommitUrl = null)
        {
            internal bool MissingRelease { get; init; } = false;
            internal bool InitializesRelease { get; init; } = false;
            internal bool HasWritePermission { get; init; } = false;
        }
        private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 2 * 1024 * 1024 };

        internal static bool Valid(Metadata values) =>
            values.Status is "Working" or "Not Working" &&
            Version.TryParse(values.Game, out _);

        internal static Task<Snapshot> Read(ReleaseChecks.UnifiedMod mod, DllPackage.DeveloperRelease release,
            CancellationToken token) => Access(mod, release, default, null, token);

        internal static Task<Snapshot> Save(ReleaseChecks.UnifiedMod mod, DllPackage.DeveloperRelease release,
            Snapshot expected, Metadata values, CancellationToken token) => Access(mod, release, expected, values, token);

        private static async Task<Snapshot> Access(ReleaseChecks.UnifiedMod mod, DllPackage.DeveloperRelease release,
            Snapshot expected, Metadata? change, CancellationToken token)
        {
            var session = await GitHubSession.ForRequest(token).ConfigureAwait(false);
            long account = GitHubSession.DeveloperAccountId(session);
            if (account == 0 || !GitHubSession.CanManageRepository(mod.Repository))
                throw new IOException("Sign in with verified Read & Write access.");
            var publisher = await Get(mod.Repository, "", session, token).ConfigureAwait(false);
            if (!PublicRepository(publisher, mod.Repository) || publisher.GetProperty("owner").GetProperty("id").GetInt64() != account)
                throw new IOException("Only mods owned by the signed-in publisher can be managed.");

            if (!TrySource(mod.Source, out string repository, out string reference, out string path))
                return default;
            var target = string.Equals(repository, mod.Repository, StringComparison.OrdinalIgnoreCase) ? publisher :
                await Get(repository, "", session, token).ConfigureAwait(false);
            if (!PublicRepository(target, repository) ||
                mod.PublisherSourceFallback && target.GetProperty("owner").GetProperty("id").GetInt64() != account) return default;
            string branch = target.GetProperty("default_branch").GetString();
            if (!string.Equals(branch, reference, StringComparison.Ordinal)) return default;
            bool writable = target.TryGetProperty("permissions", out var permissions) &&
                permissions.TryGetProperty("push", out var push) && push.ValueKind == JsonValueKind.True;
            if (writable)
            {
                var branchInfo = await Get(repository, "/branches/" + Uri.EscapeDataString(branch), session, token).ConfigureAwait(false);
                writable = branchInfo.TryGetProperty("protected", out var protect) && protect.ValueKind == JsonValueKind.False;
            }
            string endpoint = "/contents/" + string.Join("/", Array.ConvertAll(path.Split('/'), Uri.EscapeDataString));
            var file = await Get(repository, endpoint + "?ref=" + Uri.EscapeDataString(branch), session, token).ConfigureAwait(false);
            string sha = file.GetProperty("sha").GetString();
            if (file.GetProperty("type").GetString() != "file" || file.GetProperty("path").GetString() != path ||
                file.GetProperty("encoding").GetString() != "base64" || file.GetProperty("size").GetInt32() > 1024 * 1024 ||
                sha == null || !Regex.IsMatch(sha, "^[0-9a-f]{40}$"))
                throw new IOException("Unsupported catalog metadata file.");
            var root = JsonNode.Parse(Convert.FromBase64String(file.GetProperty("content").GetString()));
            string version = release.Prerelease ? mod.Prerelease : mod.Stable;
            string tag = release.Prerelease ? mod.PrereleaseTag : mod.StableTag;
            var row = tag == release.Tag && mod.Asset == release.Asset
                ? FindEntry(root, mod.SourceName, mod.Repository, release, version, mod.PublisherSourceFallback) : null;
            bool initializes = row == null;
            if (initializes && writable && tag == release.Tag && mod.Asset == release.Asset && !release.Prerelease)
                row = FindPriorStableEntry(root, mod.SourceName, mod.Repository, release, version, mod.PublisherSourceFallback);
            if (row == null)
            {
                if (change != null) throw new IOException("The catalog has no editable record for this release.");
                return new(branch, sha, null) { MissingRelease = true, HasWritePermission = writable };
            }
            var status = initializes ? null : row["status"] as JsonObject;
            var tested = initializes ? null : row["testedon"] as JsonObject;
            string state = status?["working"] is JsonValue flag && flag.TryGetValue<bool>(out bool works)
                ? (works ? "Working" : "Not Working") : null;
            var values = new Metadata(mod.Name, state, Text(tested, "tldversion"), Text(tested, "mlversion"));
            if (change is not Metadata next) return new(branch, sha, values, writable)
                { MissingRelease = initializes, InitializesRelease = initializes, HasWritePermission = writable };
            if (!expected.CanSave || !writable || expected.Branch != branch || expected.Sha != sha ||
                expected.InitializesRelease != initializes)
                throw new IOException("The catalog file or its permissions changed. Reload it before saving.");
            if (!Valid(next) || next.Name != values.Name ||
                next.Game != ReleaseChecks.GameVersion?.Trim() || next.Loader != values.Loader)
                throw new IOException("Choose a result for the detected TLD version. Other metadata is read-only.");
            if (next == values) return expected;

            var published = await Get(mod.Repository, "/releases/" + release.Id, session, token).ConfigureAwait(false);
            bool assetFound = false;
            foreach (var asset in published.GetProperty("assets").EnumerateArray())
                assetFound |= asset.GetProperty("name").GetString() == release.Asset &&
                    asset.GetProperty("state").GetString() == "uploaded";
            if (!assetFound || published.GetProperty("id").GetInt64() != release.Id ||
                published.GetProperty("draft").GetBoolean() || published.GetProperty("tag_name").GetString() != tag ||
                (initializes && (published.GetProperty("prerelease").GetBoolean() || ModVersion.Parse(tag)?.IsPrerelease == true)))
                throw new IOException("The published release or asset changed. Reload the catalog.");

            if (initializes) InitializeRelease(row, mod.Repository, release, version);
            ApplyTest(row, next);
            var response = await Send(repository, endpoint, HttpMethod.Put, session, token, JsonSerializer.Serialize(new
            {
                message = "Update mod compatibility for " + tag,
                content = Convert.ToBase64String(Encoding.UTF8.GetBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n")),
                branch,
                sha
            })).ConfigureAwait(false);
            string commit = response.TryGetProperty("commit", out var receipt) &&
                receipt.TryGetProperty("sha", out var commitSha) ? commitSha.GetString() : null;
            string commitUrl = commit != null && Regex.IsMatch(commit, "\\A[0-9a-f]{40}\\z")
                ? $"https://github.com/{repository}/commit/{commit}" : null;
            return new(branch, response.GetProperty("content").GetProperty("sha").GetString(), next, true, commitUrl)
                { HasWritePermission = true };
        }

        internal static JsonObject FindPriorStableEntry(JsonNode root, string name, string repository,
            DllPackage.DeveloperRelease release, string version, bool allowUniqueAsset = false)
        {
            if (release.Prerelease || string.IsNullOrEmpty(name) && !allowUniqueAsset ||
                ModVersion.Parse(version) is not { IsPrerelease: false } selected || root?["mods"] is not JsonArray rows)
                return null;
            JsonObject match = null;
            foreach (var candidate in rows)
            {
                if (candidate is not JsonObject row || (name != null && Text(row, "name") != name) ||
                    !string.Equals(ReleaseChecks.Repository(Text(row, "modURL")), repository, StringComparison.OrdinalIgnoreCase) ||
                    !IsPublisherReleaseAsset(row, release.Asset, repository))
                    continue;
                if (match != null) return null;
                match = row;
            }
            if (match == null || ModVersion.Parse(Text(match, "version")) is not { IsPrerelease: false } prior ||
                !(prior < selected) || match["status"] != null && match["status"] is not JsonObject ||
                ((match["status"] as JsonObject)?["beta"] is JsonValue flag && flag.TryGetValue<bool>(out bool beta) && beta))
                return null;
            return match;
        }

        private static bool IsPublisherReleaseAsset(JsonObject row, string asset, string repository)
        {
            if (!Uri.TryCreate(Text(row, "downloadURL"), UriKind.Absolute, out var url) ||
                url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
                return false;
            var segments = url.AbsolutePath.Trim('/').Split('/');
            return segments.Length == 6 && segments[2] == "releases" && segments[3] == "download" &&
                string.Equals(Uri.UnescapeDataString(segments[5]), asset, StringComparison.Ordinal) &&
                string.Equals(url.GetLeftPart(UriPartial.Authority) + "/" + segments[0] + "/" + segments[1],
                    "https://github.com/" + repository, StringComparison.OrdinalIgnoreCase);
        }

        internal static void InitializeRelease(JsonObject row, string repository, DllPackage.DeveloperRelease release, string version)
        {
            row["version"] = version;
            row["downloadURL"] = ReleaseAssetUrl(repository, release);
            if (row["status"] is JsonObject status) status.Remove("working");
            row.Remove("testedon");
        }

        private static string ReleaseAssetUrl(string repository, DllPackage.DeveloperRelease release) =>
            "https://github.com/" + repository + "/releases/download/" +
            Uri.EscapeDataString(release.Tag) + "/" + Uri.EscapeDataString(release.Asset);

        private static void ApplyTest(JsonObject row, Metadata next)
        {
            var status = row["status"] as JsonObject;
            var tested = row["testedon"] as JsonObject;
            if ((row["status"] != null && status == null) || (row["testedon"] != null && tested == null))
                throw new IOException("The catalog test fields have an unsupported format.");
            status ??= (JsonObject)(row["status"] = new JsonObject());
            tested ??= (JsonObject)(row["testedon"] = new JsonObject());
            status["working"] = next.Status == "Working";
            tested["tldversion"] = next.Game;
        }

        private static JsonObject FindEntry(JsonNode root, string name, string repository,
            DllPackage.DeveloperRelease release, string version, bool allowUniqueAsset)
        {
            if (string.IsNullOrEmpty(name) && !allowUniqueAsset || ModVersion.Parse(version) == null || root?["mods"] is not JsonArray rows)
                return null;
            JsonObject match = null;
            foreach (var candidate in rows)
            {
                if (candidate is not JsonObject row || (name != null && Text(row, "name") != name)) continue;
                var package = ReleaseChecks.Repository(Text(row, "modURL"));
                string exactDownload = ReleaseAssetUrl(repository, release);
                if (!string.Equals(package, repository, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Text(row, "downloadURL"), exactDownload, StringComparison.OrdinalIgnoreCase) ||
                    ModVersion.Parse(Text(row, "version")) != ModVersion.Parse(version)) continue;
                if (match != null) throw new IOException("Multiple catalog entries match this release.");
                match = row;
            }
            return match;
        }

        internal static string BrowseSource(string source) =>
            TrySource(source, out string repository, out string reference, out string path)
                ? "https://github.com/" + repository + "/blob/" + reference + "/" + path : null;

        internal static string BrowseSourceHistory(string source) =>
            TrySource(source, out string repository, out string reference, out string path)
                ? "https://github.com/" + repository + "/commits/" + reference + "/" + path : null;

        private static bool TrySource(string source, out string repo, out string reference, out string path)
        {
            repo = reference = path = null;
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                uri.IdnHost != "raw.githubusercontent.com" || !uri.IsDefaultPort ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;
            string[] parts = uri.AbsolutePath.Trim('/').Split('/');
            int branch = parts.Length >= 6 && parts[2] == "refs" && parts[3] == "heads" ? 4 : 2;
            if (parts.Length <= branch + 1) return false;
            foreach (string part in parts)
                if (part.Length == 0 || part is "." or ".." || part.IndexOfAny(new[] { '%', '\\', ':' }) >= 0) return false;
            repo = ReleaseChecks.Repository("https://github.com/" + parts[0] + "/" + parts[1]);
            reference = parts[branch];
            path = string.Join("/", parts, branch + 1, parts.Length - branch - 1);
            return repo != null && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        }

        private static bool PublicRepository(JsonElement repo, string name) =>
            repo.GetProperty("visibility").GetString() == "public" &&
            string.Equals(repo.GetProperty("full_name").GetString(), name, StringComparison.OrdinalIgnoreCase);

        private static string Text(JsonObject row, string key) =>
            row?[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        private static Task<JsonElement> Get(string repo, string path, GitHubSession.RequestSession session,
            CancellationToken token) => Send(repo, path, HttpMethod.Get, session, token);

        private static async Task<JsonElement> Send(string repo, string path, HttpMethod method,
            GitHubSession.RequestSession session, CancellationToken token, string body = null)
        {
            if (GitHubSession.DeveloperAccountId(session) == 0) throw new IOException("The GitHub session changed.");
            using var request = new HttpRequestMessage(method, "https://api.github.com/repos/" + repo + path);
            request.Headers.UserAgent.ParseAdd("TldModManager");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
            if (!GitHubSession.ObserveScopes(session, response) || GitHubSession.DeveloperAccountId(session) == 0)
                throw new IOException("The GitHub session changed or write access was revoked.");
            DllPackage.ObserveAccountQuota(session.Generation, response);
            if (!response.IsSuccessStatusCode)
                throw new IOException($"GitHub denied the catalog operation (HTTP {(int)response.StatusCode}).");
            using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            return data.RootElement.Clone();
        }
    }
}
