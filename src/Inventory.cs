using System;
using System.Collections.Generic;
using System.IO;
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
        internal static List<ModRow> Read()
        {
            var rows = new List<ModRow>();
            var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var melon in MelonBase.RegisteredMelons)
            {
                var path = melon.MelonAssembly.Location;
                if (!string.IsNullOrEmpty(path))
                {
                    path = Path.GetFullPath(path, MelonEnvironment.GameRootDirectory);
                    loaded.Add(path);
                }
                rows.Add(new ModRow(melon.Info.Name, melon.Info.Version, Path.GetFileName(path), ModState.Enabled, path));
            }

            ReadFolder(MelonEnvironment.ModsDirectory, false, loaded, rows);
            ReadFolder(MelonEnvironment.PluginsDirectory, false, loaded, rows);
            var packages = Path.Combine(MelonEnvironment.UserDataDirectory, "TldModManager", "PackageInventory");
            if (Directory.Exists(packages))
                foreach (string receipt in Directory.EnumerateFiles(packages, "*.json"))
                {
                    string folder = Path.Combine(MelonEnvironment.ModsDirectory, Path.GetFileNameWithoutExtension(receipt));
                    if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0)
                        ReadFolder(folder, false, loaded, rows);
                    string disabledPackage = Path.Combine(MelonEnvironment.UserDataDirectory, "TldModManager",
                        "Disabled", "Mods", Path.GetFileNameWithoutExtension(receipt));
                    if (Directory.Exists(disabledPackage) && (File.GetAttributes(disabledPackage) & FileAttributes.ReparsePoint) == 0)
                        ReadFolder(disabledPackage, true, loaded, rows);
                }
            var disabled = Path.Combine(MelonEnvironment.UserDataDirectory, "TldModManager", "Disabled");
            ReadFolder(Path.Combine(disabled, "Mods"), true, loaded, rows);
            ReadFolder(Path.Combine(disabled, "Plugins"), true, loaded, rows);
            rows.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            return rows;
        }

        private static void ReadFolder(string folder, bool disabled, HashSet<string> loaded, List<ModRow> rows)
        {
            if (!Directory.Exists(folder)) return;
            foreach (string path in Directory.EnumerateFiles(folder, "*.dll"))
            {
                if (loaded.Contains(Path.GetFullPath(path))) continue;
                try
                {
                    using var assembly = AssemblyDefinition.ReadAssembly(path);
                    foreach (var attribute in assembly.CustomAttributes)
                    {
                        if (attribute.AttributeType.FullName != typeof(MelonInfoAttribute).FullName ||
                            attribute.ConstructorArguments.Count < 3) continue;
                        string name = attribute.ConstructorArguments[1].Value as string ?? Path.GetFileNameWithoutExtension(path);
                        string version = attribute.ConstructorArguments[2].Value as string ?? "Unknown";
                        rows.Add(new ModRow(name, version, Path.GetFileName(path),
                            disabled ? ModState.Disabled : ModState.FailedToLoad, path));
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
    }
}
