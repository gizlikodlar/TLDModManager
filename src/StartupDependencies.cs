using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Mono.Cecil;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal const string DependencyVersionMismatch = "Dependency Version Mismatch";
        internal readonly record struct DependencyNotice(string Key, string Name, string Version, string State, string Consumer,
            string InstalledVersion = null);

        internal static bool TryDependencyVersionMismatch(ModRow consumer, ModRow dependency, out string detail)
        {
            detail = null;
            var target = dependency.Dependencies;
            if (target == null || consumer.Dependencies == null ||
                !consumer.Dependencies.Required.TryGetValue(target.Name, out var referenced) ||
                AssemblyEnvironment.MeetsAssemblyReferenceVersion(target.Version, referenced)) return false;
            detail = $"Assembly reference: {referenced} | Installed: {target.Version?.ToString() ?? "Unknown"}";
            return true;
        }

        internal static Inventory.DependencyMetadata ReadDependencyMetadata(AssemblyDefinition assembly)
        {
            var optional = StringAttributes(assembly, "MelonOptionalDependenciesAttribute");
            var declared = StringAttributes(assembly, "MelonAdditionalDependenciesAttribute");
            declared.ExceptWith(optional);
            var required = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in declared) required[name] = null;
            foreach (var reference in assembly.MainModule.AssemblyReferences)
                if (!optional.Contains(reference.Name)) required[reference.Name] = reference.Version;
            return new Inventory.DependencyMetadata(assembly.Name.Name, assembly.Name.Version, required, optional);
        }

        internal static List<DependencyNotice> InspectActiveDependencies(List<ModRow> inventory,
            List<ReleaseChecks.Entry> catalog, CancellationToken token)
        {
            var notices = new List<DependencyNotice>();
            var identities = new Dictionary<string, List<(ModRow Row, Version Version)>>(StringComparer.OrdinalIgnoreCase);
            var consumers = new Dictionary<ModRow, Dictionary<string, Version>>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unreadable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lookup = new ReleaseChecks.CatalogPluginIndex(catalog);
            foreach (var row in inventory)
            {
                token.ThrowIfCancellationRequested();
                if (row.Path == null || !visited.Add(row.Path)) continue;
                try
                {
                    var metadata = row.Dependencies ?? Inventory.ReadDependencyMetadata(row.Path);
                    if (metadata == null)
                    {
                        unreadable.Add(Path.GetFileNameWithoutExtension(row.File));
                        continue;
                    }
                    var name = metadata.Name;
                    if (!identities.TryGetValue(name, out var matches)) identities[name] = matches = new();
                    matches.Add((row, metadata.Version));
                    if (row.State != ModState.Enabled) continue;
                    var requirements = metadata.Required;
                    var supplemental = lookup.For(row);
                    if (supplemental != null)
                    {
                        requirements = new Dictionary<string, Version>(requirements, StringComparer.OrdinalIgnoreCase);
                        foreach (var dependency in supplemental)
                            if (!metadata.Optional.Contains(dependency)) requirements.TryAdd(dependency, null);
                    }
                    consumers.Add(row, requirements);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or
                    AssemblyResolutionException or InvalidOperationException or ArgumentException)
                {
                    unreadable.Add(Path.GetFileNameWithoutExtension(row.File));
                }
            }
            var runtime = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var runtimeFiles = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            string mods = Path.TrimEndingDirectorySeparator(MelonLoader.Utils.MelonEnvironment.ModsDirectory) + Path.DirectorySeparatorChar;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (!assembly.IsDynamic && assembly.Location is { Length: > 0 } &&
                    !assembly.Location.StartsWith(mods, StringComparison.OrdinalIgnoreCase) && !Inventory.IsPluginPath(assembly.Location))
                    runtime.Add(assembly.GetName().Name);
            foreach (var consumer in consumers)
            {
                token.ThrowIfCancellationRequested();
                foreach (var required in consumer.Value)
                {
                    string state;
                    string installedVersion = null;
                    if (identities.TryGetValue(required.Key, out var matches))
                    {
                        if (matches.Count != 1) continue;
                        var installed = matches[0];
                        installedVersion = installed.Version?.ToString();
                        if (installed.Row.State == ModState.Disabled) state = "Disabled";
                        else if (installed.Row.State == ModState.FailedToLoad) state = "Failed to Load";
                        else if (!AssemblyEnvironment.MeetsAssemblyReferenceVersion(installed.Version, required.Value))
                            state = DependencyVersionMismatch;
                        else continue;
                    }
                    else
                    {
                        if (unreadable.Contains(required.Key) || runtime.Contains(required.Key)) continue;
                        if (!runtimeFiles.TryGetValue(required.Key, out bool present))
                            runtimeFiles[required.Key] = present = HasRuntimeAssembly(required.Key);
                        if (present) continue;
                        state = "Missing";
                    }
                    notices.Add(new DependencyNotice(required.Key.ToUpperInvariant() + "|" + state, required.Key,
                        required.Value?.ToString(), state, consumer.Key.Name, installedVersion));
                }
            }
            return notices;
        }
    }
}
