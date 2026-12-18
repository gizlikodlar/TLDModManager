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
        // Catalog entries are value records, but their parsed arrays and dictionaries
        // have reference equality. Compare their contents when a snapshot is replaced.
        internal static bool SameDependencyCatalog(List<Entry> previous, List<Entry> current)
        {
            if (ReferenceEquals(previous, current)) return true;
            if (previous == null || current == null || previous.Count != current.Count) return false;
            for (int i = 0; i < current.Count; i++)
            {
                var left = previous[i];
                var right = current[i];
                if (DependencyFields(left) != DependencyFields(right) ||
                    !SameItems(left.Dependencies, right.Dependencies) ||
                    !SameItems(left.OptionalDependencies, right.OptionalDependencies) ||
                    !SameItems(left.IdentityAliases, right.IdentityAliases) ||
                    !SameItems(left.CatalogAliases, right.CatalogAliases) ||
                    !SameItems(left.VerifiedContentMembers, right.VerifiedContentMembers) ||
                    !SameItems(left.VerifiedPredecessors, right.VerifiedPredecessors) ||
                    !SameAssemblyRequirements(left.RequiredAssemblyVersions, right.RequiredAssemblyVersions) ||
                    !SameLoaderRequirements(left.LoaderRequirements, right.LoaderRequirements))
                    return false;
            }
            return true;
        }

        private static Entry DependencyFields(Entry entry) => entry with
        {
            Dependencies = null, OptionalDependencies = null, IdentityAliases = null, CatalogAliases = null,
            VerifiedContentMembers = null, VerifiedPredecessors = null, RequiredAssemblyVersions = null,
            LoaderRequirements = null,
            // Display metadata and alternative game-version packages are not inputs
            // to the installed dependency graph. Eligibility and source evidence are retained.
            Updated = null, Categories = null, Description = null, Website = null,
            Status = null, Game = null, CatalogGame = null, RecordedTestStatus = null, GameVariants = null,
            UnifiedReleaseAsset = entry.UnifiedReleaseAsset with { VariantNotes = null, TestedLoader = null }
        };

        private static bool SameItems<T>(T[] left, T[] right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (!EqualityComparer<T>.Default.Equals(left[i], right[i])) return false;
            return true;
        }

        private static bool SameAssemblyRequirements(Dictionary<string, Version> left, Dictionary<string, Version> right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Count != right.Count) return false;
            foreach (var requirement in left)
                if (!right.TryGetValue(requirement.Key, out var version) || version != requirement.Value) return false;
            return true;
        }

        private static bool SameLoaderRequirements(LoaderVersionRequirement[] left, LoaderVersionRequirement[] right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (left[i].Exact != right[i].Exact || left[i].Version != right[i].Version) return false;
            return true;
        }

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
            DependencyRequirement requirement, string id = null)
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
                bool exact = exactAssembly || UnifiedEquals(row.Name, requirement.Name);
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
