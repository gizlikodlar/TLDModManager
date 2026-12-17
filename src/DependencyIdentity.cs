using System;
using System.Collections.Generic;
using System.IO;

namespace TldModManager
{
    internal readonly record struct DependencyRequirement(string Name, Version AssemblyVersion = null, bool ContentMember = false)
    {
        internal static string ContentKey(string name) => name.EndsWith(".modcomponent", StringComparison.OrdinalIgnoreCase)
            ? name[..^".modcomponent".Length] : name;

        internal bool MatchesContentName(string name) => ContentMember &&
            string.Equals(ContentKey(Name), ContentKey(name), StringComparison.OrdinalIgnoreCase);
    }

    internal static partial class ReleaseChecks
    {
        internal static bool MatchesDependencyName(Entry entry, DependencyRequirement requirement)
        {
            if (requirement.ContentMember)
            {
                if (!HasUnifiedPackagePlan(entry)) return false;
                string member = DependencyRequirement.ContentKey(requirement.Name);
                return (DllPackage.IsComponentPath(entry.File) &&
                    UnifiedEquals(member, Path.GetFileNameWithoutExtension(entry.File))) ||
                    (entry.VerifiedContentMembers != null && Array.Exists(entry.VerifiedContentMembers,
                        name => UnifiedEquals(member, Path.GetFileNameWithoutExtension(name))));
            }
            if (requirement.AssemblyVersion != null && entry.InspectedAssetAssembly != null)
                return UnifiedEquals(entry.InspectedAssetAssembly, requirement.Name);
            return entry.Custom ? entry.MatchesCatalogName(requirement.Name) ||
                UnifiedEquals(Path.GetFileNameWithoutExtension(entry.File ?? ""), requirement.Name) :
                entry.MatchesNormalizedCatalogName(ManagerMod.NormalizeCatalogName(requirement.Name)) ||
                ManagerMod.NormalizeCatalogName(Path.GetFileNameWithoutExtension(entry.File ?? "")) ==
                    ManagerMod.NormalizeCatalogName(requirement.Name);
        }

        internal static string DependencyCatalogId(List<Entry> catalog, DependencyRequirement requirement)
        {
            string id = null;
            foreach (var entry in catalog)
            {
                if (entry.UnifiedId == null || entry.Custom || entry.CatalogError != null ||
                    !MatchesDependencyName(entry, requirement)) continue;
                if (id != null && id != entry.UnifiedId)
                    throw new IOException("Multiple catalog identities match required mod: " + requirement.Name);
                id = entry.UnifiedId;
            }
            return id;
        }

        internal static string VerifiedDependencyId(ModRow row, List<Entry> catalog, string requiredId = null)
        {
            if (row.PreparedDependencyId is string prepared)
                return requiredId == null || requiredId == prepared ? prepared : null;
            if (row.Path == null || row.PendingPackageChange || IsDisconnected(row)) return null;
            if (!catalog.Exists(entry => entry.UnifiedId != null && (requiredId == null || entry.UnifiedId == requiredId) &&
                (UnifiedEquals(entry.UnifiedAssembly, row.RepositoryIdentity?.Assembly) ||
                    entry.MatchesCatalogName(row.Name) || entry.MatchesNormalizedCatalogName(ManagerMod.NormalizeCatalogName(row.Name)))))
                return null;
            var options = row.PreparedSource ?? Options(row);
            // Package identity is bound by the install receipt or by the published bytes. Discovery preferences
            // such as the tag prefix must not affect this decision.
            var matched = MatchUnified(row, options with { TagPrefix = null, AliasTag = null }, catalog,
                requiredId: requiredId, installedVersionOnly: true);
            if (matched.UnifiedId == null) return null;
            var receipt = InstallReceipt(row, DllPackage.DiscoveryDigest(row.Path));
            if (UnifiedEquals(receipt.Repository, matched.Repository) && UnifiedEquals(receipt.Asset, matched.File) &&
                (receipt.PublishedTag == null || receipt.PublishedTag == matched.Tag) &&
                (row.ContentOnly ? DllPackage.HasVerifiedContentMember(row, row.File) :
                    UnifiedEquals(row.RepositoryIdentity?.Assembly, matched.UnifiedAssembly) || matched.UnifiedAssembly == null) &&
                VerifiedDependencyArchive(row, matched))
                return matched.UnifiedId;
            return UnifiedInstalledMatchesPublished(row, matched) || UnifiedInstalledMatchesArchive(row, matched)
                ? matched.UnifiedId : null;
        }

        private static bool VerifiedDependencyArchive(ModRow row, Entry matched)
        {
            var layout = DllPackage.ReadInstalledFlat(row) ?? DllPackage.OwnedArchive(row);
            if (layout == null) return !DllPackage.IsPackageArchive(matched.File) && !matched.UnifiedReleaseAsset.HasCompanionAssets;
            return UnifiedEquals(layout.ArchiveHash, matched.UnifiedReleaseAsset.PackageDigest) &&
                (layout.PublishedTag == null || layout.PublishedTag == matched.Tag) &&
                DllPackage.VerifyOwnedArchiveMembers(row, layout, System.Threading.CancellationToken.None);
        }

        internal static List<ModRow> ResolveDependencyProviders(List<Entry> catalog, List<ModRow> inventory,
            DependencyRequirement requirement, string id = null, bool aliasOnly = false)
        {
            id ??= DependencyCatalogId(catalog, requirement);
            var providers = new List<ModRow>();
            foreach (var row in inventory)
            {
                if (row.Path == null) continue;
                if (requirement.ContentMember)
                {
                    if (DllPackage.HasVerifiedContentMember(row, requirement.Name))
                    {
                        if (id != null && VerifiedDependencyId(row, catalog, id) != id)
                            throw new IOException("The required content file belongs to a different or unverified package: " + requirement.Name);
                        providers.Add(row);
                    }
                    continue;
                }
                if (row.ContentOnly) continue;
                string assembly = (row.Dependencies ?? Inventory.ReadDependencyMetadata(row.Path))?.Name;
                bool exactAssembly = UnifiedEquals(assembly, requirement.Name);
                if (requirement.AssemblyVersion != null)
                {
                    if (exactAssembly) providers.Add(row);
                    continue;
                }
                bool exact = !aliasOnly && (exactAssembly || UnifiedEquals(row.Name, requirement.Name));
                if (exact && id != null && (row.PreparedDependencyId != null && row.PreparedDependencyId != id ||
                    (row.PreparedSource ?? Options(row)).Repository is string repository &&
                    !catalog.Exists(entry => entry.UnifiedId == id && UnifiedEquals(entry.Repository, repository))))
                    throw new IOException("The installed dependency comes from a different package source: " + requirement.Name);
                if (exact || id != null && VerifiedDependencyId(row, catalog, id) == id)
                    providers.Add(row);
            }
            return providers;
        }
    }
}
