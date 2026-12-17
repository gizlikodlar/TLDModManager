using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using MelonLoader;
using MelonLoader.Utils;
using Mono.Cecil;

namespace TldModManager
{
    internal enum ModState { Enabled, Disabled, PendingRestart, FailedToLoad, UpdateAvailable }
    internal sealed class ModRow
    {
        internal readonly string Name;
        internal readonly string Version;
        internal readonly string File;
        internal readonly ModState State; internal readonly string Path;
        // Boxed so a scan and an in-flight refresh can exchange the stamp atomically.
        internal object FileStamp;
        private readonly bool contentOnly;
        internal bool ContentOnly
        {
            get => contentOnly || Content != null || DllPackage.IsComponentPath(File);
            init => contentOnly = value;
        }
        internal DllPackage.ContentMetadata Content { get; init; }
        internal bool ManagedFlatPackage;
        internal bool ManagedSplitRelease;
        internal bool ManagedPlugin;
        internal DllPackage.InstalledPackageIntegrity PackageIntegrity;
        internal string[] EmbeddedComponents;
        internal readonly List<(string Path, string Hash)> GeneratedComponents = new();
        internal bool HasGeneratedComponents => GeneratedComponents.Count != 0;
        internal bool ComponentActivationMismatch;
        internal bool HasUnverifiedGeneratedComponents;
        internal Guid? LoadedModule;
        internal bool RegisteredAtScan { get; init; }
        internal Inventory.DependencyMetadata Dependencies;
        internal bool PendingPackageChange;
        internal Inventory.RepositoryIdentity RepositoryIdentity;
        internal ReleaseChecks.SourceOptions? PreparedSource { get; init; }
        internal string PreparedDependencyId { get; init; }
        internal DllPackage.ArchiveLayout PreparedPackage { get; init; }

        internal ModRow(string name, string version, string file, ModState state, string path)
        {
            Name = name;
            Version = version;
            File = file;
            State = state; Path = path;
        }
    }

    internal static class Inventory
    {
        private static readonly object MetadataLock = new();
        internal sealed class RepositoryIdentity
        {
            internal readonly string Assembly, Author;
            internal RepositoryIdentity(string assembly, string author)
            {
                Assembly = assembly;
                Author = author;
            }
        }
        private readonly record struct DiskIdentity(string Name, string Version, Guid Module, RepositoryIdentity Publisher);
        internal sealed class DependencyMetadata
        {
            internal readonly string Name;
            internal readonly Version Version;
            internal readonly Dictionary<string, Version> Required;
            internal readonly HashSet<string> Optional;

            internal DependencyMetadata(string name, Version version, Dictionary<string, Version> required, HashSet<string> optional)
            {
                Name = name;
                Version = version;
                Required = required;
                Optional = optional;
            }
        }
        private readonly record struct DiskInspection(DiskIdentity[] Identities, DependencyMetadata Dependencies, string[] Components);
        private static readonly Dictionary<string, (DllPackage.FileStamp Stamp, DiskInspection Inspection)> DiskMetadata =
            new(StringComparer.OrdinalIgnoreCase);

