using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private static ReleaseChecks.Entry ResolveDependencyUpdate(List<ReleaseChecks.Entry> catalog, ModRow installed, string assembly)
        {
            var source = ReleaseChecks.Options(installed);
            ReleaseChecks.Entry selected = default;
            foreach (var entry in catalog)
            {
                if (entry.UnifiedId == null || entry.Custom || !SameName(entry.InspectedAssetAssembly, assembly) ||
                    source.Repository != null && !SameName(source.Repository, entry.Repository) ||
                    entry.Experimental || ModVersion.Parse(entry.Version) is not ModVersion version)
                    continue;
                if (selected.UnifiedId != null && selected.UnifiedId != entry.UnifiedId)
                    throw new IOException("Multiple verified catalog identities publish this dependency assembly.");
                if (selected.UnifiedId == null || version > ModVersion.Parse(selected.Version))
                    selected = entry;
                else if (version == ModVersion.Parse(selected.Version) &&
                    (!SameName(entry.File, selected.File) || entry.Tag != selected.Tag ||
                        !SameName(entry.InspectedAssetHash, selected.InspectedAssetHash)))
                    throw new IOException("The catalog lists conflicting packages for the same dependency release.");
            }
            return selected;
        }

        private static string DependencyUpdateBlocker(ModRow installed, ReleaseChecks.Entry candidate, Version required)
        {
            if (candidate.InspectedAssemblyVersion is Version published && published < required)
                return "The newest verified assembly is too old.";
            if (!ReleaseChecks.HasUnifiedPackagePlan(candidate))
                return "The catalog has no eligible update with a verified release checksum.";
            var source = ReleaseChecks.Options(installed);
            if (ReleaseChecks.IsDisconnected(installed) || source.Repository != null && !SameName(source.Repository, candidate.Repository))
                return "The installed dependency is disconnected or linked to a different repository.";
            if (candidate.Experimental)
                return "The candidate is experimental. Review the dependency update separately.";
            if (ModVersion.Parse(candidate.Version) is not ModVersion publishedVersion ||
                ModVersion.Parse(installed.Version) is not ModVersion installedVersion ||
                publishedVersion.CompareTo(installedVersion) <= 0)
                return "The catalog does not provide a newer release on the selected channel.";
            if (installed.HasGeneratedComponents || installed.HasUnverifiedGeneratedComponents || installed.ContentOnly)
                return "This package needs a separate package-wide update.";
            if (installed.ManagedFlatPackage && installed.State != ModState.Enabled)
                return "Enable the multi-file dependency before updating it.";
            var loader = ReleaseChecks.Parse(ReleaseChecks.LoaderVersion);
            if (candidate.UnsupportedLoaderRequirement ||
                candidate.LoaderRequirements != null && Array.Exists(candidate.LoaderRequirements, requirement =>
                    !requirement.IsSatisfiedBy(LoaderVersionRequirement.Installed)))
                return "The verified release declares a MelonLoader requirement this installation does not meet.";
            if (Version.TryParse(candidate.LoaderReference, out var reference) && loader != null &&
                !CatalogCompatibility.SameLoaderRelease(loader, reference) && loader < reference)
                return $"The verified release references MelonLoader assembly {reference}. Installed loader: {loader}.";
            return null;
        }

        private static IOException DependencyUpdateUnavailable(string name, Version required, ModRow installed,
            ReleaseChecks.Entry candidate, string reason, Version inspected = null, Exception cause = null)
        {
            var current = installed?.Path == null ? null : (installed.Dependencies ?? Inventory.ReadDependencyMetadata(installed.Path))?.Version;
            var newest = inspected ?? candidate.InspectedAssemblyVersion;
            if (newest == null && installed?.Path != null && candidate.InspectedAssetHash != null &&
                SameName(candidate.InspectedAssetHash, DllPackage.Digest(installed.Path)))
                newest = current;
            string release = candidate.Version == null ? "" : $" (release v{candidate.Version})";
            var error = new IOException($"{name} requires assembly {required}. Installed assembly: " +
                $"{current?.ToString() ?? "not verified"}. Latest verified assembly: {newest?.ToString() ?? "not available"}{release}. {reason}", cause);
            error.Data["Dependencies"] = false;
            return error;
        }

        private static void ValidateDependencyReplacement(InstallDraft item, List<ModRow> projected)
        {
            if (item.ReplacedDependency is not ModRow installed) return;
            if (DllPackage.Digest(installed.Path) != item.OriginalDependencyHash || DllPackage.Digest(item.Path) != item.Hash)
                throw new IOException("The installed or prepared dependency changed: " + installed.Name);
            var original = AssemblyName.GetAssemblyName(installed.Path);
            var updated = AssemblyName.GetAssemblyName(item.Path);
            if (!SameName(original.Name, updated.Name) || !SameName(original.CultureName ?? "", updated.CultureName ?? "") ||
                Convert.ToHexString(original.GetPublicKeyToken() ?? Array.Empty<byte>()) !=
                Convert.ToHexString(updated.GetPublicKeyToken() ?? Array.Empty<byte>()) || updated.Version < original.Version)
                throw new IOException("The dependency update changes or downgrades the assembly identity: " + installed.Name);
            foreach (var consumer in projected)
            {
                if (consumer.State != ModState.Enabled || consumer.ContentOnly || consumer.Path == null ||
                    SameName(consumer.Path, item.Path)) continue;
                var metadata = consumer.Dependencies ?? Inventory.ReadDependencyMetadata(consumer.Path);
                if (metadata != null && metadata.Required.TryGetValue(updated.Name, out var required) &&
                    !AssemblyEnvironment.MeetsAssemblyReferenceVersion(updated.Version, required))
                    throw new IOException($"{consumer.Name} needs {updated.Name} assembly {required}. " +
                        $"The proposed dependency update supplies {updated.Version}.");
            }
        }

        private static void AddDependencyReplacementOperations(List<object> operations, InstallDraft item)
        {
            var installed = item.ReplacedDependency;
            bool enabled = installed.State == ModState.Enabled;
            var source = ReleaseChecks.Options(installed) with
            {
                Repository = item.Origin, Asset = item.ReleaseAsset, PublishedTag = item.OriginalReleaseTag,
                PackageSource = item.PackageSource
            };
            if (item.Package?.Flat == true)
            {
                if (!enabled) throw new IOException("Enable the multi-file dependency before updating it.");
                operations.AddRange(DllPackage.FlatReplacementOperations(installed, item.Package, item.Path, item.Hash, source));
            }
            else if (item.Package != null)
                operations.Add(DllPackage.ReplaceArchiveOperation(installed, DllPackage.OwnedArchive(installed),
                    item.Package, item.Path, item.Hash, source, true));
            else
                operations.Add(DllPackage.CreateFileOperation(installed, enabled, true, item.Path, item.Hash,
                    enabled, source, item.OriginalDependencyHash));
        }

        private void VerifyNoPendingReplacementConflict(InstallDraft item, Dictionary<ModRow, bool> activation = null)
        {
            if (item.ReplacedDependency is not ModRow installed) return;
            var source = ReleaseChecks.Options(installed);
            if (ReleaseChecks.IsDisconnected(installed) ||
                source.Repository != null && !SameName(source.Repository, item.Origin) ||
                item.CatalogPreviewTag != null || ModVersion.Parse(item.Identity.Version)?.IsPrerelease == true)
                throw new IOException("The dependency update source changed after review: " + installed.Name);
            if (!rows.Contains(installed) || staged.ContainsKey(installed) || IsRemovalQueued(installed) ||
                QueuedDependencyEnable(installed) || QueuedRemovalDisable(installed) || IsPendingPreview(installed) ||
                (activation?.ContainsKey(installed) ?? false))
                throw new IOException("Review the conflicting pending change for " + installed.Name + " first.");
        }
    }
}
