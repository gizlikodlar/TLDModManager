using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Threading;
using UnityEngine;

namespace TldModManager
{
    internal static partial class DllPackage
    {
        internal sealed class ArchiveVariantRequired : IOException
        {
            internal string Digest { get; set; }
            internal VerifiedVariantArchive Archive { get; set; }
            internal VariantInstructions Instructions { get; set; }
            internal readonly string[] Options;
            internal ArchiveVariantRequired(Dictionary<string, string>.KeyCollection options)
                : base("This archive has alternative packages. Select one installation variant.")
            {
                Options = new List<string>(options).ToArray();
            }
        }

        internal sealed class VerifiedVariantArchive : IDisposable
        {
            private string path;
            private readonly Asset source;
            private readonly CancellationTokenRegistration shutdown;

            internal VerifiedVariantArchive(string path, Asset source, CancellationToken shutdownToken)
            {
                this.path = path;
                this.source = source;
                shutdown = shutdownToken.Register(Release);
            }

            internal async Task<string> Take(Asset asset, CancellationToken token)
            {
                if (source.Url != asset.Url || source.Digest != asset.Digest || source.Size != asset.Size ||
                    source.Version != asset.Version || source.Prerelease != asset.Prerelease)
                    throw new IOException("The release changed after variant selection. Start the installation again.");
                string staged = Interlocked.Exchange(ref path, null);
                if (staged == null) throw new IOException("The verified archive is no longer staged. Start the installation again.");
                try
                {
                    CheckImportPath(Path.GetDirectoryName(staged));
                    CheckImportPath(staged);
                    if (new FileInfo(staged).Length != asset.Size || await PackageDigest(staged, token).ConfigureAwait(false) != asset.Digest)
                        throw new IOException("The staged archive changed after variant selection. Start the installation again.");
                    return staged;
                }
                catch { DiscardStaging(staged); throw; }
            }

            private void Release()
            {
                string staged = Interlocked.Exchange(ref path, null);
                if (staged != null) DiscardStaging(staged);
            }

            public void Dispose()
            {
                shutdown.Dispose();
                Release();
            }
        }

        private static Dictionary<string, string> ArchiveVariants(ZipArchive zip, CancellationToken token)
        {
            // Every payload must belong to exactly one alternative or be publisher documentation.
            var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var entry in zip.Entries)
            {
                string path = entry.FullName;
                if (path.EndsWith("/", StringComparison.Ordinal)) continue;
                int slash = path.LastIndexOf('/');
                string name = path[(slash + 1)..];
                string folder = slash < 0 ? "" : path[..slash];
                if (name.Equals("README.txt", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("README.md", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!groups.TryGetValue(folder, out var files)) groups[folder] = files = new();
                files.Add(name);
            }
            if (groups.Count != 2) return null;
            var variants = new Dictionary<string, string>(StringComparer.Ordinal);
            string common = null, entryPoint = null;
            foreach (var group in groups)
            {
                var parts = group.Key.Split('/');
                string folder = parts[^1];
                string variant = folder.EndsWith("NoDLC", StringComparison.OrdinalIgnoreCase) ? "NoDLC" :
                    folder.EndsWith("DLC", StringComparison.OrdinalIgnoreCase) ? "DLC" : null;
                if (variant == null || !variants.TryAdd(variant, group.Key + "/")) return NamedArchiveVariants(zip, groups, token);
                string stem = group.Key[..^variant.Length].TrimEnd(' ', '-', '_');
                if (common != null && !string.Equals(common, stem, StringComparison.OrdinalIgnoreCase))
                    return NamedArchiveVariants(zip, groups, token);
                common = stem;
                string dll = null;
                int components = 0;
                foreach (string file in group.Value)
                    if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && dll == null) dll = file;
                    else if (IsComponentPath(file)) components++;
                    else return null;
                if (dll == null || components == 0 || (entryPoint != null && entryPoint != dll)) return null;
                entryPoint = dll;
            }
            return variants;
        }

        private static Dictionary<string, string> NamedArchiveVariants(ZipArchive zip,
            Dictionary<string, List<string>> groups, CancellationToken token)
        {
            // An explicit variant label plus identical install paths and entry DLL bytes establish
            // alternatives. Independent DLLs or non-overlapping resources are separate packages.
            var variants = new Dictionary<string, string>(StringComparer.Ordinal);
            string parent = null, dllName = null, componentName = null, dllDigest = null;
            uint componentCrc = 0;
            bool marked = false;
            foreach (var group in groups)
            {
                if (group.Key.Length == 0 || group.Value.Count != 2) return null;
                int slash = group.Key.LastIndexOf('/');
                string folder = group.Key[(slash + 1)..];
                string currentParent = group.Key[..(slash + 1)];
                if (parent != null && parent != currentParent) return null;
                parent = currentParent;
                marked |= folder.EndsWith(" Variant", StringComparison.OrdinalIgnoreCase);
                string dll = group.Value.Find(name => name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
                string component = group.Value.Find(IsComponentPath);
                if (dll == null || component == null || (dllName != null && (dll != dllName || component != componentName)))
                    return null;

                string prefix = group.Key + "/";
                var executable = zip.GetEntry(prefix + dll);
                var resource = zip.GetEntry(prefix + component);
                if (executable == null || !IsSupportedAssetSize(executable.Name, executable.Length) ||
                    resource == null || resource.Length <= 0) return null;

                string digest = VariantEntryDigest(executable, token);
                if (dllDigest != null && (digest != dllDigest || resource.Crc32 == componentCrc)) return null;
                dllName = dll;
                componentName = component;
                dllDigest = digest;
                componentCrc = resource.Crc32;
                variants.Add("Folder:" + folder, prefix);
            }
            return marked ? variants : null;
        }

        private static string VariantEntryDigest(ZipArchiveEntry entry, CancellationToken token)
        {
            using var stream = entry.Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[64 * 1024];
            long total = 0;
            uint crc = uint.MaxValue;
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                total += count;
                if (total > entry.Length) throw ArchivePathError(entry.FullName, "the DLL expands beyond its declared size");
                hash.AppendData(buffer, 0, count);
                crc = UpdateZipCrc(crc, buffer, count);
            }
            if (total != entry.Length || ~crc != entry.Crc32)
                throw ArchivePathError(entry.FullName, "the DLL failed its CRC-32 integrity check");
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        internal static bool ValidVariant(string key) => key is null or "DLC" or "NoDLC" ||
            (key.StartsWith("Folder:", StringComparison.Ordinal) && SafeArchiveSegment(key[7..]));

        internal static string VariantLabel(string key) => key switch
        {
            "DLC" => "TFTFT DLC",
            "NoDLC" => "No DLC",
            _ => key[7..]
        };
    }

