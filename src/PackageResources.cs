using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal static Task<long> VerifyExistingComponent(string path, CancellationToken token)
        {
            CheckImportPath(Path.GetDirectoryName(path));
            CheckImportPath(path);
            return ValidateModComponent(path, new byte[64 * 1024], MaxExpandedBytes, token);
        }

        internal static bool IsModComponentContainer(string path)
        {
            using var archive = OpenVerifiedZip(path, ComponentZipEntryLimit);
            return archive.Entries.Count > 0;
        }

        private static bool PackageResourceExtension(string extension) =>
            extension is ".json" or ".txt" or ".md" or ".png" or ".jpg" or ".jpeg" or ".bundle" or ".unity3d";

        internal readonly record struct PackageComponentInfo(string File, string Version, bool RequiresDlc,
            IReadOnlyList<string> Dependencies);

        private static readonly Dictionary<string, PackageComponentInfo> ComponentMetadata = new(StringComparer.OrdinalIgnoreCase);

        internal static bool PackageRequiresDlc(ArchiveLayout package, CancellationToken token) =>
            ReadPackageComponents(package, token).Exists(component => component.RequiresDlc);

        internal static List<PackageComponentInfo> ReadPackageComponents(ArchiveLayout package, CancellationToken token)
        {
            var result = new List<PackageComponentInfo>();
            if (package == null) return result;
            foreach (var file in package.Files)
            {
                if (!IsComponentPath(file.Relative)) continue;
                token.ThrowIfCancellationRequested();
                result.Add(ReadComponentInfo(file));
            }
            return result;
        }

        private static PackageComponentInfo ReadComponentInfo(ArchiveFile file)
        {
            lock (ComponentMetadata)
                if (file.Hash != null && ComponentMetadata.TryGetValue(file.Hash, out var cached))
                    return cached with { File = file.Relative };

            using var archive = OpenVerifiedZip(file.Staged, ComponentZipEntryLimit);
            var component = new PackageComponentInfo(file.Relative, null, false, new[] { SplitContentLoader });
            foreach (var entry in archive.Entries)
            {
                if (!entry.FullName.Equals("buildinfo.json", StringComparison.OrdinalIgnoreCase)) continue;
                if (entry.Length > 64 * 1024) throw new IOException("ModComponent BuildInfo exceeds its size limit.");
                using var stream = entry.Open();
                using var document = JsonDocument.Parse(stream);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    throw new IOException("ModComponent BuildInfo must be a JSON object.");
                bool needsDlc = false;
                if (document.RootElement.TryGetProperty("RequiresDLC", out var requirement))
                {
                    needsDlc = requirement.ValueKind == JsonValueKind.True;
                    if (!needsDlc && requirement.ValueKind != JsonValueKind.False)
                        throw new IOException("ModComponent BuildInfo contains an invalid DLC requirement.");
                }
                string version = document.RootElement.TryGetProperty("Version", out var value) &&
                    value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                var dependencies = new List<string> { SplitContentLoader };
                dependencies.AddRange(ReadContentRequirements(document.RootElement));
                component = new(file.Relative, ModVersion.Parse(version) != null ? version : null, needsDlc, dependencies);
                break;
            }
            if (file.Hash != null)
                lock (ComponentMetadata)
                {
                    if (ComponentMetadata.Count >= 512) ComponentMetadata.Clear();
                    ComponentMetadata[file.Hash] = component;
                }
            return component;
        }

        internal static IEnumerable<ArchiveFile> VerifiedContentFiles(ModRow row, string requiredFile = null)
        {
            if (row.Path == null || row.ComponentActivationMismatch || row.HasUnverifiedGeneratedComponents) yield break;
            var package = row.PreparedPackage ?? (row.PendingPackageChange ? null : ReadInstalledFlat(row) ?? OwnedArchive(row));
            if (package?.Files == null || !string.Equals(package.Main, row.File, StringComparison.OrdinalIgnoreCase)) yield break;
            string root = Path.GetDirectoryName(row.Path);
            if (!package.Flat && row.PreparedPackage == null) root = Path.GetDirectoryName(root);
            bool checkedOwner = row.PreparedPackage != null;
            foreach (var member in package.Files)
            {
                if (!IsComponentPath(member.Relative) || requiredFile != null &&
                    !string.Equals(Path.GetFileNameWithoutExtension(member.Relative),
                        DependencyRequirement.ContentKey(requiredFile), StringComparison.OrdinalIgnoreCase)) continue;
                string path = row.PreparedPackage == null ? ArchiveBackupPath(root, package, member.Relative, allowMissing: true) : member.Staged;
                if (path != null && File.Exists(path) && string.Equals(DiscoveryDigest(path), member.Hash, StringComparison.OrdinalIgnoreCase))
                {
                    if (!checkedOwner)
                    {
                        var main = package.Files.Find(file => string.Equals(file.Relative, package.Main, StringComparison.OrdinalIgnoreCase));
                        if (main.Hash == null || !string.Equals(DiscoveryDigest(row.Path), main.Hash, StringComparison.OrdinalIgnoreCase)) yield break;
                        checkedOwner = true;
                    }
                    yield return member with { Staged = path };
                }
            }
        }

        internal static bool HasVerifiedContentMember(ModRow row, string name) => VerifiedContentMemberDigest(row, name) != null;

        internal static string VerifiedContentMemberDigest(ModRow row, string name)
        {
            try
            {
                using var matches = VerifiedContentFiles(row, name).GetEnumerator();
                if (!matches.MoveNext()) return null;
                string digest = matches.Current.Hash;
                return !matches.MoveNext() ? digest : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }

        internal static IEnumerable<DependencyRequirement> ComponentRequirements(IEnumerable<PackageComponentInfo> components)
        {
            if (components == null) yield break;
            foreach (var component in components)
                foreach (string name in component.Dependencies)
                    yield return new(name, ContentMember: !string.Equals(name, SplitContentLoader, StringComparison.OrdinalIgnoreCase));
        }

        internal static IEnumerable<DependencyRequirement> InstalledComponentRequirements(ModRow row)
        {
            foreach (var file in VerifiedContentFiles(row))
                foreach (var requirement in ComponentRequirements(new[] { ReadComponentInfo(file) }))
                    yield return requirement;
        }

        // A ModComponent file is itself a content archive. Validate it without expanding it
        // on disk, since ModComponent reads the original container at runtime.
        private static async Task<long> ValidateModComponent(string path, byte[] buffer, long expansionBudget,
            CancellationToken token)
        {
            using var archive = OpenVerifiedZip(path, ComponentZipEntryLimit);
            var paths = new ArchivePaths();
            long expanded = 0;
            foreach (var entry in archive.Entries)
            {
                token.ThrowIfCancellationRequested();
                bool directory = entry.FullName.EndsWith("/", StringComparison.Ordinal);
                paths.Add(entry.FullName, directory, entry.ExternalAttributes);
                if (directory)
                {
                    if (entry.Length != 0) throw ArchivePathError(entry.FullName, "a ModComponent directory record contains file data");
                    continue;
                }
                string extension = Path.GetExtension(entry.FullName).ToLowerInvariant();
                bool rarityData = extension == ".ir";
                bool catalogHash = extension == ".hash";
                if (catalogHash)
                {
                    // Addressables cache metadata stays inside the component. It is not a package digest.
                    if (entry.Length != 32 || !entry.FullName.StartsWith("bundle/catalog", StringComparison.Ordinal) ||
                        entry.FullName.IndexOf('/', 7) >= 0 || !entry.FullName.EndsWith(".hash", StringComparison.Ordinal) ||
                        archive.GetEntry(entry.FullName[..^5] + ".json") == null)
                        throw UnsupportedPackage("Unsupported or unpaired Addressables hash: " + entry.FullName);
                }
                else if (!PackageResourceExtension(extension) && !rarityData)
                    throw UnsupportedPackage("The ModComponent contains unsupported content: " + entry.FullName);
                if (entry.Length <= 0 || entry.Length > expansionBudget - expanded)
                    throw new IOException("The ModComponent exceeds the remaining archive expansion budget or contains an empty file.");
                if (rarityData && entry.Length > 64 * 1024)
                    throw UnsupportedPackage("Item rarity data exceeds the 64 KiB limit: " + entry.FullName);
                expanded += entry.Length;
                bool paired = extension == ".json" && archive.GetEntry(entry.FullName[..^5] + ".hash") != null;
                if (paired && entry.Length > 1024 * 1024)
                    throw UnsupportedPackage("The Addressables catalog exceeds the 1 MiB inspection limit.");
                using var catalog = paired ? new MemoryStream((int)entry.Length) : null;
                using var stream = entry.Open();
                long read = 0;
                uint crc = uint.MaxValue;
                int count;
                while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, token)) != 0)
                {
                    read += count;
                    if (read > entry.Length) throw new IOException("A ModComponent entry expands beyond its declared size.");
                    if (catalogHash)
                        for (int i = 0; i < count; i++)
                            if (!Uri.IsHexDigit((char)buffer[i]))
                                throw UnsupportedPackage("Invalid Addressables catalog hash: " + entry.FullName);
                    catalog?.Write(buffer, 0, count);
                    if (rarityData)
                        for (int i = 0; i < count; i++)
                            if (buffer[i] is not (9 or 10 or 13 or >= 32 and <= 126))
                                throw UnsupportedPackage("Item rarity data is not plain text: " + entry.FullName);
                    crc = UpdateZipCrc(crc, buffer, count);
                }
                if (read != entry.Length || ~crc != entry.Crc32)
                    throw new IOException("A ModComponent entry failed its CRC-32 integrity check.");
                if (paired) ValidateAddressablesCatalog(archive, catalog);
            }
            if (expanded == 0) throw new IOException("The ModComponent contains no resources.");
            return expanded;
        }

        private static void ValidateAddressablesCatalog(ZipArchive archive, MemoryStream catalog)
        {
            try
            {
                catalog.Position = 0;
                using var document = JsonDocument.Parse(catalog);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("m_LocatorId", out var locator) && locator.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(locator.GetString()) &&
                    root.TryGetProperty("m_InternalIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
                {
                    bool found = false;
                    foreach (var id in ids.EnumerateArray())
                    {
                        if (id.ValueKind != JsonValueKind.String) throw UnsupportedPackage("Invalid Addressables resource ID.");
                        string path = id.GetString().Replace('\\', '/');
                        if (!path.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) continue;
                        if (path.Contains(':') || path.StartsWith("//", StringComparison.Ordinal) ||
                            path.Contains("/../", StringComparison.Ordinal) || path.StartsWith("../", StringComparison.Ordinal) ||
                            archive.GetEntry("bundle/" + Path.GetFileName(path)) == null)
                            throw UnsupportedPackage("The Addressables catalog requires a non-local or missing bundle.");
                        found = true;
                    }
                    if (found) return;
                }
            }
            catch (JsonException) { throw UnsupportedPackage("The Addressables catalog is not valid JSON."); }
            throw UnsupportedPackage("The Addressables catalog does not identify local bundles.");
        }

        private static IOException ArchivePathError(string name, string reason)
        {
            var error = new IOException($"Archive entry {JsonSerializer.Serialize(name)} was rejected because {reason}.");
            error.Data["Package structure"] = false;
            return error;
        }

        // Track implicit directories so a file cannot shadow a directory regardless of ZIP order.
        private sealed class ArchivePaths
        {
            private readonly HashSet<string> entries = new(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> files = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, string> directories = new(StringComparer.OrdinalIgnoreCase);

            internal void Add(string name, bool directory, int attributes)
            {
                if (((attributes >> 16) & 0xF000) == 0xA000 ||
                    (attributes & (int)FileAttributes.ReparsePoint) != 0)
                    throw ArchivePathError(name, "archive links are unsupported");
                string path = directory ? name[..^1] : name;
                if (name.Contains('\\'))
                    throw ArchivePathError(name, "ZIP paths must use forward slashes");
                if (path.StartsWith("/", StringComparison.Ordinal))
                    throw ArchivePathError(name, "absolute paths are unsupported");
                string[] parts = path.Split('/');
                if (parts.Length > 12)
                    throw ArchivePathError(name, "the path exceeds the allowed directory depth");
                foreach (string part in parts)
                {
                    if (part is "." or "..")
                        throw ArchivePathError(name, "relative traversal segments are unsupported");
                    if (!SafeArchiveSegment(part))
                        throw ArchivePathError(name, $"the path segment {JsonSerializer.Serialize(part)} is unsafe");
                }
                if (!entries.Add(path))
                    throw ArchivePathError(name, "another ZIP record already uses this path");
                string parent = "";
                for (int i = 0; i < parts.Length - (directory ? 0 : 1); i++)
                {
                    parent = i == 0 ? parts[i] : parent + "/" + parts[i];
                    if (files.Contains(parent))
                        throw ArchivePathError(name, $"parent path {JsonSerializer.Serialize(parent)} is already a file");
                    if (directories.TryGetValue(parent, out string spelling) && spelling != parent)
                        throw ArchivePathError(name, $"directory casing conflicts with {JsonSerializer.Serialize(spelling)}");
                    directories[parent] = parent;
                }
                if (!directory && (directories.ContainsKey(path) || !files.Add(path)))
                    throw ArchivePathError(name, "the file path conflicts with an existing directory");
            }
        }
    }
}
