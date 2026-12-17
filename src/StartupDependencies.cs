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
        internal const string MissingDependency = "Missing";
        internal readonly record struct DependencyNotice(string Key, string Name, string Version, string State, string Consumer,
            string InstalledVersion = null)
        {
            internal string ConsumerPath { get; init; } = null;
        }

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
            {
                if (optional.Contains(reference.Name)) continue;
                if (EmbeddedDependencies.Satisfies(assembly, reference)) required.Remove(reference.Name);
                else required[reference.Name] = reference.Version;
            }
            return new Inventory.DependencyMetadata(assembly.Name.Name, assembly.Name.Version, required, optional);
        }

        internal static List<DependencyNotice> InspectActiveDependencies(List<ModRow> inventory,
            List<ReleaseChecks.Entry> catalog, CancellationToken token)
        {
            var notices = new List<DependencyNotice>();
            _ = BuildDependencyGraph(inventory, catalog, observe: (consumer, required, provider, state) =>
            {
                if (consumer.State != ModState.Enabled || consumer.PackageIntegrity is { } integrity &&
                    System.Linq.Enumerable.Any(integrity.Damage, item => item.Member.Role == "EntryPoint" && item.Original.Length == 0))
                    return;

                string installedVersion = null;
                if (provider != null)
                {
                    var version = required.ContentMember ? null :
                        (provider.Dependencies ?? Inventory.ReadDependencyMetadata(provider.Path))?.Version;
                    installedVersion = version?.ToString();
                    state = provider.State switch
                    {
                        ModState.Disabled => "Disabled",
                        ModState.FailedToLoad => "Failed to Load",
                        _ when !AssemblyEnvironment.MeetsAssemblyReferenceVersion(version, required.AssemblyVersion) => DependencyVersionMismatch,
                        _ => null
                    };
                }
                if (state == null) return;
                notices.Add(new DependencyNotice(required.Name.ToUpperInvariant() + "|" + state, required.Name,
                    required.AssemblyVersion?.ToString(), state, consumer.Name, installedVersion) { ConsumerPath = consumer.Path });
            }, token: token);
            return notices;
        }
    }
}
