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
        internal Guid? LoadedModule;
        internal Inventory.DependencyMetadata Dependencies;
        internal Inventory.RepositoryIdentity RepositoryIdentity;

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
        private readonly record struct DiskInspection(DiskIdentity[] Identities, DependencyMetadata Dependencies);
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
                    { LoadedModule = melon.MelonAssembly.Assembly?.ManifestModule.ModuleVersionId });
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
                        var disk = inspection.Identities;
                        var replacement = Array.Find(disk, candidate => candidate.Name == row.Name);
                        row.RepositoryIdentity = replacement.Publisher;
                        if (replacement.Name != null && (replacement.Version != row.Version || replacement.Module != row.LoadedModule))
                        {
                            rows[i] = DiskRow(row.Path, ModState.Enabled, stamp, replacement, inspection.Dependencies);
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
            rows.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            return rows;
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
                        rows.Add(DiskRow(path, state, stamp, identity, inspection.Dependencies));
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

            using var assembly = AssemblyDefinition.ReadAssembly(path);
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
            var inspection = new DiskInspection(result.ToArray(), dependencies);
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
