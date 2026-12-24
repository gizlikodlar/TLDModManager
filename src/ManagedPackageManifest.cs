using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using MelonLoader.Utils;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal readonly record struct ManagedPackageManifest(int SchemaVersion, string PackageId, string Version,
            IReadOnlyList<ManagedPackageMember> Members)
        {
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string ArchiveHash { get; init; } = null;
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string PublishedTag { get; init; } = null;
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
            public bool SplitRelease { get; init; } = false;
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
            public bool Plugin { get; init; } = false;
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public ContentMetadata Content { get; init; } = null;
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string Variant { get; init; } = null;
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string ResourceRoot { get; init; } = null;
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public PackageSourceReceipt Source { get; init; } = null;
        }

        internal sealed class PackageSourceReceipt
        {
            public string Repository { get; init; }
            public string Tag { get; init; }
            public string Asset { get; init; }
            public string Digest { get; init; }
            public string CatalogId { get; init; }
            public long RepositoryId { get; init; }
            public long ReleaseId { get; init; }
            public long AssetId { get; init; }
            public bool Experimental { get; init; }

            internal bool SameRelease(PackageSourceReceipt other) => RepositoryId == other.RepositoryId &&
                ReleaseId == other.ReleaseId && AssetId == other.AssetId && CatalogId == other.CatalogId &&
                Experimental == other.Experimental && Tag == other.Tag && Asset == other.Asset && Digest == other.Digest;
        }

        internal readonly record struct ManagedPackageMember(string Target, string Role, long Size, string Hash);

        private static ManagedPackageManifest DescribeInstall(string file, string staged, string digest,
            PackageIdentity identity, ArchiveLayout archive, string existingId = null, string publishedTag = null,
            PackageSourceReceipt source = null)
        {
            // These fields are taken from the verified DLL, independent of its path and release version.
            // The ID identifies the declared mod; it is not proof of publisher or file ownership.
            string Normalize(string value) => (value ?? "").Trim().Normalize().ToUpperInvariant();
            byte[] key = JsonSerializer.SerializeToUtf8Bytes(archive?.Content is ContentMetadata content
                ? new[] { "ModComponent", Normalize(content.Repository), Normalize(file) } : new[]
                { Normalize(identity.Assembly), Normalize(identity.Name), Normalize(identity.Author) });
            string id = existingId ?? Convert.ToHexString(SHA256.HashData(key));
            var members = new List<ManagedPackageMember>();
            if (archive == null)
                members.Add(new ManagedPackageMember(file, "EntryPoint", new FileInfo(staged).Length, digest));
            else
                foreach (var member in archive.Files)
                    members.Add(new ManagedPackageMember((archive.Flat ? "" : archive.Folder + "/") + member.Relative,
                        archive.Flat ? FlatMemberRole(archive.Main, member.Relative, archive.ResourceRoot) :
                        member.Relative == archive.Main ? "EntryPoint" : "Resource",
                        new FileInfo(member.Staged).Length, member.Hash));
            return new ManagedPackageManifest(1, id, identity.Version, members)
            {
                ArchiveHash = archive?.Flat == true ? archive.ArchiveHash : null,
                PublishedTag = publishedTag ?? archive?.PublishedTag,
                SplitRelease = archive?.SplitRelease == true,
                Plugin = identity.Plugin,
                Content = archive?.Content,
                Variant = archive?.Variant,
                ResourceRoot = archive?.ResourceRoot,
                Source = source
            };
        }

        internal static bool HasFlatOwnership(ModRow row)
        {
            if (string.IsNullOrEmpty(row.Path) || string.IsNullOrEmpty(row.File) || !SafeArchiveSegment(row.File)) return false;
            string folder = Path.GetDirectoryName(row.Path);
            if (!string.Equals(folder, MelonEnvironment.ModsDirectory, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(folder, Path.Combine(Root, "Disabled", "Mods"), StringComparison.OrdinalIgnoreCase)) return false;
            return File.Exists(Path.Combine(Root, "PackageInventory", "flat-" + row.File + ".json"));
        }

        internal static ArchiveLayout ReadFlatBackup(string folder)
        {
            CheckImportPath(folder);
            return ReadFlatReceipt(Path.Combine(folder, "ownership.json"));
        }

        internal static ArchiveLayout ReadInstalledFlat(ModRow row) => HasFlatOwnership(row)
            ? ReadFlatReceipt(Path.Combine(Root, "PackageInventory", "flat-" + row.File + ".json")) : null;

        internal static string ReadOwnedStandaloneTag(ModRow row, string digest)
        {
            if (!SupportsStandaloneLocation(row) || !SafeArchiveSegment(row.File) || row.ManagedFlatPackage ||
                row.ManagedPlugin || row.HasGeneratedComponents || row.HasUnverifiedGeneratedComponents ||
                row.ComponentActivationMismatch) return null;
            var directories = PackageDirectories.Current;
            string path = Path.Combine(directories.Ownership, "single-" + row.File + ".json");
            try
            {
                if (!File.Exists(path)) return null;
                var package = ReadInstalledPackageReceipt(directories, path);
                var member = package.Members[0];
                return SamePackagePath(member.Target, row.File) && member.Hash == digest &&
                    ModVersion.Parse(package.Version) == ModVersion.Parse(row.Version) &&
                    member.Size == new FileInfo(row.Path).Length ? package.Layout.PublishedTag : null;
            }
            catch (Exception error) when (IsOwnershipReadError(error)) { return null; }
        }

        private static ArchiveLayout ReadFlatReceipt(string receipt)
        {
            CheckImportPath(Path.GetDirectoryName(receipt));
            CheckImportPath(receipt);
            if (new FileInfo(receipt).Length > 256 * 1024) throw new IOException("Flat package backup manifest is too large.");
            var record = JsonSerializer.Deserialize<ManagedPackageManifest>(File.ReadAllText(receipt));
            if (record.SchemaVersion != 1 || !ValidVariant(record.Variant) || record.PackageId?.Length != 64 || record.Members == null ||
                record.Members.Count is < 1 or > 128 || ModVersion.Parse(record.Version) == null ||
                (record.ResourceRoot != null && (!SafeArchiveSegment(record.ResourceRoot) || record.ArchiveHash?.Length != 64)))
                throw new IOException("Invalid flat package backup manifest.");
            var files = new List<ArchiveFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string main = null;
            foreach (var member in record.Members)
                if (member.Role == "EntryPoint")
                {
                    if (main != null) throw new IOException("The backup has multiple mod entry points.");
                    main = member.Target ?? throw new IOException("Invalid backup entry point.");
                }
            if (main == null || FlatMemberRole(main, main) != "EntryPoint" ||
                (IsComponentPath(main) ? record.Content == null || string.IsNullOrWhiteSpace(record.Content.Name) ||
                    string.IsNullOrWhiteSpace(record.Content.Author) || record.Content.Dependencies == null ||
                    ReleaseChecks.Repository("https://github.com/" + record.Content.Repository) != record.Content.Repository ||
                    record.Members.Count != 1 || record.SplitRelease || record.Plugin :
                    record.Content != null || record.Members.Count < 2))
                throw new IOException("The backup has no valid mod entry point.");
            foreach (var member in record.Members)
            {
                string role = FlatMemberRole(main, member.Target, record.ResourceRoot);
                if (role == null || member.Role != role || !seen.Add(member.Target) ||
                    member.Hash?.Length != 64 || member.Size <= 0)
                    throw new IOException("Invalid flat package backup member.");
                files.Add(new ArchiveFile(member.Target, null, member.Hash));
            }
            if (record.SplitRelease && (files.Count > 32 || record.ArchiveHash?.Length != 64 ||
                !Array.TrueForAll(record.ArchiveHash.ToCharArray(), Uri.IsHexDigit) ||
                files.Exists(file => file.Relative != main && FlatMemberRole(main, file.Relative) != "Resource")))
                throw new IOException("Invalid split release members.");
            return new ArchiveLayout { Folder = "", Main = main, Files = files, Version = record.Version,
                ArchiveHash = record.ArchiveHash, PublishedTag = record.PublishedTag, SplitRelease = record.SplitRelease,
                Content = record.Content, Variant = record.Variant, ResourceRoot = record.ResourceRoot };
        }

        internal static List<Asset> FlatBackups(ModRow row)
        {
            var assets = new List<Asset>();
            string root = Path.Combine(Root, "FlatBackups");
            if (!HasFlatOwnership(row) || !Directory.Exists(root)) return assets;
            CheckImportPath(root);
            string packageId = FlatReceiptId(Path.Combine(Root, "PackageInventory", "flat-" + row.File + ".json"));
            string variant = ReadInstalledFlat(row)?.Variant;
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                try
                {
                    var backup = ReadFlatBackup(folder);
                    if (backup.Main != row.File || backup.Variant != variant || FlatReceiptId(Path.Combine(folder, "ownership.json")) != packageId) continue;
                    var dll = backup.Files.Find(file => file.Relative == backup.Main);
                    assets.Add(new Asset(backup.Version, dll.Hash, null, 0, null, ArchiveBackup: folder));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            }
            return assets;
        }

        internal static ArchiveLayout StageFlatRollback(ModRow row, string folder)
        {
            var root = Path.Combine(Root, "FlatBackups");
            if (!HasFlatOwnership(row) || !string.Equals(Path.GetDirectoryName(folder), root, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The backup is outside the managed package backup store.");
            CheckImportPath(root);
            var backup = ReadFlatBackup(folder);
            string installed = Path.Combine(Root, "PackageInventory", "flat-" + row.File + ".json");
            if (backup.Main != row.File || backup.Variant != ReadInstalledFlat(row)?.Variant ||
                FlatReceiptId(Path.Combine(folder, "ownership.json")) != FlatReceiptId(installed))
                throw new IOException("The backup belongs to a different managed package.");
            return StageArchivedLayout(folder, backup);
        }

        private static string FlatReceiptId(string file)
        {
            CheckImportPath(file);
            if (new FileInfo(file).Length > 256 * 1024) throw new IOException("Flat package manifest is too large.");
            string id = JsonSerializer.Deserialize<ManagedPackageManifest>(File.ReadAllText(file)).PackageId;
            if (id?.Length != 64 || !Array.TrueForAll(id.ToCharArray(), Uri.IsHexDigit))
                throw new IOException("Invalid flat package identity.");
            return id;
        }

        internal static object FlatRestoreRepair(ModRow row, ArchiveLayout replacement, string staged, string digest)
        {
            var previous = ReadInstalledFlat(row);
            if (previous == null || !replacement.Flat || row.State == ModState.Disabled ||
                previous.Version != replacement.Version || previous.Main != replacement.Main || previous.Variant != replacement.Variant ||
                previous.Files.Count != replacement.Files.Count ||
                !previous.Files.TrueForAll(item => replacement.Files.Exists(file =>
                    item.Relative == file.Relative && item.Hash == file.Hash))) return null;

            string owner = Path.Combine(Root, "PackageInventory", "flat-" + row.File + ".json");
            CheckImportPath(owner);
            var manifest = JsonSerializer.Deserialize<ManagedPackageManifest>(File.ReadAllText(owner));
            var originals = new List<object>();
            bool needsRepair = false;
            foreach (var item in previous.Files)
            {
                string path = ArchiveBackupPath(MelonEnvironment.ModsDirectory, previous, item.Relative, allowMissing: true);
                if (Directory.Exists(path)) throw new IOException("A directory occupies a managed file path: " + item.Relative);
                string original = File.Exists(path) ? Digest(path) : "";
                if (previous.ResourceRoot != null && original.Length > 0 && original != item.Hash &&
                    item.Relative.StartsWith(previous.ResourceRoot + "/", StringComparison.Ordinal))
                    throw new IOException("A resource in the publisher's directory was modified: " + item.Relative +
                        ". Preserve it before restoring the package.");
                originals.Add(new { item.Relative, Hash = original });
                needsRepair |= original != item.Hash;
            }
            if (!needsRepair) return null;
            return new { Kind = "InstallFlatPackage", Destination = row.Path, Staged = staged, Hash = digest,
                Package = replacement, Manifest = manifest, RepairOwnerHash = Digest(owner), RepairOriginals = originals };
        }

        internal static object[] FlatReplacementOperations(ModRow row, ArchiveLayout replacement, string staged,
            string digest, ReleaseChecks.SourceOptions options)
        {
            var previous = ReadInstalledFlat(row);
            if (previous == null || !replacement.Flat || previous.Variant != replacement.Variant ||
                !string.Equals(row.File, replacement.Main, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The package layout or entry point changed.");
            string original = Digest(row.Path);
            if (previous.Files.Find(member => member.Relative == previous.Main).Hash != original)
                throw new IOException("The installed entry point changed.");
            var manifest = replacement.Content == null ? DescribeReplacement(row, original, staged, digest, replacement.Version, previous, replacement) :
                DescribeInstall(row.File, staged, digest, replacement.Content.Identity(replacement.Version), replacement,
                    FlatReceiptId(Path.Combine(Root, "PackageInventory", "flat-" + row.File + ".json")), options.PublishedTag);
            manifest = manifest with { PublishedTag = options.PublishedTag ?? replacement.PublishedTag,
                Source = options.PackageSource };
            return new object[]
            {
                FlatRemoveOperation(row),
                new { Kind = "InstallFlatPackage", Destination = row.Path, Staged = staged, Hash = digest,
                    Package = replacement, Manifest = manifest, options.Repository, ReleaseAsset = options.Asset,
                    options.TagPrefix, options.Prereleases, options.AliasTag, PublishedTag = manifest.PublishedTag }
            };
        }

        internal static object FlatRemoveOperation(ModRow row)
        {
            if (!HasFlatOwnership(row)) throw new IOException("The multi-file package ownership record is missing.");
            string receipt = Path.Combine(Root, "PackageInventory", "flat-" + row.File + ".json");
            CheckImportPath(receipt);
            return new { Kind = "ArchiveFlatPackage", Main = row.File, Disabled = row.State == ModState.Disabled,
                OwnerHash = Digest(receipt), ArchiveId = Guid.NewGuid().ToString("N") };
        }

        internal static object FlatActivationOperation(ModRow row, bool enabled)
        {
            if (!HasFlatOwnership(row)) throw new IOException("The multi-file package ownership record is missing.");
            string receipt = Path.Combine(Root, "PackageInventory", "flat-" + row.File + ".json");
            CheckImportPath(receipt);
            return new { Kind = "ActivateFlatPackage", Main = row.File, Enable = enabled, OwnerHash = Digest(receipt) };
        }

        internal static object GeneratedActivationOperation(ModRow row, bool enabled) =>
            GeneratedPackageOperation(row, enabled, null);

        internal static object[] GeneratedReplacementOperations(ModRow row, string staged, string digest,
            ReleaseChecks.SourceOptions options)
        {
            if (row.State == ModState.Disabled || row.HasUnverifiedGeneratedComponents)
                throw new IOException("Resolve the generated package state before replacing it.");
            string original = Digest(row.Path);
            string version = ReadModVersion(staged);
            return new object[] {
                GeneratedRemoveOperation(row),
                new { Kind = "Install", Destination = row.Path, Staged = staged, Hash = digest,
                    options.Repository, ReleaseAsset = options.Asset, options.TagPrefix, options.Prereleases, options.AliasTag, options.PublishedTag,
                    Manifest = DescribeReplacement(row, original, staged, digest, version,
                        publishedTag: options.PublishedTag, source: options.PackageSource) }
            };
        }

        internal static object GeneratedRemoveOperation(ModRow row) =>
            GeneratedPackageOperation(row, false, Guid.NewGuid().ToString("N"));

        private static object GeneratedPackageOperation(ModRow row, bool enabled, string archiveId)
        {
            if (!row.HasGeneratedComponents || row.HasUnverifiedGeneratedComponents || row.ManagedFlatPackage || row.File.Equals("TldModManager.dll", StringComparison.OrdinalIgnoreCase))
                throw new IOException("A verified generated component is required.");
            string mods = MelonEnvironment.ModsDirectory;
            string disabled = Path.Combine(Root, "Disabled", "Mods");
            string target = enabled ? mods : disabled;
            string mainRoot = row.State == ModState.Disabled ? disabled : mods;
            if (!SafeArchiveSegment(row.File) || !string.Equals(row.Path, Path.Combine(mainRoot, row.File), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected generated package entry location.");
            CheckImportPath(mainRoot);
            CheckImportPath(row.Path);
            VerifyIdentity(row, row.Path, row.Version);
            var members = new List<object>();
            var archiveFiles = new List<ArchiveFile>();
            string original = Digest(row.Path);
            Add(row.Path, original);
            foreach (var component in row.GeneratedComponents)
            {
                string name = Path.GetFileName(component.Path);
                string source = Path.GetDirectoryName(component.Path);
                if (!SafeArchiveSegment(name) || (!string.Equals(source, mods, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(source, disabled, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Unexpected generated component location.");
                CheckImportPath(source);
                CheckImportPath(component.Path);
                if (Digest(component.Path) != component.Hash ||
                    !Inventory.MatchesEmbeddedComponent(row.Path, name, component.Hash, CancellationToken.None))
                    throw new IOException("A generated component changed. Refresh inventory before moving the package.");
                Add(component.Path, component.Hash);
            }
            if (archiveId == null)
                return new { Kind = "ActivateGeneratedPackage", Main = row.File, Enable = enabled, Members = members };
            var archive = new ArchiveLayout { Folder = "", Main = row.File, Files = archiveFiles, Version = row.Version };
            var manifest = DescribeInstall(row.File, row.Path, original, InstalledPackageIdentity(row, row.Version), archive,
                ReadPackageLineage(row.File, original, null));
            return new { Kind = "ArchiveGeneratedPackage", Main = row.File, ArchiveId = archiveId, Members = members, Manifest = manifest };

            void Add(string path, string hash)
            {
                string name = Path.GetFileName(path);
                members.Add(new { Source = path, Destination = Path.Combine(target, name), Hash = hash });
                if (archiveId != null) archiveFiles.Add(new ArchiveFile(name, path, hash));
            }
        }

        private static string PackageRecordPrefix(string target, string digest) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant() + "\n" + digest)));

        private static string ReadPackageLineage(string file, string digest, ArchiveLayout archive, bool plugin = false) =>
            ReadPackageLineage(file, digest, archive, plugin, false, null, out _);

        private static string ReadPackageLineage(string file, string digest, ArchiveLayout archive, bool plugin,
            bool readSource, string repository, out PackageSourceReceipt source,
            string requiredReceiptHash = null)
        {
            source = null;
            string store = Path.Combine(Root, "PackageStore");
            if (!Directory.Exists(store)) return null;
            if ((File.GetAttributes(store) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The package store is a linked directory.");
            string target = archive == null || archive.Flat ? file : archive.Folder + "/" + archive.Main;
            string prefix = PackageRecordPrefix(target, digest);
            string id = null;
            bool conflictingSource = false;
            bool matchedReceipt = requiredReceiptHash == null;
            foreach (string path in Directory.EnumerateFiles(store, prefix + "-*.json"))
            {
                var info = new FileInfo(path);
                if (info.Length > 256 * 1024 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The package history record is unsafe.");
                byte[] bytes = File.ReadAllBytes(path);
                string recordHash = Convert.ToHexString(SHA256.HashData(bytes));
                string expected = prefix + "-" + recordHash + ".json";
                if (!string.Equals(info.Name, expected, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The package history record failed its integrity check.");
                var record = JsonSerializer.Deserialize<ManagedPackageManifest>(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
                if (record.SchemaVersion != 1 || record.Members == null || record.PackageId?.Length != 64)
                    throw new IOException("The package history record is invalid.");
                if (record.Plugin != plugin) continue;
                if (archive != null && (record.Members.Count != archive.Files.Count ||
                    archive.Files.Exists(fileEntry => !HasMember(record, (archive.Flat ? "" : archive.Folder + "/") + fileEntry.Relative, fileEntry.Hash))))
                    continue;
                if (!HasMember(record, target, digest) || (archive == null && record.Members.Count != 1)) continue;
                if (id != null && id != record.PackageId)
                    throw new IOException("Installed package history matches more than one package identity.");
                if (readSource && record.Source != null &&
                    (repository == null || string.Equals(repository, record.Source.Repository, StringComparison.OrdinalIgnoreCase)) &&
                    ValidStoredSource(record.Source, record.PublishedTag, archive?.ArchiveHash ?? digest))
                {
                    conflictingSource |= source != null && !source.SameRelease(record.Source);
                    source = record.Source;
                }
                matchedReceipt |= recordHash == requiredReceiptHash;
                id = record.PackageId;
            }
            if (conflictingSource) source = null;
            return matchedReceipt ? id : null;
        }

        private static bool ValidStoredSource(PackageSourceReceipt source, string tag, string digest) =>
            source.RepositoryId > 0 && source.ReleaseId > 0 && source.AssetId > 0 &&
            !string.IsNullOrEmpty(source.CatalogId) && SafeArchiveSegment(source.Asset) &&
            !string.IsNullOrEmpty(tag) && tag == source.Tag && IsPackageHash(source.Digest) &&
            string.Equals(source.Digest, digest, StringComparison.OrdinalIgnoreCase) &&
            ReleaseChecks.Repository("https://github.com/" + source.Repository) == source.Repository;

        internal static PackageSourceReceipt ReadVerifiedPackageSource(ModRow row, string digest, string repository)
        {
            try
            {
                var archive = OwnedArchive(row) ?? ReadInstalledFlat(row);
                if (archive == null && !SupportsStandaloneLocation(row) && !row.ManagedPlugin) return null;
                ReadPackageLineage(row.File, digest, archive, row.ManagedPlugin, true, repository, out var source);
                return source != null && (archive == null || VerifyOwnedArchiveMembers(row, archive, CancellationToken.None))
                    ? source : null;
            }
            catch (Exception error) when (IsOwnershipReadError(error)) { return null; }
        }

        internal static bool HasPluginHistory(string file, string digest) =>
            ReadPackageLineage(file, digest, null, plugin: true) != null;

        internal static bool HasManagedPluginOwnership(ModRow row)
        {
            if (!IsPluginLocation(row.Path) || row.RepositoryIdentity == null ||
                row.File == null || !SafeArchiveSegment(row.File)) return false;
            try
            {
                ReadActivePluginManifest(row);
                return true;
            }
            catch (Exception error) when (IsOwnershipReadError(error)) { return false; }
        }

        private static ManagedPackageManifest ReadActivePluginManifest(ModRow row, string digest = null)
        {
            if (!SafeArchiveSegment(row.File)) throw new IOException("Invalid plugin filename.");
            var directories = PackageDirectories.Current;
            string path = Path.Combine(directories.Ownership, "plugin-" + row.File + ".json");
            if (!File.Exists(path)) throw new IOException("The plugin installation record is missing. Refresh the mod list before retrying.");
            CheckImportPath(path);
            var owned = ReadInstalledPackageReceipt(directories, path, out var manifest);
            digest ??= DiscoveryDigest(row.Path);
            // Several releases can contain identical DLL bytes. Use the complete active receipt,
            // including Source, because the helper verifies the hash of the entire original manifest.
            if (!owned.Plugin || owned.Layout.Version != row.Version || owned.Members[0].Hash != digest ||
                owned.Members[0].Size != new FileInfo(row.Path).Length ||
                !string.Equals(owned.Members[0].Target, row.File, StringComparison.OrdinalIgnoreCase) ||
                (manifest.Source != null && !ValidStoredSource(manifest.Source, manifest.PublishedTag, digest)) ||
                ReadPackageLineage(row.File, digest, null, true, false, null, out _, owned.ReceiptHash) != owned.PackageId)
                throw new IOException("The plugin DLL or its installation record changed. Refresh the mod list and verify the original package before retrying.");
            return manifest;
        }

        private static bool HasMember(ManagedPackageManifest manifest, string target, string hash)
        {
            foreach (var member in manifest.Members)
                if (string.Equals(member.Target, target, StringComparison.OrdinalIgnoreCase) && member.Hash == hash)
                    return true;
            return false;
        }

        private static ManagedPackageManifest DescribeReplacement(ModRow row, string original, string staged, string digest,
            string version, ArchiveLayout oldArchive = null, ArchiveLayout newArchive = null, string publishedTag = null,
            PackageSourceReceipt source = null) =>
            DescribeInstall(row.File, staged, digest,
                InstalledPackageIdentity(row, version),
                newArchive, ReadPackageLineage(row.File, original, oldArchive, row.ManagedPlugin), publishedTag, source);

        private static PackageIdentity InstalledPackageIdentity(ModRow row, string version) =>
            new(row.Name, row.RepositoryIdentity?.Author, version,
                row.RepositoryIdentity?.Assembly ?? row.Dependencies?.Name ?? Path.GetFileNameWithoutExtension(row.File), null)
                { Plugin = row.ManagedPlugin };

        private static ManagedPackageManifest? DescribeInstalled(ModRow row, string path, string digest, ArchiveLayout archive)
        {
            if (row.RepositoryIdentity == null || row.File.Equals("TldModManager.dll", StringComparison.OrdinalIgnoreCase))
                return null;
            string parent = Path.GetDirectoryName(path);
            string disabled = Path.Combine(Root, "Disabled", "Mods");
            string root = archive == null ? parent : Path.GetDirectoryName(parent);
            if (!string.Equals(root, MelonEnvironment.ModsDirectory, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(root, disabled, StringComparison.OrdinalIgnoreCase) &&
                !(archive == null && row.ManagedPlugin && IsPluginLocation(path))) return null;
            if (row.ManagedPlugin) return ReadActivePluginManifest(row, digest);
            string id = ReadPackageLineage(row.File, digest, archive);
            string publishedTag = archive?.PublishedTag;
            if (archive != null)
            {
                var files = new List<ArchiveFile>();
                foreach (var file in archive.Files)
                {
                    string[] segments = file.Relative.Split('/');
                    if (Array.Exists(segments, segment => !SafeArchiveSegment(segment)))
                        throw new IOException("An installed package has an unsafe member path.");
                    files.Add(new ArchiveFile(file.Relative, Path.Combine(parent, Path.Combine(segments)), file.Hash));
                }
                archive = new ArchiveLayout { Folder = archive.Folder, Main = archive.Main, Files = files };
            }
            return DescribeInstall(row.File, path, digest, InstalledPackageIdentity(row, row.Version), archive, id, publishedTag);
        }
    }
}
