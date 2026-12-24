using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using MelonLoader.Utils;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal enum PackageIntegrityState { Verified, Incomplete, Modified, Removed, Unverified }

        internal sealed class InstalledPackage
        {
            internal readonly string Receipt, ReceiptHash, PackageId;
            internal readonly ArchiveLayout Layout;
            internal readonly bool Plugin;
            internal readonly IReadOnlyList<ManagedPackageMember> Members;

            internal InstalledPackage(string receipt, string receiptHash, string packageId, ArchiveLayout layout,
                bool plugin, IReadOnlyList<ManagedPackageMember> members)
            {
                Receipt = receipt;
                ReceiptHash = receiptHash;
                PackageId = packageId;
                Layout = layout;
                Plugin = plugin;
                Members = members;
            }

            internal string EntryPoint => Layout.Flat ? Layout.Main : Layout.Folder + "/" + Layout.Main;
            internal string Version => Layout.Version;
        }

        internal readonly record struct DamagedPackageMember(ManagedPackageMember Member, string Original);
        internal sealed class InstalledPackageIntegrity
        {
            internal readonly InstalledPackage Package;
            internal readonly PackageIntegrityState State;
            internal readonly IReadOnlyList<DamagedPackageMember> Damage;

            internal InstalledPackageIntegrity(InstalledPackage package, PackageIntegrityState state,
                IReadOnlyList<DamagedPackageMember> damage)
            {
                Package = package;
                State = state;
                Damage = damage;
            }

            internal bool CanRepair => State is PackageIntegrityState.Incomplete or PackageIntegrityState.Modified;
            internal string Label => State switch
            {
                PackageIntegrityState.Verified => "Verified",
                PackageIntegrityState.Incomplete => "Package Incomplete",
                PackageIntegrityState.Modified => "Package Modified",
                _ => "Package integrity could not be verified"
            };
        }

        internal readonly record struct PackageDirectories(string Manager, string Mods, string Plugins)
        {
            internal static PackageDirectories Current => new(Root, MelonEnvironment.ModsDirectory, MelonEnvironment.PluginsDirectory);
            internal string Active(bool plugin) => plugin ? Plugins : Mods;
            internal string Disabled(bool plugin) => Path.Combine(Manager, "Disabled", plugin ? "Plugins" : "Mods");
            internal string Ownership => Path.Combine(Manager, "PackageInventory");
        }

        internal readonly record struct PackageVerificationSummary(int Verified, int Damaged, int Unverified, bool Deferred)
        {
            internal IReadOnlyList<string> UnmatchedOwnershipRecords { get; init; } = null;
            internal IReadOnlySet<string> SkippedPaths { get; init; } = null;

            internal string Message => Deferred ? "Package verification deferred until pending operations finish." :
                Damaged > 0 ? $"Package verification found {Damaged} {(Damaged == 1 ? "package" : "packages")} needing attention." :
                Unverified > 0 ? $"Verified {Verified} packages. {Unverified} ownership records could not be checked." :
                $"Verified {Verified} {(Verified == 1 ? "package" : "packages")}.";
        }

        private static bool IsPackageHash(string value) =>
            value?.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

        private static bool SamePackagePath(string left, string right) =>
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        // Data directories and common settings/save paths are mutable even when an archive ships defaults.
        private static bool IsMutablePackageMember(string path, string entryPoint)
        {
            if (SamePackagePath(path, entryPoint)) return false;
            var parts = path.Split('/');
            if (parts.Take(parts.Length - 1).Any(part => part.Equals("UserData", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("Config", StringComparison.OrdinalIgnoreCase) || part.Equals("Settings", StringComparison.OrdinalIgnoreCase) ||
                part.Equals("Saves", StringComparison.OrdinalIgnoreCase) || part.Equals("SaveGames", StringComparison.OrdinalIgnoreCase)))
                return true;
            string file = parts[^1];
            string extension = Path.GetExtension(file).ToLowerInvariant();
            return extension is ".cfg" or ".ini" or ".toml" or ".yaml" or ".yml" or ".sav" or ".save" or ".savegame" or ".defaults" ||
                (extension == ".json" && (SamePackagePath(file, Path.GetFileNameWithoutExtension(entryPoint) + ".json") ||
                    SamePackagePath(file, "config.json") || SamePackagePath(file, "settings.json") ||
                    file.EndsWith(".config.json", StringComparison.OrdinalIgnoreCase) ||
                    file.EndsWith(".settings.json", StringComparison.OrdinalIgnoreCase)));
        }

        private static string VerifiedPackagePath(string root, string relative)
        {
            string fullRoot = Path.GetFullPath(root);
            // Include the root's parents, e.g. Disabled, before accepting a missing child.
            for (var directory = new DirectoryInfo(fullRoot); directory != null; directory = directory.Parent)
                PackageAttributes(directory.FullName);
            string path = fullRoot;
            foreach (string part in relative.Split('/'))
            {
                if (!SafeArchiveSegment(part)) throw new IOException("Unsafe installed package path.");
                path = Path.Combine(path, part);
                PackageAttributes(path);
            }
            return path;
        }

        private static FileAttributes? PackageAttributes(string path)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked installed package path: " + path);
            return attributes;
        }

        private static string ReadOwnedDigest(string path, bool full)
        {
            var attributes = PackageAttributes(path);
            if (!attributes.HasValue) return "";
            if ((attributes.Value & FileAttributes.Directory) != 0) throw new IOException("A package file path is a directory: " + path);
            return full ? Digest(path) : DiscoveryDigest(path);
        }

        private static bool PackageTransactionPending(string manager) => Directory.Exists(manager) &&
            Directory.EnumerateFiles(manager, "*.json").Any(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _));

        private static bool IsOwnershipReadError(Exception error) =>
            error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or System.Security.SecurityException;

        private static InstalledPackage ReadInstalledPackageReceipt(PackageDirectories directories, string receipt) =>
            ReadInstalledPackageReceipt(directories, receipt, out _);

        private static InstalledPackage ReadInstalledPackageReceipt(PackageDirectories directories, string receipt,
            out ManagedPackageManifest manifest)
        {
            string name = Path.GetFileNameWithoutExtension(receipt);
            VerifiedPackagePath(directories.Ownership, Path.GetFileName(receipt));
            var info = new FileInfo(receipt);
            if (info.Length > 256 * 1024) throw new IOException("Package ownership record is too large.");
            byte[] bytes = File.ReadAllBytes(receipt);
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            string json = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            using var document = JsonDocument.Parse(json);
            ArchiveLayout layout;
            IReadOnlyList<ManagedPackageMember> members;
            manifest = default;
            bool plugin = false;
            string id = null;
            if (document.RootElement.TryGetProperty("Members", out _))
            {
                manifest = JsonSerializer.Deserialize<ManagedPackageManifest>(json);
                if (manifest.SchemaVersion != 1 || !IsPackageHash(manifest.PackageId) || manifest.Members == null ||
                    manifest.Members.Count is < 1 or > 128) throw new IOException("Invalid managed package ownership.");
                id = manifest.PackageId;
                plugin = manifest.Plugin;
                members = manifest.Members;
                if (name.StartsWith("flat-", StringComparison.OrdinalIgnoreCase))
                    layout = ReadFlatReceipt(receipt);
                else
                {
                    var main = members[0];
                    if (members.Count != 1 || main.Role != "EntryPoint" || !SafeArchiveSegment(main.Target) ||
                        !main.Target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                        !SamePackagePath(name, (plugin ? "plugin-" : "single-") + main.Target))
                        throw new IOException("Invalid standalone package ownership.");
                    layout = new ArchiveLayout { Folder = "", Main = main.Target, Version = manifest.Version, PublishedTag = manifest.PublishedTag,
                        Files = new() { new(main.Target, null, main.Hash) } };
                }
                if (name.StartsWith("flat-", StringComparison.OrdinalIgnoreCase) &&
                    (plugin || !SamePackagePath(name, "flat-" + layout.Main)))
                    throw new IOException("Package entry point does not match its ownership record.");
            }
            else
            {
                layout = JsonSerializer.Deserialize<ArchiveLayout>(json);
                if (layout?.Files == null || layout.Files.Count is < 1 or > 128 ||
                    !SafeArchiveSegment(layout.Folder) || !SamePackagePath(name, layout.Folder) || !SafeArchiveSegment(layout.Main))
                    throw new IOException("Invalid folder package ownership.");
                members = layout.Files.ConvertAll(file => new ManagedPackageMember(layout.Folder + "/" + file.Relative,
                    SamePackagePath(file.Relative, layout.Main) ? "EntryPoint" : "Resource", 0, file.Hash));
            }
            if (ModVersion.Parse(layout.Version) == null || !SafeArchiveSegment(layout.Main) ||
                SamePackagePath(layout.Main, "TldModManager.dll") ||
                members.Count(member => member.Role == "EntryPoint") != 1 ||
                !members.Any(member => member.Role == "EntryPoint" &&
                    SamePackagePath(member.Target, layout.Flat ? layout.Main : layout.Folder + "/" + layout.Main)) ||
                members.Select(member => member.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() != members.Count ||
                members.Any(member => !IsPackageHash(member.Hash) || member.Target == null ||
                    member.Target.Split('/').Any(part => !SafeArchiveSegment(part))))
                throw new IOException("Invalid package member ownership.");
            return new(receipt, hash, id, layout, plugin, members);
        }

        internal static InstalledPackageIntegrity InspectInstalledPackage(PackageDirectories directories,
            InstalledPackage package, bool full, CancellationToken token)
        {
            var damage = new List<DamagedPackageMember>();
            int missing = 0, required = 0;
            foreach (var member in package.Members)
            {
                token.ThrowIfCancellationRequested();
                if (IsMutablePackageMember(member.Target, package.EntryPoint)) continue;
                required++;
                if (PackageAttributes(VerifiedPackagePath(directories.Disabled(package.Plugin), member.Target)).HasValue)
                    return null;
                string current = ReadOwnedDigest(VerifiedPackagePath(directories.Active(package.Plugin), member.Target), full);
                if (current == member.Hash) continue;
                if (current.Length == 0) missing++;
                damage.Add(new(member, current));
            }
            var state = missing == required ? PackageIntegrityState.Removed : missing > 0 ? PackageIntegrityState.Incomplete :
                damage.Count > 0 ? PackageIntegrityState.Modified : PackageIntegrityState.Verified;
            return new(package, state, damage);
        }

        internal static InstalledPackageIntegrity RecheckStandaloneOwnership(PackageDirectories directories, ModRow row, long expectedSize)
        {
            if (row.ManagedPlugin || string.IsNullOrEmpty(row.File) || !SafeArchiveSegment(row.File) ||
                !row.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                !SamePackagePath(row.Path, Path.Combine(directories.Mods, row.File))) return null;
            string receipt = Path.Combine(directories.Ownership, "single-" + row.File + ".json");
            try
            {
                if (!File.Exists(receipt)) return null;
                string path = VerifiedPackagePath(directories.Mods, row.File);
                if (new FileInfo(path).Length != expectedSize) return null;
                return InspectInstalledPackage(directories, ReadInstalledPackageReceipt(directories, receipt), full: true, CancellationToken.None);
            }
            catch (Exception error) when (IsOwnershipReadError(error))
            {
                System.Diagnostics.Trace.TraceWarning("Standalone package ownership recheck: " + error.Message);
                return null;
            }
        }

        internal static PackageVerificationSummary VerifyInstalledPackages(PackageDirectories directories, List<ModRow> rows,
            IReadOnlySet<string> pending, bool full, CancellationToken token)
        {
            if (!Directory.Exists(directories.Manager)) return default;
            if (PackageTransactionPending(directories.Manager)) return new(0, 0, 0, true);
            using var gate = TryLockMigration(Path.Combine(directories.Manager, "transaction.lock"));
            if (gate == null || PackageTransactionPending(directories.Manager)) return new(0, 0, 0, true);
            CaptureStandaloneOwnership(directories, rows, pending, token);
            if (!Directory.Exists(directories.Ownership)) return default;
            var rowsByPath = rows.Where(row => row.Path != null).ToLookup(row => row.Path, StringComparer.OrdinalIgnoreCase);
            int verified = 0, damaged = 0, unverified = 0;
            List<string> unmatchedOwnershipRecords = null;
            HashSet<string> skippedPaths = null;
            foreach (var receipt in Directory.EnumerateFiles(directories.Ownership, "*.json"))
            {
                token.ThrowIfCancellationRequested();
                InstalledPackage package = null;
                string path = null;
                InstalledPackageIntegrity integrity;
                try
                {
                    package = ReadInstalledPackageReceipt(directories, receipt);
                    path = Path.Combine(directories.Active(package.Plugin), package.EntryPoint.Replace('/', Path.DirectorySeparatorChar));
                    if (pending.Contains(path) || rowsByPath[path].Any(row => row.State is ModState.Disabled or ModState.PendingRestart)) continue;
                    integrity = InspectInstalledPackage(directories, package, full, token);
                }
                catch (Exception error) when (IsOwnershipReadError(error))
                {
                    unverified++;
                    if (path != null && rowsByPath[path].Any())
                        foreach (var row in rowsByPath[path]) row.PackageIntegrity = new(package, PackageIntegrityState.Unverified, Array.Empty<DamagedPackageMember>());
                    else (unmatchedOwnershipRecords ??= new()).Add(Path.GetFileName(receipt));
                    continue;
                }
                if (integrity == null)
                {
                    (skippedPaths ??= new(StringComparer.OrdinalIgnoreCase)).Add(path);
                    continue;
                }
                if (integrity.State == PackageIntegrityState.Removed)
                {
                    // Release stale ownership after all required files disappear so a subsequent install can claim it.
                    // Keep the original receipt outside the active inventory.
                    try
                    {
                        string retired = Path.Combine(directories.Ownership, "Retired");
                        VerifiedPackagePath(directories.Ownership, "Retired");
                        Directory.CreateDirectory(retired);
                        if (Digest(receipt) == package.ReceiptHash)
                            File.Move(receipt, Path.Combine(retired, Guid.NewGuid().ToString("N") + ".json"));
                    }
                    catch (Exception error) when (IsOwnershipReadError(error))
                    {
                        System.Diagnostics.Trace.TraceWarning("Could not retire package ownership: {0}", error.Message);
                    }
                    continue;
                }
                if (integrity.State == PackageIntegrityState.Verified) verified++;
                else damaged++;
                var matches = rowsByPath[path];
                if (!matches.Any() && integrity.CanRepair)
                {
                    var row = new ModRow(package.Layout.Content?.Name ?? Path.GetFileNameWithoutExtension(package.Layout.Main),
                        package.Version, package.Layout.Main, ModState.FailedToLoad, path)
                    {
                        Content = package.Layout.Content, ContentOnly = package.Layout.Content != null,
                        ManagedFlatPackage = package.Layout.Flat && package.Members.Count > 1,
                        ManagedPlugin = package.Plugin, PackageIntegrity = integrity
                    };
                    rows.Add(row);
                }
                foreach (var row in matches) row.PackageIntegrity = integrity;
            }
            return new(verified, damaged, unverified, false)
            {
                UnmatchedOwnershipRecords = unmatchedOwnershipRecords,
                SkippedPaths = skippedPaths
            };
        }

        // Older standalone installs recorded immutable history and a publisher receipt, but no active manifest.
        private static void CaptureStandaloneOwnership(PackageDirectories directories, List<ModRow> rows,
            IReadOnlySet<string> pending, CancellationToken token)
        {
            string store = Path.Combine(directories.Manager, "PackageStore");
            if (!Directory.Exists(store)) return;
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                if (row.State is ModState.Disabled or ModState.PendingRestart || row.Path == null || row.ManagedPlugin ||
                    row.ManagedFlatPackage || row.HasGeneratedComponents || !SafeArchiveSegment(row.File) ||
                    !row.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || SamePackagePath(row.File, "TldModManager.dll") ||
                    !SamePackagePath(row.Path, Path.Combine(directories.Mods, row.File)) || pending.Contains(row.Path)) continue;
                string destination = Path.Combine(directories.Ownership, "single-" + row.File + ".json");
                try
                {
                    VerifiedPackagePath(directories.Manager, "PackageStore");
                    string current = ReadOwnedDigest(VerifiedPackagePath(directories.Mods, row.File), full: false);
                    if (!IsPackageHash(current) || !File.Exists(VerifiedPackagePath(directories.Manager, "InstallSources/" + current + ".txt")))
                        continue;
                    if (File.Exists(destination) && ReadInstalledPackageReceipt(directories, destination).Members[0].Hash == current)
                        continue;
                    string prefix = PackageRecordPrefix(row.File, current);
                    var candidates = Directory.GetFiles(store, prefix + "-*.json");
                    if (candidates.Length != 1) continue;
                    CheckImportPath(candidates[0]);
                    if (new FileInfo(candidates[0]).Length > 256 * 1024) continue;
                    byte[] bytes = File.ReadAllBytes(candidates[0]);
                    if (Path.GetFileName(candidates[0]) != prefix + "-" + Convert.ToHexString(SHA256.HashData(bytes)) + ".json")
                        continue;
                    var record = JsonSerializer.Deserialize<ManagedPackageManifest>(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
                    if (record.SchemaVersion != 1 || record.Plugin || !IsPackageHash(record.PackageId) || record.Members?.Count != 1 ||
                        !HasMember(record, row.File, current) || record.Version != row.Version) continue;
                    if (File.Exists(destination) && ReadInstalledPackageReceipt(directories, destination).PackageId != record.PackageId)
                        continue;
                    VerifiedPackagePath(directories.Manager, "PackageInventory");
                    Directory.CreateDirectory(directories.Ownership);
                    string draft = Path.Combine(directories.Ownership, Guid.NewGuid().ToString("N") + ".draft");
                    try
                    {
                        File.WriteAllBytes(draft, bytes);
                        File.Move(draft, destination, overwrite: true);
                    }
                    finally { File.Delete(draft); }
                }
                catch (Exception error) when (IsOwnershipReadError(error))
                {
                    // A standalone baseline requires a readable, matching install receipt and history.
                    System.Diagnostics.Trace.TraceWarning("Standalone package ownership: {0}", error.Message);
                }
            }
        }
    }
}
