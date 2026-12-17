using System;
using System.Collections.Generic;
using System.IO;

namespace TldModManager
{
    internal static partial class ReleaseChecks
    {
        internal const string NoDiscoverySource = "No verified repository source was found.";
        internal const string SourceDisconnected = "The repository is disconnected. Connect a source to check for updates.";
        internal const string DiscoveryMismatch = "Catalog identity does not match the installed DLL metadata.";
        internal const string DiscoveryConflict = "Catalog sources disagree on the repository or release asset.";
        internal const string DiscoveryVersionUnavailable = "The catalog has no usable release version.";
        internal const string DiscoverySourceUnverified = "The catalog could not verify this package's update source.";
        internal const string DiscoveryChecksumUnavailable = "The catalog has no verified SHA-256 for this package.";
        internal const string DiscoveryCatalogUnavailable = "A current catalog snapshot is unavailable.";
        internal const string DiscoveryPackageUnsupported = "This package has no supported verification path.";
        internal const string InstalledVersionUnsupported = "Installed version cannot be compared safely.";

        internal static bool IsDiscoveryStatus(string reason) => reason is NoDiscoverySource or DiscoveryMismatch or
            DiscoveryConflict or DiscoveryVersionUnavailable or DiscoverySourceUnverified or DiscoveryChecksumUnavailable or
            DiscoveryCatalogUnavailable or DiscoveryPackageUnsupported or
            InstalledVersionUnsupported or SourceDisconnected or DisabledCheck or ChecksOff or CheckDeferred;

        private readonly record struct DiscoveredSource(Entry Entry, string Version, string VersionSource, string Error);

        private static Dictionary<string, List<Entry>> IndexDiscoveryEntries(List<Entry> entries, List<Entry> collection)
        {
            var index = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
            Add(entries);
            Add(collection);
            return index;

            void Add(List<Entry> source)
            {
                foreach (var entry in source)
                {
                    AddName(entry.Name, entry);
                    if (entry.CatalogAliases != null)
                        foreach (var alias in entry.CatalogAliases) AddName(alias, entry);
                }
            }

            void AddName(string name, Entry entry)
            {
                name = name?.Trim().TrimEnd('!');
                if (string.IsNullOrEmpty(name)) return;
                if (!index.TryGetValue(name, out var list)) index[name] = list = new();
                if (!list.Contains(entry)) list.Add(entry);
            }
        }

        internal static bool CanUpdateDiscovered(ModRow row, Entry entry) =>
            !IsManagerRow(row) && (DllPackage.Supports(row) ||
                (row.HasGeneratedComponents && !row.HasUnverifiedGeneratedComponents && !row.ComponentActivationMismatch &&
                 DllPackage.SupportsStandaloneLocation(row))) && entry.SingleDll && !entry.Plugin &&
            !entry.Blocked && !entry.RequiresMultipleFiles && entry.File?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true;