        internal static bool IsPluginPath(string path)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(MelonEnvironment.PluginsDirectory)) return false;
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(MelonEnvironment.PluginsDirectory));
            return Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        internal static List<ModRow> Read() => ReadFiles(CaptureLoaded(), CancellationToken.None);

        internal static List<ModRow> CaptureLoaded()
        {
            var rows = new List<ModRow>();
            foreach (var melon in MelonBase.RegisteredMelons)
            {
                var path = melon.MelonAssembly.Location;
                if (!string.IsNullOrEmpty(path))
                    path = Path.GetFullPath(path, MelonEnvironment.GameRootDirectory);
                rows.Add(new ModRow(melon.Info.Name, melon.Info.Version, Path.GetFileName(path), ModState.Enabled, path)
                    { LoadedModule = melon.MelonAssembly.Assembly?.ManifestModule.ModuleVersionId, RegisteredAtScan = true });
            }
            return rows;
        }

        internal static List<ModRow> ReadFiles(List<ModRow> rows, CancellationToken token)
        {
            var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = rows.Count - 1; i >= 0; i--)
            {
                token.ThrowIfCancellationRequested();
                var row = rows[i];
                if (row.Path == null) continue;
                try
                {
                    var stamp = DllPackage.ReadFileStamp(row.Path);
                    row.FileStamp = stamp;
                    if (row.LoadedModule.HasValue)
                    {
                        var inspection = ReadMetadata(row.Path, stamp);
                        row.Dependencies = inspection.Dependencies;
                        row.EmbeddedComponents = inspection.Components;
                        var disk = inspection.Identities;
                        var replacement = Array.Find(disk, candidate => candidate.Name == row.Name);
                        row.RepositoryIdentity = replacement.Publisher;
                        if (replacement.Name != null && (replacement.Version != row.Version || replacement.Module != row.LoadedModule))
                        {
                            rows[i] = DiskRow(row.Path, ModState.Enabled, stamp, replacement, inspection.Dependencies);
                            rows[i].EmbeddedComponents = inspection.Components;
                        }
                        else if (replacement.Name == null && disk.Length > 0 &&
                            disk[0].Module != row.LoadedModule)
                        {
                            rows.RemoveAt(i);
                            continue;
                        }
                    }
                    loaded.Add(row.Path);
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                {
                    rows.RemoveAt(i);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    BadImageFormatException or AssemblyResolutionException or InvalidOperationException or ArgumentException)
                {
                    // Keep the registered identity when the file cannot be inspected.
                    loaded.Add(row.Path);
                }
            }

            ReadFolder(MelonEnvironment.ModsDirectory, false, loaded, rows, token);
            ReadFolder(MelonEnvironment.PluginsDirectory, false, loaded, rows, token);
            var packages = Path.Combine(MelonEnvironment.UserDataDirectory, "TldModManager", "PackageInventory");
            if (Directory.Exists(packages))
                foreach (string receipt in Directory.EnumerateFiles(packages, "*.json"))
                {
                    token.ThrowIfCancellationRequested();
                    string folder = Path.Combine(MelonEnvironment.ModsDirectory, Path.GetFileNameWithoutExtension(receipt));
                    if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0)
                        ReadFolder(folder, false, loaded, rows, token);
                    string disabledPackage = Path.Combine(MelonEnvironment.UserDataDirectory, "TldModManager",
                        "Disabled", "Mods", Path.GetFileNameWithoutExtension(receipt));
                    if (Directory.Exists(disabledPackage) && (File.GetAttributes(disabledPackage) & FileAttributes.ReparsePoint) == 0)
                        ReadFolder(disabledPackage, true, loaded, rows, token);
                }
            var disabled = Path.Combine(MelonEnvironment.UserDataDirectory, "TldModManager", "Disabled");
            ReadFolder(Path.Combine(disabled, "Mods"), true, loaded, rows, token);
            ReadFolder(Path.Combine(disabled, "Plugins"), true, loaded, rows, token);
            var owners = IndexComponentOwners(rows, token);
            string disabledMods = Path.Combine(disabled, "Mods");
            ReadStandaloneComponents(MelonEnvironment.ModsDirectory, false, rows, token, owners, disabledMods);
            ReadStandaloneComponents(disabledMods, true, rows, token, owners, MelonEnvironment.ModsDirectory);
            rows.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            return rows;
        }

        private static void ReadStandaloneComponents(string folder, bool disabled, List<ModRow> rows, CancellationToken token,
            Dictionary<string, List<(ModRow Row, string Digest)>> owners, string otherFolder)
        {
            if (!Directory.Exists(folder) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
            foreach (string path in Directory.EnumerateFiles(folder, "*.modcomponent"))
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileNameWithoutExtension(path);
                try
                {
                    owners.TryGetValue(Path.GetFileName(path), out var candidates);
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                        !DllPackage.IsModComponentContainer(path))
                    {
                        FlagUnverified(candidates);
                        continue;
                    }
                    if (candidates != null)
                    {
                        string digest = DllPackage.DiscoveryDigest(path);
                        var matches = candidates.FindAll(candidate => candidate.Digest == digest ||
                            (candidate.Digest == null && MatchesEmbeddedComponent(candidate.Row.Path, Path.GetFileName(path), digest, token)));
                        if (matches.Count == 1 && !File.Exists(Path.Combine(otherFolder, Path.GetFileName(path))))
                        {
                            var owner = matches[0].Row;
                            if (matches[0].Digest == null) owner.GeneratedComponents.Add((path, digest));
                            owner.ComponentActivationMismatch |= disabled != (owner.State == ModState.Disabled);
                            continue;
                        }
                        FlagUnverified(candidates);
                    }
                    var row = new ModRow(name, null, Path.GetFileName(path),
                        disabled ? ModState.Disabled : ModState.Enabled, path) { ContentOnly = true };
                    var layout = DllPackage.ReadInstalledFlat(row);
                    if (layout?.Content is DllPackage.ContentMetadata content)
                    {
                        row = new ModRow(content.Name, layout.Version, row.File, row.State, path)
                        {
                            ContentOnly = true, Content = content, ManagedFlatPackage = true,
                            ComponentActivationMismatch = File.Exists(Path.Combine(otherFolder, row.File)),
                            FileStamp = DllPackage.ReadFileStamp(path)
                        };
                    }
                    rows.Add(row);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    owners.TryGetValue(Path.GetFileName(path), out var candidates);
                    FlagUnverified(candidates);
                }
            }

            static void FlagUnverified(List<(ModRow Row, string Digest)> candidates)
            {
                if (candidates == null) return;
                foreach (var candidate in candidates)
                    if (candidate.Digest == null) candidate.Row.HasUnverifiedGeneratedComponents = true;
            }
        }

        private static Dictionary<string, List<(ModRow Row, string Digest)>> IndexComponentOwners(List<ModRow> rows, CancellationToken token)
        {
            var owners = new Dictionary<string, List<(ModRow, string)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                row.ManagedPlugin = DllPackage.HasManagedPluginOwnership(row);
                row.ManagedFlatPackage = !row.ContentOnly && DllPackage.HasFlatOwnership(row);
                if (row.Path == null || row.RepositoryIdentity == null || IsPluginPath(row.Path)) continue;
                try
                {
                    if (row.ManagedFlatPackage)
                    {
                        var layout = DllPackage.ReadInstalledFlat(row);
                        row.ManagedSplitRelease = DllPackage.NeedsSplitContentLoader(layout);
                        if (layout?.Main != row.File || layout.Files.Find(item => item.Relative == row.File).Hash != DllPackage.DiscoveryDigest(row.Path))
                            continue;
                        foreach (var item in layout.Files)
                            if (item.Relative.EndsWith(".modcomponent", StringComparison.OrdinalIgnoreCase))
                                Add(item.Relative, item.Hash, row);
                    }
                    else if (row.EmbeddedComponents != null)
                    {
                        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (string resource in row.EmbeddedComponents)
                        {
                            names.Add(resource);
                            int extension = resource.LastIndexOf('.');
                            for (int separator = resource.IndexOf('.'); separator >= 0 && separator < extension;
                                separator = resource.IndexOf('.', separator + 1))
                                names.Add(resource[(separator + 1)..]);
                        }
                        foreach (string name in names) Add(name, null, row);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
                {
                    // Keep component rows visible when the evidence cannot be read.
                }
            }
            return owners;

            void Add(string name, string digest, ModRow row)
            {
                if (!owners.TryGetValue(name, out var list)) owners[name] = list = new();
                list.Add((row, digest));
            }
        }

        private static bool IsEmbeddedComponentName(string resource, string file) =>
            string.Equals(resource, file, StringComparison.OrdinalIgnoreCase) ||
            resource.EndsWith("." + file, StringComparison.OrdinalIgnoreCase);

        internal static bool MatchesEmbeddedComponent(string path, string name, string digest, CancellationToken token)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
                using var assembly = DllPackage.ReadPackageAssembly(path);
                foreach (var resource in assembly.MainModule.Resources)
                    if (resource is EmbeddedResource embedded && IsEmbeddedComponentName(resource.Name, name))
                    {
                        using var stream = embedded.GetResourceStream();
                        using var sha = System.Security.Cryptography.SHA256.Create();
                        var buffer = new byte[64 * 1024];
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer, 0, read, null, 0);
                        }
                        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                        if (Convert.ToHexString(sha.Hash) == digest) return true;
                    }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or ArgumentException)
            {
                // No association without a verifiable resource.
            }
            return false;
        }

        private static void ReadFolder(string folder, bool disabled, HashSet<string> loaded, List<ModRow> rows,
            CancellationToken token)
        {
            if (!Directory.Exists(folder)) return;
            foreach (string path in Directory.EnumerateFiles(folder, "*.dll"))
            {
                token.ThrowIfCancellationRequested();
                if (loaded.Contains(Path.GetFullPath(path))) continue;
                try
                {
                    var stamp = DllPackage.ReadFileStamp(path);
                    var state = disabled ? ModState.Disabled : ModState.FailedToLoad;
                    var inspection = ReadMetadata(path, stamp);
                    foreach (var identity in inspection.Identities)
                    {
                        var row = DiskRow(path, state, stamp, identity, inspection.Dependencies);
                        row.EmbeddedComponents = inspection.Components;
                        rows.Add(row);
                    }
                }
                catch (BadImageFormatException)
                {
                    // Native libraries are outside MelonLoader's managed mod list.
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or AssemblyResolutionException or InvalidOperationException or ArgumentException)
                {
                    // A file that cannot be inspected does not identify a mod.
                }
            }
        }

        private static ModRow DiskRow(string path, ModState state, DllPackage.FileStamp? stamp, DiskIdentity identity, DependencyMetadata dependencies) =>
            new(identity.Name, identity.Version, Path.GetFileName(path), state, path)
                { FileStamp = stamp, LoadedModule = identity.Module, Dependencies = dependencies, RepositoryIdentity = identity.Publisher };

        internal static DependencyMetadata ReadDependencyMetadata(string path) =>
            ReadMetadata(path, DllPackage.ReadFileStamp(path)).Dependencies;

        private static DiskInspection ReadMetadata(string path, DllPackage.FileStamp? stamp)
        {
            if (stamp.HasValue)
                lock (MetadataLock)
                    if (DiskMetadata.TryGetValue(path, out var cached) && cached.Stamp == stamp)
                        return cached.Inspection;

            using var assembly = DllPackage.ReadPackageAssembly(path);
            var result = new List<DiskIdentity>();
            foreach (var attribute in assembly.CustomAttributes)
            {
                if (attribute.AttributeType.FullName != typeof(MelonInfoAttribute).FullName ||
                    attribute.ConstructorArguments.Count < 3) continue;
                string name = attribute.ConstructorArguments[1].Value as string ?? Path.GetFileNameWithoutExtension(path);
                string version = attribute.ConstructorArguments[2].Value as string ?? "Unknown";
                string author = attribute.ConstructorArguments.Count > 3 ? attribute.ConstructorArguments[3].Value as string : null;
                result.Add(new DiskIdentity(name, version, assembly.MainModule.Mvid, new RepositoryIdentity(assembly.Name.Name, author)));
            }
            if (result.Count > 1)
                for (int i = 0; i < result.Count; i++) result[i] = result[i] with { Publisher = null };
            DependencyMetadata dependencies = null;
            try { dependencies = DllPackage.ReadDependencyMetadata(assembly); }
            catch (Exception error) when (error is IOException or ArgumentException or AssemblyResolutionException or InvalidOperationException)
            {
                // Keep the mod visible even when optional or required dependency attributes are unreadable.
            }
            var components = new List<string>();
            if (result.Count == 1)
                foreach (var resource in assembly.MainModule.Resources)
                    if (resource is EmbeddedResource && resource.Name.EndsWith(".modcomponent", StringComparison.OrdinalIgnoreCase) &&
                        resource.Name.IndexOfAny(new[] { '/', '\\' }) < 0)
                        components.Add(resource.Name);
            var inspection = new DiskInspection(result.ToArray(), dependencies, components.ToArray());
            if (stamp.HasValue)
                lock (MetadataLock)
                {
                    if (DiskMetadata.Count >= 2048 && !DiskMetadata.ContainsKey(path)) DiskMetadata.Clear();
                    DiskMetadata[path] = (stamp.Value, inspection);
                }
            return inspection;
        }
    }
}
