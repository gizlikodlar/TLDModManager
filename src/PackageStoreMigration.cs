using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using MelonLoader.Utils;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal static void MigratePackageStore(List<ModRow> rows, CancellationToken token)
        {
            string ownership = Path.Combine(Root, "PackageInventory");
            string store = Path.Combine(Root, "PackageStore");
            string completed = Path.Combine(store, "migration-v1.done");
            if (File.Exists(completed) || !Directory.Exists(ownership)) return;
            CheckImportPath(Root);
            CheckImportPath(ownership);
            using var gate = TryLockMigration(Path.Combine(Root, "transaction.lock"));
            if (gate == null || File.Exists(completed)) return;
            foreach (string plan in Directory.EnumerateFiles(Root, "*.json"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(plan), "N", out _)) return;

            Directory.CreateDirectory(store);
            CheckImportPath(store);
            string disabled = Path.Combine(Root, "Disabled", "Mods");
            if (Directory.Exists(Path.GetDirectoryName(disabled))) CheckImportPath(Path.GetDirectoryName(disabled));
            var imported = new List<string>();
            var skipped = new List<string>();
            var byDirectory = new Dictionary<string, List<ModRow>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (row.Path == null) continue;
                string directory = Path.GetDirectoryName(row.Path);
                if (!byDirectory.TryGetValue(directory, out var matches)) byDirectory[directory] = matches = new();
                matches.Add(row);
            }

            foreach (string receipt in Directory.EnumerateFiles(ownership, "*.json"))
            {
                token.ThrowIfCancellationRequested();
                string folder = Path.GetFileNameWithoutExtension(receipt);
                if (!SafeArchiveSegment(folder)) { skipped.Add(folder); continue; }
                ManagedPackageManifest? manifest = null;
                try
                {
                    string enabledFolder = Path.Combine(MelonEnvironment.ModsDirectory, folder);
                    string disabledFolder = Path.Combine(disabled, folder);
                    bool enabled = Directory.Exists(enabledFolder);
                    bool disabledExists = Directory.Exists(disabledFolder);
                    if (enabled == disabledExists || !byDirectory.TryGetValue(enabled ? enabledFolder : disabledFolder, out var candidates))
                        throw new IOException("No unique installed package directory.");
                    CheckImportPath(receipt);
                    if (new FileInfo(receipt).Length > 256 * 1024) throw new IOException("Package ownership record is too large.");
                    var layout = JsonSerializer.Deserialize<ArchiveLayout>(File.ReadAllText(receipt));
                    var matches = candidates.FindAll(row => row.RepositoryIdentity != null &&
                        string.Equals(row.File, layout?.Main, StringComparison.OrdinalIgnoreCase));
                    if (matches.Count != 1 || layout?.Files == null || layout.Files.Count is < 1 or > 128 ||
                        !string.Equals(layout.Folder, folder, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("No unique owned package entry point.");
                    var row = matches[0];
                    string packageParent = Path.GetDirectoryName(Path.GetDirectoryName(row.Path));
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    long total = 0;
                    foreach (var member in layout.Files)
                    {
                        token.ThrowIfCancellationRequested();
                        if (member.Relative == null || !seen.Add(member.Relative))
                            throw new IOException("Duplicate or missing owned package path.");
                        string memberPath = ArchiveBackupPath(packageParent, layout, member.Relative);
                        long size = new FileInfo(memberPath).Length;
                        if ((total += size) > MaxExpandedBytes || PackageDigest(memberPath, token).GetAwaiter().GetResult() != member.Hash)
                            throw new IOException("Installed file differs from its ownership record: " + member.Relative);
                    }
                    string hash = layout.Files.Find(member => member.Relative == layout.Main).Hash;
                    if (hash == null) throw new IOException("Package receipt has no entry point digest.");
                    if (ReadPackageLineage(row.File, hash, layout) == null)
                        manifest = DescribeInstalled(row, row.Path, hash, layout);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
                {
                    skipped.Add(folder + ": " + error.Message);
                    continue;
                }
                if (manifest is ManagedPackageManifest record)
                {
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(record);
                    var main = EntryPoint(record);
                    string name = PackageRecordPrefix(main.Target, main.Hash) + "-" +
                        Convert.ToHexString(SHA256.HashData(bytes)) + ".json";
                    WriteMigrationRecord(Path.Combine(store, name), bytes);
                }
                imported.Add(folder);
            }
            token.ThrowIfCancellationRequested();
            WriteMigrationRecord(completed, JsonSerializer.SerializeToUtf8Bytes(new { SchemaVersion = 1, Imported = imported, Skipped = skipped }));

            static ManagedPackageMember EntryPoint(ManagedPackageManifest record)
            {
                foreach (var member in record.Members)
                    if (member.Role == "EntryPoint") return member;
                throw new IOException("Package manifest has no entry point.");
            }
        }

        private static FileStream TryLockMigration(string path)
        {
            if (File.Exists(path)) CheckImportPath(path);
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return null; }
        }

        private static void WriteMigrationRecord(string path, byte[] content)
        {
            if (File.Exists(path)) return;
            string draft = path + ".migration.tmp";
            if (File.Exists(draft))
            {
                CheckImportPath(draft);
                File.Delete(draft);
            }
            using (var output = new FileStream(draft, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(content, 0, content.Length);
                output.Flush(flushToDisk: true);
            }
            File.Move(draft, path);
        }
    }
}