    public sealed partial class ManagerMod
    {
        private ReleaseChecks.Entry? variantCatalogEntry;
        private string variantDigest;
        private DllPackage.VerifiedVariantArchive variantArchive;
        private string[] archiveVariantOptions;
        private DllPackage.VariantInstructions variantInstructions;
        private string variantRecommendation, variantRecommendationReason;
        private Vector2 variantScroll;

        private void CloseArchiveVariants()
        {
            variantArchive?.Dispose();
            variantArchive = null;
            variantCatalogEntry = null;
            variantDigest = null;
            archiveVariantOptions = null;
            variantInstructions = default;
            variantRecommendation = variantRecommendationReason = null;
            variantScroll = default;
        }

        private void SetArchiveVariantInstructions(DllPackage.VariantInstructions instructions)
        {
            variantInstructions = instructions;
            string dependency = instructions.Dependency;
            if (dependency == null || inventoryRefresh != null || inventoryError != null) return;

            ModRow match = null;
            foreach (var row in inventoryRows)
            {
                if (!SameName(row.RepositoryIdentity?.Assembly, dependency) &&
                    !SameName(row.Dependencies?.Name, dependency) &&
                    !SameName(row.Name, dependency)) continue;
                if (match != null) return;
                match = row;
            }
            if (match != null)
            {
                if (!match.ContentOnly && match.RepositoryIdentity != null &&
                    (SameName(match.RepositoryIdentity.Assembly, dependency) || SameName(match.Dependencies?.Name, dependency)) &&
                    match.State == ModState.Enabled && match.RegisteredAtScan && PlannedEnabled(match) && !IsRowPendingRestart(match))
                {
                    variantRecommendation = instructions.WhenInstalled;
                    variantRecommendationReason = dependency + " is installed, enabled and loaded.";
                }
                return;
            }

            // Only infer absence when the catalog gives an exact DLL identity for the named dependency.
            var known = compatibilityEntries.FindAll(entry => entry.Repository != null && entry.SingleDll &&
                SameName(entry.File, dependency + ".dll") && entry.CatalogError == null);
            if (known.Count == 1 && !rows.Exists(row => SameName(row.File, known[0].File)) &&
                !newInstalls.Exists(item => SameName(item.File, known[0].File)))
            {
                variantRecommendation = instructions.Otherwise;
                variantRecommendationReason = dependency + " was not found in the current mod inventory.";
            }
        }

        private void DrawArchiveVariants()
        {
            if (variantCatalogEntry is not ReleaseChecks.Entry entry) return;
            string digest = variantDigest;
            void Choose(string variant)
            {
                var archive = variantArchive;
                variantArchive = null;
                CloseArchiveVariants();
                PrepareCatalogInstall(entry, variant, digest, variantArchive: archive);
            }

            var rows = new List<DialogRow>
            {
                new(entry.Name, Heading: true),
                new("Select one variant using the publisher's installation instructions.")
            };
            foreach (string option in archiveVariantOptions)
            {
                bool recommended = option == variantRecommendation;
                rows.Add(new(DllPackage.VariantLabel(option), recommended ? "Recommended" : null,
                    recommended ? Green : null, Heading: true));
                if (variantInstructions.Dlc)
                    rows.Add(new(option == variantInstructions.WhenInstalled
                        ? "For players who own Tales from the Far Territory."
                        : "For players who do not own Tales from the Far Territory."));
                else if (variantInstructions.Dependency is string dependency)
                    rows.Add(new(option == variantInstructions.WhenInstalled
                        ? "Use when " + dependency + " is installed."
                        : "Use when " + dependency + " is not installed."));
                if (recommended) rows.Add(new(variantRecommendationReason, Tint: Green));
                rows.Add(new("", Button: "Choose", Divider: true, Action: () => Choose(option)));
            }
            if (CatalogPublisherLink(entry) is string instructions)
                rows.Add(new("", Button: "Publisher instructions", Action: () => OpenDocumentation(instructions)));
            DrawDialog("Select Installation Variant", rows, Array.Empty<DialogNotice>(), ref variantScroll,
                null, false, CloseArchiveVariants, null);
        }
    }
}
