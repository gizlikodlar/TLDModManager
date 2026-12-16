using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Mono.Cecil;

namespace TldModManager
{
    internal static class EmbeddedDependencies
    {
        private const string Prefix = "Manager.Dependency.";
        private static readonly Assembly Owner = typeof(EmbeddedDependencies).Assembly;
        private static readonly Dictionary<string, Lazy<Assembly>> Libraries = FindLibraries();

        private static Dictionary<string, Lazy<Assembly>> FindLibraries()
        {
            var libraries = new Dictionary<string, Lazy<Assembly>>(StringComparer.Ordinal);
            foreach (var reference in Owner.GetReferencedAssemblies())
            {
                string prefix = Prefix + reference.Name + ".";
                foreach (string resource in Owner.GetManifestResourceNames())
                {
                    if (!resource.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    string digest = resource[prefix.Length..];
                    if (digest.Length != 64 || !Array.TrueForAll(digest.ToCharArray(), Uri.IsHexDigit)) continue;
                    libraries.Add(reference.Name, new Lazy<Assembly>(() => LoadVerified(resource, digest, reference)));
                }
            }
            return libraries;
        }

        private static Assembly LoadVerified(string resource, string digest, AssemblyName reference)
        {
            using var stream = Owner.GetManifestResourceStream(resource) ??
                throw new IOException("The embedded assembly resource is missing.");
            using var sha256 = SHA256.Create();
            if (!string.Equals(Convert.ToHexString(sha256.ComputeHash(stream)), digest, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The embedded assembly SHA-256 does not match: " + reference.Name);
            stream.Position = 0;
            using var definition = AssemblyDefinition.ReadAssembly(stream);
            if (definition.Name.FullName != reference.FullName)
                throw new BadImageFormatException("The embedded assembly identity does not match: " + reference.Name);
            stream.Position = 0;
            var context = AssemblyLoadContext.GetLoadContext(Owner) ??
                throw new InvalidOperationException("The manager assembly load context is unavailable.");
            var loaded = context.LoadFromStream(stream);
            if (loaded.ManifestModule.ModuleVersionId != definition.MainModule.Mvid)
                throw new BadImageFormatException("The loaded assembly does not match the embedded assembly: " + reference.Name);
            return loaded;
        }

        internal static Assembly Load(string name) => Libraries.TryGetValue(name, out var factory) ? factory.Value :
            throw new FileNotFoundException("The embedded assembly is not registered: " + name);

        internal static bool Satisfies(AssemblyDefinition consumer, AssemblyNameReference reference)
        {
            if (consumer.MainModule.Mvid != Owner.ManifestModule.ModuleVersionId ||
                !Libraries.TryGetValue(reference.Name, out var factory)) return false;
            try { return factory.Value.FullName == reference.FullName; }
            catch (Exception error) when (error is IOException or BadImageFormatException or
                InvalidOperationException or NotSupportedException or CryptographicException)
            {
                // An unverifiable resource remains a missing dependency. Loading it explicitly reports the original error.
                return false;
            }
        }
    }
}
