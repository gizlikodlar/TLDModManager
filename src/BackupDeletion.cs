using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private bool CanOfferBackupDeletion(RemovedPackage item) =>
            unresolvedRecoveryPlan == null && !PreparingOperations &&
            newInstalls.Count == 0 && staged.Count == 0 && removalPlans.Count == 0 && queuedPackageRepairs.Count == 0 && activationIntent.Count == 0 &&
            (item.Package == null || (!item.Package.Flat && string.IsNullOrEmpty(item.Package.SettingsHash)));

        private void OpenBackupDeletion(List<RemovedPackage> items, bool all)
        {
            deleteBackupReview = items;
            deleteAllBackups = all;
            deleteBackupScroll = default;
        }

        private void DrawBackupDeletion()
        {
            var items = deleteBackupReview;
            string title = deleteAllBackups ? "Delete All Backups" : "Delete Backup";
            var details = new List<DialogRow> { new("Backups to delete", items.Count.ToString()) };
            if (deleteAllBackups)
                details.Add(new DialogRow("Backups kept", (removedPackages.Count - items.Count).ToString()));
            else
                details.Add(new DialogRow(items[0].Name, "v" + items[0].Version));
            DrawDialog(title, details, new[] { new DialogNotice("Deleted backups cannot be restored.", Pending) },
                ref deleteBackupScroll, title, true, () => deleteBackupReview = null, () =>
                {
                    deleteBackupReview = null;
                    if (!items.TrueForAll(CanOfferBackupDeletion))
                    {
                        addMessage = new("The backup is in use or protected. Finish pending operations and try again.", MessageKind.Warning);
                        return;
                    }
                    AddWork(token =>
                    {
                        using var lease = DllPackage.LockBackupDeletion();
                        var deleted = new List<RemovedPackage>();
                        string error = null;
                        foreach (var item in items)
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                DllPackage.DeleteUninstalledBackup(item.Path, item.Hash, item.Package);
                                deleted.Add(item);
                            }
                            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                            {
                                error = failure.Message;
                                break;
                            }
                        }
                        return Task.FromResult((deleted, error));
                    }, result =>
                    {
                        foreach (var item in result.deleted) removedPackages.Remove(item);
                        addMessage = result.error == null ? default : new("Backup deletion stopped. " + result.error, MessageKind.Error);
                    });
                });
        }
    }

    internal static partial class DllPackage
    {
        internal static FileStream LockBackupDeletion()
        {
            RequirePlainBackupPath(Root);
            var path = Path.Combine(Root, "transaction.lock");
            if (File.Exists(path)) RequirePlainBackupPath(path);
            var lease = File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            try
            {
                foreach (string plan in Directory.EnumerateFiles(Root, "*.json"))
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(plan), "N", out _))
                        throw new IOException("Backups are protected while an interrupted transaction is present.");
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        internal static void DeleteUninstalledBackup(string main, string hash, ArchiveLayout package)
        {
            string root = Path.GetFullPath(Path.Combine(Root, "Uninstalled"));
            string folder = Path.GetDirectoryName(Path.GetFullPath(main));
            if (package != null) folder = Path.GetDirectoryName(folder);
            if (!string.Equals(Path.GetDirectoryName(folder), root, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(Path.GetFileName(folder), "N", out _))
                throw new IOException("Invalid uninstalled backup location.");
            RequirePlainBackupPath(folder);
            string checksum = Path.Combine(folder, "sha256.txt");
            RequirePlainBackupPath(checksum);
            RequirePlainBackupPath(main);
            if (new FileInfo(checksum).Length > 128 || !string.Equals(File.ReadAllText(checksum).Trim(), hash, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Digest(main), hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The backup no longer matches its verified checksum.");

            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { checksum };
            if (package == null)
            {
                expected.Add(main);
                string captured = Path.Combine(folder, "captured.original");
                RequirePlainBackupPath(captured);
                if (!string.Equals(Digest(captured), hash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The captured original no longer matches its checksum.");
                expected.Add(captured);
            }
            else
            {
                string receipt = Path.Combine(folder, "package.json");
                string ownership = Path.Combine(folder, "ownership.original");
                RequirePlainBackupPath(receipt);
                RequirePlainBackupPath(ownership);
                var current = ReadArchivedLayout(folder);
                var original = System.Text.Json.JsonSerializer.Deserialize<ArchiveLayout>(File.ReadAllText(ownership).TrimStart('\uFEFF'));
                if (current?.Files == null || original?.Files == null || !string.IsNullOrEmpty(current.SettingsHash) ||
                    current.Folder != original.Folder || current.Main != original.Main ||
                    !current.Files.TrueForAll(original.Files.Contains) || current.Files.Count != original.Files.Count ||
                    !string.Equals(ArchiveMainPath(folder, current), main, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Package ownership or archived settings require this backup to be kept.");
                expected.Add(receipt);
                expected.Add(ownership);
                foreach (var file in current.Files)
                {
                    string path = ArchiveBackupPath(folder, current, file.Relative);
                    if (!expected.Add(path) || !string.Equals(Digest(path), file.Hash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The archived package files no longer match their ownership record.");
                }
            }

            var directories = new List<string> { folder };
            var files = new List<string>();
            for (int i = 0; i < directories.Count; i++)
                foreach (string path in Directory.EnumerateFileSystemEntries(directories[i]))
                {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Linked backup entries are protected.");
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        bool recognized = false;
                        foreach (string file in expected)
                            if (file.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            {
                                recognized = true;
                                break;
                            }
                        if (!recognized)
                            throw new IOException("The backup contains an unrecognized folder.");
                        directories.Add(path);
                    }
                    else if (expected.Remove(path)) files.Add(path);
                    else throw new IOException("The backup contains an unrecognized file.");
                }
            if (expected.Count != 0) throw new IOException("The backup is incomplete.");
            foreach (string path in files)
            {
                RequirePlainBackupPath(path);
                File.Delete(path);
            }
            for (int i = directories.Count - 1; i >= 0; i--)
                Directory.Delete(directories[i], recursive: false);
        }

        private static void RequirePlainBackupPath(string path)
        {
            for (string current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked backup paths are protected.");
        }
    }
}
