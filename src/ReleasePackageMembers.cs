using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        private const string ReleaseManifestFence = "```tldmodmanager-package";

        internal readonly record struct ReleaseMember(string Name, string Target, Uri Url, long Size, string Digest);
        internal readonly record struct ReleaseCompanion(string Name, Uri Url, long Size, string Digest,
            string PackageDigest, string MembersJson = null);

        private static bool HasReleaseManifest(string body) =>
            body?.Contains(ReleaseManifestFence, StringComparison.Ordinal) == true;

        private static bool IsReleaseDocumentation(JsonElement asset)
        {
            if (!TryPublishedReleaseDigest(asset, out _)) return false;
            string name = asset.GetProperty("name").GetString()?.ToLowerInvariant();
            if (name is "sha256sums" or "sha256sums.txt" or "checksums.txt" or "checksums.sha256") return true;
            string stem = Path.GetFileNameWithoutExtension(name);
            return stem is "readme" or "license" or "licence" or "copying" or "notice" or "changelog" &&
                (Path.GetExtension(name) is "" or ".md" or ".txt" or ".rst");
        }

        private static bool TryPublishedReleaseDigest(JsonElement asset, out string hash)
        {
            hash = null;
            if (!asset.TryGetProperty("digest", out var node) || node.ValueKind != JsonValueKind.String ||
                !ValidPublishedDigest(node.GetString())) return false;
            hash = node.GetString()[7..].ToUpperInvariant();
            return true;
        }

        private static bool NeedsReleaseMembership(string file, JsonElement assets, string body)
        {
            if (HasReleaseManifest(body)) return true;
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString();
                if (string.Equals(name, file, StringComparison.Ordinal) || IsReleaseDocumentation(asset)) continue;
                // Independently versioned DLLs can share a repository. An ancillary payload needs a package declaration.
                if (name?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) != true) return true;
            }
            return false;
        }

        private static ReleaseCompanion? FindReleaseCompanion(string repository, string tag, string dll,
            string digest, JsonElement assets, string body)
        {
            if (!SafeArchiveSegment(dll) || digest == null || !dll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                dll.Equals("TldModManager.dll", StringComparison.OrdinalIgnoreCase)) return null;
            if (HasReleaseManifest(body))
                return DeclaredReleaseCompanion(repository, tag, dll, digest, assets, body);

            // Preserve compatibility for an exact DLL + ModComponent pair, with optional verified documentation.
            string companionName = Path.ChangeExtension(dll, ".modcomponent");
            ReleaseMember? companion = null;
            int entryPoints = 0;
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString();
                if (name == dll) { entryPoints++; continue; }
                if (IsReleaseDocumentation(asset)) continue;
                if (name != companionName || companion.HasValue ||
                    !TryReleaseMember(asset, repository, tag, companionName, out var member)) return null;
                companion = member;
            }
            if (entryPoints != 1 || companion is not ReleaseMember content) return null;
            string fingerprint = HashReleaseMembers($"TLDModManager split release v1\n{dll}\n{digest}\n{companionName}\n{content.Digest}");
            return new ReleaseCompanion(content.Name, content.Url, content.Size, content.Digest, fingerprint);
        }

        private static ReleaseCompanion? DeclaredReleaseCompanion(string repository, string tag, string dll,
            string digest, JsonElement assets, string body)
        {
            int start = body.IndexOf(ReleaseManifestFence, StringComparison.Ordinal);
            int json = start + ReleaseManifestFence.Length;
            if ((start > 0 && body[start - 1] != '\n') || json >= body.Length || body[json] is not ('\r' or '\n')) return null;
            int end = body.IndexOf("\n```", json, StringComparison.Ordinal);
            if (end < 0 || end - json > 32 * 1024 ||
                (end + 4 < body.Length && body[end + 4] is not ('\r' or '\n')) ||
                body.IndexOf(ReleaseManifestFence, json, StringComparison.Ordinal) >= 0) return null;
            try
            {
                using var document = JsonDocument.Parse(body.Substring(json, end - json));
                var manifest = document.RootElement;
                if (!ManifestFields(manifest, "schemaVersion", "packages") ||
                    manifest.GetProperty("schemaVersion").GetInt32() != 1) return null;
                var packages = manifest.GetProperty("packages");
                if (packages.GetArrayLength() is < 1 or > 32) return null;
                JsonElement selected = default;
                foreach (var package in packages.EnumerateArray())
                {
                    if (!ManifestFields(package, "entryPoint", "files")) return null;
                    if (package.GetProperty("entryPoint").GetString() != dll) continue;
                    if (selected.ValueKind != JsonValueKind.Undefined) return null;
                    selected = package.GetProperty("files");
                }
                if (selected.ValueKind != JsonValueKind.Array || selected.GetArrayLength() is < 1 or > 31) return null;
                var releaseAssets = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var asset in assets.EnumerateArray())
                    if (!releaseAssets.TryAdd(asset.GetProperty("name").GetString(), asset)) return null;

                var members = new List<ReleaseMember>();
                var assetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dll };
                var paths = new ArchivePaths();
                paths.Add(dll, false, 0);
                long total = 0;
                foreach (var file in selected.EnumerateArray())
                {
                    if (!ManifestFields(file, "asset", "target")) return null;
                    string name = file.GetProperty("asset").GetString();
                    string target = file.GetProperty("target").GetString();
                    if (name == null || !assetNames.Add(name) || FlatMemberRole(dll, target) != "Resource" ||
                        !string.Equals(Path.GetExtension(name), Path.GetExtension(target), StringComparison.OrdinalIgnoreCase) ||
                        !releaseAssets.TryGetValue(name, out var asset) || asset.GetProperty("name").GetString() != name ||
                        !TryReleaseMember(asset, repository, tag, target, out var member)) return null;
                    paths.Add(target, false, 0);
                    total += member.Size;
                    if (total > MaxArchiveBytes) return null;
                    members.Add(member);
                }
                members.Sort((left, right) => StringComparer.Ordinal.Compare(left.Target, right.Target));
                var fingerprint = new StringBuilder("TLDModManager declared release v1\n")
                    .Append(dll).Append('\n').Append(digest).Append('\n');
                foreach (var member in members) fingerprint.Append(member.Name).Append('\n')
                    .Append(member.Target).Append('\n').Append(member.Digest).Append('\n');
                var first = members[0];
                return new ReleaseCompanion(first.Name, first.Url, total, first.Digest,
                    HashReleaseMembers(fingerprint.ToString()), JsonSerializer.Serialize(members));
            }
            catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or
                ArgumentException or FormatException or IOException) { return null; }
        }

        private static bool ManifestFields(JsonElement node, string first, string second)
        {
            if (node.ValueKind != JsonValueKind.Object) return false;
            int fields = 0;
            foreach (var property in node.EnumerateObject())
                fields |= property.Name == first && (fields & 1) == 0 ? 1 :
                    property.Name == second && (fields & 2) == 0 ? 2 : 4;
            return fields == 3;
        }

        private static bool TryReleaseMember(JsonElement asset, string repository, string tag, string target,
            out ReleaseMember member)
        {
            member = default;
            string name = asset.GetProperty("name").GetString();
            long size = asset.GetProperty("size").GetInt64();
            if (string.IsNullOrEmpty(name) || !SafeArchiveSegment(name) || !IsSupportedAssetSize(name, size) ||
                !TryPublishedReleaseDigest(asset, out string digest)) return false;
            var url = new Uri($"https://github.com/{repository}/releases/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(name)}");
            member = new ReleaseMember(name, target, url, size, digest);
            return true;
        }

        private static string HashReleaseMembers(string value) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        internal static ReleaseCompanion? CatalogReleaseCompanion(string repository, string tag, string dll,
            string digest, JsonElement assets)
        {
            if (!SafeArchiveSegment(dll) || !dll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                assets.ValueKind != JsonValueKind.Array || assets.GetArrayLength() is < 1 or > 31) return null;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { dll };
            var paths = new ArchivePaths();
            var members = new List<ReleaseMember>();
            long total = 0;
            try
            {
                paths.Add(dll, false, 0);
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString();
                    string target = asset.TryGetProperty("target", out var destination) ? destination.GetString() : name;
                    if (name == null || !names.Add(name) || !SafeArchiveSegment(name) || FlatMemberRole(dll, target) != "Resource" ||
                        !string.Equals(Path.GetExtension(name), Path.GetExtension(target), StringComparison.OrdinalIgnoreCase) ||
                        !ReleaseChecks.ValidUnifiedAsset(repository, tag, name, asset) ||
                        ReleaseChecks.UnifiedAssetDigest(asset, out _) is not string hash) return null;
                    var size = asset.GetProperty("size").GetInt64();
                    if (!IsSupportedAssetSize(name, size) || (total += size) > MaxArchiveBytes) return null;
                    paths.Add(target, false, 0);
                    members.Add(new ReleaseMember(name, target, new Uri(asset.GetProperty("url").GetString()), size, hash.ToUpperInvariant()));
                }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                return null;
            }
            members.Sort((left, right) => StringComparer.Ordinal.Compare(left.Target, right.Target));
            var fingerprint = new StringBuilder("TLDModManager declared release v1\n").Append(dll).Append('\n').Append(digest).Append('\n');
            foreach (var member in members)
                fingerprint.Append(member.Name).Append('\n').Append(member.Target).Append('\n').Append(member.Digest).Append('\n');
            var first = members[0];
            return new ReleaseCompanion(first.Name, first.Url, total, first.Digest,
                HashReleaseMembers(fingerprint.ToString()), JsonSerializer.Serialize(members));
        }
    }
}
