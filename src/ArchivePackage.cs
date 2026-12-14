using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader.Utils;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        private static IOException UnsupportedPackage(string reason) => new IOException("Manual package structure: " + reason);
        internal readonly record struct ArchiveFile(string Relative, string Staged, string Hash);
        internal sealed class ArchiveLayout
        {
            public string Folder { get; init; }
            public string Main { get; init; }
            public List<ArchiveFile> Files { get; init; }
            public string Version { get; set; }
            public string ArchiveHash { get; set; }
            public string SettingsHash { get; init; }
            public ArchiveFile? Settings { get; init; }
        }

        internal static async Task<(string File, string Path, ArchiveLayout Layout)> StageArchive(
            string archive, CancellationToken token, ArchiveLayout replacing = null)
        {
            using var zip = OpenVerifiedZip(archive);
            var files = new List<ArchiveFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string folder = null, main = null, mainPath = null;
            bool manifest = false;
            long expanded = 0;
            try
            {
                if (zip.Entries.Count > 128) throw new IOException("The archive has too many entries.");
                foreach (var entry in zip.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    expanded += entry.Length;
                    if (expanded > ExpandedZipLimit)
                        throw new IOException("The archive exceeds the 2 GiB expanded size limit.");
                }
                RequireStagingSpace(archive, expanded);
                var buffer = new byte[64 * 1024];
                foreach (var entry in zip.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    string name = entry.FullName;
                    bool directory = name.EndsWith("/", StringComparison.Ordinal);
                    if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000 ||
                        (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Archive links are unsupported.");
                    string[] parts = name.TrimEnd('/').Split('/');
                    if (parts.Length > 12 || Array.Exists(parts, part => !SafeArchiveSegment(part)))
                        throw new IOException("The archive contains an unsafe package path.");
                    if (directory)
                    {
                        if (entry.Length != 0 || !seen.Add(name.TrimEnd('/')))
                            throw new IOException("Invalid duplicate archive directory.");
                        continue;
                    }
                    if (!seen.Add(name) || entry.Length <= 0)
                        throw new IOException("The archive contains a duplicate or empty file.");
                    string packageFolder = parts.Length == 1 ? "" : parts[0];
                    folder ??= packageFolder;
                    if (folder != packageFolder)
                        throw UnsupportedPackage("The archive must use one top-level package folder.");
                    string relative = folder.Length == 0 ? name : name.Substring(folder.Length + 1);
                    string extension = Path.GetExtension(relative).ToLowerInvariant();
                    if (extension == ".dll")
                    {
                        if (entry.Length > Limit) throw new IOException("An archive DLL exceeds the 64 MiB size limit.");
                        if (main != null || relative.Contains('/'))
                            throw UnsupportedPackage("The archive must contain one mod DLL next to its manifest.");
                        main = relative;
                        if (replacing == null) InstallTarget(main);
                        else if (!string.Equals(main, replacing.Main, StringComparison.OrdinalIgnoreCase))
                            throw new IOException(WrongMod);
                    }
                    else if (extension is not (".json" or ".txt" or ".md" or ".png" or ".jpg" or ".jpeg" or ".bundle" or ".unity3d" or ".modcomponent" or ".raw"))
                        throw UnsupportedPackage("Unsupported archive file: " + relative);
                    if (relative == "manifest.json" && entry.Length > 1024 * 1024)
                        throw new IOException("The archive manifest exceeds the 1 MiB size limit.");
                    string staged = archive + "." + files.Count + ".stage";
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    using (var input = entry.Open())
                    using (var output = File.Open(staged, FileMode.CreateNew))
                    {
                        files.Add(new ArchiveFile(relative, staged, null));
                        long total = 0;
                        uint crc = uint.MaxValue;
                        int count;
                        while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token)) != 0)
                        {
                            total += count;
                            if (total > entry.Length) throw new IOException("The archive expands beyond its declared size.");
                            hash.AppendData(buffer, 0, count);
                            crc = UpdateZipCrc(crc, buffer, count);
                            await output.WriteAsync(buffer, 0, count, token);
                        }
                        if (total != entry.Length) throw new IOException("An archive entry is incomplete.");
                        if (~crc != entry.Crc32) throw new IOException("An archive entry failed its CRC-32 integrity check.");
                    }
                    files[^1] = new ArchiveFile(relative, staged, Convert.ToHexString(hash.GetHashAndReset()));
                    if (extension == ".raw" && !IsRawUnityBundle(staged))
                        throw UnsupportedPackage("Unrecognized raw resource format: " + relative);
                    if (relative == main) mainPath = staged;
                    if (relative == "manifest.json")
                    {
                        using var manifestStream = File.OpenRead(staged);
                        using var json = JsonDocument.Parse(manifestStream);
                        manifest = json.RootElement.ValueKind == JsonValueKind.Object;
                    }
                }
                if (mainPath == null) throw UnsupportedPackage("The archive contains no mod DLL.");
                if (folder.Length == 0 && files.Count == 1 && replacing == null) return (main, mainPath, null);
                if (folder.Length == 0 || !manifest)
                    throw UnsupportedPackage("Multi-file archives need a single named folder with a MelonLoader manifest.json.");
                string target = Path.Combine(MelonEnvironment.ModsDirectory, folder);
                if (replacing != null && folder != replacing.Folder)
                    throw new IOException("The replacement archive changes the package folder.");
                if (replacing == null && (Directory.Exists(target) || File.Exists(target)))
                    throw new IOException("The package folder is already occupied: " + folder);
                return (main, mainPath, new ArchiveLayout { Folder = folder, Main = main, Files = files });
            }
            catch
            {
                foreach (var file in files) File.Delete(file.Staged);
                throw;
            }
        }

        private static bool IsRawUnityBundle(string path)
        {
            // Some packages ship UnityFS data masked with XOR 0xAA. Keep the original bytes.
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            byte[] header = reader.ReadBytes(12);
            if (header.Length != 12) return false;
            ReadOnlySpan<byte> signature = stackalloc byte[] { 85, 110, 105, 116, 121, 70, 83, 0 };
            byte mask = header[0] == signature[0] ? (byte)0 : (byte)0xAA;
            for (int i = 0; i < header.Length; i++) header[i] ^= mask;
            return header.AsSpan(0, signature.Length).SequenceEqual(signature) &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(signature.Length)) is >= 6 and <= 8;
        }

        private static bool SafeArchiveSegment(string part)
        {
            if (part.Length == 0 || part.Length > 150 || part[0] == '.' || part.EndsWith(".", StringComparison.Ordinal) ||
                part != part.Trim() || part.Contains((char)92) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            foreach (char c in part)
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or ' ' or '_' or '.' or '-'))
                    return false;
            if (!(part[0] is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9')) return false;
            string device = part.Split('.')[0].ToUpperInvariant();
            return device is not ("CON" or "PRN" or "AUX" or "NUL") &&
                !(device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)) &&
                    (char.IsDigit(device[3]) || device[3] is '¹' or '²' or '³'));
        }

        internal static ArchiveLayout ReadArchivedLayout(string root)
        {
            string receipt = Path.Combine(root, "package.json");
            return File.Exists(receipt) ? JsonSerializer.Deserialize<ArchiveLayout>(File.ReadAllText(receipt)) : null;
        }

        internal static string ArchiveMainPath(string root, ArchiveLayout layout) =>
            ArchiveBackupPath(root, layout, layout.Main);

        private static string ArchiveBackupPath(string root, ArchiveLayout layout, string relative)
        {
            if (!SafeArchiveSegment(layout.Folder) || relative == null || Array.Exists(relative.Split('/'), part => !SafeArchiveSegment(part)))
                throw new IOException("Unsafe package backup path.");
            string path = Path.Combine(root, layout.Folder);
            foreach (string part in relative.Split('/'))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked package backup paths are unsupported.");
                path = Path.Combine(path, part);
            }
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked package backup files are unsupported.");
            return path;
        }

        internal static ArchiveLayout StageArchivedLayout(string root, ArchiveLayout package)
        {
            if (package?.Files == null) throw new IOException("The package backup has no ownership manifest.");
            var files = new List<ArchiveFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ArchiveFile? settings = null;
            string directory = Path.Combine(Root, "Staging");
            Directory.CreateDirectory(directory);
            try
            {
                foreach (var item in package.Files)
                {
                    string source = ArchiveBackupPath(root, package, item.Relative);
                    if (!seen.Add(item.Relative) || Digest(source) != item.Hash)
                        throw new IOException("The archived package failed SHA-256 verification.");
                    string staged = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".stage");
                    files.Add(item with { Staged = staged });
                    File.Copy(source, staged);
                    if (Digest(staged) != item.Hash) throw new IOException("The archived package copy failed verification.");
                }
                if (!seen.Contains(package.Main)) throw new IOException("The archived package is missing its mod DLL.");
                if (package.SettingsHash != null)
                {
                    string relative = Path.ChangeExtension(package.Main, ".json");
                    if (seen.Contains(relative)) throw new IOException("The backup has conflicting settings files.");
                    string source = ArchiveBackupPath(root, package, relative);
                    string staged = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".stage");
                    settings = new ArchiveFile(relative, staged, package.SettingsHash);
                    File.Copy(source, staged);
                    if (Digest(staged) != package.SettingsHash) throw new IOException("The archived settings failed verification.");
                }
                return new ArchiveLayout { Folder = package.Folder, Main = package.Main, Files = files,
                    Version = package.Version, ArchiveHash = package.ArchiveHash, Settings = settings };
            }
            catch
            {
                foreach (var file in files) File.Delete(file.Staged);
                if (settings is ArchiveFile setting) File.Delete(setting.Staged);
                throw;
            }
        }

        internal static List<Asset> ArchiveBackups(ModRow row)
        {
            var assets = new List<Asset>();
            var package = OwnedArchive(row);
            string root = Path.Combine(Root, "Backups", "Packages");
            if (package == null || !Directory.Exists(root)) return assets;
            foreach (string directory in Directory.EnumerateDirectories(root))
                try
                {
                    if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
                    var backup = ReadArchivedLayout(directory);
                    if (backup?.Folder != package.Folder || backup.Main != package.Main ||
                        ModVersion.Parse(backup.Version) == null) continue;
                    var dll = backup.Files.Find(file => file.Relative == backup.Main);
                    if (dll.Hash == null) continue;
                    assets.Add(new Asset(backup.Version, dll.Hash, null, 0, null, ArchiveBackup: directory));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
            return assets;
        }

        internal static Asset LocalArchive(string path)
        {
            if (!File.Exists(path) || !path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose an existing ZIP file.");
            long size = new FileInfo(path).Length;
            if (size < 1 || size > ZipLimit) throw new IOException("ZIP size is outside the supported range.");
            return new Asset(null, Digest(path), null, size, path);
        }

        internal static string ValidateArchiveReplacement(ModRow row, string path, string version, List<ModRow> inventory)
        {
            // Extracted DLLs use a .stage suffix. Validate their metadata independently of the picker.
            string actualVersion = ReadModVersion(path);
            VerifyIdentity(row, path, version ?? actualVersion, inventory);
            return actualVersion;
        }

        internal static object ReplaceArchiveOperation(ModRow row, ArchiveLayout oldPackage, ArchiveLayout package,
            string staged, string digest, string repository, string asset, string prefix, bool prereleases, bool enabled)
        {
            string root = enabled ? MelonEnvironment.ModsDirectory : Path.Combine(Root, "Disabled", "Mods");
            string destination = Path.Combine(root, oldPackage.Folder);
            return new { Kind = "ReplacePackage", Source = Path.Combine(destination, oldPackage.Main), Original = Digest(row.Path),
                Destination = destination, Staged = staged, Hash = digest, Repository = repository,
                ReleaseAsset = asset, TagPrefix = prefix, Prereleases = prereleases, Previous = oldPackage, Package = package };
        }

        internal static ArchiveLayout OwnedArchive(ModRow row)
        {
            if (string.IsNullOrEmpty(row.Path)) return null;
            try
            {
                string fullPath = Path.GetFullPath(row.Path, MelonEnvironment.GameRootDirectory);
                string parent = Path.GetDirectoryName(fullPath);
                if (parent == null) return null;
                string mods = Path.TrimEndingDirectorySeparator(Path.GetFullPath(MelonEnvironment.ModsDirectory));
                string disabled = Path.GetFullPath(Path.Combine(Root, "Disabled", "Mods"));
                string packageRoot = Path.GetDirectoryName(parent);
                if (!string.Equals(packageRoot, mods, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(packageRoot, disabled, StringComparison.OrdinalIgnoreCase))
                    return null;
                string folder = Path.GetFileName(parent);
                if (!SafeArchiveSegment(folder)) return null;
                string manifest = Path.Combine(Root, "PackageInventory", folder + ".json");
                if (!File.Exists(manifest)) return null;
                var layout = JsonSerializer.Deserialize<ArchiveLayout>(File.ReadAllText(manifest));
                return layout != null && string.Equals(layout.Folder, folder, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(layout.Main, Path.GetFileName(fullPath), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(layout.Main, row.File, StringComparison.OrdinalIgnoreCase) &&
                    layout.Files != null ? layout : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return null; }
        }
    }
}
