using System;
using System.Collections.Generic;
using System.IO;
using MelonLoader.Utils;
using Mono.Cecil;
using Mono.Cecil.Cil;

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
            return CheckInstalledApi(consumer, reference, path);
        }

        internal static bool TryCheckLoaderRevision(AssemblyDefinition consumer, AssemblyNameReference reference,
            out bool compatible, out Version installedVersion)
        {
            compatible = false;
            installedVersion = null;
            if (!string.Equals(reference.Name, "MelonLoader", StringComparison.OrdinalIgnoreCase)) return false;
            var loader = typeof(MelonLoader.MelonMod).Assembly;
            installedVersion = loader.GetName().Version;
            if (!CatalogCompatibility.SameLoaderRelease(installedVersion, reference.Version) ||
                Math.Max(installedVersion.Revision, 0) == Math.Max(reference.Version.Revision, 0)) return false;
            compatible = CheckInstalledApi(consumer, reference, loader.Location) != null;
            return true;
        }

        private static string CheckInstalledApi(AssemblyDefinition consumer, AssemblyNameReference reference, string path)
        {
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
                        MethodReference method => metadata.Resolve(method) is MethodDefinition resolved &&
                            (resolved.IsPublic || (string.Equals(reference.Name, "MelonLoader", StringComparison.OrdinalIgnoreCase) &&
                                CallsProtectedBaseConstructor(consumer, method, resolved, reference))),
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

        private static bool CallsProtectedBaseConstructor(AssemblyDefinition consumer, MethodReference reference,
            MethodDefinition target, AssemblyNameReference loader)
        {
            if (!target.IsConstructor || target.IsStatic || !(target.IsFamily || target.IsFamilyOrAssembly)) return false;
            bool used = false;
            var types = new Queue<TypeDefinition>(consumer.MainModule.Types);
            while (types.TryDequeue(out var type))
            {
                foreach (var nested in type.NestedTypes) types.Enqueue(nested);
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    foreach (var instruction in method.Body.Instructions)
                    {
                        if (instruction.Operand is not MethodReference called || called.FullName != reference.FullName ||
                            !FromAssembly(called.DeclaringType, loader)) continue;
                        if (instruction.OpCode.Code != Code.Call || !method.IsConstructor || method.IsStatic ||
                            type.BaseType?.FullName != reference.DeclaringType.FullName || !FromAssembly(type.BaseType, loader))
                            return false;
                        used = true;
                    }
                }
            }
            return used;
        }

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
