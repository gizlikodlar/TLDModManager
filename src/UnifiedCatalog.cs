using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;

namespace TldModManager
{
    internal static partial class ReleaseChecks
    {
        private static bool UnifiedEquals(string left, string right) =>
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        internal readonly record struct UnifiedMod(string Id, string Repository, string Name, string Asset, IReadOnlyList<string> Dependencies)
        {
            internal string Author { get; init; } = null;
            internal bool Community { get; init; } = false;
            internal string Source { get; init; } = null;
            internal string SourceName { get; init; } = null;
            internal bool PublisherSourceFallback { get; init; } = false;
            internal string Stable { get; init; } = null;
            internal string Prerelease { get; init; } = null;
            internal string StableTag { get; init; } = null;
            internal string PrereleaseTag { get; init; } = null;
            internal string UnverifiedStable { get; init; } = null;
            internal string TestedVersion { get; init; } = null;
            internal string TestedGame { get; init; } = null;
            internal string TestedLoader { get; init; } = null;
            internal string TestedStatus { get; init; } = null;
            internal string[] Aliases { get; init; } = null;
        }

        internal static List<Entry> ReadUnifiedEntries(JsonElement root) => ReadUnifiedSnapshot(root, null);

        internal static List<Entry> ReadUnifiedSnapshot(JsonElement root, List<UnifiedMod> identities)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var schema) ||
                schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int version) || version != 1 ||
                !root.TryGetProperty("mods", out var mods) || mods.ValueKind != JsonValueKind.Array ||
                mods.GetArrayLength() is 0 or > 5000)
                throw new InvalidDataException("Invalid unified catalog schema.");
            var entries = new List<Entry>();
            var ids = new HashSet<Guid>();
            foreach (var row in mods.EnumerateArray())
            {
                string id = UnifiedField(row, "id"), repo = UnifiedField(row, "repository"), name = UnifiedField(row, "name");
                if (!Guid.TryParse(id, out var key) || !ids.Add(key) || Repository("https://github.com/" + repo) == null ||
                    string.IsNullOrWhiteSpace(name))
                    throw new InvalidDataException("Invalid or duplicate unified catalog identity.");
                string selector = UnifiedField(row, "asset");
                string[] catalogAliases = null;
                if (row.TryGetProperty("aliases", out var aliasList) && aliasList.ValueKind == JsonValueKind.Array &&
                    aliasList.GetArrayLength() <= 64)
                {
                    var aliases = new List<string>();
                    foreach (var alias in aliasList.EnumerateArray())
                        if (alias.ValueKind == JsonValueKind.String && alias.GetString() is string text &&
                            text.Length is > 0 and <= 240) aliases.Add(text);
                    catalogAliases = aliases.ToArray();
                }
                string[] declaredDependencies = UnifiedNames(row, "dependencies");
                row.TryGetProperty("compatibility", out var evidence);
                row.TryGetProperty("origins", out var origins);
                string source = UnifiedField(row, "metadataSource");
                bool publisherSourceFallback = source == null && HasOrigin(origins, "collection") &&
                    repo.StartsWith(DeveloperRepository.CollectionPublisher + "/", StringComparison.OrdinalIgnoreCase);
                var listing = new UnifiedMod(id, repo, name, selector, declaredDependencies)
                {
                    Author = UnifiedField(row, "author"),
                    Aliases = catalogAliases,
                    Community = HasOrigin(origins, "community"),
                    Source = publisherSourceFallback ? DeveloperRepository.CollectionPublisherSource : source,
                    SourceName = UnifiedField(row, "metadataName"),
                    PublisherSourceFallback = publisherSourceFallback,
                    TestedVersion = UnifiedField(evidence, "version"),
                    TestedGame = UnifiedField(evidence, "game"),
                    TestedLoader = UnifiedField(evidence, "loader"),
                    TestedStatus = UnifiedTestStatus(evidence), UnverifiedStable = ReadUnverifiedRelease(row, "stable")
                };
                int listingIndex = identities?.Count ?? -1;
                identities?.Add(listing);
                if (!string.IsNullOrEmpty(selector) && listing.TestedVersion is string tested && ModVersion.Parse(tested) is ModVersion testedVersion)
                {
                    var (testedGame, testedLoader, testedStatus, _) = UnifiedCompatibility(row, testedVersion);
                    entries.Add(new Entry(repo, selector, name, tested, testedGame, testedLoader, false,
                        testedStatus == "Not Working", UnifiedField(row, "author"), Array.Empty<string>(), false, testedStatus)
                        { CatalogAliases = catalogAliases });
                }
                if (UnifiedField(row, "status") != "matched" || !row.TryGetProperty("channels", out var channels) ||
                    channels.ValueKind != JsonValueKind.Object) continue;
                foreach (string channel in new[] { "stable", "prerelease" })
                {
                    if (!channels.TryGetProperty(channel, out var release) || release.ValueKind != JsonValueKind.Object ||
                        !release.TryGetProperty("asset", out var asset)) continue;
                    string tag = UnifiedField(release, "tag"), file = UnifiedField(asset, "name");
                    string modVersion = UnifiedField(release, "version");
                    bool beta = channel == "prerelease";
                    if (ModVersion.Parse(modVersion) is not ModVersion parsed ||
                        (!beta && (parsed.IsPrerelease || DllPackage.PrereleaseLabel(tag) || DllPackage.PrereleaseLabel(file))) ||
                        !ValidUnifiedAsset(repo, tag, file, asset)) continue;
                    if (identities != null)
                    {
                        listing = beta ? listing with { Prerelease = modVersion, PrereleaseTag = tag } : listing with { Stable = modVersion, StableTag = tag };
                        identities[listingIndex] = listing;
                    }
                    var (game, loader, status, recordedStatus) = UnifiedCompatibility(row, parsed, release);
                    bool blocked = status == "Not Working";
                    bool companion = release.TryGetProperty("otherAssets", out var members) &&
                        members.ValueKind == JsonValueKind.Array && members.GetArrayLength() > 0;
                    string membership = UnifiedField(release, "packageMembership");
                    bool oversized = !DllPackage.IsSupportedAssetSize(file, asset.GetProperty("size").GetInt64());
                    bool hasBlockers = release.TryGetProperty("installationBlockers", out var blockers) &&
                        blockers.ValueKind == JsonValueKind.Array && blockers.GetArrayLength() > 0;
                    if (membership == "manualOversizeDll" && !oversized && !companion && !hasBlockers &&
                        file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        membership = "singleReleaseAsset";
                    bool unsupported = oversized || membership == "manualOversizeDll" || hasBlockers;
                    release.TryGetProperty("identity", out var identity);
                    release.TryGetProperty("packageMetadata", out var packageMetadata);
                    var optionalDependencies = UnifiedNames(release, "optionalDependencies");
                    var releaseDependencies = release.TryGetProperty("dependencies", out _)
                        ? UnifiedNames(release, "dependencies")
                        : ModVersion.Parse(UnifiedField(row, "seedVersion")) is ModVersion seed && seed != parsed
                            ? Array.Empty<string>() : declaredDependencies;
                    string inspectedDigest = UnifiedField(packageMetadata, "assetSha256");
                    string expectedDigest = UnifiedField(asset, "sha256") ?? UnifiedField(asset, "expectedSha256");
                    bool verifiedPackageMetadata = IsUnifiedDigest(inspectedDigest) &&
                        (expectedDigest == null || UnifiedEquals(expectedDigest, inspectedDigest)) &&
                        (UnifiedField(identity, "assembly") is not string reviewedAssembly ||
                            UnifiedEquals(reviewedAssembly, UnifiedField(packageMetadata, "assembly")));
                    bool invalidLoaderRequirements = false;
                    var loaderRequirements = verifiedPackageMetadata
                        ? ReadLoaderRequirements(packageMetadata, out invalidLoaderRequirements) : null;
                    string author = UnifiedField(identity, "author") ?? UnifiedField(row, "author");
                    string declaredName = UnifiedField(identity, "name");
                    var releaseIds = new DllPackage.CatalogReleaseIds(UnifiedLong(row, "repositoryId"),
                        UnifiedLong(release, "releaseId"), UnifiedLong(asset, "id"));
                    var package = ReadUnifiedPackageAsset(repo, tag, file, modVersion, asset, release, blocked, beta)
                        with { ReleaseIds = releaseIds };
                    entries.Add(new Entry(repo, file, name, modVersion, game, loader, !unsupported, blocked,
                        author, releaseDependencies, !companion && file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase),
                        status, tag, companion, Beta: beta)
                    {
                        UnifiedId = id, UnifiedAssembly = UnifiedField(identity, "assembly") ??
                            (verifiedPackageMetadata ? UnifiedField(packageMetadata, "assembly") : null),
                        InspectedAssetAssembly = verifiedPackageMetadata ? UnifiedField(packageMetadata, "assembly") : null,
                        UnifiedReleaseAsset = package,
                        PackageMembership = membership,
                        ArchiveAlternative = ReadArchiveAlternative(repo, tag, file, release, asset, package),
                        PackagePlanError = oversized
                            ? $"Package size is outside the supported range (maximum {DllPackage.MaxAssetBytes(file):N0} bytes)."
                            : package.Digest == null && expectedDigest != null
                            ? "The catalog package has conflicting or invalid SHA-256 evidence."
                            : membership == "publisherDeclaredMembers" && package.Companion == null
                                ? "The catalog does not provide a verified complete set of required package files."
                                : companion && membership is "singleReleaseAsset" or "publisherDeclaredIndependent"
                                    ? "The catalog declares both a standalone package and required companion files." : null,
                        RequiresDlc = release.TryGetProperty("requiresDlc", out var dlc) && dlc.ValueKind == JsonValueKind.True,
                        MinimumGame = UnifiedField(release, "minimumGame"),
                        MaximumGame = UnifiedField(release, "maximumGame"),
                        ResourceRoot = IsUnifiedDigest(package.Digest) && UnifiedField(release, "versionSource") == "melonInfo"
                            ? UnifiedField(release, "resourceRoot") : null,
                        GameVariants = ReadGamePackageVariants(repo, tag, release, blocked, beta, releaseIds),
                        OptionalDependencies = optionalDependencies.Length == 0 ? null : optionalDependencies,
                        UnifiedSelector = selector,
                        VerifiedPredecessors = verifiedPackageMetadata && IsUnifiedDigest(package.Digest)
                            ? ReadVerifiedPredecessors(release) : null,
                        StableFallbackFor = !beta && verifiedPackageMetadata && IsUnifiedDigest(package.Digest) &&
                            ModVersion.Parse(UnifiedField(release, "stableFallbackFor")) is ModVersion rejectedStable &&
                            !rejectedStable.IsPrerelease && rejectedStable > parsed ? rejectedStable : null,
                        VerifiedTagVersion = beta && parsed.IsPrerelease && verifiedPackageMetadata &&
                            IsUnifiedDigest(package.Digest) && UnifiedField(release, "versionSource") == "melonInfo" &&
                            ModVersion.Parse(UnifiedField(packageMetadata, "declaredVersion")) == parsed
                            ? ModVersion.Parse(UnifiedField(release, "releaseVersion")) : null,
                        UnverifiedRelease = ReadUnverifiedRelease(row, channel),
                        IdentityAliases = declaredName == null ? null : new[] { declaredName },
                        CatalogAliases = ManagerMod.MergeCatalogAliases(name, catalogAliases,
                            verifiedPackageMetadata ? new[] { declaredName, UnifiedField(packageMetadata, "assembly") } : null),
                        GitHubTag = tag, GitHubAsset = file, GitHubStable = beta ? null : modVersion,
                        GitHubDigest = UnifiedField(asset, "sha256"),
                        RecordedTestStatus = recordedStatus,
                        BuiltWithLoader = CatalogCompatibility.ParseVersion(verifiedPackageMetadata
                            ? UnifiedField(packageMetadata, "publisherBuildVersion") : UnifiedField(identity, "builtWithMelonLoader"))?.ToString(),
                        LoaderReference = verifiedPackageMetadata
                            ? CatalogCompatibility.ParseVersion(UnifiedField(packageMetadata, "assemblyReference"))?.ToString() : null,
                        InspectedAssemblyVersion = verifiedPackageMetadata &&
                            System.Version.TryParse(UnifiedField(packageMetadata, "assemblyVersion"), out var inspectedVersion)
                            ? inspectedVersion : null,
                        InspectedAssetHash = verifiedPackageMetadata ? inspectedDigest : null,
                        VerifiedContentMembers = verifiedPackageMetadata && IsUnifiedDigest(package.Digest) &&
                            UnifiedEquals(package.Digest, inspectedDigest) ? UnifiedNames(packageMetadata, "componentMembers") : null,
                        RequiredAssemblyVersions = verifiedPackageMetadata ? ReadRequiredAssemblyVersions(release, releaseDependencies) : null,
                        LoaderRequirements = loaderRequirements,
                        UnsupportedLoaderRequirement = invalidLoaderRequirements || verifiedPackageMetadata &&
                            packageMetadata.TryGetProperty("unsupportedRequirement", out var unsupportedLoader) &&
                            unsupportedLoader.ValueKind == JsonValueKind.True
                    });
                }
            }
            if (!entries.Exists(entry => entry.UnifiedId != null))
                throw new InvalidDataException("The unified catalog has no usable published versions.");
            return entries;
        }

        private static Dictionary<string, Version> ReadRequiredAssemblyVersions(JsonElement release, string[] dependencies)
        {
            if (!release.TryGetProperty("requiredAssemblyVersions", out var versions) || versions.ValueKind != JsonValueKind.Object)
                return null;
            var result = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
            foreach (string dependency in dependencies)
                if (versions.TryGetProperty(dependency, out var value) && value.ValueKind == JsonValueKind.String &&
                    Version.TryParse(value.GetString(), out var version))
                    result[dependency] = version;
            return result;
        }

        private static LoaderVersionRequirement[] ReadLoaderRequirements(JsonElement metadata, out bool invalid)
        {
            invalid = false;
            if (!metadata.TryGetProperty("requirements", out var values)) return null;
            if (values.ValueKind == JsonValueKind.Array && values.GetArrayLength() <= 32)
            {
                var result = new List<LoaderVersionRequirement>();
                foreach (var value in values.EnumerateArray())
                {
                    string kind = UnifiedField(value, "kind");
                    if (kind is "minimum" or "exact" &&
                        LoaderVersionRequirement.Parse(UnifiedField(value, "version"), kind == "exact") is { } requirement)
                        result.Add(requirement);
                    else invalid = true;
                }
                return result.ToArray();
            }
            invalid = true;
            return null;
        }

        private static string[] UnifiedNames(JsonElement element, string property, int maxLength = 100)
        {
            if (!element.TryGetProperty(property, out var list) || list.ValueKind != JsonValueKind.Array ||
                list.GetArrayLength() is 0 or > 64) return Array.Empty<string>();
            var names = new List<string>();
            foreach (var item in list.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is string name &&
                    name.Length > 0 && name.Length <= maxLength) names.Add(name);
            return names.ToArray();
        }

        private static string ReadUnverifiedRelease(JsonElement row, string channel)
        {
            if (!row.TryGetProperty("unverifiedReleases", out var releases) || releases.ValueKind != JsonValueKind.Object ||
                !releases.TryGetProperty(channel, out var candidate) || candidate.ValueKind != JsonValueKind.Object) return null;
            string tag = UnifiedField(candidate, "tag");
            string reason = UnifiedField(candidate, "reason");
            return string.IsNullOrWhiteSpace(tag) || tag.Length > 120 || reason?.Length > 400 ? null :
                $"Newer GitHub release {tag} could not be verified. {reason}";
        }

        private static VerifiedPredecessor[] ReadVerifiedPredecessors(JsonElement release)
        {
            if (!release.TryGetProperty("verifiedPredecessors", out var list) || list.ValueKind != JsonValueKind.Array ||
                list.GetArrayLength() is 0 or > 16) return null;
            var result = new List<VerifiedPredecessor>();
            foreach (var item in list.EnumerateArray())
            {
                string file = UnifiedField(item, "name"), tag = UnifiedField(item, "tag");
                string version = UnifiedField(item, "version"), digest = UnifiedField(item, "sha256");
                if (string.IsNullOrEmpty(file) || file != System.IO.Path.GetFileName(file) ||
                    !DllPackage.IsSupportedAssetSize(file, UnifiedLong(item, "size")) ||
                    ModVersion.Parse(version) == null || string.IsNullOrWhiteSpace(tag) || !IsUnifiedDigest(digest) ||
                    UnifiedLong(item, "assetId") <= 0 || UnifiedLong(item, "releaseId") <= 0) continue;
                bool standalone = item.TryGetProperty("standaloneDll", out var role) && role.ValueKind == JsonValueKind.True;
                result.Add(new(file, tag, version, digest, UnifiedLong(item, "releaseId"), UnifiedLong(item, "assetId"), standalone));
            }
            return result.Count == 0 ? null : result.ToArray();
        }

        private static long UnifiedLong(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetInt64(out long number) ? number : 0;

        private static DllPackage.Asset ReadUnifiedPackageAsset(string repo, string tag, string file, string version,
            JsonElement asset, JsonElement release, bool blocked, bool beta)
        {
            string digest = UnifiedAssetDigest(asset, out string provenance)?.ToUpperInvariant();
            string membership = UnifiedField(release, "packageMembership");
            var result = new DllPackage.Asset(version, digest, new Uri(UnifiedField(asset, "url")),
                asset.GetProperty("size").GetInt64(), null, CatalogBlocked: blocked, Prerelease: beta,
                HasCompanionAssets: membership is "publisherDeclaredMembers" or "requiresReview", MissingPublishedChecksum: digest == null)
                { HashSource = provenance, GitHubPrerelease = beta };
            if (membership == "publisherDeclaredMembers" && digest != null &&
                release.TryGetProperty("otherAssets", out var members))
                return result with { Companion = DllPackage.CatalogReleaseCompanion(repo, tag, file, digest, members) };
            return result;
        }

        internal static string UnifiedAssetDigest(JsonElement asset, out string provenance)
        {
            string github = UnifiedField(asset, "sha256");
            string expected = UnifiedField(asset, "expectedSha256");
            provenance = UnifiedField(asset, "hashSource");
            if (github != null)
            {
                if (!IsUnifiedDigest(github) || (expected != null && !UnifiedEquals(github, expected))) return null;
                provenance = "githubAssetDigest";
                return github;
            }
            if (provenance is not ("catalogSha256" or "publisherSha256") || !IsUnifiedDigest(expected) ||
                !asset.TryGetProperty("hashes", out var sources) || !UnifiedEquals(UnifiedField(sources, provenance), expected))
                return null;
            if (provenance == "catalogSha256" &&
                (!asset.TryGetProperty("communityCatalogHash", out var reviewed) || reviewed.ValueKind != JsonValueKind.True))
                return null;
            return expected;
        }

        internal static bool HasUnifiedPackagePlan(Entry entry) =>
            !IsManagerEntry(entry) && entry.UnifiedId != null && entry.Eligible && !entry.Blocked && entry.PackagePlanError == null &&
            (entry.PackageMembership is "singleReleaseAsset" or "publisherDeclaredIndependent" or "publisherDeclaredMembers" ||
                entry.PackageMembership == "singleModComponent" && DllPackage.IsComponentPath(entry.File) && !entry.RequiresMultipleFiles) &&
            entry.UnifiedReleaseAsset.Url != null && IsUnifiedDigest(entry.UnifiedReleaseAsset.Digest) &&
            (!entry.UnifiedReleaseAsset.HasCompanionAssets || entry.UnifiedReleaseAsset.Companion != null);

        private static DllPackage.Asset? ReadArchiveAlternative(string repo, string tag, string file,
            JsonElement release, JsonElement asset, DllPackage.Asset primary)
        {
            if (UnifiedField(release, "packageMembership") != "requiresReview" ||
                !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || primary.HashSource != "githubAssetDigest" ||
                primary.GitHubPrerelease || UnifiedLong(release, "releaseId") <= 0 || UnifiedLong(asset, "id") is not > 0 ||
                !release.TryGetProperty("otherAssets", out var assets) || assets.ValueKind != JsonValueKind.Array ||
                assets.GetArrayLength() != 1) return null;

            var candidate = assets[0];
            string name = UnifiedField(candidate, "name");
            long size = UnifiedLong(candidate, "size");
            if (name == null || !DllPackage.IsPackageArchive(name) || !ValidUnifiedAsset(repo, tag, name, candidate) ||
                !DllPackage.CanInspectReleaseAlternative(primary.Size, size) || UnifiedLong(candidate, "id") <= 0 ||
                UnifiedLong(candidate, "id") == UnifiedLong(asset, "id") ||
                UnifiedAssetDigest(candidate, out string provenance) is not string digest || provenance != "githubAssetDigest") return null;
            var url = new Uri(UnifiedField(candidate, "url"));
            if (DllPackage.PublishedReleaseTag(primary) != tag ||
                Uri.UnescapeDataString(url.Segments[^2].TrimEnd('/')) != tag ||
                Uri.UnescapeDataString(url.Segments[^1]) != name) return null;
            return new DllPackage.Asset(primary.Version, digest.ToUpperInvariant(), url, size, null)
            {
                HashSource = provenance,
                ReleaseIds = primary.ReleaseIds with { Asset = UnifiedLong(candidate, "id") }
            };
        }

        internal static string PreserveUnifiedPackageRestrictions(string json, List<Entry> entries, List<Entry> previous)
        {
            if (previous == null) return json;
            var byChannel = new Dictionary<(string Id, bool Beta), Entry>();
            foreach (var entry in previous)
                if (entry.UnifiedId != null && IsUnifiedDigest(entry.UnifiedReleaseAsset.Digest))
                    byChannel[(entry.UnifiedId, entry.Beta)] = entry;

            JsonNode root = null;
            var releases = new Dictionary<(string Id, bool Beta), JsonObject>();
            for (int index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                var key = (entry.UnifiedId, entry.Beta);
                if (entry.UnifiedId == null || !byChannel.TryGetValue(key, out var prior) ||
                    !UnifiedEquals(prior.Repository, entry.Repository) || prior.Tag != entry.Tag ||
                    prior.UnifiedReleaseAsset.Url != entry.UnifiedReleaseAsset.Url ||
                    prior.UnifiedReleaseAsset.Size != entry.UnifiedReleaseAsset.Size ||
                    !UnifiedEquals(prior.UnifiedReleaseAsset.Digest, entry.UnifiedReleaseAsset.Digest)) continue;

                // Retain verified restrictions for the same bytes. A refresh may
                // tighten them, but changing the asset requires fresh evidence.
                var restricted = entry with
                {
                    RequiresDlc = entry.RequiresDlc || prior.RequiresDlc,
                    MinimumGame = Stricter(entry.MinimumGame, prior.MinimumGame, minimum: true),
                    MaximumGame = Stricter(entry.MaximumGame, prior.MaximumGame, minimum: false)
                };
                bool reviewedPlan = HasUnifiedPackagePlan(prior) && entry.Eligible && !entry.Blocked &&
                    entry.PackagePlanError == null && ModVersion.Parse(entry.Version) == ModVersion.Parse(prior.Version) &&
                    (entry.UnifiedAssembly == null || prior.UnifiedAssembly == null ||
                     UnifiedEquals(entry.UnifiedAssembly, prior.UnifiedAssembly));
                bool restoreVariants = reviewedPlan && entry.GameVariants == null &&
                    prior.GameVariants is { Length: > 0 } &&
                    prior.PackageMembership is "singleReleaseAsset" or "publisherDeclaredIndependent" &&
                    entry.PackageMembership == "requiresReview";
                bool restoreRoot = reviewedPlan && entry.ResourceRoot == null && prior.ResourceRoot != null &&
                    entry.PackageMembership == prior.PackageMembership && HasUnifiedPackagePlan(entry);
                if (restricted == entry && !restoreVariants && !restoreRoot) continue;
                if (root == null)
                {
                    root = JsonNode.Parse(json);
                    foreach (var mod in root["mods"].AsArray())
                        if (mod["channels"] is JsonObject channels)
                        {
                            string id = (string)mod["id"];
                            if (channels["stable"] is JsonObject stable) releases[(id, false)] = stable;
                            if (channels["prerelease"] is JsonObject preview) releases[(id, true)] = preview;
                        }
                }
                if (!releases.TryGetValue(key, out var release)) continue;
                if (restoreVariants && !release.ContainsKey("gameVariants") &&
                    MatchesReviewedAlternatives(release, entry, prior.GameVariants))
                {
                    release["gameVariants"] = new JsonArray(Array.ConvertAll(prior.GameVariants,
                        variant => JsonNode.Parse(variant.Evidence.GetRawText())));
                    release["otherAssets"] = new JsonArray();
                    release["packageMembership"] = prior.PackageMembership;
                    restricted = restricted with
                    {
                        PackageMembership = prior.PackageMembership, RequiresMultipleFiles = false,
                        SingleDll = entry.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase),
                        UnifiedReleaseAsset = entry.UnifiedReleaseAsset with { HasCompanionAssets = false },
                        GameVariants = prior.GameVariants
                    };
                }
                if (restoreRoot && !release.ContainsKey("resourceRoot"))
                {
                    release["resourceRoot"] = prior.ResourceRoot;
                    release["versionSource"] = "melonInfo";
                    restricted = restricted with { ResourceRoot = prior.ResourceRoot };
                }
                if (restricted == entry) continue;
                if (restricted.RequiresDlc) release["requiresDlc"] = true;
                if (restricted.MinimumGame != null) release["minimumGame"] = restricted.MinimumGame;
                if (restricted.MaximumGame != null) release["maximumGame"] = restricted.MaximumGame;
                entries[index] = restricted;
            }
            return root?.ToJsonString() ?? json;

            static string Stricter(string current, string prior, bool minimum)
            {
                var oldBound = ModVersion.Parse(prior);
                if (oldBound == null) return current;
                var newBound = ModVersion.Parse(current);
                return current == null || newBound != null && (minimum ? oldBound > newBound : oldBound < newBound)
                    ? prior : current;
            }
        }

        private static bool MatchesReviewedAlternatives(JsonObject release, Entry entry, GamePackageVariant[] variants)
        {
            if (release["otherAssets"] is not JsonArray siblings || siblings.Count != variants.Length) return false;
            using var document = JsonDocument.Parse(siblings.ToJsonString());
            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var asset in document.RootElement.EnumerateArray())
            {
                string file = UnifiedField(asset, "name");
                if (!ValidUnifiedAsset(entry.Repository, entry.Tag, file, asset) || !matched.Add(file) ||
                    !Array.Exists(variants, variant => UnifiedEquals(variant.File, file) &&
                        variant.Asset.Url == new Uri(UnifiedField(asset, "url")) &&
                        variant.Asset.Size == asset.GetProperty("size").GetInt64() &&
                        UnifiedEquals(variant.Asset.Digest, UnifiedAssetDigest(asset, out _))))
                    return false;
            }
            return true;
        }

        private static bool IsManagerEntry(Entry entry) =>
            UnifiedEquals(entry.Repository, "gizlikodlar/TLDModManager") || UnifiedEquals(entry.File, "TldModManager.dll");

        internal static void VerifyUnifiedGameTarget(Entry entry, string runningGame)
        {
            if (!MatchesGameRange(runningGame, entry.MinimumGame, entry.MaximumGame))
                throw new IOException("This release asset is not verified for the running version of The Long Dark.");
        }

        private static bool MatchesGameRange(string gameVersion, string minimumGame, string maximumGame)
        {
            if (minimumGame == null && maximumGame == null) return true;
            var game = ModVersion.Parse(gameVersion);
            return game != null &&
                (minimumGame == null || ModVersion.Parse(minimumGame) is ModVersion minimum && !(game < minimum)) &&
                (maximumGame == null || ModVersion.Parse(maximumGame) is ModVersion maximum && !(game > maximum));
        }

        private static GamePackageVariant[] ReadGamePackageVariants(string repo, string tag, JsonElement release,
            bool blocked, bool beta, DllPackage.CatalogReleaseIds releaseIds)
        {
            if (!release.TryGetProperty("gameVariants", out var variants) || variants.ValueKind != JsonValueKind.Array ||
                variants.GetArrayLength() > 16) return null;
            var result = new List<GamePackageVariant>();
            foreach (var variant in variants.EnumerateArray())
            {
                if (variant.ValueKind != JsonValueKind.Object || !variant.TryGetProperty("asset", out var asset)) continue;
                string file = UnifiedField(asset, "name"), version = UnifiedField(variant, "version");
                string minimum = UnifiedField(variant, "minimumGame"), maximum = UnifiedField(variant, "maximumGame");
                if (minimum == null && maximum == null ||
                    minimum != null && ModVersion.Parse(minimum) == null ||
                    maximum != null && ModVersion.Parse(maximum) == null ||
                    !ValidUnifiedAsset(repo, tag, file, asset) ||
                    ModVersion.Parse(version) is not ModVersion actual || UnifiedAssetDigest(asset, out string provenance) is not string hash)
                    continue;
                variant.TryGetProperty("manualOnly", out var flag);
                if (flag.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False)) continue;
                var package = new DllPackage.Asset(version, hash.ToUpperInvariant(), new Uri(UnifiedField(asset, "url")),
                    asset.GetProperty("size").GetInt64(), null, CatalogBlocked: blocked, Prerelease: beta)
                    { HashSource = provenance, GitHubPrerelease = beta,
                        ReleaseIds = releaseIds with { Asset = UnifiedLong(asset, "id") } };
                result.Add(new(file, minimum, maximum, package, flag.ValueKind == JsonValueKind.True || actual.IsPrerelease != beta ||
                    !DllPackage.IsSupportedAssetSize(file, package.Size), variant.Clone()));
            }
            return result.ToArray();
        }

        internal static Entry SelectUnifiedGamePackage(Entry entry, string runningGame)
        {
            if (entry.GameVariants == null || entry.GameVariants.Length == 0)
            {
                VerifyUnifiedGameTarget(entry, runningGame);
                return entry;
            }
            bool primary = MatchesGameRange(runningGame, entry.MinimumGame, entry.MaximumGame);
            GamePackageVariant? selected = null;
            foreach (var variant in entry.GameVariants)
            {
                if (!MatchesGameRange(runningGame, variant.MinimumGame, variant.MaximumGame)) continue;
                if (primary || selected.HasValue) throw new IOException("Multiple release variants match the running game version.");
                selected = variant;
            }
            if (primary) return entry;
            if (selected is not GamePackageVariant alternative || alternative.ManualOnly)
                throw new IOException("No verified automatic variant is available for this game version. See the publisher's releases.");
            return entry with { File = alternative.File, Version = alternative.Asset.Version, UnifiedReleaseAsset = alternative.Asset,
                MinimumGame = alternative.MinimumGame, MaximumGame = alternative.MaximumGame, ResourceRoot = null,
                SingleDll = alternative.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase), RequiresMultipleFiles = false,
                GitHubDigest = alternative.Asset.HashSource == "githubAssetDigest" ? alternative.Asset.Digest : null };
        }

        internal static DllPackage.PackageSourceReceipt VerifiedPackageSource(Entry candidate, DllPackage.Asset asset,
            string repository, string file, string digest, string canonicalId = null)
        {
            var ids = candidate.UnifiedReleaseAsset.ReleaseIds;
            string tag = DllPackage.PublishedReleaseTag(asset);
            if (!ids.Complete || candidate.UnifiedId == null || tag == null || candidate.Tag != tag ||
                !UnifiedEquals(candidate.File, file) || !IsUnifiedDigest(asset.Digest) ||
                !UnifiedEquals(asset.PackageDigest, digest) ||
                !UnifiedEquals(candidate.UnifiedReleaseAsset.PackageDigest, digest) ||
                candidate.Experimental != asset.Prerelease ||
                (canonicalId != candidate.UnifiedId || asset.Url != candidate.UnifiedReleaseAsset.Url) &&
                    (asset.ReleaseIds.Release != ids.Release || asset.ReleaseIds.Asset != ids.Asset ||
                        asset.ReleaseIds.Repository > 0 && asset.ReleaseIds.Repository != ids.Repository))
                return null;
            return new DllPackage.PackageSourceReceipt
            {
                Repository = repository, Tag = tag, Asset = file, Digest = digest, CatalogId = candidate.UnifiedId,
                RepositoryId = ids.Repository, ReleaseId = ids.Release, AssetId = ids.Asset, Experimental = asset.Prerelease
            };
        }

        private static string UnifiedField(JsonElement value, string name) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
            field.ValueKind == JsonValueKind.String && field.GetString() is string text && text.Length <= 512 ? text : null;

        private static bool IsUnifiedDigest(string value)
        {
            if (value?.Length != 64) return false;
            foreach (char digit in value)
                if (!Uri.IsHexDigit(digit)) return false;
            return true;
        }

        internal static bool ValidUnifiedAsset(string repo, string tag, string file, JsonElement asset)
        {
            if (string.IsNullOrWhiteSpace(tag) || string.IsNullOrWhiteSpace(file) || file.IndexOfAny(new[] {'/', '\\', ':'}) >= 0 ||
                file != Path.GetFileName(file) || !Uri.TryCreate(UnifiedField(asset, "url"), UriKind.Absolute, out var url) ||
                url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.IdnHost != "github.com" ||
                url.Query.Length != 0 || url.Fragment.Length != 0 || url.UserInfo.Length != 0 ||
                !asset.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number ||
                !size.TryGetInt64(out long bytes) || bytes <= 0) return false;
            return string.Equals(Uri.UnescapeDataString(url.AbsolutePath),
                "/" + repo + "/releases/download/" + tag + "/" + file, StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasOrigin(JsonElement origins, string expected)
        {
            if (origins.ValueKind != JsonValueKind.Array) return false;
            foreach (var origin in origins.EnumerateArray())
                if (origin.ValueKind == JsonValueKind.String && origin.GetString() == expected) return true;
            return false;
        }

        private static string UnifiedTestStatus(JsonElement evidence)
        {
            string status = UnifiedField(evidence, "status");
            if (status is "Working" or "Not Working" or "Not Tested") return status;
            if (evidence.ValueKind == JsonValueKind.Object && evidence.TryGetProperty("working", out var working))
                return working.ValueKind switch
                {
                    JsonValueKind.True => "Working",
                    JsonValueKind.False => "Not Working",
                    _ => null
                };
            return null;
        }

        private static (string Game, string Loader, string Status, string RecordedStatus) UnifiedCompatibility(JsonElement row, ModVersion version,
            JsonElement release = default)
        {
            if (release.ValueKind == JsonValueKind.Object)
            {
                var currentGame = CatalogCompatibility.ParseVersion(GameVersion);
                if (currentGame != null && release.TryGetProperty("compatibilityHistory", out var scoped) &&
                    scoped.ValueKind == JsonValueKind.Array)
                {
                    JsonElement matching = default, matchingLoader = default;
                    foreach (var item in scoped.EnumerateArray())
                        if (CatalogCompatibility.ParseVersion(UnifiedField(item, "game")) == currentGame)
                        {
                            matching = item;
                            if (CatalogCompatibility.SameTestedLoaderRelease(UnifiedField(item, "loader"), LoaderVersion))
                                matchingLoader = item;
                        }
                    if (matchingLoader.ValueKind != JsonValueKind.Undefined) return Read(matchingLoader);
                    if (matching.ValueKind != JsonValueKind.Undefined) return Read(matching);
                }
                if (release.TryGetProperty("compatibility", out var published) && published.ValueKind == JsonValueKind.Object)
                    return Read(published);
            }
            if (row.TryGetProperty("compatibility", out var current) && ModVersion.Parse(UnifiedField(current, "version")) == version)
                return Read(current);
            if (row.TryGetProperty("compatibilityHistory", out var history) && history.ValueKind == JsonValueKind.Array)
                foreach (var item in history.EnumerateArray())
                    if (UnifiedField(item, "source") != "developerRepository" &&
                        ModVersion.Parse(UnifiedField(item, "version")) == version) return Read(item);
            return (null, null, "Unknown", null);

            static (string, string, string, string) Read(JsonElement item)
            {
                string game = UnifiedField(item, "game"), status = UnifiedTestStatus(item);
                return (game, UnifiedField(item, "loader"), CatalogCompatibility.ClassifyTest(status, game, GameVersion), status);
            }
        }

        internal static Result ResolveUnified(ModRow row, CatalogReport snapshot, string defer)
        {
            var stamp = row.FileStamp;
            long revision = SourceRevision(row);
            string bound = IsManagerRow(row) ? "gizlikodlar/TLDModManager" : GetBinding(row) ?? row.Content?.Repository;
            var options = Options(row, bound);
            Result ResultFor(string repository, string error) =>
                new(row, repository, "Unified Catalog", new(), error) { Revision = revision, ObservedFile = stamp };
            if (!IsManagerRow(row) && IsDisconnected(row)) return ResultFor(null, SourceDisconnected);
            if (defer != null) return ResultFor(bound, defer);
            if (ModVersion.Parse(row.Version) is not ModVersion current) return ResultFor(bound, InstalledVersionUnsupported);
            if (snapshot.Statistics.Stale) return ResultFor(bound, DiscoveryCatalogUnavailable);
            var match = MatchUnifiedUpdate(row, options, snapshot.Entries, out var exact, out var receipt);
            bool experimental = !IsManagerRow(row) && (current.IsPrerelease || exact.Experimental || receipt?.Experimental == true);
            if (experimental && (exact.UnifiedId != null || match.UnifiedId != null) &&
                !(ModVersion.Parse(match.Version) > current))
            {
                bool verifiedReinstall = exact.Experimental && HasVerifiedReinstallPackage(exact, receipt);
                var installedAsset = exact.UnifiedReleaseAsset with { MatchesInstalled = true };
                return ResultFor(exact.Repository ?? match.Repository ?? bound, null) with
                {
                    Assets = verifiedReinstall || exact.Experimental && HasUnifiedPackagePlan(exact)
                        ? new() { installedAsset } : new(),
                    UnifiedPackage = verifiedReinstall ? exact with { UnifiedReleaseAsset = installedAsset } : null,
                    CatalogIdentity = exact.UnifiedId == null ? null : exact,
                    CatalogVersion = exact.Version ?? match.Version,
                    VersionSource = exact.Experimental || receipt?.Experimental == true
                        ? "Unified Catalog / verified installed prerelease" : "Unified Catalog / stable release",
                    InstalledPrereleaseOnly = true
                };
            }
            if (match.UnifiedId == null) return ResultFor(bound, DiscoverySourceUnverified);
            var catalogResult = ResultFor(match.Repository, null) with
            {
                CatalogVersion = match.Version,
                VersionSource = "Unified Catalog / GitHub release"
            };
            bool verifiedRepository = receipt != null && receipt.RepositoryId == match.UnifiedReleaseAsset.ReleaseIds.Repository;
            bool pinned = HasUnifiedPackagePlan(match) && !row.ManagedPlugin &&
                (verifiedRepository || (bound == null ? CanUpdateDiscovered(row, match) : UnifiedEquals(bound, match.Repository)));
            bool matchesInstalled = exact.UnifiedId == match.UnifiedId && !exact.Experimental && exact.Tag == match.Tag ||
                UnifiedInstalledMatchesPublished(row, match) || UnifiedInstalledMatchesArchive(row, match) ||
                OwnsReviewedStandalone(match, row, recheckOwnership: true);
            if (!IsManagerRow(row))
            {
                bool verifiedIdentity = verifiedRepository || matchesInstalled || exact.UnifiedId == match.UnifiedId ||
                    match.VerifiedPredecessors != null && MatchesLegacyStandaloneSource(row, match, options) ||
                    HasVerifiedInstalledBinding(row, options);
                bool publishedHash = IsUnifiedDigest(match.UnifiedReleaseAsset.Digest);
                string error = match.UnverifiedRelease ?? match.PackagePlanError;
                if (error == null && (match.Blocked || !match.Eligible)) error = DiscoveryPackageUnsupported;
                if (error == null && !publishedHash) error = DiscoveryChecksumUnavailable;
                if (error == null && (!verifiedIdentity || !matchesInstalled && ModVersion.Parse(match.Version) == current))
                    error = DiscoverySourceUnverified;
                if (error != null)
                {
                    bool identified = verifiedIdentity ||
                        MatchRecordedCatalogSource(row, options, snapshot.Entries, match).UnifiedId != null;
                    return identified ? catalogResult with { Error = error, CatalogIdentity = match } : ResultFor(bound, error);
                }
            }
            else if (match.UnverifiedRelease != null || match.PackagePlanError != null || match.Blocked || !match.Eligible)
                return ResultFor(match.Repository, match.UnverifiedRelease ?? match.PackagePlanError ?? DiscoveryPackageUnsupported);
            return catalogResult with
            {
                CatalogIdentity = match,
                GitHubConfirmsCurrent = !match.Experimental && matchesInstalled,
                CatalogDiscovery = bound == null && !verifiedRepository ? match : null,
                UnifiedPackage = pinned ? match : null,
                Assets = pinned ? new List<DllPackage.Asset> { match.UnifiedReleaseAsset } : new()
            };
        }

        internal static Entry MatchCatalogOnlyConnection(ModRow row, SourceOptions options, string tag, List<Entry> entries,
            out Entry selected)
        {
            selected = MatchUnified(row, options with { Prereleases = false }, entries);
            if (IsManagerRow(row) || selected.UnifiedId == null || selected.UnifiedReleaseAsset.Digest != null ||
                selected.UnverifiedRelease != null || tag != null && selected.Tag != tag)
                return default;
            return MatchRecordedCatalogSource(row, options, entries, selected);
        }

        private static Entry MatchRecordedCatalogSource(ModRow row, SourceOptions options, List<Entry> entries, Entry candidate)
        {
            if (options.Repository == null || candidate.UnifiedId == null || !candidate.UnifiedReleaseAsset.ReleaseIds.Complete ||
                !UnifiedEquals(options.Repository, candidate.Repository) || !UnifiedEquals(options.Asset, candidate.File) ||
                string.IsNullOrEmpty(row.Path) || row.ManagedPlugin)
                return default;

            try
            {
                string digest = DllPackage.DiscoveryDigest(row.Path);
                var selector = InstallReceipt(row, digest);
                if (!UnifiedEquals(selector.Repository, options.Repository) || !UnifiedEquals(selector.Asset, options.Asset))
                    return default;
                var package = DllPackage.OwnedArchive(row) ?? DllPackage.ReadInstalledFlat(row);
                string installedTag = package?.PublishedTag ?? DllPackage.ReadOwnedStandaloneTag(row, digest);
                if (installedTag == null || selector.PublishedTag != null && selector.PublishedTag != installedTag ||
                    package != null && !DllPackage.VerifyOwnedArchiveMembers(row, package, CancellationToken.None))
                    return default;
                if (row.ContentOnly ? !UnifiedEquals(row.Content?.Repository, candidate.Repository) :
                    string.IsNullOrEmpty(candidate.InspectedAssetAssembly) ||
                    !UnifiedEquals(row.RepositoryIdentity?.Assembly, candidate.InspectedAssetAssembly))
                    return default;
                string prefix = selector.TagPrefix ?? "";
                if (!installedTag.StartsWith(prefix, StringComparison.Ordinal) ||
                    !candidate.Tag.StartsWith(prefix, StringComparison.Ordinal) ||
                    entries.Exists(other => other.UnifiedId != null && other.UnifiedId != candidate.UnifiedId &&
                        UnifiedEquals(other.Repository, candidate.Repository) &&
                        (UnifiedEquals(other.File, selector.Asset) || UnifiedEquals(other.UnifiedSelector, selector.Asset)) &&
                        other.Tag.StartsWith(prefix, StringComparison.Ordinal)))
                    return default;
                if (installedTag == candidate.Tag &&
                    (ModVersion.Parse(row.Version) != ModVersion.Parse(candidate.Version) ||
                    candidate.InspectedAssetHash != null &&
                    !UnifiedEquals(package?.ArchiveHash ?? digest, candidate.InspectedAssetHash)))
                    return default;
                return candidate;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            { return default; }
        }

        internal static Entry MatchUnifiedUpdate(ModRow row, SourceOptions options, List<Entry> entries,
            out Entry exact, out DllPackage.PackageSourceReceipt receipt)
        {
            exact = default;
            receipt = null;
            if (IsManagerRow(row) || string.IsNullOrEmpty(row.Path))
                return MatchUnified(row, options with { Prereleases = false }, entries);
            bool configured = TryGetConfiguredBinding(row, out string configuredRepository);
            if (configured && configuredRepository == null) return default;
            try
            {
                receipt = DllPackage.ReadVerifiedPackageSource(row, DllPackage.DiscoveryDigest(row.Path), configuredRepository);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { receipt = null; }

            // A legacy selector can predate the current installation. Use verified package
            // identity for discovery while retaining an explicit repository selection.
            if (receipt != null && configured && !UnifiedEquals(receipt.Asset, options.Asset))
                receipt = null;
            if (receipt != null && !configured)
                options = new SourceOptions(receipt.Repository, receipt.Asset, "", false);
            if (options.Repository == null)
                return MatchUnified(row, options with { Prereleases = false }, entries);

            var installed = receipt != null ? options with { PublishedTag = receipt.Tag } :
                options.PublishedTag != null ? options : InstallReceipt(row);
            string catalogId = receipt?.CatalogId;
            bool publishedTagPresent = false;
            foreach (var candidate in entries)
            {
                if (receipt != null && candidate.UnifiedId == receipt.CatalogId && candidate.Tag == receipt.Tag)
                    publishedTagPresent = true;
                if (candidate.UnifiedId == null || candidate.Tag != installed.PublishedTag ||
                    !UnifiedEquals(candidate.File, installed.Asset) ||
                    !UnifiedEquals(installed.Repository, options.Repository) || !UnifiedEquals(installed.Asset, options.Asset) ||
                    ModVersion.Parse(candidate.Version) != ModVersion.Parse(row.Version) ||
                    !IsUnifiedDigest(candidate.UnifiedReleaseAsset.Digest)) continue;
                bool verified = MatchesStoredRelease(candidate, receipt);
                if (!verified && (receipt != null || !UnifiedEquals(candidate.Repository, installed.Repository) ||
                    !UnifiedInstalledMatchesPublished(row, candidate) && !UnifiedInstalledMatchesArchive(row, candidate) &&
                    !OwnsReviewedStandalone(candidate, row, recheckOwnership: true))) continue;
                if (exact.UnifiedId != null && (exact.UnifiedId != candidate.UnifiedId || exact.Experimental != candidate.Experimental))
                {
                    exact = default;
                    receipt = null;
                    return default;
                }
                exact = candidate;
                catalogId = candidate.UnifiedId;
            }
            if (publishedTagPresent && exact.UnifiedId == null)
            {
                receipt = null;
                return default;
            }
            return MatchUnified(row, options with { Prereleases = false }, entries, requiredId: catalogId,
                installedSource: receipt, verifiedInstalledRelease: exact);
        }

        private static bool MatchesStoredRelease(Entry candidate, DllPackage.PackageSourceReceipt receipt)
        {
            var asset = candidate.UnifiedReleaseAsset;
            var ids = asset.ReleaseIds;
            return receipt != null && candidate.UnifiedId == receipt.CatalogId && candidate.Tag == receipt.Tag &&
                UnifiedEquals(candidate.File, receipt.Asset) && ids.Complete && receipt.RepositoryId == ids.Repository &&
                receipt.ReleaseId == ids.Release && receipt.AssetId == ids.Asset &&
                receipt.Experimental == candidate.Experimental && IsUnifiedDigest(asset.Digest) &&
                UnifiedEquals(receipt.Digest, asset.PackageDigest);
        }

        internal static bool HasVerifiedReinstallPackage(Entry candidate, DllPackage.PackageSourceReceipt receipt) =>
            MatchesStoredRelease(candidate, receipt) && candidate.Eligible && !candidate.Blocked &&
            candidate.PackagePlanError == null && candidate.UnifiedReleaseAsset.Url != null &&
            (!candidate.UnifiedReleaseAsset.HasCompanionAssets || candidate.UnifiedReleaseAsset.Companion != null);

        private static bool UnifiedInstalledMatchesPublished(ModRow row, Entry candidate)
        {
            if (!candidate.SingleDll || !IsUnifiedDigest(candidate.GitHubDigest) ||
                !UnifiedEquals(candidate.GitHubDigest, candidate.UnifiedReleaseAsset.Digest) ||
                !UnifiedEquals(row.File, candidate.File) || !DllPackage.SupportsStandaloneLocation(row) ||
                row.ManagedFlatPackage || row.HasUnverifiedGeneratedComponents || row.ComponentActivationMismatch ||
                ModVersion.Parse(row.Version) != ModVersion.Parse(candidate.Version))
                return false;
            try { return UnifiedEquals(DllPackage.DiscoveryDigest(row.Path), candidate.GitHubDigest); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }

        internal static bool MatchesOwnedStandalonePredecessor(ModRow row, Entry candidate, SourceOptions installed, string digest)
        {
            var ids = candidate.UnifiedReleaseAsset.ReleaseIds;
            if (!ids.Complete || !HasUnifiedPackagePlan(candidate) || candidate.Experimental || candidate.Blocked ||
                !candidate.SingleDll || candidate.Plugin || candidate.RequiresMultipleFiles ||
                candidate.VerifiedPredecessors == null || !IsUnifiedDigest(candidate.GitHubDigest) ||
                !UnifiedEquals(candidate.GitHubDigest, candidate.UnifiedReleaseAsset.Digest) ||
                !UnifiedEquals(candidate.Repository, installed.Repository) ||
                !UnifiedEquals(candidate.File, installed.Asset) || !UnifiedEquals(candidate.File, row.File) ||
                !UnifiedEquals(candidate.InspectedAssetAssembly, row.RepositoryIdentity?.Assembly) ||
                string.IsNullOrEmpty(candidate.InspectedAssetAssembly) ||
                ManagerMod.NormalizeCatalogName(row.Name ?? "") != ManagerMod.NormalizeCatalogName(candidate.Name) ||
                ModVersion.Parse(row.Version) is not ModVersion current || current.IsPrerelease ||
                !(ModVersion.Parse(candidate.Version) > current)) return false;

            string tag = DllPackage.ReadOwnedStandaloneTag(row, digest);
            if (tag == null || installed.PublishedTag != null && installed.PublishedTag != tag) return false;
            bool matched = false;
            foreach (var prior in candidate.VerifiedPredecessors)
            {
                if (!prior.StandaloneDll || prior.ReleaseId == ids.Release || prior.AssetId == ids.Asset ||
                    prior.Tag != tag || prior.Tag == candidate.Tag || !UnifiedEquals(prior.File, installed.Asset) ||
                    !UnifiedEquals(prior.Digest, digest) || ModVersion.Parse(prior.Version) != current) continue;
                if (matched) return false;
                matched = true;
            }
            return matched;
        }
        private static bool UnifiedInstalledMatchesArchive(ModRow row, Entry candidate)
        {
            bool split = candidate.UnifiedReleaseAsset.Companion.HasValue;
            bool content = DllPackage.IsComponentPath(candidate.File);
            if ((!split && !content && !DllPackage.IsPackageArchive(candidate.File)) ||
                !IsUnifiedDigest(candidate.GitHubDigest) ||
                !UnifiedEquals(candidate.GitHubDigest, candidate.UnifiedReleaseAsset.Digest) ||
                !IsUnifiedDigest(candidate.UnifiedReleaseAsset.PackageDigest) ||
                ModVersion.Parse(row.Version) != ModVersion.Parse(candidate.Version)) return false;
            try
            {
                var package = DllPackage.OwnedArchive(row) ?? DllPackage.ReadInstalledFlat(row);
                return package != null && package.SplitRelease == split && (!content || package.Content != null && package.Flat) &&
                    UnifiedEquals(package.Main, row.File) &&
                    ModVersion.Parse(package.Version) == ModVersion.Parse(row.Version) &&
                    (package.PublishedTag == null || package.PublishedTag == candidate.Tag) &&
                    UnifiedEquals(package.ArchiveHash, candidate.UnifiedReleaseAsset.PackageDigest) &&
                    DllPackage.VerifyOwnedArchiveMembers(row, package, CancellationToken.None);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            { return false; }
        }

        private static string UnifiedPublisherKey(string value) =>
            string.Concat(Array.FindAll((value ?? "").ToCharArray(), c => c != '-' && c != '_' && !char.IsWhiteSpace(c)));

        private static readonly Regex AssetVersionSuffix = new(
            @"[._ -]v?[0-9]+(?:\.[0-9]+){1,3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool IsVersionedAssetSuccessor(string prior, string candidate)
        {
            if (string.IsNullOrEmpty(prior) || string.IsNullOrEmpty(candidate) ||
                UnifiedEquals(prior, candidate) || !UnifiedEquals(Path.GetExtension(prior), Path.GetExtension(candidate))) return false;
            var oldVersion = AssetVersionSuffix.Match(Path.GetFileNameWithoutExtension(prior));
            var newVersion = AssetVersionSuffix.Match(Path.GetFileNameWithoutExtension(candidate));
            return oldVersion.Success && newVersion.Success && oldVersion.Index > 0 && newVersion.Index > 0 &&
                UnifiedEquals(prior[..oldVersion.Index], candidate[..newVersion.Index]);
        }

        internal static Entry MatchUnified(ModRow row, SourceOptions options, List<Entry> entries,
            bool installedPreviewOnly = false, string requiredId = null, bool installedVersionOnly = false,
            DllPackage.PackageSourceReceipt installedSource = null, Entry verifiedInstalledRelease = default)
        {
            Entry selected = default;
            foreach (var candidate in entries)
            {
                bool matchingRepositoryId = installedSource != null &&
                    installedSource.RepositoryId == candidate.UnifiedReleaseAsset.ReleaseIds.Repository;
                if (candidate.UnifiedId == null || (requiredId != null && candidate.UnifiedId != requiredId) ||
                    (options.Repository != null && !UnifiedEquals(options.Repository, candidate.Repository) && !matchingRepositoryId) ||
                    (installedSource != null && !matchingRepositoryId) ||
                    (installedSource != null && candidate.Tag == installedSource.Tag &&
                        UnifiedEquals(candidate.File, installedSource.Asset) && candidate != verifiedInstalledRelease) ||
                    (installedVersionOnly ? ModVersion.Parse(candidate.Version) != ModVersion.Parse(row.Version) :
                    installedPreviewOnly ? !candidate.Beta || candidate.Blocked ||
                        ModVersion.Parse(candidate.Version) != ModVersion.Parse(row.Version) :
                        candidate.Experimental && (!options.Prereleases || IsManagerRow(row))) ||
                    (!string.IsNullOrEmpty(options.TagPrefix) && !candidate.Tag.StartsWith(options.TagPrefix, StringComparison.Ordinal) &&
                        candidate != verifiedInstalledRelease) ||
                    (options.AliasTag != null && !DllPackage.IsLatestAlias(options.AliasTag) && candidate.Tag != options.AliasTag))
                    continue;
                string author = row.RepositoryIdentity?.Author ?? row.Content?.Author;
                bool name = ManagerMod.NormalizeCatalogName(row.Name ?? "") == ManagerMod.NormalizeCatalogName(candidate.Name) ||
                    candidate.IdentityAliases != null && Array.Exists(candidate.IdentityAliases, item => UnifiedEquals(row.Name, item));
                bool asset = UnifiedEquals(candidate.File, options.Asset) || UnifiedEquals(candidate.UnifiedSelector, options.Asset);
                bool assembly = !string.IsNullOrEmpty(candidate.UnifiedAssembly) &&
                    UnifiedEquals(candidate.UnifiedAssembly, row.RepositoryIdentity?.Assembly);
                if (IsManagerRow(row))
                {
                    if (!UnifiedEquals(candidate.Repository, "gizlikodlar/TLDModManager") ||
                        !UnifiedEquals(candidate.File, "TldModManager.dll")) continue;
                }
                else
                {
                    bool exactAuthor = ManagerMod.MatchesCatalogAuthor(candidate.Author, author);
                    // The name pattern only establishes continuity after source, publisher and DLL identity agree.
                    if (!asset && options.Repository != null && name && exactAuthor && assembly &&
                        candidate.InspectedAssetAssembly != null &&
                        UnifiedEquals(row.RepositoryIdentity?.Assembly, candidate.InspectedAssetAssembly) &&
                        IsUnifiedDigest(candidate.GitHubDigest))
                        asset = (candidate.VerifiedPredecessors != null &&
                            Array.Exists(candidate.VerifiedPredecessors, previous => UnifiedEquals(previous.File, options.Asset))) ||
                            IsVersionedAssetSuccessor(options.Asset, candidate.File);
                    if (!asset && (options.Repository != null || !assembly)) continue;
                    string publisherKey = UnifiedPublisherKey(candidate.Author);
                    bool equivalentPublisher = publisherKey.Length > 0 &&
                        UnifiedEquals(publisherKey, UnifiedPublisherKey(author));
                    bool boundAsset = options.Repository != null && asset;
                    bool archiveProof = boundAsset && (exactAuthor || equivalentPublisher) &&
                        (installedPreviewOnly || !name || !exactAuthor) && UnifiedInstalledMatchesArchive(row, candidate);
                    bool alias = !name && exactAuthor && asset && assembly && candidate.MatchesCatalogName(row.Name);
                    bool dllProof = (boundAsset && name && (installedPreviewOnly || !exactAuthor) || alias) &&
                        UnifiedInstalledMatchesPublished(row, candidate);
                    bool verifiedSource = asset && (matchingRepositoryId && requiredId == candidate.UnifiedId ||
                        verifiedInstalledRelease.UnifiedId == candidate.UnifiedId &&
                        UnifiedEquals(verifiedInstalledRelease.Repository, candidate.Repository));
                    if (!verifiedSource && installedSource == null && !exactAuthor && name && assembly && boundAsset &&
                        candidate.VerifiedPredecessors != null && !installedPreviewOnly)
                        verifiedSource = MatchesLegacyStandaloneSource(row, candidate, options);
                    if (installedPreviewOnly ? !archiveProof && !dllProof :
                        (!name || !exactAuthor) && !archiveProof && !dllProof && !verifiedSource) continue;
                }
                if (selected.UnifiedId != null && selected.UnifiedId != candidate.UnifiedId)
                    return default;
                if (selected.UnifiedId == null || ModVersion.Parse(candidate.Version) > ModVersion.Parse(selected.Version))
                    selected = candidate;
            }
            return selected;
        }

        private static bool MatchesLegacyStandaloneSource(ModRow row, Entry candidate, SourceOptions options)
        {
            var installed = InstallReceipt(row);
            if (!UnifiedEquals(options.Repository, installed.Repository) || !UnifiedEquals(options.Asset, installed.Asset))
                return false;
            try { return MatchesOwnedStandalonePredecessor(row, candidate, installed, DllPackage.DiscoveryDigest(row.Path)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        }
    }
}
