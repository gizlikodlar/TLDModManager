using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using MelonLoader.Utils;
using Mono.Cecil;

namespace TldModManager
{
    internal sealed class AssemblyEnvironment
    {
        private readonly Dictionary<string, List<AssemblyName>> available = new(StringComparer.OrdinalIgnoreCase);
        private readonly string[] runtimeDirectories;

        internal AssemblyEnvironment(List<ModRow> inventory)
        {
            string game = MelonEnvironment.GameRootDirectory;
            runtimeDirectories = new[] { RuntimeEnvironment.GetRuntimeDirectory(),
                Path.Combine(game, "MelonLoader", "net6"), Path.Combine(game, "MelonLoader", "Il2CppAssemblies") };
            var managedMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in inventory)
            {
                if (row.Path == null || row.ContentOnly) continue;
                var name = AssemblyName.GetAssemblyName(row.Path);
                managedMods.Add(name.Name);
                if (row.State == ModState.Enabled) Add(name);
            }
            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (loaded.IsDynamic) continue;
                var name = loaded.GetName();
                if (managedMods.Contains(name.Name)) continue;
                string location = loaded.Location;
                if (!string.IsNullOrEmpty(location) &&
                    (Under(location, MelonEnvironment.ModsDirectory) || Under(location, MelonEnvironment.PluginsDirectory))) continue;
                Add(name);
            }
        }

        private static bool Under(string path, string directory) =>
            path.StartsWith(directory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        private void Add(AssemblyName name)
        {
            if (!available.TryGetValue(name.Name, out var candidates)) available[name.Name] = candidates = new List<AssemblyName>();
            candidates.Add(name);
        }

        internal bool Satisfies(AssemblyNameReference reference, out string found)
        {
            found = null;
            if (!available.TryGetValue(reference.Name, out var candidates) && reference.Name == Path.GetFileName(reference.Name))
            {
                foreach (string directory in runtimeDirectories)
                {
                    string path = Path.Combine(directory, reference.Name + ".dll");
                    if (File.Exists(path)) Add(AssemblyName.GetAssemblyName(path));
                }
                available.TryGetValue(reference.Name, out candidates);
            }
            if (candidates == null) return false;
            var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in candidates)
            {
                if (MeetsAssemblyReferenceVersion(candidate.Version, reference.Version) &&
                    string.Equals(candidate.CultureName ?? "", reference.Culture ?? "", StringComparison.OrdinalIgnoreCase) &&
                    Convert.ToHexString(candidate.GetPublicKeyToken() ?? Array.Empty<byte>()) ==
                    Convert.ToHexString(reference.PublicKeyToken ?? Array.Empty<byte>())) return true;
                identities.Add(candidate.FullName);
            }
            found = string.Join(" / ", identities);
            return false;
        }

        internal static bool MeetsAssemblyReferenceVersion(Version installed, Version referenced) =>
            referenced == null || installed != null && installed >= referenced;
    }
}
