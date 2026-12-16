using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static partial class ReleaseChecks
    {
        internal static bool MatchesOwnedArchiveIdentity(ModRow row, Entry entry)
        {
            if (row.RepositoryIdentity == null || string.IsNullOrWhiteSpace(entry.Name) || string.IsNullOrWhiteSpace(row.Name))
                return false;
            if (!entry.MatchesNormalizedCatalogName(ManagerMod.NormalizeCatalogName(row.Name)) &&
                !entry.MatchesNormalizedCatalogName(ManagerMod.NormalizeCatalogName(row.RepositoryIdentity.Assembly ?? ""))) return false;

            string author = row.RepositoryIdentity.Author;
            if (ManagerMod.MatchesCatalogAuthor(entry.Author, author)) return true;
            // A hyphen and underscore can differ between publisher and assembly credits.
            // This comparison is only used alongside package ownership and release identity.
            return !string.IsNullOrWhiteSpace(author) && !string.IsNullOrWhiteSpace(entry.Author) &&
                string.Equals(entry.Author.Replace('_', '-'), author.Replace('_', '-'), StringComparison.OrdinalIgnoreCase);
        }

        private static ModVersion ArchiveTagVersion(string tag) =>
            ModVersion.Parse(tag?.StartsWith("v.", StringComparison.OrdinalIgnoreCase) == true ? tag[2..] : tag);

        internal static Entry FindOwnedArchiveSource(ModRow row, DllPackage.ArchiveLayout package, List<Entry> entries)
        {
            var installed = ModVersion.Parse(row.Version);
            if (package?.ArchiveHash?.Length != 64 || !Array.TrueForAll(package.ArchiveHash.ToCharArray(), Uri.IsHexDigit) ||
                installed == null || installed.IsPrerelease || ModVersion.Parse(package.Version) != installed ||
                !string.Equals(package.Main, row.File, StringComparison.OrdinalIgnoreCase) || package.SplitRelease ||
                row.ComponentActivationMismatch || row.HasUnverifiedGeneratedComponents) return default;

            Entry found = default;
            foreach (var entry in entries)
            {
                if (entry.Custom || entry.CatalogError != null || entry.HasCatalogError || entry.Plugin ||
                    entry.RequiresMultipleFiles || entry.Blocked || !MatchesOwnedArchiveIdentity(row, entry) ||
                    entry.Repository == null || Repository("https://github.com/" + entry.Repository) != entry.Repository ||
                    !DllPackage.IsPackageArchive(entry.File) ||
                    ModVersion.Parse(entry.Version) != installed || ArchiveTagVersion(entry.Tag) != installed ||
                    (package.PublishedTag != null && package.PublishedTag != entry.Tag)) continue;
                if (found.Repository != null &&
                    (!string.Equals(found.Repository, entry.Repository, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(found.File, entry.File, StringComparison.OrdinalIgnoreCase) || found.Tag != entry.Tag))
                    return default;
                found = entry;
            }
            return found;
        }

        private static async Task<Result?> RecoverArchiveSource(ModRow row, List<Entry> entries,
            long revision, bool allowNetwork, CancellationToken token)
        {
            if (row.ContentOnly || IsManagerRow(row) || IsDisconnected(row)) return null;
            try
            {
                var package = DllPackage.OwnedArchive(row) ?? DllPackage.ReadInstalledFlat(row);
                var candidate = FindOwnedArchiveSource(row, package, entries);
                if (candidate.Repository == null) return null;
                string prefix = DllPackage.ReleasePrefix(candidate, ModVersion.Parse(candidate.Version));
                DllPackage.Asset current = default;
                bool published = !candidate.Beta && string.Equals(candidate.File, candidate.GitHubAsset, StringComparison.OrdinalIgnoreCase) &&
                    ModVersion.Parse(candidate.GitHubStable) == ModVersion.Parse(row.Version) &&
                    string.Equals(candidate.GitHubDigest, package.ArchiveHash, StringComparison.OrdinalIgnoreCase);
                if (!published)
                {
                    bool previous = DllPackage.CachedMetadataOnly.Value;
                    DllPackage.CachedMetadataOnly.Value = previous || !allowNetwork;
                    try
                    {
                        var assets = await DllPackage.History(candidate.Repository, candidate.File, token,
                            tagPrefix: prefix, prereleases: candidate.Beta, exactTag: candidate.Tag).ConfigureAwait(false);
                        published = assets.Count == 1 && (candidate.Beta || !assets[0].Prerelease) && !assets[0].MissingPublishedChecksum &&
                            ModVersion.Parse(assets[0].Version) == ModVersion.Parse(row.Version) &&
                            assets[0].PackageDigest == package.ArchiveHash;
                        if (published) current = assets[0];
                    }
                    finally { DllPackage.CachedMetadataOnly.Value = previous; }
                }
                if (!published || !DllPackage.VerifyOwnedArchiveMembers(row, package, token)) return null;
                if (Options(row).Repository != null || IsDisconnected(row)) return null;
                var options = new SourceOptions(candidate.Repository, candidate.File, prefix, false);
                if (!SaveBinding(row, options.Repository, null, options, false, expectedRevision: revision)) return null;
                if (candidate.Beta)
                    return new Result(row, candidate.Repository, "Verified installed release", new() { current with { MatchesInstalled = true } })
                        { Revision = SourceRevision(row), InstalledDigest = DllPackage.DiscoveryDigest(row.Path) };
                return new Result(row, candidate.Repository, "Verified package archive and catalog", new())
                {
                    Revision = SourceRevision(row), CatalogVersion = candidate.Version,
                    VersionSource = "Community Mods / verified package archive"
                };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
                HttpRequestException or InvalidOperationException or KeyNotFoundException) { return null; }
        }
    }

    internal static partial class DllPackage
    {
        internal static bool VerifyOwnedArchiveMembers(ModRow row, ArchiveLayout package, CancellationToken token)
        {
            string root = Path.GetDirectoryName(row.Path);
            if (!package.Flat) root = Path.GetDirectoryName(root);
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool entryPoint = false;
            foreach (var member in package.Files)
            {
                token.ThrowIfCancellationRequested();
                if (!unique.Add(member.Relative) ||
                    DiscoveryDigest(ArchiveBackupPath(root, package, member.Relative)) != member.Hash) return false;
                entryPoint |= string.Equals(member.Relative, row.File, StringComparison.OrdinalIgnoreCase);
            }
            return entryPoint;
        }
    }
}
