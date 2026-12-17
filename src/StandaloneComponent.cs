using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal sealed class ContentMetadata
        {
            public string Name { get; }
            public string Author { get; }
            public string Repository { get; }
            public string[] Dependencies { get; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string ArchiveAsset { get; init; }

            public ContentMetadata(string name, string author, string repository, string[] dependencies)
            {
                Name = name;
                Author = author;
                Repository = repository;
                Dependencies = dependencies;
            }
            internal PackageIdentity Identity(string version) => new(Name, Author, version, Name, Dependencies);
        }

        internal static bool IsComponentPath(string path) =>
            path?.EndsWith(".modcomponent", StringComparison.OrdinalIgnoreCase) == true;

        internal static async Task<ArchiveLayout> StageContent(string path, string file, string digest, string version,
            ContentMetadata source, CancellationToken token)
        {
            if (!IsComponentPath(file) || !SafeArchiveSegment(file) || digest == null || ModVersion.Parse(version) == null)
                throw UnsupportedPackage("A standalone ModComponent requires an exact release asset, version and published SHA-256.");
            if (Digest(path) != digest) throw new IOException("ModComponent SHA-256 does not match the published asset.");
            await VerifyExistingComponent(path, token).ConfigureAwait(false);
            using var archive = OpenVerifiedZip(path, ComponentZipEntryLimit);
            System.IO.Compression.ZipArchiveEntry info = null;
            foreach (var entry in archive.Entries)
                if (entry.FullName.Equals("buildinfo.json", StringComparison.OrdinalIgnoreCase)) info = entry;
            if (info == null || info.Length is <= 0 or > 65536)
                throw UnsupportedPackage("No bounded buildinfo.json declares the ModComponent identity.");
            using var stream = info.Open();
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            string Name(string field) => root.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
            string name = Name("Name"), author = Name("Author");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(author) ||
                !string.Equals(NormalizeContentName(name), NormalizeContentName(source.Name), StringComparison.OrdinalIgnoreCase) ||
                !ManagerMod.MatchesCatalogAuthor(source.Author, author) ||
                ModVersion.Parse(Name("Version")) != ModVersion.Parse(version))
                throw new IOException("The ModComponent buildinfo name, publisher or version does not match the verified release.");
            var dependencies = new HashSet<string>(source.Dependencies ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase)
                { SplitContentLoader };
            dependencies.UnionWith(ReadContentRequirements(root));
            return new ArchiveLayout { Folder = "", Main = file, Version = version, ArchiveHash = digest,
                Content = new ContentMetadata(source.Name, source.Author, source.Repository, new List<string>(dependencies).ToArray())
                    { ArchiveAsset = source.ArchiveAsset },
                Files = new() { new ArchiveFile(file, path, digest) } };
        }

        private static IEnumerable<string> ReadContentRequirements(JsonElement root)
        {
            if (root.TryGetProperty("Requires", out var required))
            {
                if (required.ValueKind != JsonValueKind.Array || required.GetArrayLength() > 32)
                    throw UnsupportedPackage("Invalid ModComponent dependency metadata.");
                foreach (var dependency in required.EnumerateArray())
                {
                    if (dependency.ValueKind != JsonValueKind.String || dependency.GetString().Length > 150)
                        throw UnsupportedPackage("Unrecognized ModComponent dependency metadata.");
                    string name = dependency.GetString().Trim();
                    if (name.Length != 0) yield return name;
                }
            }
        }

        private static string NormalizeContentName(string value) =>
            string.Concat(Array.FindAll((value ?? "").ToCharArray(), char.IsLetterOrDigit));

        internal static void VerifyContentDependencies(ArchiveLayout package, List<ModRow> inventory,
            List<ReleaseChecks.Entry> catalog = null, ModRow owner = null)
        {
            if (package == null) return;
            catalog ??= new();
            var missing = new List<string>();
            var members = new List<DependencyRequirement>(owner == null
                ? ComponentRequirements(ReadPackageComponents(package, CancellationToken.None))
                : InstalledComponentRequirements(owner));
            foreach (string dependency in package.Content?.Dependencies ?? Array.Empty<string>())
                if (!members.Exists(item => item.MatchesContentName(dependency))) members.Add(new(dependency));
            foreach (var requirement in members)
            {
                if (requirement.ContentMember && package.Files.Exists(file => IsComponentPath(file.Relative) &&
                    string.Equals(Path.GetFileNameWithoutExtension(file.Relative), DependencyRequirement.ContentKey(requirement.Name),
                        StringComparison.OrdinalIgnoreCase) &&
                    (owner == null ? file.Staged != null && string.Equals(DiscoveryDigest(file.Staged), file.Hash, StringComparison.OrdinalIgnoreCase) :
                        HasVerifiedContentMember(owner, requirement.Name)))) continue;
                if (ReleaseChecks.ResolveDependencyProviders(catalog, inventory, requirement).FindAll(row => row.State == ModState.Enabled).Count != 1)
                    missing.Add(requirement.Name);
            }
            if (missing.Count != 0) throw new MissingModDependencies(missing.ToArray());
        }
    }

    public sealed partial class ManagerMod
    {
        private async Task<InstallDraft> StageContentInstall(ReleaseChecks.Entry entry, string file, DllPackage.Asset asset,
            List<ModRow> inventory, CancellationToken token, bool planning, CatalogDownloadProgress progress)
        {
            if (!CatalogTargetEvidence(entry, file, asset).HasValue || asset.MissingPublishedChecksum ||
                !SameName(file, entry.File) || entry.RequiresMultipleFiles || asset.HasCompanionAssets)
                throw new CatalogAssetUnavailable("A standalone ModComponent requires an exact catalog release asset and published SHA-256.");
            var occupants = inventory.FindAll(row => SameName(row.File, file));
            var existing = occupants.Count == 1 && occupants[0].ContentOnly && !occupants[0].ManagedFlatPackage
                ? occupants[0] : null;
            if (occupants.Count != 0 && existing == null)
                throw new IOException("A ModComponent already occupies this file name. Existing files will be preserved.");
            string path = await StageInstallAsset(asset, token, progress);
            try
            {
                var package = await DllPackage.StageContent(path, file, asset.Digest, asset.Version,
                    new DllPackage.ContentMetadata(entry.Name, entry.Author, entry.Repository, entry.Dependencies), token);
                package.PublishedTag = DllPackage.PublishedReleaseTag(asset);
                if (existing != null)
                {
                    string root = existing.State == ModState.Disabled
                        ? Path.Combine(DllPackage.Root, "Disabled", "Mods") : MelonLoader.Utils.MelonEnvironment.ModsDirectory;
                    if (!SameName(existing.Path, Path.Combine(root, file)))
                        throw new IOException("The existing ModComponent is outside its supported installation folder.");
                    await DllPackage.VerifyExistingComponent(existing.Path, token);
                    if (DllPackage.Digest(existing.Path) != asset.Digest)
                        throw new IOException("The installed ModComponent does not match the exact published SHA-256. Its file has been preserved.");
                    package.AdoptExistingPath = existing.Path;
                }
                if (!planning) DllPackage.VerifyContentDependencies(package, inventory);
                return new InstallDraft(file, path, asset.Digest, package.Content.Identity(asset.Version),
                    entry.Repository, Package: package, ReleaseAsset: file) { OriginalReleaseTag = package.PublishedTag };
            }
            catch { DropDraft(path); throw; }
        }
    }
}
