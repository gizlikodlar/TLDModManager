using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal readonly record struct PackageRepairSnapshot(string Relative, string Hash);
        internal readonly record struct PackageRepairPayload(string Main, IReadOnlyList<ArchiveFile> Files);
        internal readonly record struct PackageRepairOperation(string Kind, string RepairReceipt, string RepairOwnerHash,
            PackageRepairPayload Package, IReadOnlyList<PackageRepairSnapshot> RepairOriginals);

        internal static async Task<PackageRepairOperation> StageInstalledRepair(PackageDirectories directories, ModRow row,
            InstalledPackageIntegrity approved, CancellationToken token,
            Func<InstalledPackage, CancellationToken, Task<IReadOnlyList<ArchiveFile>>> download = null)
        {
            if (approved?.CanRepair != true || PackageTransactionPending(directories.Manager))
                throw new IOException("Finish pending package operations before preparing a repair.");
            var package = ReadInstalledPackageReceipt(directories, approved.Package.Receipt);
            if (package.ReceiptHash != approved.Package.ReceiptHash)
                throw new IOException("The package ownership changed. Verify packages again.");
            var current = InspectInstalledPackage(directories, package, full: true, token);
            if (current?.CanRepair != true || !current.Damage.SequenceEqual(approved.Damage))
                throw new IOException("The installed files changed. Verify packages again before repairing.");
            AssertExclusiveRepairOwnership(directories, package, current.Damage);

            var files = new List<ArchiveFile>();
            var remaining = new List<DamagedPackageMember>();
            IReadOnlyList<ArchiveFile> downloaded = Array.Empty<ArchiveFile>();
            try
            {
                foreach (var damaged in current.Damage)
                {
                    token.ThrowIfCancellationRequested();
                    var member = damaged.Member;
                    string stage = null;
                    foreach (string local in RepairBackups(directories, row, package, member))
                    {
                        try
                        {
                            long size = new FileInfo(local).Length;
                            if (size < 1 || (member.Size > 0 && size != member.Size)) continue;
                            stage = await StageAsset(null, new Asset(package.Version, member.Hash, null, size, local),
                                null, () => { }, token, null, false, MaxInstalledMemberBytes(member.Target),
                                TimeSpan.FromMinutes(10)).ConfigureAwait(false);
                            break;
                        }
                        catch (Exception error) when (IsOwnershipReadError(error))
                        {
                            System.Diagnostics.Trace.TraceWarning("Repair backup unavailable: {0}", error.Message);
                        }
                    }
                    if (stage != null) files.Add(new(member.Target, stage, member.Hash));
                    else remaining.Add(damaged);
                }
                if (remaining.Count != 0)
                {
                    downloaded = download == null ? await DownloadInstalledPackage(row, package, token).ConfigureAwait(false) :
                        await download(package, token).ConfigureAwait(false);
                    foreach (var damaged in remaining)
                    {
                        var member = damaged.Member;
                        var candidate = downloaded.SingleOrDefault(file => SamePackagePath(file.Relative, member.Target));
                        if (candidate.Staged == null || candidate.Hash != member.Hash ||
                            (member.Size > 0 && new FileInfo(candidate.Staged).Length != member.Size) ||
                            await PackageDigest(candidate.Staged, token).ConfigureAwait(false) != member.Hash)
                            throw new IOException("The original release does not match the required package member: " + member.Target);
                        files.Add(new(member.Target, candidate.Staged, member.Hash));
                    }
                }
                return new("RepairPackage", Path.GetFileName(package.Receipt), package.ReceiptHash,
                    new(package.EntryPoint, files), current.Damage.Select(damage => new PackageRepairSnapshot(damage.Member.Target, damage.Original)).ToArray());
            }
            catch
            {
                foreach (var file in files) DiscardStaging(file.Staged);
                files.Clear();
                throw;
            }
            finally
            {
                foreach (var file in downloaded)
                    if (!files.Any(retained => retained.Staged == file.Staged)) DiscardStaging(file.Staged);
            }
        }

        private static void AssertExclusiveRepairOwnership(PackageDirectories directories, InstalledPackage package,
            IReadOnlyList<DamagedPackageMember> damage)
        {
            var targets = damage.Select(item => item.Member.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.EnumerateFiles(directories.Ownership, "*.json"))
            {
                if (SamePackagePath(path, package.Receipt)) continue;
                var other = ReadInstalledPackageReceipt(directories, path);
                if (other.Plugin == package.Plugin && other.Members.Any(member => targets.Contains(member.Target)))
                    throw new IOException("A required repair file is also owned by another package.");
            }
        }

        private static IEnumerable<string> RepairBackups(PackageDirectories directories, ModRow row, InstalledPackage package,
            ManagedPackageMember member)
        {
            string manager = directories.Manager;
            // Recovery snapshots are content-addressed and retain both pre-operation and verified payloads.
            foreach (string directory in Directory.EnumerateDirectories(manager, "*.recovery"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(directory), "N", out _)) continue;
                string path = FindBackup(manager, Path.GetFileName(directory) + "/" + member.Hash + ".payload");
                if (path != null) yield return path;
            }
            if (member.Size > 0 && Directory.Exists(Path.Combine(manager, "Staging")))
                foreach (string stage in Directory.EnumerateFiles(Path.Combine(manager, "Staging"), "*.stage"))
                {
                    string path = FindBackup(manager, "Staging/" + Path.GetFileName(stage));
                    if (path != null && new FileInfo(path).Length == member.Size) yield return path;
                }
            if (package.Members.Count == 1 && !IsComponentPath(package.Layout.Main))
            {
                foreach (var backup in Backups(row))
                    if (string.Equals(backup.Digest, member.Hash, StringComparison.OrdinalIgnoreCase))
                    {
                        string path = FindBackup(manager, "Backups/" + Path.GetFileName(backup.Backup));
                        if (path != null) yield return path;
                    }
            }
            foreach (string backupRoot in new[] { package.Layout.Flat ? "FlatBackups" : "Backups/Packages", "Uninstalled" })
            {
                string backupDirectory = VerifiedPackagePath(manager, backupRoot);
                if (!Directory.Exists(backupDirectory)) continue;
                foreach (string directory in Directory.EnumerateDirectories(backupDirectory))
                {
                    if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out _)) continue;
                    string relative = backupRoot + "/" + Path.GetFileName(directory) + "/" + member.Target;
                    string path = FindBackup(manager, relative);
                    if (path != null) yield return path;
                }
            }
        }

        private static string FindBackup(string manager, string relative)
        {
            try
            {
                string path = VerifiedPackagePath(manager, relative);
                var attributes = PackageAttributes(path);
                return attributes.HasValue && (attributes.Value & FileAttributes.Directory) == 0 ? path : null;
            }
            catch (Exception error) when (IsOwnershipReadError(error))
            {
                System.Diagnostics.Trace.TraceWarning("Repair backup path unavailable: {0}", error.Message);
                return null;
            }
        }

        private static async Task<IReadOnlyList<ArchiveFile>> DownloadInstalledPackage(ModRow row, InstalledPackage package,
            CancellationToken token)
        {
            var main = package.Members.Single(member => member.Role == "EntryPoint");
            var source = ReleaseChecks.InstallReceipt(row, main.Hash);
            if (source.Repository == null || source.Asset == null)
                throw new IOException("The original publisher and release asset could not be verified, and no matching local backup was found.");
            var layout = package.Layout;
            bool archive = IsPackageArchive(source.Asset);
            bool preview = ModVersion.Parse(package.Version)?.IsPrerelease == true;
            if (layout.PublishedTag != null && source.PublishedTag != null && layout.PublishedTag != source.PublishedTag)
                throw new IOException("The package ownership and publisher receipt identify different releases.");
            string exactTag = layout.PublishedTag ?? source.PublishedTag ?? (IsLatestAlias(source.AliasTag) ? null : source.AliasTag);
            if (!layout.SplitRelease && (archive || package.Members.Count > 1) &&
                (!archive || !IsPackageHash(layout.ArchiveHash)))
                throw new IOException("The original archive has no verified SHA-256 in the ownership record.");
            bool Matches(Asset asset) => ModVersion.Parse(asset.Version)?.CompareTo(ModVersion.Parse(package.Version)) == 0 &&
                (exactTag != null || asset.Prerelease == preview) &&
                (archive ? asset.Digest == layout.ArchiveHash : asset.Digest == main.Hash) &&
                (layout.SplitRelease ? asset.Companion.HasValue && asset.PackageDigest == layout.ArchiveHash : !asset.Companion.HasValue);

            var matches = new List<Asset>();
            if (preview && exactTag != null)
            {
                var snapshot = await ManagerMod.ReadUnifiedCatalog(token).ConfigureAwait(false);
                if (!snapshot.Statistics.Stale)
                    foreach (var candidate in snapshot.Entries)
                        if (candidate.Experimental && candidate.Tag == exactTag &&
                            string.Equals(candidate.Repository, source.Repository, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(candidate.File, source.Asset, StringComparison.OrdinalIgnoreCase) &&
                            ReleaseChecks.HasUnifiedPackagePlan(candidate) && Matches(candidate.UnifiedReleaseAsset))
                            matches.Add(candidate.UnifiedReleaseAsset);
            }
            try
            {
                if (matches.Count == 0)
                {
                    var releases = await History(source.Repository, source.Asset, token, source.TagPrefix,
                        prereleases: preview || (exactTag != null && source.Prereleases), exactTag: exactTag,
                        archiveVersion: archive ? package.Version : null, checkCompanionAssets: layout.SplitRelease,
                        exactPublishedVersion: package.Version).ConfigureAwait(false);
                    matches = releases.FindAll(Matches);
                }
            }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                throw new IOException("The original release could not be found at the recorded publisher.", error);
            }
            if (matches.Count != 1)
                throw new IOException("The original version and release channel could not be uniquely verified against the installed SHA-256.");
            var release = matches[0];
            if (layout.SplitRelease)
                return (await StageSplitRelease(layout.Main, release, (_, _) => { }, () => { }, token, layout).ConfigureAwait(false)).Files;
            string stage = await Stage(null, release, (_, _) => { }, () => { }, token).ConfigureAwait(false);
            if (!archive) return new[] { new ArchiveFile(main.Target, stage, main.Hash) };
            var extractedFiles = new List<ArchiveFile>();
            bool retainStage = false;
            try
            {
                if (layout.Content != null)
                {
                    var content = await StageRecordedContentArchive(stage, layout.Main, release, layout.Content, token).ConfigureAwait(false);
                    extractedFiles = content.Files;
                    if (extractedFiles[0].Hash != main.Hash)
                        throw new IOException("The original archive does not match the installed content SHA-256.");
                    retainStage = extractedFiles[0].Staged == stage;
                    return extractedFiles;
                }
                var extracted = await StagePackageArchive(stage, source.Asset, token, layout).ConfigureAwait(false);
                extractedFiles = extracted.Layout.Files;
                if (extracted.Layout.Settings is ArchiveFile settings) DiscardStaging(settings.Staged);
                if (!SamePackagePath(extracted.Layout.Main, layout.Main) || !SamePackagePath(extracted.Layout.Folder, layout.Folder) ||
                    extracted.Layout.Variant != layout.Variant ||
                    !extractedFiles.Any(file => SamePackagePath(file.Relative, layout.Main) && file.Hash == main.Hash))
                    throw new IOException("The original archive does not match the installed package identity or variant.");
                return extractedFiles.ConvertAll(file => file with { Relative = layout.Flat ? file.Relative : layout.Folder + "/" + file.Relative });
            }
            catch
            {
                foreach (var file in extractedFiles) DiscardStaging(file.Staged);
                throw;
            }
            finally { if (!retainStage) DiscardStaging(stage); }
        }

        internal static void DiscardInstalledRepair(PackageRepairOperation operation)
        {
            foreach (var file in operation.Package.Files) File.Delete(file.Staged);
        }

        private static void DiscardStaging(string path)
        {
            try { File.Delete(path); }
            catch (Exception error) when (IsOwnershipReadError(error))
            {
                System.Diagnostics.Trace.TraceWarning("Repair staging cleanup: {0}", error.Message);
            }
        }
    }
}