        internal static async System.Threading.Tasks.Task<DllPackage.Asset> VerifyDiscoveredUpdate(
            ModRow row, Entry expected, string version, List<Entry> entries, List<Entry> collection,
            long revision, System.Threading.CancellationToken token)
        {
            var match = expected.UnifiedId == null
                ? DiscoverCatalogSource(row, IndexDiscoveryEntries(entries, collection))
                : FindUnifiedUpdate(row, entries);
            var entry = match.Entry;
            if (revision != SourceRevision(row) || IsDisconnected(row) || Options(row).Repository != null ||
                match.Error != null || !CanUpdateDiscovered(row, entry) ||
                !string.Equals(expected.Repository, entry.Repository, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(expected.File, entry.File, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(expected.Tag, entry.Tag, StringComparison.Ordinal) || expected.UnifiedId != entry.UnifiedId ||
                ModVersion.Parse(version) != ModVersion.Parse(match.Version) ||
                !(ModVersion.Parse(version) > ModVersion.Parse(row.Version)))
                throw new IOException("The catalog update source changed. Refresh and review the update again.");

            bool component = DllPackage.CanUseCatalogComponentRelease(entry);
            string exactTag = component || ModVersion.Parse(entry.Version) == ModVersion.Parse(version) ? entry.Tag : null;
            var assets = component ? new List<DllPackage.Asset> { await DllPackage.CatalogComponentRelease(entry, token).ConfigureAwait(false) } :
                await DllPackage.History(entry.Repository, entry.File, token,
                    tagPrefix: DllPackage.ReleasePrefix(entry, ModVersion.Parse(entry.Version)), exactTag: exactTag,
                    catalogAliasVersion: version, checkCompanionAssets: true).ConfigureAwait(false);
            var matches = assets.FindAll(item => item.Url != null && item.Digest != null && !item.MissingPublishedChecksum &&
                !item.Prerelease && !item.HasCompanionAssets && !item.CatalogBlocked &&
                ModVersion.Parse(item.Version) == ModVersion.Parse(version));
            if (matches.Count != 1 || revision != SourceRevision(row) || IsDisconnected(row))
                throw new IOException("GitHub has no unique stable asset with a published SHA-256 for this catalog update.");
            return matches[0];
        }

        private static DiscoveredSource FindUnifiedUpdate(ModRow row, List<Entry> entries)
        {
            var entry = MatchUnified(row, Options(row), entries);
            return new(entry, entry.Version, "Unified Catalog", entry.UnifiedId == null ? DiscoveryVersionUnavailable : null);
        }

        private static DiscoveredSource DiscoverCatalogSource(ModRow row, Dictionary<string, List<Entry>> index)
        {
            string name = row.Name?.Trim().TrimEnd('!');
            var identity = row.RepositoryIdentity;
            if (string.IsNullOrEmpty(name) || !index.TryGetValue(name, out var entries))
                return new(default, null, null, NoDiscoverySource);
            if (string.IsNullOrWhiteSpace(identity?.Assembly) || string.IsNullOrWhiteSpace(identity.Author))
                return new(default, null, null, DiscoveryMismatch);

            Entry match = default;
            string version = null, source = null;
            foreach (var entry in entries)
            {
                if (entry.CatalogError != null || entry.HasCatalogError || entry.Beta ||
                    Repository("https://github.com/" + entry.Repository) == null || entry.File == null)
                    continue;
                bool dll = string.Equals(entry.File, identity.Assembly + ".dll", StringComparison.OrdinalIgnoreCase);
                bool archive = entry.Version != null && string.Equals(entry.File,
                    identity.Assembly + "-v" + entry.Version + ".zip", StringComparison.OrdinalIgnoreCase);
                if (!dll && !archive) continue;

                // Conflicting publisher identities must not silently select a different repository.
                if (!ManagerMod.MatchesCatalogAuthor(entry.Author, identity.Author))
                    return new(default, null, null, DiscoveryMismatch);
                if (match.Repository != null && (!string.Equals(match.Repository, entry.Repository, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(match.File, entry.File, StringComparison.OrdinalIgnoreCase)))
                    return new(default, null, null, DiscoveryConflict);
                match = entry;

                var catalogVersion = ModVersion.Parse(entry.Version);
                bool component = DllPackage.CanUseCatalogComponentRelease(entry);
                if (catalogVersion == null || catalogVersion.IsPrerelease ||
                    (entry.Tag != null && !DllPackage.IsLatestAlias(entry.Tag) && ModVersion.Parse(entry.Tag) != catalogVersion && !component))
                    continue;
                var stable = ModVersion.Parse(entry.GitHubStable);
                bool extended = !component && stable != null && !stable.IsPrerelease &&
                    string.Equals(entry.File, entry.GitHubAsset, StringComparison.OrdinalIgnoreCase);
                string discoveredVersion = extended ? entry.GitHubStable : entry.Version;
                string discoveredSource = extended ? "Community Mods / GitHub stable metadata" :
                    entry.Custom ? "gizlikodlar's collection" : "Community Mods / tldmods.net version";
                if (version != null && ModVersion.Parse(version) != ModVersion.Parse(discoveredVersion))
                    return new(default, null, null, DiscoveryConflict);
                if (version == null || extended)
                {
                    version = discoveredVersion;
                    source = discoveredSource;
                }
            }
            if (match.Repository == null) return new(default, null, null, DiscoveryMismatch);
            return new(match, version, source, version == null ? DiscoveryVersionUnavailable : null);
        }
    }
}
