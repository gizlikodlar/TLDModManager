using System;
using System.Collections.Generic;
using System.IO;
using MelonLoader.Utils;
using Mono.Cecil;

namespace TldModManager
{
    internal static class RuntimeAssemblyReview
    {
        internal static string Check(AssemblyDefinition consumer, AssemblyNameReference reference)
        {
            if (reference.Name.Equals("MelonLoader", StringComparison.OrdinalIgnoreCase) ||
                reference.Name != Path.GetFileName(reference.Name))
                return null;

            string path = Path.Combine(MelonEnvironment.GameRootDirectory, "MelonLoader", "net6", reference.Name + ".dll");
            if (!File.Exists(path)) return null;

            using var target = AssemblyDefinition.ReadAssembly(path);
            var actual = target.Name;
            if (!string.Equals(actual.Name, reference.Name, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(actual.Culture ?? "", reference.Culture ?? "", StringComparison.OrdinalIgnoreCase) ||
                !Convert.ToHexString(actual.PublicKeyToken ?? Array.Empty<byte>()).Equals(
                    Convert.ToHexString(reference.PublicKeyToken ?? Array.Empty<byte>()), StringComparison.Ordinal) ||
                actual.Version == reference.Version)
                return null;

            foreach (var loaded in AppDomain.CurrentDomain.GetAssemblies())
                if (!loaded.IsDynamic && string.Equals(loaded.GetName().Name, reference.Name, StringComparison.OrdinalIgnoreCase) &&
                    loaded.ManifestModule.ModuleVersionId != target.MainModule.Mvid)
                    return null;

            using var resolver = new BundledAssemblyResolver(target);
            var metadata = new MetadataResolver(resolver);
            bool checkedApi = false;
            try
            {
                foreach (var type in consumer.MainModule.GetTypeReferences())
                {
                    if (!FromAssembly(type, reference)) continue;
                    var resolved = metadata.Resolve(type);
                    if (resolved == null || !IsPublic(resolved)) return null;
                    checkedApi = true;
                }
                foreach (var member in consumer.MainModule.GetMemberReferences())
                {
                    if (!FromAssembly(member.DeclaringType, reference)) continue;
                    bool available = member switch
                    {
                        MethodReference method => metadata.Resolve(method)?.IsPublic == true,
                        FieldReference field => metadata.Resolve(field)?.IsPublic == true,
                        _ => false
                    };
                    if (!available) return null;
                    checkedApi = true;
                }
            }
            catch (AssemblyResolutionException) { return null; }

            return checkedApi
                ? $"{reference.Name}: DLL references {reference.Version}. Installed: {actual.Version}. Referenced APIs were found, but runtime compatibility is not guaranteed."
                : null;
        }

        private static bool FromAssembly(TypeReference type, AssemblyNameReference assembly) =>
            type.GetElementType().Scope is AssemblyNameReference scope &&
            string.Equals(scope.FullName, assembly.FullName, StringComparison.OrdinalIgnoreCase);

        private static bool IsPublic(TypeDefinition type) =>
            type.IsNested ? type.IsNestedPublic && IsPublic(type.DeclaringType) : type.IsPublic;

        // Only resolve against the installed bundle member. Unverified forwarding or
        // inherited members in other assemblies cannot qualify for an override.
        private sealed class BundledAssemblyResolver : IAssemblyResolver
        {
            private readonly AssemblyDefinition assembly;

            internal BundledAssemblyResolver(AssemblyDefinition assembly) => this.assembly = assembly;

            public AssemblyDefinition Resolve(AssemblyNameReference name) =>
                string.Equals(name.Name, assembly.Name.Name, StringComparison.OrdinalIgnoreCase)
                    ? assembly : throw new AssemblyResolutionException(name);

            public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters) => Resolve(name);

            public void Dispose() { }
        }
    }
}
