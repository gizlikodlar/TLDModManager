using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader.Utils;
using Mono.Cecil;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        private static IOException UnsupportedPackage(string reason) => new IOException("Manual package structure: " + reason);
        private const int MaxVerifiedSettingsBytes = 64 * 1024;
        internal readonly record struct ArchiveFile(string Relative, string Staged, string Hash);
        internal sealed class ExistingPackageDirectory
        {
            public string SettingsHash { get; init; }
        }
        internal sealed class ArchiveLayout
        {
            public string Folder { get; init; }
            internal bool Flat => Folder == "";
            public string Main { get; init; }
            public List<ArchiveFile> Files { get; init; }
            public string Version { get; set; }
            public string ArchiveHash { get; set; }
            public string PublishedTag { get; set; }
            public bool SplitRelease { get; init; }
            public ContentMetadata Content { get; init; }
            public string AdoptExistingPath { get; set; }
            public string Variant { get; init; }
            public string ResourceRoot { get; init; }
            public string SettingsHash { get; init; }
            public ArchiveFile? Settings { get; init; }
            public ExistingPackageDirectory ExistingDirectory { get; init; }
        }

        internal static async Task<(string File, string Path, ArchiveLayout Layout)> StageArchive(
            string archive, CancellationToken token, ArchiveLayout replacing = null) =>
            await StageVariantArchive(archive, token, replacing);

        internal static async Task<(string File, string Path, ArchiveLayout Layout)> StageVariantArchive(
            string archive, CancellationToken token, ArchiveLayout replacing = null, string selectedVariant = null,
            string resourceRoot = null, bool normalizedArchive = false)
        {
            if (resourceRoot != null && !SafeArchiveSegment(resourceRoot))
                throw UnsupportedPackage("Invalid declared resource directory.");
            using var zip = OpenVerifiedZip(archive, normalizedArchive: normalizedArchive);
            var files = new List<ArchiveFile>();
            var paths = new ArchivePaths();
            string folder = null, main = null, mainPath = null;
            bool manifest = false;
            long expanded = 0;
            try
            {
                if (zip.Entries.Count > 128) throw new IOException("The archive has too many entries.");
                foreach (var entry in zip.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    bool directory = entry.FullName.EndsWith("/", StringComparison.Ordinal);
                    paths.Add(entry.FullName, directory, entry.ExternalAttributes);
                    if (directory && entry.Length != 0)
                        throw ArchivePathError(entry.FullName, "a directory record contains file data");
                    if (!directory && !entry.FullName.Contains('/') && entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        folder = "";
                    expanded += entry.Length;
                    if (expanded > MaxExpandedBytes)
                        throw new IOException($"The archive exceeds the expanded size limit ({MaxExpandedBytes:N0} bytes).");
                }
                var variants = ArchiveVariants(zip, token);
                string variant = replacing?.Variant ?? selectedVariant;
                string prefix = null;
                if (variants != null)
                {
                    if (variant == null && replacing == null)
                    {
                        var choice = new ArchiveVariantRequired(variants.Keys);
                        choice.Instructions = ParseVariantInstructions(choice.Options,
                            ReadArchiveVariantInstructions(zip, variants, token));
                        throw choice;
                    }
                    if (variant == null || !variants.TryGetValue(variant, out prefix))
                        throw UnsupportedPackage("The release cannot preserve the installed package variant.");
                    folder = "";
                }
                else if (variant != null)
                    throw UnsupportedPackage("The selected package variant is absent from the release.");
                RequireStagingSpace(archive, expanded);
                var buffer = new byte[64 * 1024];
                foreach (var entry in zip.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    string name = entry.FullName;
                    bool directory = name.EndsWith("/", StringComparison.Ordinal);
                    if (directory || (prefix != null && !name.StartsWith(prefix, StringComparison.Ordinal))) continue;
                    if (prefix != null) name = name[prefix.Length..];
                    if (entry.Length <= 0) throw new IOException("The archive contains an empty file.");
                    string[] parts = name.Split('/');
                    string packageFolder = parts.Length == 1 ? "" : parts[0];
                    folder ??= packageFolder;
                    if (folder.Length != 0 && folder != packageFolder)
                        throw UnsupportedPackage("The archive must use one top-level package folder.");
                    string relative = folder.Length == 0 ? name : name.Substring(folder.Length + 1);
                    string extension = Path.GetExtension(relative).ToLowerInvariant();
                    if (extension == ".dll")
                    {
                        if (entry.Length > MaxDllBytes)
                            throw new IOException($"An archive DLL exceeds the DLL size limit ({MaxDllBytes:N0} bytes).");
                        if (!relative.Contains('/'))
                        {
                            if (main != null) throw UnsupportedPackage("The archive has multiple mod DLLs at the loading root.");
                            main = relative;
                            if (replacing == null) InstallTarget(main);
                            else if (!string.Equals(main, replacing.Main, StringComparison.OrdinalIgnoreCase))
                                throw new IOException(WrongMod);
                        }
                        else if (folder.Length != 0)
                            throw UnsupportedPackage("The archive must contain one mod DLL next to its manifest.");
                    }
                    else if (!PackageResourceExtension(extension) && extension is not ("" or ".modcomponent" or ".raw"))
                        throw UnsupportedPackage("Unsupported archive file: " + relative);
                    if (extension == ".modcomponent" && entry.Length > MaxArchiveBytes)
                        throw new IOException($"A ModComponent exceeds the archive size limit ({MaxArchiveBytes:N0} bytes).");
                    if (relative == "manifest.json" && entry.Length > 1024 * 1024)
                        throw new IOException("The archive manifest exceeds the 1 MiB size limit.");
                    string staged = archive + "." + files.Count + ".stage";
                    files.Add(new ArchiveFile(relative, staged, null));
                    string hash = await StageArchiveEntry(entry, staged, buffer, token);
                    files[^1] = new ArchiveFile(relative, staged, hash);
                    if ((extension is "" or ".raw") && !IsRawUnityBundle(staged, allowMasked: extension == ".raw"))
                        throw UnsupportedPackage("Unrecognized Unity resource format: " + relative);
                    if (extension == ".modcomponent")
                        expanded += await ValidateModComponent(staged, buffer, MaxExpandedBytes - expanded, token);
                    if (relative == main) mainPath = staged;
                    if (relative == "manifest.json")
                    {
                        using var manifestStream = File.OpenRead(staged);
                        using var json = JsonDocument.Parse(manifestStream);
                        manifest = json.RootElement.ValueKind == JsonValueKind.Object;
                    }
                }
                if (mainPath == null) throw UnsupportedPackage("The archive contains no mod DLL.");
                if (folder.Length == 0)
                    OmitFlatSettingsDefault(main, mainPath, files);
                if (folder.Length == 0 && files.Count == 1 && replacing == null) return (main, mainPath, null);
                if (folder.Length == 0 && (replacing == null || replacing.Flat))
                {
                    foreach (var file in files)
                        if (FlatMemberRole(main, file.Relative, resourceRoot) == null)
                            throw UnsupportedPackage("This file is not allowed at this package location: " + file.Relative);
                    ValidatePrivateLibraries(mainPath, main, files, token);
                    int entryPoint = files.FindIndex(file => file.Relative == main);
                    var entryFile = files[entryPoint];
                    files.RemoveAt(entryPoint);
                    files.Add(entryFile);
                    return (main, mainPath, new ArchiveLayout { Folder = "", Main = main, Files = files, Variant = variant, ResourceRoot = resourceRoot });
                }
                if (folder.Length == 0 || !manifest)
                    throw UnsupportedPackage("Multi-file archives need a single named folder with a MelonLoader manifest.json.");
                if (replacing != null && folder != replacing.Folder)
                    throw new IOException("The replacement archive changes the package folder.");
                var existingDirectory = replacing == null ? InspectInstallDirectory(folder, main, mainPath, files) : null;
                return (main, mainPath, new ArchiveLayout
                    { Folder = folder, Main = main, Files = files, ExistingDirectory = existingDirectory });
            }
            catch
            {
                foreach (var file in files) File.Delete(file.Staged);
                throw;
            }
        }

        private static async Task<string> StageArchiveEntry(ZipArchiveEntry entry, string staged, byte[] buffer,
            CancellationToken token)
        {
            using var input = entry.Open();
            return await StageArchiveEntry(input, entry.Length, entry.Crc32, staged, buffer, token).ConfigureAwait(false);
        }

        private static async Task<string> StageArchiveEntry(Stream input, long length, uint crcExpected,
            string staged, byte[] buffer, CancellationToken token)
        {
            using var output = File.Open(staged, FileMode.CreateNew);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            uint crc = uint.MaxValue;
            int count;
            while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
            {
                total += count;
                if (total > length) throw new IOException("The archive expands beyond its declared size.");
                hash.AppendData(buffer, 0, count);
                crc = UpdateZipCrc(crc, buffer, count);
                await output.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
            }
            if (total != length) throw new IOException("An archive entry is incomplete.");
            if (~crc != crcExpected) throw new IOException("An archive entry failed its CRC-32 integrity check.");
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        internal static async Task<ArchiveLayout> StageSplitRelease(string file, Asset asset, Action<long, long> progress,
            Action verifying, CancellationToken token, ArchiveLayout replacing = null)
        {
            if (asset.Companion is not ReleaseCompanion companion || asset.Digest == null || asset.Url == null ||
                file != Uri.UnescapeDataString(asset.Url.Segments[^1]) ||
                (companion.MembersJson == null && companion.Name != Path.ChangeExtension(file, ".modcomponent")))
                throw UnsupportedPackage("The separate release files do not form a verified package.");

            if (replacing == null) InstallTarget(file);
            else if (!replacing.SplitRelease || !string.Equals(replacing.Main, file, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The release does not match the installed split package.");
            long total = checked(asset.Size + companion.Size);
            if (total > MaxArchiveBytes) throw new IOException($"The combined release exceeds the package size limit ({MaxArchiveBytes:N0} bytes).");
            RequireStagingSpace(Path.Combine(Root, "Staging"), total);
            var members = companion.MembersJson == null
                ? new[] { new ReleaseMember(companion.Name, companion.Name, companion.Url, companion.Size, companion.Digest) }
                : JsonSerializer.Deserialize<ReleaseMember[]>(companion.MembersJson);
            var files = new List<ArchiveFile>();
            string main = null;
            try
            {
                main = await Download(file, asset, 0, () => { });
                long received = asset.Size, expanded = MaxExpandedBytes - total;
                byte[] buffer = null;
                for (int i = 0; i < members.Length; i++)
                {
                    var member = members[i];
                    if (FlatMemberRole(file, member.Target) != "Resource")
                        throw UnsupportedPackage("Invalid declared resource target: " + member.Target);
                    var content = new Asset(asset.Version, member.Digest, member.Url, member.Size, null);
                    string path = await Download(member.Name, content, received, i == members.Length - 1 ? verifying : () => { });
                    files.Add(new ArchiveFile(member.Target, path, member.Digest));
                    received += member.Size;
                    try
                    {
                        string extension = Path.GetExtension(member.Target).ToLowerInvariant();
                        if (extension == ".modcomponent")
                            expanded -= await ValidateModComponent(path, buffer ??= new byte[64 * 1024], expanded, token);
                        else if ((extension is "" or ".raw") && !IsRawUnityBundle(path, allowMasked: extension == ".raw"))
                            throw UnsupportedPackage("Unrecognized Unity resource format.");
                    }
                    catch (IOException error)
                    {
                        throw new IOException($"Release asset {member.Name} failed resource validation. {error.Message}", error);
                    }
                }
                token.ThrowIfCancellationRequested();
                files.Add(new ArchiveFile(file, main, asset.Digest));
                return new ArchiveLayout
                {
                    Folder = "", Main = file, Version = asset.Version, SplitRelease = true,
                    ArchiveHash = asset.PackageDigest,
                    PublishedTag = PublishedReleaseTag(asset),
                    Files = files
                };
            }
            catch
            {
                foreach (var staged in files) File.Delete(staged.Staged);
                if (main != null) File.Delete(main);
                throw;
            }

            async Task<string> Download(string name, Asset fileAsset, long offset, Action verify)
            {
                try { return await Stage(null, fileAsset, (received, _) => progress(offset + received, total), verify, token); }
                catch (IOException error) { throw new IOException($"Release asset {name} could not be verified. {error.Message}", error); }
            }
        }

        internal const string SplitContentLoader = "ModComponent";

        internal static bool NeedsSplitContentLoader(ArchiveLayout package) => package?.Content == null &&
            package?.Files.Exists(file => IsComponentPath(file.Relative)) == true;

        internal static PackageIdentity WithSplitContentDependency(PackageIdentity identity, ArchiveLayout package)
        {
            if (!NeedsSplitContentLoader(package)) return identity;
            if (Array.Exists(identity.RequiredMods, name => string.Equals(name, SplitContentLoader, StringComparison.OrdinalIgnoreCase)))
                return identity;
            var dependencies = new List<string>(identity.RequiredMods) { SplitContentLoader };
            return identity with { RequiredMods = dependencies.ToArray() };
        }

        internal static void VerifySplitContentDependency(ArchiveLayout package, List<ModRow> inventory)
        {
            if (!NeedsSplitContentLoader(package)) return;
            int matches = 0;
            foreach (var row in inventory)
                if (row.State == ModState.Enabled && row.Path != null && !Inventory.IsPluginPath(row.Path) &&
                    HasAssemblyName(row, SplitContentLoader))
                    matches++;
            if (matches != 1) throw new MissingModDependencies(new[] { SplitContentLoader });
        }

        private static string FlatMemberRole(string main, string target, string resourceRoot = null)
        {
            if (main == null || target == null || !SafeArchiveSegment(main) ||
                !(main.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || IsComponentPath(main))) return null;
            var parts = target.Split('/');
            if (Array.Exists(parts, part => !SafeArchiveSegment(part))) return null;
            if (target == main) return "EntryPoint";
            if (IsComponentPath(main)) return null;
            string extension = Path.GetExtension(target).ToLowerInvariant();
            if (parts.Length == 1) return extension == ".modcomponent" ? "Resource" : null;
            if (!string.Equals(parts[0], Path.GetFileNameWithoutExtension(main), StringComparison.OrdinalIgnoreCase))
                return resourceRoot != null && SafeArchiveSegment(resourceRoot) &&
                    string.Equals(parts[0], resourceRoot, StringComparison.Ordinal) &&
                    PackageResourceExtension(extension) ? "Resource" : null;
            return extension == ".dll" ? "Library" :
                PackageResourceExtension(extension) || extension is ".modcomponent" or ".raw" or "" ? "Resource" : null;
        }

        private static void OmitFlatSettingsDefault(string main, string mainPath, List<ArchiveFile> files)
        {
            string name = Path.ChangeExtension(main, ".json");
            int index = files.FindIndex(file => string.Equals(file.Relative, name, StringComparison.OrdinalIgnoreCase));
            if (index < 0) return;
            var settings = files[index];
            // ModSettings owns this sidecar. Never install it over the live user file
            // or include it in the package ownership and repair records.
            if (!UsesModSettings(mainPath) || new FileInfo(settings.Staged).Length > MaxVerifiedSettingsBytes) return;
            using (var stream = File.OpenRead(settings.Staged))
            using (var json = JsonDocument.Parse(stream))
                if (json.RootElement.ValueKind != JsonValueKind.Object)
                    throw UnsupportedPackage("A ModSettings default must be a JSON object.");
            File.Delete(settings.Staged);
            files.RemoveAt(index);
        }

        private static bool UsesModSettings(string mainPath)
        {
            using var assembly = ReadPackageAssembly(mainPath);
            foreach (var reference in assembly.MainModule.AssemblyReferences)
                if (reference.Name == "ModSettings") return true;
            return false;
        }

        private static ExistingPackageDirectory InspectInstallDirectory(string folder, string main, string mainPath,
            List<ArchiveFile> files)
        {
            string target = Path.Combine(MelonEnvironment.ModsDirectory, folder);
            string receipt = Path.Combine(Root, "PackageInventory", folder + ".json");
            string disabled = Path.Combine(Root, "Disabled", "Mods", folder);
            if (Attributes(receipt).HasValue || Attributes(disabled).HasValue)
                throw new IOException("The disabled package location or ownership record is occupied: " + folder);
            if (Attributes(target) is not FileAttributes targetAttributes) return null;
            if ((targetAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException("The package destination is a file or a linked folder: " + folder);
            CheckImportPath(MelonEnvironment.ModsDirectory);
            string settings = Path.ChangeExtension(main, ".json");
            string hash = null;
            foreach (string path in Directory.EnumerateFileSystemEntries(target))
            {
                if (hash != null || (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                    !string.Equals(Path.GetFileName(path), settings, StringComparison.OrdinalIgnoreCase) ||
                    files.Exists(file => string.Equals(file.Relative, settings, StringComparison.OrdinalIgnoreCase)) ||
                    !UsesModSettings(mainPath))
                    throw new IOException("The package folder contains an unowned file or a conflicting package member: " + Path.GetFileName(path));
                using var stream = File.OpenRead(path);
                if (stream.Length > MaxVerifiedSettingsBytes)
                    throw new IOException("The existing settings file exceeds the verification limit: " + settings);
                try
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                    using var json = JsonDocument.Parse(reader.ReadToEnd());
                    if (json.RootElement.ValueKind != JsonValueKind.Object)
                        throw new IOException("The existing settings must be a JSON object: " + settings);
                }
                catch (JsonException error)
                {
                    throw new IOException("The existing settings file is not valid JSON: " + settings, error);
                }
                stream.Position = 0;
                using var sha256 = SHA256.Create();
                hash = Convert.ToHexString(sha256.ComputeHash(stream));
            }
            return new ExistingPackageDirectory { SettingsHash = hash };

            static FileAttributes? Attributes(string path)
            {
                try { return File.GetAttributes(path); }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
            }
        }

        private static void ValidatePrivateLibraries(string mainPath, string main, List<ArchiveFile> files, CancellationToken token)
        {
            var libraries = new Dictionary<string, (string Path, string Identity)>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                if (FlatMemberRole(main, file.Relative) != "Library") continue;
                using var library = ReadPackageAssembly(file.Staged);
                string name = Path.GetFileNameWithoutExtension(file.Relative);
                foreach (var reference in library.MainModule.AssemblyReferences)
                    if (string.Equals(reference.Name, "MelonLoader", StringComparison.OrdinalIgnoreCase))
                        throw UnsupportedPackage("A private library references the mod loader: " + file.Relative);
                foreach (var attribute in library.CustomAttributes)
                    if (attribute.AttributeType.Namespace.StartsWith("MelonLoader", StringComparison.Ordinal))
                        throw UnsupportedPackage("A private library declares mod metadata: " + file.Relative);
                if (!string.Equals(name, library.Name.Name, StringComparison.OrdinalIgnoreCase) ||
                    !libraries.TryAdd(name, (file.Staged, library.Name.FullName)))
                    throw UnsupportedPackage("Unverified private library: " + file.Relative);
            }
            if (libraries.Count == 0) return;
            using var assembly = ReadPackageAssembly(mainPath);
            var pending = new Queue<string>();
            var types = new Queue<TypeDefinition>(assembly.MainModule.Types);
            while (types.TryDequeue(out var type))
            {
                token.ThrowIfCancellationRequested();
                foreach (var nested in type.NestedTypes) types.Enqueue(nested);
                foreach (var method in type.Methods)
                    if (method.HasBody)
                        foreach (var instruction in method.Body.Instructions)
                            if (instruction.OpCode.Code == Mono.Cecil.Cil.Code.Ldstr &&
                                instruction.Operand is string literal && literal.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                                libraries.ContainsKey(literal[..^4]))
                                pending.Enqueue(literal[..^4]);
            }
            AddReferences(assembly);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (pending.TryDequeue(out string name))
            {
                token.ThrowIfCancellationRequested();
                if (!visited.Add(name)) continue;
                var library = libraries[name];
                using var child = ReadPackageAssembly(library.Path);
                AddReferences(child);
            }
            if (visited.Count != libraries.Count)
                throw UnsupportedPackage("A private DLL is not referenced by the mod or its verified libraries.");

            void AddReferences(AssemblyDefinition parent)
            {
                foreach (var reference in parent.MainModule.AssemblyReferences)
                    if (libraries.TryGetValue(reference.Name, out var match))
                    {
                        if (reference.FullName != match.Identity)
                            throw UnsupportedPackage("A private library does not match its assembly reference: " + reference.Name);
                        pending.Enqueue(reference.Name);
                    }
            }
        }

        private static bool IsRawUnityBundle(string path, bool allowMasked)
        {
            // Some packages ship UnityFS data masked with XOR 0xAA. Keep the original bytes.
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            byte[] header = reader.ReadBytes(12);
            if (header.Length != 12) return false;
            ReadOnlySpan<byte> signature = stackalloc byte[] { 85, 110, 105, 116, 121, 70, 83, 0 };
            byte mask = allowMasked && header[0] != signature[0] ? (byte)0xAA : (byte)0;
            for (int i = 0; i < header.Length; i++) header[i] ^= mask;
            if (!header.AsSpan(0, signature.Length).SequenceEqual(signature) ||
                System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(signature.Length)) is < 6 or > 8)
                return false;
            if (allowMasked) return true;

            // Extensionless UnityFS resources must also have a complete bounded header.
            if (!ReadVersionString() || !ReadVersionString()) return false;
            byte[] sizes = reader.ReadBytes(20);
            if (sizes.Length != 20) return false;
            long declaredSize = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(sizes);
            uint compressedInfo = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(sizes.AsSpan(8));
            uint expandedInfo = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(sizes.AsSpan(12));
            return declaredSize == stream.Length && compressedInfo > 0 &&
                compressedInfo <= stream.Length - stream.Position && expandedInfo > 0 && expandedInfo <= MaxMetadataBytes;

            bool ReadVersionString()
            {
                for (int i = 0; i < 64; i++)
                {
                    int value = stream.ReadByte();
                    if (value == 0) return i != 0;
                    if (value is < 32 or > 126) return false;
                }
                return false;
            }
        }

        private static bool SafeArchiveSegment(string part, bool localized = false)
        {
            if (part.Length == 0 || part.Length > 150 || part[0] == '.' || part.EndsWith(".", StringComparison.Ordinal) ||
                part != part.Trim() || part.Contains((char)92) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            foreach (char c in part)
                if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or ' ' or '_' or '.' or '-' or '!') &&
                    !(localized && char.IsLetterOrDigit(c)))
                    return false;
            if (!(part[0] is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '!') &&
                !(localized && char.IsLetterOrDigit(part[0]))) return false;
            string device = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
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

        private static string ArchiveBackupPath(string root, ArchiveLayout layout, string relative, bool allowMissing = false)
        {
            if ((!layout.Flat && !SafeArchiveSegment(layout.Folder)) || relative == null ||
                (layout.Flat && FlatMemberRole(layout.Main, relative, layout.ResourceRoot) == null) ||
                Array.Exists(relative.Split('/'), part => !SafeArchiveSegment(part)))
                throw new IOException("Unsafe package backup path.");
            string path = Path.Combine(root, layout.Folder);
            foreach (string part in relative.Split('/'))
            {
                CheckPath(path);
                path = Path.Combine(path, part);
            }
            CheckPath(path);
            return path;

            void CheckPath(string candidate)
            {
                try { CheckImportPath(candidate); }
                catch (FileNotFoundException) when (allowMissing) { }
                catch (DirectoryNotFoundException) when (allowMissing) { }
            }
        }

        internal static ArchiveLayout StageArchivedLayout(string root, ArchiveLayout package, bool restoring = false)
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
                if (!seen.Contains(package.Main)) throw new IOException("The archived package is missing its entry file.");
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
                var existingDirectory = restoring && !package.Flat
                    ? InspectInstallDirectory(package.Folder, package.Main,
                        files.Find(item => string.Equals(item.Relative, package.Main, StringComparison.OrdinalIgnoreCase)).Staged, files)
                    : null;
                return new ArchiveLayout { Folder = package.Folder, Main = package.Main, Files = files,
                    Version = package.Version, ArchiveHash = package.ArchiveHash, PublishedTag = package.PublishedTag,
                    SplitRelease = package.SplitRelease, Content = package.Content, Variant = package.Variant,
                    ResourceRoot = package.ResourceRoot, Settings = settings, ExistingDirectory = existingDirectory };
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
            if (!File.Exists(path) || !IsPackageArchive(path))
                throw new IOException("Choose an existing ZIP, RAR, or 7z file.");
            long size = new FileInfo(path).Length;
            if (size < 1 || size > MaxArchiveBytes) throw new IOException("Archive size is outside the supported range.");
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
            string staged, string digest, ReleaseChecks.SourceOptions options, bool enabled)
        {
            string root = enabled ? MelonEnvironment.ModsDirectory : Path.Combine(Root, "Disabled", "Mods");
            string destination = Path.Combine(root, oldPackage.Folder);
            string original = Digest(row.Path);
            return new { Kind = "ReplacePackage", Source = Path.Combine(destination, oldPackage.Main), Original = original,
                Destination = destination, Staged = staged, Hash = digest, options.Repository,
                ReleaseAsset = options.Asset, options.TagPrefix, options.Prereleases, options.AliasTag,
                PublishedTag = options.PublishedTag ?? package.PublishedTag, Previous = oldPackage, Package = package,
                OriginalManifest = DescribeInstalled(row, row.Path, original, oldPackage),
                Manifest = DescribeReplacement(row, original, staged, digest, package.Version, oldPackage, package,
                    options.PublishedTag, options.PackageSource) };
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
