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
        internal sealed class ContentMetadata
        {
            public string Name { get; }
            public string Author { get; }
            public string Repository { get; }
            public string[] Dependencies { get; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string ArchiveAsset { get; init; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string DeclaredName { get; init; }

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

        internal static Task<ArchiveLayout> StageContent(string path, string file, string digest, string version,
            ContentMetadata source, CancellationToken token) => StageContentPayload(path, file, digest, version, source, MaxExpandedBytes, token);

        private static async Task<ArchiveLayout> StageContentPayload(string path, string file, string digest, string version,
            ContentMetadata source, long expansionBudget, CancellationToken token)
        {
            if (!IsComponentPath(file) || !SafeArchiveSegment(file) || digest == null || ModVersion.Parse(version) == null)
                throw UnsupportedPackage("A standalone ModComponent requires an exact release asset, version and published SHA-256.");
            CheckImportPath(Path.GetDirectoryName(path));
            CheckImportPath(path);
            if (await PackageDigest(path, token).ConfigureAwait(false) != digest)
                throw new IOException("ModComponent SHA-256 does not match the verified asset.");
            await ValidateModComponent(path, new byte[64 * 1024], expansionBudget, token).ConfigureAwait(false);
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
                !string.Equals(NormalizeContentName(name), NormalizeContentName(source.DeclaredName ?? source.Name), StringComparison.OrdinalIgnoreCase) ||
                !ManagerMod.MatchesCatalogAuthor(source.Author, author) ||
                ModVersion.Parse(Name("Version")) != ModVersion.Parse(version))
                throw new IOException("The ModComponent buildinfo name, publisher or version does not match the verified release.");
            var dependencies = new HashSet<string>(source.Dependencies ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase)
                { SplitContentLoader };
            dependencies.UnionWith(ReadContentRequirements(root));
            return new ArchiveLayout { Folder = "", Main = file, Version = version, ArchiveHash = digest,
                Content = new ContentMetadata(source.Name, source.Author, source.Repository, new List<string>(dependencies).ToArray())
                    { ArchiveAsset = source.ArchiveAsset, DeclaredName = source.DeclaredName },
                Files = new() { new ArchiveFile(file, path, digest) } };
        }

        internal static async Task<ArchiveLayout> TryStageContentArchive(string archive, bool normalized, string digest,
            string version, ContentMetadata source, string expectedFile, CancellationToken token)
        {
            using var zip = OpenVerifiedZip(archive, normalizedArchive: normalized);
            bool buildInfo = false;
            int files = 0, components = 0;
            ZipArchiveEntry component = null;
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                if (entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return null;
                files++;
                buildInfo |= entry.FullName.Equals("buildinfo.json", StringComparison.OrdinalIgnoreCase);
                if (IsComponentPath(entry.FullName)) { component = entry; components++; }
            }
            if (!buildInfo && components == 0) return null;
            if (components > 1 || components > 0 && (buildInfo || files != 1))
                throw UnsupportedPackage("The content archive has multiple payloads with unverified package roles.");
            if (source?.ArchiveAsset == null || digest == null)
                throw UnsupportedPackage("A content archive requires an exact catalog release and a verified SHA-256.");

            string file = component == null ? Path.ChangeExtension(source.ArchiveAsset, ".modcomponent") : component.Name;
            if (!SafeArchiveSegment(file) || expectedFile != null && !SamePackagePath(expectedFile, file))
                throw UnsupportedPackage("The content archive changes the installed package target.");
            if (component == null)
            {
                string payloadHash = normalized ? await PackageDigest(archive, token).ConfigureAwait(false) : digest;
                return await StageContent(archive, file, payloadHash, version, source, token).ConfigureAwait(false);
            }

            var paths = new ArchivePaths();
            foreach (var entry in zip.Entries)
            {
                bool directory = entry.FullName.EndsWith("/", StringComparison.Ordinal);
                paths.Add(entry.FullName, directory, entry.ExternalAttributes);
                if (directory && entry.Length != 0)
                    throw ArchivePathError(entry.FullName, "a directory record contains file data");
            }
            if (!IsSupportedAssetSize(file, component.Length))
                throw new IOException("The nested ModComponent is outside the supported archive size range.");
            RequireStagingSpace(archive, component.Length);
            string staged = archive + ".content.stage";
            try
            {
                string nestedHash = await StageArchiveEntry(component, staged, new byte[64 * 1024], token).ConfigureAwait(false);
                return await StageContentPayload(staged, file, nestedHash, version, source,
                    MaxExpandedBytes - component.Length, token).ConfigureAwait(false);
            }
            catch { DiscardStaging(staged); throw; }
        }

        internal static async Task<ArchiveLayout> StageRecordedContentArchive(string original, string file, Asset asset,
            ContentMetadata source, CancellationToken token)
        {
            string archive = NormalizePackageArchive(original, source.ArchiveAsset, token);
            ArchiveLayout layout = null;
            try
            {
                layout = await TryStageContentArchive(archive, archive != original, asset.Digest, asset.Version, source, file, token)
                    .ConfigureAwait(false) ?? throw UnsupportedPackage("The release no longer contains the recorded content package.");
                layout.ArchiveHash = asset.Digest;
                layout.PublishedTag = PublishedReleaseTag(asset);
                return layout;
            }
            finally
            {
                if (archive != original && layout?.Files[0].Staged != archive) DiscardStaging(archive);
            }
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
        private static DllPackage.ContentMetadata CatalogContentSource(ReleaseChecks.Entry entry, string archive = null) =>
            new(entry.Name, entry.Author, entry.Repository, entry.Dependencies)
            {
                ArchiveAsset = archive,
                DeclaredName = entry.IdentityAliases is { Length: 1 } names ? names[0] : null
            };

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
                    CatalogContentSource(entry), token);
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
