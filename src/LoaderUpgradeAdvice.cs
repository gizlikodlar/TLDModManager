using System;
using System.IO;
using MelonLoader.Utils;

namespace TldModManager
{
    internal static class LoaderUpgradeAdvice
    {
        // Assembly metadata read from the SHA-256 verified official Windows x64 v0.7.3 archive.
        private static readonly Version VerifiedLoader = new(0, 7, 3, 0);

        internal static string For(DllPackage.AssemblyRequirementFailure failure)
        {
            if (failure == null) return null;
            var required = failure.RequiredIdentity;
            bool direct = string.Equals(required.Name, "MelonLoader", StringComparison.OrdinalIgnoreCase);
            bool verifiedPlatform = OperatingSystem.IsWindows() && Environment.Is64BitProcess;
            Version bundled = verifiedPlatform ? required.Name switch
            {
                "MelonLoader" => VerifiedLoader,
                "0Harmony" => new Version(2, 10, 2, 0),
                "Il2CppInterop.Runtime" => new Version(1, 5, 1, 0),
                _ => null
            } : null;

            string component = required.Name;
            if (component != Path.GetFileName(component)) return null;
            string loader = Path.Combine(MelonEnvironment.GameRootDirectory, "MelonLoader");
            bool loaderComponent = direct || bundled != null ||
                File.Exists(Path.Combine(loader, "net6", component + ".dll")) ||
                File.Exists(Path.Combine(loader, "Il2CppAssemblies", component + ".dll"));
            if (!loaderComponent) return null;

            var current = ReleaseChecks.Parse(ReleaseChecks.LoaderVersion);
            if (bundled != null && string.IsNullOrEmpty(required.Culture) &&
                (required.PublicKeyToken?.Length ?? 0) == 0 && current != null && current < VerifiedLoader)
            {
                if (AssemblyEnvironment.MeetsAssemblyReferenceVersion(bundled, required.Version))
                    return direct ? "Update to MelonLoader 0.7.3 to meet this assembly requirement." :
                        $"Update to MelonLoader 0.7.3, which includes {component} {bundled}.";
                if (!direct)
                    return $"MelonLoader 0.7.3 includes {component} {bundled}. Use a MelonLoader release with a compatible component or a mod build for your loader.";
            }
            return direct ? "Use a compatible MelonLoader release or a mod build for your installed loader." :
                $"Use a MelonLoader release with a compatible {component} assembly or a mod build for your installed loader.";
        }
    }
}
