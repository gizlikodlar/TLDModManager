using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace TldModManager
{
    internal static partial class ReleaseChecks
    {
        private readonly record struct RecoveryRelease(string Repository, string Asset, string Hash,
            string Version, bool Prerelease, string Tag);

        internal static byte[] CreateRecoveryReleaseEvidence(byte[] plan, List<Entry> catalog)
        {
            // The helper writes Windows PowerShell UTF-8 files with a BOM. The plan hash still covers every byte.
            int offset = plan.Length >= 3 && plan[0] == 0xEF && plan[1] == 0xBB && plan[2] == 0xBF ? 3 : 0;
            using var document = JsonDocument.Parse(plan.AsMemory(offset));
            if (!document.RootElement.TryGetProperty("Operations", out var operations) ||
                operations.ValueKind != JsonValueKind.Array || operations.GetArrayLength() > 128)
                throw new IOException("The pending transaction does not contain a supported operation list.");

            var verified = new HashSet<RecoveryRelease>();
            foreach (var operation in operations.EnumerateArray())
            {
                if (UnifiedField(operation, "Kind") == "InstallGroup")
                {
                    if (!operation.TryGetProperty("Installs", out var installs) || installs.ValueKind != JsonValueKind.Array ||
                        installs.GetArrayLength() > 128) throw new IOException("The pending transaction contains an invalid install group.");
                    foreach (var install in installs.EnumerateArray()) AddEvidence(install);
                }
                else AddEvidence(operation);
            }
            return verified.Count == 0 ? null : JsonSerializer.SerializeToUtf8Bytes(new
            {
                PlanHash = Convert.ToHexString(SHA256.HashData(plan)), Releases = verified
            });

            void AddEvidence(JsonElement operation)
            {
                string repository = UnifiedField(operation, "Repository");
                string file = UnifiedField(operation, "ReleaseAsset");
                if (repository == null || file == null || UnifiedField(operation, "AliasTag") is { Length: > 0 } ||
                    UnifiedField(operation, "PublishedTag") is { Length: > 0 } ||
                    !operation.TryGetProperty("Manifest", out var manifest) || manifest.ValueKind != JsonValueKind.Object ||
                    UnifiedField(manifest, "PublishedTag") is { Length: > 0 }) return;
                string version = UnifiedField(manifest, "Version");
                var installed = ModVersion.Parse(version);
                bool prerelease = operation.TryGetProperty("Prereleases", out var channel) &&
                    channel.ValueKind == JsonValueKind.True;
                string digest = DllPackage.IsPackageArchive(file)
                    ? operation.TryGetProperty("Package", out var package) && package.ValueKind == JsonValueKind.Object
                        ? UnifiedField(package, "ArchiveHash") : null
                    : UnifiedField(operation, "Hash");
                if (installed == null || !IsUnifiedDigest(digest)) return;

                foreach (var candidate in catalog)
                {
                    if (!HasUnifiedPackagePlan(candidate) || candidate.Beta != prerelease ||
                        !UnifiedEquals(candidate.Repository, repository) || candidate.File != file ||
                        !UnifiedEquals(candidate.UnifiedReleaseAsset.Digest, digest) ||
                        ModVersion.Parse(candidate.Version) != installed) continue;
                    string tag = DllPackage.PublishedReleaseTag(candidate.UnifiedReleaseAsset);
                    if (tag == null || candidate.Tag != tag) continue;
                    verified.Add(new(repository, file, digest.ToUpperInvariant(), version, prerelease, tag));
                }
            }
        }
    }
}
