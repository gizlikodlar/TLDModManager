using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private long addActivityId;

        private void AddWork<T>(Func<CancellationToken, Task<T>> work, Action<T> finish, Action<T> discard = null, Action<Exception> onFailure = null,
            CancellationTokenSource preparation = null)
        {
            int request = ++addRequest;
            var token = preparation?.Token ?? shutdown.Token;
            addBusy = true;
            addLoading = LoadingState.Begin();
            addMessage = default;
            long activityId = addActivityId = StartLauncherActivity(DetailsActivity);
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await work(token);
                    operationEvents.Enqueue(() =>
                    {
                        bool cancelled = FinishAddWork(request, preparation, token);
                        bool succeeded = false;
                        try
                        {
                            if (cancelled) discard?.Invoke(result);
                            else
                            {
                                finish(result);
                                succeeded = result is not null && addLoading.Phase != LoadingPhase.Failed;
                            }
                        }
                        finally { FinishLauncherActivity(activityId, succeeded); }
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        FinishLauncherActivity(activityId, false);
                        if (FinishAddWork(request, preparation, token))
                        {
                            (error as DllPackage.ArchiveVariantRequired)?.Archive?.Dispose();
                            return;
                        }
                        addLoading = LoadingState.Failed;
                        addMessage = OperationError(error);
                        if (onFailure == null) ReportLauncherMessage(addMessage.Text, addMessage.Kind);
                        onFailure?.Invoke(error);
                        LoggerInstance.Warning("Add Mod: " + error.Message);
                    });
                }
            });
        }

        private bool FinishAddWork(int request, CancellationTokenSource preparation, CancellationToken token)
        {
            preparation?.Dispose();
            if (request != addRequest) return true;
            if (catalogPreparation == preparation) catalogPreparation = null;
            catalogDownload = null;
            addBusy = false;
            addLoading = token.IsCancellationRequested ? default : LoadingState.Complete();
            return token.IsCancellationRequested;
        }

        private volatile bool choosingInstallFile;

        private void ReadFileForInstall()
        {
            string selectedFile = null;
            choosingInstallFile = true;
            PrepareInstallWithDependencies(async (inventory, token) =>
            {
                string path;
                try { path = DllPackage.PickDll(includeZip: true, cancellation: token); }
                finally { choosingInstallFile = false; }
                if (path.Length == 0) return default;
                selectedFile = Path.GetFileName(path);
                try
                {
                    if (DllPackage.IsPackageArchive(path))
                        return (await StageZipInstall(DllPackage.LocalArchive(path), "Local file", inventory, token, planning: true))
                            with { SelectedFile = selectedFile, TestedLoader = "" };
                    var draft = (await StageInstall(selectedFile, DllPackage.ManualAsset(path), "Local file", inventory, token, planning: true))
                        with { SelectedFile = selectedFile, TestedLoader = "" };
                    try { return await MatchCachedLocalSource(draft, token).ConfigureAwait(false); }
                    catch { DiscardInstall(draft); throw; }
                }
                catch (Exception error)
                {
                    if (Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase))
                        DllPackage.AddDeclaredModDetails(error, path);
                    throw;
                }
            }, "Install from File", () => selectedFile);
        }

        private static async Task<InstallDraft> MatchCachedLocalSource(InstallDraft draft, CancellationToken token)
        {
            var policy = ReadCachedExtendedCatalog();
            var entries = policy.Entries;
            var matches = new List<ReleaseChecks.Entry>(entries);
            matches.AddRange(ReadCachedCollection());
            string canonicalDll = draft.Identity.Assembly + ".dll";
            matches.RemoveAll(entry => !entry.SingleDll || entry.Blocked || entry.RequiresMultipleFiles ||
                entry.CatalogError != null || entry.HasCatalogError || entry.Beta ||
                (entry.Tag != null && ModVersion.Parse(entry.Tag) != ModVersion.Parse(entry.Version) &&
                    !DllPackage.CanUseCatalogComponentRelease(entry)) ||
                !entry.MatchesCatalogName(draft.Identity.Name) ||
                (!SameName(entry.File, draft.File) && !SameName(entry.File, canonicalDll)) ||
                !MatchesCatalogAuthor(entry.Author, draft.Identity.Author) ||
                ReleaseChecks.Repository("https://github.com/" + entry.Repository) == null);
            if (matches.Count == 0) return draft;
            var match = matches[0];
            if (matches.Exists(entry => !SameName(entry.Repository, match.Repository) || !SameName(entry.File, match.File) ||
                (DllPackage.HasSeparateCatalogVersion(match) || DllPackage.HasSeparateCatalogVersion(entry)) &&
                (entry.Tag != match.Tag || ModVersion.Parse(entry.Version) != ModVersion.Parse(match.Version))))
                return draft;
            var installed = ModVersion.Parse(draft.Identity.Version);
            bool exact;
            string latest = null;
            bool previous = DllPackage.CachedMetadataOnly.Value;
            DllPackage.CachedMetadataOnly.Value = true;
            try
            {
                var assets = DllPackage.CanUseCatalogComponentRelease(match)
                    ? new List<DllPackage.Asset> { await DllPackage.CatalogComponentRelease(match, token).ConfigureAwait(false) }
                    : await DllPackage.History(match.Repository, match.File, token,
                        checkCompanionAssets: true).ConfigureAwait(false);
                exact = assets.Exists(asset => !asset.Prerelease && !asset.HasCompanionAssets &&
                    ModVersion.Parse(asset.Version) == installed && SameName(asset.Digest, draft.Hash));
                if (exact)
                    foreach (var asset in assets)
                        if (!asset.Prerelease && !asset.HasCompanionAssets &&
                            (latest == null || ModVersion.Parse(asset.Version) > ModVersion.Parse(latest)))
                            latest = asset.Version;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.Net.Http.HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
            {
                return draft;
            }
            finally { DllPackage.CachedMetadataOnly.Value = previous; }
            if (!exact) return draft;
            try { DllPackage.InstallTarget(match.File); }
            catch (IOException) { return draft; }
            var options = new ReleaseChecks.SourceOptions(match.Repository, match.File, "", false);
            var row = new ModRow(draft.Identity.Name, draft.Identity.Version, match.File, ModState.PendingRestart, draft.Path);
            var collection = matches.FindAll(entry => entry.Custom);
            latest = ReleaseChecks.ExtendedCatalogVersion(row, options, entries) ??
                ReleaseChecks.CatalogVersionFor(row, options, policy) ??
                ReleaseChecks.CustomCatalogVersion(row, options, collection) ?? latest;
            return draft with { Origin = match.Repository, File = match.File, ReleaseAsset = match.File, CachedVersion = latest,
                AliasTag = DllPackage.CanUseCatalogComponentRelease(match) ? match.Tag : null };
        }

        private void FindInstallAssets()
        {
            var repo = ReleaseChecks.Repository(addRepository);
            if (repo == null) { addMessage = new("Enter a GitHub repository URL.", MessageKind.Warning); return; }
            addAssets = null;
            addReleases = null;
            AddWork(token => DllPackage.AssetNames(repo, "", false, token), assets =>
            {
                fetchedRepository = repo;
                addAssets = assets;
                selectedAsset = null;
            });
        }

        private void FindInstallReleases()
        {
            string repo = fetchedRepository, file = selectedAsset;
            addReleases = null;
            addScroll = UnityEngine.Vector2.zero;
            AddWork(token => DllPackage.History(repo, file, token), releases =>
            {
                releases.Sort((left, right) => ModVersion.Parse(right.Version).CompareTo(ModVersion.Parse(left.Version)));
                addReleases = releases;
                if (releases.Count == 0) addMessage = new("No verifiable stable release for this DLL.", MessageKind.Warning);
            });
        }

        private static bool IsManagerCatalogEntry(ReleaseChecks.Entry entry) =>
            SameName(entry.Repository, "gizlikodlar/TLDModManager") &&
            SameName(entry.File, "TldModManager.dll") &&
            SameName(entry.Name, "TLD Mod Manager") &&
            SameName(entry.Author, "gizlikodlar");

        internal static bool MatchesCatalog(ModRow row, ReleaseChecks.Entry entry) =>
            IsManager(row) || SameName(entry.File, "TldModManager.dll")
                ? IsManager(row) && IsManagerCatalogEntry(entry) && SameName(row.Name, entry.Name)
                : row.Content != null || DllPackage.IsComponentPath(entry.File)
                ? row.ContentOnly && SameName(row.Content?.ArchiveAsset ?? row.File, entry.File) && (row.Content == null || SameName(row.Content.Repository, entry.Repository))
                : entry.Custom
                ? SameName(row.Name, entry.Name) && (!entry.SingleDll || SameName(row.File, entry.File))
                : entry.MatchesNormalizedCatalogName(NormalizeCatalogName(row.Name)) ||
                  (!string.IsNullOrEmpty(entry.File) && SameName(row.File, entry.File));


        private sealed class CatalogAssetUnavailable : IOException
        {
            internal CatalogAssetUnavailable(string reason) : base(reason) { }
        }

        private static string CatalogKey(ReleaseChecks.Entry entry) => entry.Repository + "|" + entry.File + "|" + entry.Version;

        private static string PresentCatalogVersion(string version) =>
            string.IsNullOrWhiteSpace(version) ? "Unknown" : version.Trim();

        internal static string CatalogUnavailable(ReleaseChecks.Entry entry) =>
            SameName(entry.File, "TldModManager.dll") ? "TLD Mod Manager updates through its verified self-update channel." :
            entry.UnverifiedRelease ??
            (
            entry.Blocked ? $"{entry.Name} is marked Not Working for The Long Dark {ReleaseChecks.GameVersion} in the community catalog." :
            entry.Repository == null ? "No GitHub release source is listed." :
            ModVersion.Parse(entry.Version) == null ? "No verifiable release version is listed." :
            KnownUnsupportedCatalogPackage(entry.File) ?? (entry.RequiresMultipleFiles &&
                entry.File?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) != true
                    ? "Catalog metadata lists multiple download files, but no verified package entry point is available." : null));

        internal static string KnownUnsupportedCatalogPackage(string file)
        {
            string extension = Path.GetExtension(file)?.ToLowerInvariant();
            return extension is ".tar" or ".gz" or ".bz2" or ".xz"
                ? $"Manual package structure: Standalone {extension} packages are not supported. Follow the publisher's installation instructions."
                : null;
        }

        private void PrepareCatalogInstall(ReleaseChecks.Entry entry, string variant = null, string variantDigest = null,
            bool versionSelected = false, DllPackage.VerifiedVariantArchive variantArchive = null)
        {
            var inventory = PendingInstallInventory();
            var entries = new List<ReleaseChecks.Entry>(compatibilityEntries);
            const bool extended = true;
            if (addBusy) { variantArchive?.Dispose(); return; }
            var progress = new CatalogDownloadProgress(entry, variant, variantDigest, versionSelected, variantArchive);
            catalogDownload = progress;
            catalogPreparation = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            var planned = UnavailableInstallDependencies();
            AddWork(async token =>
                {
                    using var retainedArchive = variantArchive;
                    return await FindCatalogInstallPlans(entry, inventory,
                        await DependencyCatalogEntries(entries, token, extended), planned, token, progress);
                }, options =>
                {
                    catalogInstallChoices = options.Choices;
                    catalogBlockedRelease = options.Blocked;
                    if (catalogInstallChoices.Count == 1 && options.Blocked == null &&
                        (progress.VersionSelected || !catalogInstallChoices[0].Experimental))
                        SelectCatalogInstall(catalogInstallChoices[0].Plan);
                }, options => DiscardCatalogChoices(options.Choices),
                error =>
                {
                    if (error is DllPackage.ArchiveVariantRequired choice && choice.Digest != null)
                    {
                        addMessage = default;
                        variantCatalogEntry = entry;
                        this.variantDigest = choice.Digest;
                        this.variantArchive = choice.Archive;
                        archiveVariantOptions = choice.Options;
                        SetArchiveVariantInstructions(choice.Instructions);
                    }
                    else ShowInstallFailure(entry.Name, error, entry,
                        retry: () => PrepareCatalogInstall(entry, variant, variantDigest, versionSelected));
                }, preparation: catalogPreparation);
        }

        private readonly record struct CatalogInstallChoice(InstallPlan Plan, string Label, string Compatibility,
            ReleaseChecks.Entry? Release = null)
        {
            internal string Version => Release?.Version ?? Plan.Items[^1].Identity.Version;
            internal bool Experimental => Release is ReleaseChecks.Entry entry ? entry.Experimental :
                Plan.Items[^1].CatalogPreviewTag != null || ModVersion.Parse(Version)?.IsPrerelease == true;
        }
        private List<CatalogInstallChoice> catalogInstallChoices;
        private readonly record struct BlockedCatalogRelease(string Version, Exception Cause);
        private BlockedCatalogRelease? catalogBlockedRelease;

        private void DiscardCatalogChoices(List<CatalogInstallChoice> choices, InstallPlan keep = null)
        {
            if (choices == null) return;
            foreach (var choice in choices)
                if (choice.Plan != keep) DiscardInstallPlan(choice.Plan);
        }

        private void SelectCatalogInstall(InstallPlan plan)
        {
            DiscardCatalogChoices(catalogInstallChoices, plan);
            catalogInstallChoices = null;
            AcceptInstallPlan(plan);
        }

        private static (ReleaseChecks.Entry Stable, ReleaseChecks.Entry Experimental) CatalogInstallationReleases(
            ReleaseChecks.Entry entry, List<ReleaseChecks.Entry> entries)
        {
            var id = entry.UnifiedId ?? entry.BrowseCanonicalId;
            if (id == null || entry.Plugin || entry.HasCatalogError || entry.CatalogError != null ||
                entry.Blocked && entry.BrokenOverride) return default;
            ReleaseChecks.Entry stable = default, experimental = default;
            var current = ModVersion.Parse(entry.Version);
            foreach (var candidate in entries)
            {
                if (candidate.UnifiedId != id || !SameName(candidate.Repository, entry.Repository) ||
                    ModVersion.Parse(candidate.Version) is not ModVersion version || !CanOffer(candidate))
                    continue;
                if (!candidate.Experimental && !entry.Experimental && version < current && !PinsBrowseVersion(entry, candidate, current))
                    continue;
                ref var best = ref (candidate.Experimental ? ref experimental : ref stable);
                if (version > ModVersion.Parse(best.Version)) best = candidate;
            }
            return (stable, experimental);

            static bool CanOffer(ReleaseChecks.Entry candidate)
            {
                if (!ReleaseChecks.HasUnifiedPackagePlan(candidate) || CatalogUnavailable(candidate) != null) return false;
                try { ReleaseChecks.SelectUnifiedGamePackage(candidate, ReleaseChecks.GameVersion); }
                catch (IOException) { return false; }
                return true;
            }
        }

        private async Task<(List<CatalogInstallChoice> Choices, BlockedCatalogRelease? Blocked)> FindCatalogInstallPlans(
            ReleaseChecks.Entry entry, List<ModRow> inventory, List<ReleaseChecks.Entry> entries,
            List<ModRow> planned, CancellationToken token, CatalogDownloadProgress progress)
        {
            var choices = new List<CatalogInstallChoice>();
            if (progress?.VersionSelected != true)
            {
                var (stable, experimental) = CatalogInstallationReleases(entry, CombineDependencyEntries(entries));
                if (experimental.UnifiedId != null && ModVersion.Parse(experimental.Version) > ModVersion.Parse(stable.Version))
                {
                    if (stable.UnifiedId != null) choices.Add(Choice(stable, "Recommended"));
                    choices.Add(Choice(experimental, "Experimental"));
                    return (choices, null);
                }
                if (stable.UnifiedId != null) entry = stable;
            }
            Exception rejected = null;
            string blockedVersion = null;
            var catalogVersion = ModVersion.Parse(entry.Version);
            var taggedVersion = ModVersion.Parse(entry.Tag);
            bool explicitTrack = entry.Beta || catalogVersion?.IsPrerelease == true ||
                entry.Tag != null && !DllPackage.IsLatestAlias(entry.Tag) && (taggedVersion == null || taggedVersion.IsPrerelease);
            string file = entry.File ?? "";
            DllPackage.Asset? catalogAsset = null;
            Exception catalogRejection = null;
            int attempts = 0;
            try
            {
                if (ReleaseChecks.HasUnifiedPackagePlan(entry) || entry.ArchiveAlternative.HasValue || DllPackage.IsComponentPath(file) ||
                    entry.PackagePlanError != null ||
                    DllPackage.HasSeparateCatalogVersion(entry) || DllPackage.HasCatalogPreviewTag(entry))
                {
                    var plan = await PlanCatalogInstall(entry, inventory, entries, planned, token, progress: progress);
                    choices.Add(new CatalogInstallChoice(plan, entry.Experimental ? "Experimental" : "Catalog Version",
                        CatalogCompatibility.Display(entry.Status, ReleaseChecks.GameVersion)));
                    return (choices, null);
                }
                if (!explicitTrack && catalogVersion != null && string.IsNullOrEmpty(file))
                {
                    var names = await DllPackage.AssetNames(entry.Repository, "", false, token);
                    var matching = names.FindAll(name =>
                        entry.MatchesNormalizedCatalogName(NormalizeCatalogName(Path.GetFileNameWithoutExtension(name))));
                    if (matching.Count == 1) file = matching[0];
                }
                if (!explicitTrack && catalogVersion != null &&
                    (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || DllPackage.IsPackageArchive(file)))
                {
                    DllPackage.Asset? rejectedMetadata = null;
                    var releases = await DllPackage.History(entry.Repository, file, token, archiveVersion: entry.Version,
                        checkCompanionAssets: true, reviewMissingChecksum: true, rejectedCandidate: (asset, reason) =>
                        {
                            var error = new CatalogAssetUnavailable(reason);
                            error.Data["ReleaseAsset"] = asset;
                            var version = ModVersion.Parse(asset.Version);
                            if (version == catalogVersion) catalogRejection = error;
                            if (!rejectedMetadata.HasValue || version.CompareTo(ModVersion.Parse(rejectedMetadata.Value.Version)) > 0)
                            {
                                rejectedMetadata = asset;
                                rejected = error;
                            }
                        });
                    releases.Sort((a, b) => ModVersion.Parse(b.Version).CompareTo(ModVersion.Parse(a.Version)));
                    if (rejectedMetadata.HasValue && (releases.Count == 0 ||
                        ModVersion.Parse(rejectedMetadata.Value.Version).CompareTo(ModVersion.Parse(releases[0].Version)) >= 0))
                        blockedVersion = rejectedMetadata.Value.Version;
                    else rejected = null;
                    var exact = releases.FindAll(asset => ModVersion.Parse(asset.Version) == catalogVersion);
                    if (exact.Count == 1) catalogAsset = exact[0];
                    var tried = new HashSet<ModVersion>();
                    foreach (var release in releases)
                    {
                        var version = ModVersion.Parse(release.Version);
                        if (version == null || release.Prerelease || !tried.Add(version)) continue;
                        if (releases.Exists(asset => ModVersion.Parse(asset.Version) == version && asset != release)) continue;
                        if (attempts == 3) break;
                        attempts++;
                        try
                        {
                            var plan = await PlanCatalogInstall(entry, inventory, entries, planned, token, rootAsset: release, progress: progress);
                            bool fromCatalog = version == catalogVersion;
                            string label = fromCatalog ? "Catalog Version" :
                                rejected == null && tried.Count == 1 ? "Latest GitHub Release" : "Alternative Version";
                            string status = fromCatalog ? CatalogCompatibility.Display(entry.Status, ReleaseChecks.GameVersion)
                                : "Compatibility unconfirmed for this game version";
                            choices.Add(new CatalogInstallChoice(plan, label, status));
                            break;
                        }
                        catch (Exception error) when (error is IOException or BadImageFormatException or
                            InvalidDataException or System.Text.Json.JsonException or Mono.Cecil.AssemblyResolutionException)
                        {
                            rejected ??= error;
                            blockedVersion ??= release.Version;
                            if (version == catalogVersion) catalogRejection = error;
                            if (error is CatalogIdentityMismatch or DllPackage.ArchiveVariantRequired) throw;
                        }
                    }
                }

                if (attempts < 3 && catalogRejection == null &&
                    (choices.Count == 0 || ModVersion.Parse(choices[0].Plan.Items[^1].Identity.Version) > catalogVersion))
                {
                    try
                    {
                        var plan = await PlanCatalogInstall(entry, inventory, entries, planned, token, rootAsset: catalogAsset, progress: progress);
                        choices.Add(new CatalogInstallChoice(plan, "Catalog Version",
                            CatalogCompatibility.Display(entry.Status, ReleaseChecks.GameVersion)));
                    }
                    catch (Exception error) when (error is IOException or BadImageFormatException or
                        InvalidDataException or System.Text.Json.JsonException or Mono.Cecil.AssemblyResolutionException)
                    {
                        if (error is DllPackage.ArchiveVariantRequired) throw;
                        if (error is CatalogIdentityMismatch || choices.Count == 0)
                        {
                            if (rejected != null && error is not CatalogIdentityMismatch) throw rejected;
                            throw;
                        }
                    }
                }
                if (choices.Count == 0)
                    throw rejected ?? catalogRejection ?? new CatalogAssetUnavailable("No verified stable release was found.");
                return (choices, rejected == null ? null : new BlockedCatalogRelease(blockedVersion, rejected));
            }
            catch
            {
                DiscardCatalogChoices(choices);
                throw;
            }

            static CatalogInstallChoice Choice(ReleaseChecks.Entry release, string label) => new(null, label,
                CatalogCompatibility.Display(release.Status, ReleaseChecks.GameVersion), release);
        }

        private sealed class CatalogIdentityMismatch : IOException
        {
            internal CatalogIdentityMismatch() : base("The release DLL does not match the catalog mod identity.") { }
        }

        private sealed class ManualDependencyInstall : IOException
        {
            internal readonly ReleaseChecks.Entry Entry;
            internal readonly string RequiredName, MinimumAssemblyVersion;

            internal ManualDependencyInstall(ReleaseChecks.Entry entry, string name, string minimum, string reason, Exception inner = null)
                : base(reason, inner)
            {
                Entry = entry;
                RequiredName = name;
                MinimumAssemblyVersion = minimum;
                Data["Dependencies"] = false;
            }
        }

        private sealed class InstallPlan
        {
            internal readonly List<InstallDraft> Items = new();
            internal readonly HashSet<ModRow> Enable = new();
            internal readonly HashSet<string> AlreadyInstalled = new(StringComparer.OrdinalIgnoreCase);
            internal readonly HashSet<string> AlreadyQueued = new(StringComparer.OrdinalIgnoreCase);
            internal readonly List<DependencySelection> Dependencies = new();
        }
        private readonly record struct DependencySelection(string Consumer, DependencyRequirement Requirement,
            string ProviderPath, string CanonicalId, string Hash, string MemberHash);
        private InstallPlan draftPlan;
        private readonly Dictionary<InstallDraft, InstallPlan> queuedPlans = new();

        private async Task<InstallPlan> PlanCatalogInstall(ReleaseChecks.Entry root, List<ModRow> inventory,
            List<ReleaseChecks.Entry> entries, List<ModRow> disabled, CancellationToken token, ModRow enableRoot = null,
            DllPackage.Asset? rootAsset = null, string[] repairRequirements = null, InstallDraft preparedRoot = default,
            string repairConsumer = null, CatalogDownloadProgress progress = null, DllPackage.ArchiveLayout repairPackage = null)
        {
            var plan = new InstallPlan();
            var staged = new List<InstallDraft>();
            var checking = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var checkedLocalDependencies = new HashSet<ModRow>();
            var dependencyEntries = CombineDependencyEntries(entries);
            var graph = DllPackage.ReadDependencies(inventory, dependencyEntries);
            try
            {
                if (preparedRoot.Path != null)
                {
                    staged.Add(preparedRoot);
                    EnsureCatalogAllowsInstall(entries, preparedRoot.Identity.Name, preparedRoot.File,
                        preparedRoot.Identity.Version, ReleaseChecks.Repository("https://github.com/" + preparedRoot.Origin));
                    await RequireDraftDependencies(preparedRoot, default);
                    plan.Items.Add(preparedRoot);
                }
                else if (repairRequirements != null)
                {
                    var consumer = inventory.Find(row => SameName(row.Path, repairConsumer));
                    var content = new List<DependencyRequirement>(repairPackage != null
                        ? DllPackage.ComponentRequirements(DllPackage.ReadPackageComponents(repairPackage, token))
                        : consumer != null ? DllPackage.InstalledComponentRequirements(consumer) : Array.Empty<DependencyRequirement>());
                    foreach (string name in repairRequirements)
                        await Require(name, repairConsumer, content.Exists(item => item.MatchesContentName(name)));
                }
                else if (enableRoot == null) await Visit(root);
                else
                {
                    await RequireInstalledDependencies(enableRoot);
                    plan.Enable.Add(enableRoot);
                }
                if (plan.Items.Count == 0 && (repairRequirements == null || plan.Enable.Count == 0))
                    throw new IOException("No missing dependency could be linked to a verified catalog package.");
                ValidateInstallPlan(plan, inventory, new Dictionary<ModRow, bool>(), dependencyEntries);
                return plan;
            }
            catch
            {
                foreach (var item in staged) DiscardInstall(item);
                throw;
            }

            async Task<ModRow> Visit(ReleaseChecks.Entry entry, DependencyRequirement? required = null, ModRow replacement = null)
            {
                string key = entry.UnifiedId ?? entry.Repository + "|" + entry.File + "|" + entry.Version;
                if (!checking.Add(key)) throw new IOException("Circular installation dependency: " + entry.Name);
                EnsureCatalogAllowsInstall(entries, entry.Name, entry.File,
                    entry.Equals(root) && rootAsset.HasValue ? rootAsset.Value.Version : entry.Version, entry.Repository);
                var peers = DependencyPlanInventory(plan, inventory);
                string originalHash = replacement == null ? null : DllPackage.Digest(replacement.Path);
                if (replacement != null) peers.RemoveAll(row => SameName(row.Path, replacement.Path));
                var draft = await StageCatalogPackage(entry, peers, token, planning: true,
                    candidate: entry.Equals(root) ? rootAsset : null, progress: entry.Equals(root) ? progress : null,
                    replacement: replacement);
                staged.Add(draft);
                if (entry.Equals(root)) progress?.BeginDependencies();
                if (required is { } request && draft.CatalogPreviewTag != null)
                    throw new ManualDependencyInstall(entry, request.Name, request.AssemblyVersion?.ToString(),
                        "This dependency is an experimental release. Review its installation separately.");
                EnsureCatalogAllowsInstall(entries, draft.Identity.Name, draft.File, draft.Identity.Version, entry.Repository);
                if (required is { } intended)
                {
                    if (!MatchesRequiredPackage(entry, intended, draft)) throw new CatalogIdentityMismatch();
                    if (intended.AssemblyVersion is Version minimum)
                    {
                        var inspected = Inventory.ReadDependencyMetadata(draft.Path);
                        if (inspected == null || !AssemblyEnvironment.MeetsAssemblyReferenceVersion(inspected.Version, minimum) ||
                            entry.InspectedAssemblyVersion != null && inspected.Version != entry.InspectedAssemblyVersion)
                            throw DependencyUpdateUnavailable(intended.Name, minimum, replacement, entry,
                                "The verified package does not provide the required assembly.", inspected?.Version);
                    }
                }
                if (replacement != null)
                {
                    if (!SameName(replacement.File, draft.File) || draft.MissingPublishedChecksum ||
                        draft.ReviewedExpectedVersion != null || replacement.ManagedPlugin != draft.Identity.Plugin ||
                        replacement.ManagedFlatPackage != (draft.Package?.Flat == true) ||
                        (DllPackage.OwnedArchive(replacement) != null) != (draft.Package is { Flat: false }))
                        throw new IOException("The dependency update changes package layout or release identity. Review it separately: " + replacement.Name);
                    DllPackage.VerifyPublisher(replacement.Path, draft.Path);
                    DllPackage.VerifyIdentity(replacement, draft.Path, draft.Identity.Version);
                    draft = draft with { ReplacedDependency = replacement, OriginalDependencyHash = originalHash };
                }
                try
                {
                    await RequireDraftDependencies(draft, entry);
                }
                catch (IOException error)
                {
                    var failure = new IOException(draft.Identity.Name + " requires a dependency: " + error.Message, error);
                    failure.Data["Dependencies"] = false;
                    if (entry.Equals(root))
                    {
                        failure.Data["Repository identity"] = true;
                        if (!draft.MissingPublishedChecksum) failure.Data["SHA-256 integrity"] = true;
                        failure.Data["Target game"] = draft.Identity.TargetGame;
                        failure.Data["DLL version"] = true;
                        failure.Data["Package structure"] = true;
                        failure.Data["MelonLoader requirements"] = true;
                    }
                    throw failure;
                }
                if (plan.Items.Exists(item => SameName(item.File, draft.File) || SameName(item.Identity.Assembly, draft.Identity.Assembly)))
                    throw new IOException("Two catalog entries resolve to the same DLL: " + draft.File);
                plan.Items.Add(draft);
                checking.Remove(key);
                return StagedInstallRow(draft);
            }

            async Task RequireDraftDependencies(InstallDraft draft, ReleaseChecks.Entry entry)
            {
                var requirements = DraftDependencyNames(draft, entry.Repository == null ? dependencyEntries : null);
                var components = new List<DependencyRequirement>(DllPackage.ComponentRequirements(draft.Components));
                if (entry.Dependencies != null && ModVersion.Parse(entry.Version) == ModVersion.Parse(draft.Identity.Version))
                {
                    if (entry.Custom && Array.Exists(entry.Dependencies, name => !requirements.Contains(name)))
                        throw new IOException("The custom catalog lists a dependency not declared as required by the verified DLL.");
                    var metadata = draft.Package?.Content == null ? Inventory.ReadDependencyMetadata(draft.Path) : null;
                    foreach (var dependency in ReleaseChecks.CatalogRequiredNames(entry))
                        if (metadata?.Optional.Contains(dependency) != true) requirements.Add(dependency);
                }
                // Resolve the package requirements first. Older catalogs do not enumerate archive members,
                // but the verified packages just staged for this plan can already prove those members.
                foreach (string name in requirements)
                    if (!string.IsNullOrWhiteSpace(name) && !components.Exists(component => component.ContentMember &&
                        SameName(DependencyRequirement.ContentKey(component.Name), DependencyRequirement.ContentKey(name))))
                        await Require(name.Trim(), draft.Path);
                foreach (var component in components)
                    if (component.ContentMember && !DllPackage.HasVerifiedContentMember(StagedInstallRow(draft), component.Name))
                        await Require(component.Name, draft.Path, contentMember: true);
            }

            async Task RequireInstalledDependencies(ModRow row)
            {
                var components = new List<DependencyRequirement>(DllPackage.InstalledComponentRequirements(row));
                foreach (var provider in graph.Dependencies(row))
                    if (!components.Exists(component => component.ContentMember && DllPackage.HasVerifiedContentMember(provider, component.Name)))
                        await Require(provider.Dependencies?.Name ?? provider.Name, row.Path, existing: provider);
                foreach (var name in graph.Missing(row))
                    if (!components.Exists(component => component.ContentMember && SameName(component.Name, name)))
                        await Require(name, row.Path);
                foreach (var component in components)
                    if (component.ContentMember) await Require(component.Name, row.Path, contentMember: true);
            }

            async Task Require(string name, string consumer = null, bool contentMember = false, ModRow existing = null)
            {
                string minimum = contentMember || consumer == null || repairPackage?.Content != null && consumer == repairConsumer ||
                    DllPackage.IsComponentPath(consumer) ||
                    staged.Exists(item => item.Path == consumer && item.Package?.Content != null)
                    ? null : DllPackage.DependencyAssemblyVersion(consumer, name);
                Version.TryParse(minimum, out var requiredVersion);
                var requirement = new DependencyRequirement(name, requiredVersion, contentMember);
                string id = ReleaseChecks.DependencyCatalogId(dependencyEntries, requirement);
                var projected = DependencyPlanInventory(plan, inventory);
                var installed = existing != null && projected.Contains(existing) ? new List<ModRow> { existing } :
                    ReleaseChecks.ResolveDependencyProviders(dependencyEntries, projected, requirement, id);
                if (installed.Count > 1) throw new IOException("Multiple installed mods match required mod: " + name);
                var local = installed.Count == 1 ? installed[0] : null;
                if (local?.State is ModState.FailedToLoad or ModState.PendingRestart)
                    throw new IOException("Required mod could not be verified for this installation: " + name);
                if (local != null)
                {
                    if (entries.Exists(entry => entry.Plugin && SameName(entry.Name, name) && SameName(entry.File, local.File)) &&
                        !(local.ManagedPlugin || Inventory.IsPluginPath(local.Path)))
                        throw new IOException("The required plugin is outside Plugins: " + name);
                    EnsureCatalogAllowsInstall(entries, local.Name, local.File, local.Version, ReleaseChecks.Options(local).Repository);
                    var original = inventory.Find(row => SameName(row.Path, local.Path));
                    if (original != null && disabled.Contains(original))
                        throw new IOException("Required mod has a pending disable or uninstall: " + name);
                    var installedVersion = requiredVersion == null ? null :
                        (local.Dependencies ?? Inventory.ReadDependencyMetadata(local.Path))?.Version;
                    if (!AssemblyEnvironment.MeetsAssemblyReferenceVersion(installedVersion, requiredVersion))
                    {
                        ReleaseChecks.Entry update;
                        try { update = ResolveDependencyUpdate(dependencyEntries, local, name); }
                        catch (IOException error)
                        {
                            throw DependencyUpdateUnavailable(name, requiredVersion, local, default, error.Message, cause: error);
                        }
                        if (local.PendingPackageChange)
                            throw DependencyUpdateUnavailable(name, requiredVersion, local, update,
                                "The pending dependency update is insufficient. Review that queued change first.");
                        string reason = DependencyUpdateBlocker(local, update, requiredVersion);
                        if (reason != null) throw DependencyUpdateUnavailable(name, requiredVersion, local, update, reason);
                        try
                        {
                            var upgraded = await Visit(update, requirement, local);
                            string digest = DllPackage.DiscoveryDigest(upgraded.Path);
                            for (int i = 0; i < plan.Dependencies.Count; i++)
                            {
                                var earlier = plan.Dependencies[i];
                                if (SameName(earlier.ProviderPath, local.Path))
                                    plan.Dependencies[i] = earlier with { ProviderPath = upgraded.Path, Hash = digest,
                                        CanonicalId = upgraded.PreparedDependencyId ?? earlier.CanonicalId };
                            }
                            Bind(upgraded);
                        }
                        catch (IOException error)
                        {
                            throw DependencyUpdateUnavailable(name, requiredVersion, local, update, error.Message, cause: error);
                        }
                        return;
                    }
                    if (local.State == ModState.Enabled && original != null)
                    {
                        if (original.PendingPackageChange) plan.AlreadyQueued.Add(local.Name);
                        else if (original.State == ModState.Enabled) plan.AlreadyInstalled.Add(local.Name);
                    }
                    if (local.State == ModState.Disabled && original != null) plan.Enable.Add(original);
                    Bind(local);
                    if (original != null && checkedLocalDependencies.Add(original)) await RequireInstalledDependencies(original);
                    return;
                }
                var candidate = SelectBrowseRelease(FindDependencyCatalogRelease(dependencyEntries, requirement, id), dependencyEntries);
                try { Bind(await Visit(candidate, requirement)); }
                catch (CatalogIdentityMismatch error)
                {
                    throw new ManualDependencyInstall(candidate, name, minimum,
                        "The release DLL does not match the required dependency identity.", error);
                }
                catch (CatalogAssetUnavailable error)
                {
                    throw new ManualDependencyInstall(candidate, name, minimum,
                        "Automatic installation could not verify a suitable release package. " + error.Message, error);
                }
                catch (IOException error) when (error.Data["Target game"] is
                    DllPackage.TargetGameStatus.Mismatch or DllPackage.TargetGameStatus.NotDeclared)
                {
                    throw new ManualDependencyInstall(candidate, name, minimum,
                        error.Message + " This release is blocked. Review the publisher's releases for a compatible build.", error);
                }
                catch (IOException error) when (candidate.Plugin)
                {
                    throw new ManualDependencyInstall(candidate, name, minimum,
                        "The plugin did not pass automatic installation checks. " + error.Message, error);
                }

                void Bind(ModRow provider)
                {
                    string canonical = ReleaseChecks.VerifiedDependencyId(provider, dependencyEntries, id);
                    string memberHash = requirement.ContentMember ? DllPackage.VerifiedContentMemberDigest(provider, name) : null;
                    plan.Dependencies.Add(new(consumer, requirement, provider.Path, canonical,
                        DllPackage.DiscoveryDigest(provider.Path), memberHash));
                }
            }
        }

        private static List<ModRow> ResolveDependencyRows(List<ReleaseChecks.Entry> catalog, List<ModRow> inventory,
            string name, bool allowAlias)
        {
            return allowAlias ? ReleaseChecks.ResolveDependencyProviders(catalog, inventory, new(name)) :
                inventory.FindAll(row => SameName(row.Name, name) || DllPackage.HasAssemblyName(row, name));
        }

        private static bool MatchesRequiredPackage(ReleaseChecks.Entry entry, DependencyRequirement required, InstallDraft draft)
        {
            if (required.ContentMember)
                return draft.CanonicalDependencyId != null && DllPackage.HasVerifiedContentMember(StagedInstallRow(draft), required.Name);
            if (required.AssemblyVersion != null) return SameName(draft.Identity.Assembly, required.Name);
            if (draft.CanonicalDependencyId != null && draft.CanonicalDependencyId == entry.UnifiedId) return true;
            if (SameName(draft.Identity.Name, required.Name) || SameName(draft.Identity.Assembly, required.Name)) return true;

            // Community dependencies can use the catalog display name (e.g. with spaces).
            // An actual CLR assembly reference must still match its exact assembly identity
            // during final plan validation.
            if (entry.Custom || !entry.MatchesCatalogName(required.Name) ||
                !MatchesCatalogAuthor(entry.Author, draft.Identity.Author) ||
                !SameName(draft.File, draft.Identity.Assembly + ".dll"))
                return false;

            string normalized = NormalizeCatalogName(required.Name);
            return normalized.Length != 0 && normalized == NormalizeCatalogName(draft.Identity.Assembly);
        }

        internal static ReleaseChecks.Entry ResolveDependencyCatalogEntry(List<ReleaseChecks.Entry> entries, string name) =>
            FindDependencyCatalogRelease(entries, new DependencyRequirement(name), null);

        private static ReleaseChecks.Entry FindDependencyCatalogRelease(List<ReleaseChecks.Entry> entries,
            DependencyRequirement requirement, string id)
        {
            string name = requirement.Name;
            var candidates = entries.FindAll(entry => entry.CatalogError == null && entry.Repository != null &&
                (id == null || (entry.UnifiedId ?? entry.BrowseCanonicalId) == id) &&
                ReleaseChecks.MatchesDependencyName(entry, requirement));
            if (candidates.Count == 0)
                throw new IOException("No verified catalog source for required mod: " + name);
            var experimental = candidates.Find(entry => entry.Experimental);
            candidates.RemoveAll(entry => entry.Experimental);
            if (experimental.Repository != null && !candidates.Exists(entry => entry.Eligible && !entry.Blocked))
                throw new ManualDependencyInstall(experimental, name, null,
                    "Only an experimental release is available for this dependency. Review its installation separately.");
            var first = candidates.Find(entry => entry.MatchesCatalogName(name));
            if (first.Repository == null) first = candidates[0];
            if (candidates.Exists(entry => !SameName(entry.Repository, first.Repository) ||
                !SameName(entry.File, first.File) ||
                (!SameName(entry.Name, first.Name) && (entry.Custom || first.Custom ||
                    NormalizeCatalogName(entry.Name) != NormalizeCatalogName(first.Name))) ||
                ((entry.UnifiedId ?? entry.BrowseCanonicalId) is string candidateId &&
                    (first.UnifiedId ?? first.BrowseCanonicalId) is string firstId && candidateId != firstId) ||
                (ReleaseChecks.HasUnifiedPackagePlan(first) && ReleaseChecks.HasUnifiedPackagePlan(entry) &&
                    !SameName(entry.UnifiedReleaseAsset.PackageDigest, first.UnifiedReleaseAsset.PackageDigest)) ||
                (entry.Plugin != first.Plugin && !SameVerifiedStandaloneRelease(entry, first)) ||
                entry.RequiresMultipleFiles != first.RequiresMultipleFiles ||
                entry.SingleDll != first.SingleDll || entry.LatestAsset != first.LatestAsset ||
                ModVersion.Parse(entry.Version) != ModVersion.Parse(first.Version) ||
                !SameName(entry.Tag ?? "", first.Tag ?? "") || entry.Beta != first.Beta))
                throw new IOException("Conflicting catalog sources for required mod: " + name);
            if (candidates.Exists(entry => entry.Blocked))
                throw new IOException("The community catalog marks this required mod Not Working: " + name);
            if (candidates.Exists(entry => entry.Plugin != first.Plugin) &&
                candidates.Find(entry => !entry.Plugin && SameVerifiedStandaloneRelease(entry, first)) is
                    { Repository: not null } exact)
                return exact;
            return first;
        }

        private static bool SameVerifiedStandaloneRelease(ReleaseChecks.Entry left, ReleaseChecks.Entry right) =>
            !left.Custom && !right.Custom && left.UnifiedId != null && left.UnifiedId == right.UnifiedId &&
            ReleaseChecks.HasUnifiedPackagePlan(left) && ReleaseChecks.HasUnifiedPackagePlan(right) &&
            left.SingleDll && right.SingleDll && !left.RequiresMultipleFiles && !right.RequiresMultipleFiles &&
            left.UnifiedReleaseAsset is { HasCompanionAssets: false, Size: > 0 } source &&
            right.UnifiedReleaseAsset is { HasCompanionAssets: false } other &&
            source.Size == other.Size && source.Url == other.Url && SameName(source.Digest, other.Digest) &&
            left.Tag == right.Tag && left.File == right.File &&
            SameName(left.Repository, right.Repository) &&
            SameName(left.InspectedAssetAssembly ?? "", right.InspectedAssetAssembly ?? "");

        private void AcceptInstallPlan(InstallPlan plan)
        {
            var root = plan.Items[plan.Items.Count - 1];
            AcceptDraft(root);
            if (draftInstall != root) { DiscardInstallPlan(plan); return; }
            draftPlan = plan;
        }

        private void RepairDependencies(ModRow row, string[] requirements)
        {
            if (IsRowPendingRestart(row) || Busy(row)) return;
            var entries = new List<ReleaseChecks.Entry>(compatibilityEntries);
            var inventory = PendingInstallInventory();
            var unavailable = UnavailableInstallDependencies();
            const bool extended = true;
            ShowAdd(AddPage.Menu);
            AddWork(async token => await PlanCatalogInstall(default, inventory,
                await DependencyCatalogEntries(entries, token, extended), unavailable, token,
                repairRequirements: requirements, repairConsumer: row.Path),
                plan =>
                {
                    if (plan.Items.Count != 0) AcceptInstallPlan(plan);
                    else
                    {
                        ShowAdd(AddPage.Closed);
                        var intent = new Dictionary<ModRow, bool>(activationIntent);
                        foreach (var dependency in plan.Enable)
                            intent[dependency] = true;
                        var targets = DllPackage.ReadDependencies(rows, DependencyEntries)
                            .Plan(intent, IsEnabled, CanMoveActivation, IsRemovalQueued);
                        activationScroll = UnityEngine.Vector2.zero;
                        activationProposal = new ActivationProposal(intent, targets, DescribeActivation(targets));
                    }
                }, DiscardInstallPlan, error => ShowInstallFailure(row.Name, error));
        }

        private void DiscardInstallPlan(InstallPlan plan)
        {
            if (plan == null) return;
            foreach (var item in plan.Items) DiscardInstall(item);
        }

        private static void RememberReviewedVersions(IEnumerable<InstallDraft> items)
        {
            foreach (var item in items)
                if (item.ReviewedExpectedVersion != null)
                {
                    if (!IsPreparedStagingFile(item.Path, item.StagingStamp))
                        throw new IOException("A prepared package changed. Cancel and prepare the operation again.");
                    ReleaseChecks.RememberReviewedVersion(item.File, item.Identity.Name, item.Hash, item.Origin,
                        item.ReleaseAsset, item.ReviewedExpectedVersion, item.Identity.Version);
                }
        }

        private static bool IsPreparedStagingFile(string path, DllPackage.FileStamp? stamp) =>
            stamp.HasValue && DllPackage.ReadFileStamp(path) == stamp;

        private void QueueInstall()
        {
            if (addPage != AddPage.Review || addBusy || addLoading.Phase == LoadingPhase.Failed || draftInstall.Path == null) return;
            var plan = draftPlan;
            IReadOnlyList<InstallDraft> items = plan == null ? new[] { draftInstall } : plan.Items;
            try { VerifyInstallQueue(plan, items); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                FailInstallConfirmation(error);
                return;
            }
            AddWork(token =>
            {
                foreach (var item in items) VerifyInstallStaging(item, token);
                token.ThrowIfCancellationRequested();
                RememberReviewedVersions(items);
                return Task.FromResult(items);
            }, prepared =>
            {
                try { VerifyInstallQueue(plan, prepared); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    FailInstallConfirmation(error);
                    return;
                }
                foreach (var item in prepared)
                {
                    newInstalls.Add(item);
                    if (plan != null) queuedPlans[item] = plan;
                }
                draftPlan = null;
                draftInstall = default;
                RefreshInventory();
                ShowAdd(reviewReturn == AddPage.Catalog ? AddPage.Catalog : AddPage.Closed);
            }, onFailure: FailInstallConfirmation);
        }

        private void VerifyInstallQueue(InstallPlan plan, IReadOnlyList<InstallDraft> items)
        {
            if (plan == null) EnsureCatalogAllowsInstall(items[0]);
            else
            {
                EnsureCatalogAllowsPlan(plan);
                foreach (var item in items) VerifyNoPendingReplacementConflict(item);
                foreach (var dependency in plan.Enable)
                    if (QueuedDependencyEnable(dependency) || QueuedRemovalDisable(dependency) ||
                        IsRemovalQueued(dependency) || staged.ContainsKey(dependency) || IsPendingPreview(dependency))
                        throw new IOException("Cancel the conflicting pending change for " + dependency.Name + " first.");
            }
            foreach (var item in items)
                if (newInstalls.Exists(other => SameName(other.File, item.File) || SameName(other.Identity.Assembly, item.Identity.Assembly)))
                    throw new IOException("An installation for " + item.Identity.Name + " is already queued.");
        }

        private static void VerifyInstallStaging(InstallDraft item, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                bool unchanged = item.StagingStamp.HasValue ? IsPreparedStagingFile(item.Path, item.StagingStamp) :
                    DllPackage.Digest(item.Path) == item.Hash;
                if (!unchanged) throw new IOException(item.Identity.Name + " changed after review. Prepare the package again.");
                if (item.Package != null)
                    foreach (var member in item.Package.Files)
                    {
                        token.ThrowIfCancellationRequested();
                        if (SameName(item.Path, member.Staged)) continue;
                        // The restart helper revalidates every hash before applying the plan.
                        using var stagedMember = File.OpenRead(member.Staged);
                    }
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new IOException("A staged file for " + item.Identity.Name + " is missing. Prepare the package again.", error);
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
            {
                throw new IOException("A staged file for " + item.Identity.Name + " is locked by another process. Prepare the package again.", error);
            }
        }

        private void FailInstallConfirmation(Exception error)
        {
            addLoading = LoadingState.Failed;
            var message = OperationError(error);
            ReportLauncherMessage(message.Text, message.Kind);
            addMessage = default;
            var review = installReview ??= BuildInstallReview();
            review.Details.Insert(0, new DialogRow(message.Text, Tint: MessageColor(message.Kind)));
            addScroll = default;
        }

        internal static bool MatchesCatalogAuthor(string expected, string verified)
        {
            if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(verified)) return false;
            var authors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string credit in verified.Split(',', StringSplitOptions.TrimEntries))
            {
                // Keep credit lines intact, including names that contain an ampersand.
                authors.Add(credit);
                var contributors = credit.Split(" & ", StringSplitOptions.TrimEntries);
                if (contributors.Length > 1 && Array.TrueForAll(contributors,
                    name => name.Length > 0 && name[0] != '&' && name[^1] != '&'))
                    authors.UnionWith(contributors);
            }
            foreach (string name in expected.Split(',', StringSplitOptions.TrimEntries))
                if (name.Length == 0 || !authors.Contains(name)) return false;
            return true;
        }
        internal static bool MatchesPublishedCatalogAlias(ReleaseChecks.Entry entry, string file,
            DllPackage.Asset asset, DllPackage.PackageIdentity identity) =>
            !entry.Custom && !entry.Plugin && !entry.RequiresMultipleFiles &&
            !asset.Prerelease && !asset.GitHubPrerelease && !asset.HasCompanionAssets &&
            !asset.MissingPublishedChecksum && asset.Digest != null &&
            ModVersion.Parse(entry.Version) is ModVersion version && version == ModVersion.Parse(asset.Version) &&
            ModVersion.Parse(identity.Version) is ModVersion declared &&
            ((!entry.Beta && version == declared && (entry.SingleDll || MatchesPublishedLatestAsset(entry, file, asset))) ||
                CatalogTargetEvidence(entry, file, asset).HasValue) &&
            SameName(entry.File, file) && SameName(file, identity.Assembly + ".dll") &&
            MatchesCatalogAuthor(entry.Author, identity.Author) &&
            entry.IdentityAliases != null && Array.Exists(entry.IdentityAliases, alias =>
                SameName(alias, identity.Name) || SameName(alias, identity.Assembly));

        internal static bool MatchesPublishedArchiveIdentity(ReleaseChecks.Entry entry, string file,
            DllPackage.Asset asset, string main, DllPackage.PackageIdentity identity)
        {
            if (!DllPackage.IsPackageArchive(file) || entry.Beta || asset.Prerelease || asset.GitHubPrerelease ||
                entry.Blocked || asset.CatalogBlocked || !CatalogTargetEvidence(entry, file, asset).HasValue ||
                ModVersion.Parse(identity.Version) is not ModVersion declared || declared.IsPrerelease ||
                declared != ModVersion.Parse(entry.Version) ||
                string.IsNullOrEmpty(identity.Assembly) || !MatchesCatalogAuthor(entry.Author, identity.Author) ||
                !SameName(Path.GetFileName(main), identity.Assembly + ".dll"))
                return false;

            // A display name can differ from the publisher's project identifier.
            // Both the repository slug and the exact release archive must corroborate the entry DLL.
            string assembly = NormalizeCatalogName(identity.Assembly);
            return assembly.Length > 0 && assembly == NormalizeCatalogName(Path.GetFileNameWithoutExtension(file)) &&
                assembly == NormalizeCatalogName(entry.Repository.Split('/')[^1]);
        }

        private static bool MatchesPublishedLatestAsset(ReleaseChecks.Entry entry, string file, DllPackage.Asset asset)
        {
            if (!entry.LatestAsset || entry.HasCatalogError || entry.CatalogError != null ||
                asset.GitHubPrerelease || asset.Url == null || string.IsNullOrEmpty(entry.Repository) ||
                !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                return false;

            var url = asset.Url;
            var segments = url.AbsolutePath.Trim('/').Split('/');
            return url.Scheme == "https" && url.IdnHost == "github.com" && url.IsDefaultPort &&
                url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
                segments.Length == 6 && SameName(segments[0] + "/" + segments[1], entry.Repository) &&
                segments[2] == "releases" && segments[3] == "download" &&
                SameName(Uri.UnescapeDataString(segments[5]), file) &&
                ModVersion.Parse(Uri.UnescapeDataString(segments[4])) == ModVersion.Parse(entry.Version);
        }

        private async Task<InstallDraft> StageCatalogPackage(ReleaseChecks.Entry entry, List<ModRow> inventory, CancellationToken token, bool planning = false,
            DllPackage.Asset? candidate = null, CatalogDownloadProgress progress = null, ModRow replacement = null)
        {
            if (entry.PackagePlanError != null) throw new CatalogAssetUnavailable(entry.PackagePlanError);
            if (ReleaseChecks.HasUnifiedPackagePlan(entry) && !candidate.HasValue)
                entry = ReleaseChecks.SelectUnifiedGamePackage(entry, ReleaseChecks.GameVersion);
            string unavailable = CatalogUnavailable(entry);
            if (unavailable != null) throw new IOException(unavailable);
            var version = ModVersion.Parse(entry.Version);
            if (entry.Plugin && (entry.Custom || entry.RequiresMultipleFiles || entry.Beta ||
                entry.File?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) != true ||
                entry.HasCatalogError || entry.CatalogError != null || !DllPackage.IsStableReleaseTag(entry.Tag) ||
                ModVersion.Parse(entry.Tag) != version || string.IsNullOrWhiteSpace(entry.Author)))
                throw new CatalogAssetUnavailable("A plugin needs an unambiguous official stable DLL release.");
            bool catalogComponent = DllPackage.HasSeparateCatalogVersion(entry);
            bool catalogPreview = DllPackage.HasCatalogPreviewTag(entry);
            bool unified = !candidate.HasValue && ReleaseChecks.HasUnifiedPackagePlan(entry);
            var alternative = !candidate.HasValue && entry.UnifiedId != null && !entry.Custom && !entry.Plugin &&
                entry.Eligible && !entry.Experimental && !entry.HasCatalogError && entry.CatalogError == null
                ? entry.ArchiveAlternative : null;
            ReleaseChecks.VerifyUnifiedGameTarget(entry, ReleaseChecks.GameVersion);
            if (unified || alternative.HasValue) candidate = entry.UnifiedReleaseAsset;
            string prefix = (candidate.HasValue && !unified) || catalogComponent || catalogPreview ||
                (unified && DllPackage.IsComponentPath(entry.File)) ? "" : DllPackage.ReleasePrefix(entry, version);
            if (catalogPreview && !unified)
                candidate = await DllPackage.CatalogPreviewRelease(entry, token);
            string expected = entry.File ?? "";
            var files = new List<string>();
            if (expected.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                DllPackage.IsPackageArchive(expected) || DllPackage.IsComponentPath(expected)) files.Add(expected);
            else
            {
                var names = await DllPackage.AssetNames(entry.Repository, prefix, entry.Tag != null, token);
                files.AddRange(names.FindAll(name =>
                    entry.MatchesNormalizedCatalogName(NormalizeCatalogName(Path.GetFileNameWithoutExtension(name)))));
                if (files.Count == 0 && names.Count == 1) files.Add(names[0]);
            }

            var verified = new List<(string File, DllPackage.Asset Asset)>();
            string rejectedAsset = null;
            if (catalogComponent && !unified)
                verified.Add((entry.File, await DllPackage.CatalogComponentRelease(entry, token)));
            else if (candidate.HasValue)
                verified.Add((Uri.UnescapeDataString(candidate.Value.Url.Segments[^1]), candidate.Value));
            else foreach (string file in files)
            {
                var releases = await DllPackage.History(entry.Repository, file, token, prefix, entry.Tag != null, entry.Tag, entry.LatestAsset, entry.Version, rejectedAsset: reason => rejectedAsset = reason, checkCompanionAssets: true, reviewMissingChecksum: true);
                foreach (var asset in releases)
                    if (ModVersion.Parse(asset.Version) == version) verified.Add((file, asset));
            }
            if (verified.Count != 1 && entry.LatestAsset)
            {
                var sameFile = files.Count == 1 ? files[0] : null;
                if (sameFile != null)
                {
                    var exact = await DllPackage.History(entry.Repository, sameFile, token,
                        rejectedAsset: reason => rejectedAsset ??= reason, checkCompanionAssets: true, reviewMissingChecksum: true);
                    verified.Clear();
                    foreach (var asset in exact)
                        if (!asset.Prerelease && ModVersion.Parse(asset.Version) == version) verified.Add((sameFile, asset));
                }
            }
            if (verified.Count != 1) throw new CatalogAssetUnavailable(
                verified.Count > 1 ? $"Multiple release assets match version {entry.Version}. Choose the correct package on GitHub." :
                rejectedAsset ?? $"No matching DLL or supported archive release asset was found for version {entry.Version}.");
            var selected = verified[0];
            if (entry.RequiresMultipleFiles && (!alternative.HasValue && selected.Asset.Companion == null || !SameName(entry.File, selected.File)))
                throw new IOException("Manual package structure: the catalog requires multiple files and the release does not identify a verified complete package.");
            var targetEvidence = CatalogTargetEvidence(entry, selected.File, selected.Asset);
            InstallDraft draft = default;
            try
            {
                if (entry.Plugin && !VerifiedPluginRelease(entry, selected.File, selected.Asset))
                    throw new CatalogAssetUnavailable("The plugin release asset could not be verified against its catalog entry.");
                if (DllPackage.IsComponentPath(selected.File))
                    draft = await StageContentInstall(entry, selected.File, selected.Asset, inventory, token, planning, progress);
                else if (selected.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    draft = await StageInstall(selected.File, selected.Asset, entry.Repository, inventory, token, planning,
                        targetEvidence, plugin: entry.Plugin, progress: progress,
                        replacement: replacement, detectCatalogPlugin: unified && !selected.Asset.HasCompanionAssets, alternative: alternative);
                else
                    draft = await StageZipInstall(selected.Asset, entry.Repository, inventory, token, planning,
                        targetEvidence, progress,
                        replacement == null ? null : DllPackage.OwnedArchive(replacement) ?? DllPackage.ReadInstalledFlat(replacement));
                var components = DllPackage.ReadPackageComponents(draft.Package, token);
                bool requiresDlc = entry.RequiresDlc || components.Exists(component => component.RequiresDlc);
                draft = draft with { HashSource = selected.Asset.HashSource, OriginalReleaseTag = DllPackage.PublishedReleaseTag(selected.Asset),
                    RequiresDlc = requiresDlc, Components = components };
                bool preview = entry.Beta || selected.Asset.Prerelease;
                DllPackage.VerifyReleaseChannel(draft.Identity.Version, selected.Asset.Version, preview);
                if (unified && entry.VerifiedTagVersion != null && ModVersion.Parse(draft.Identity.Version) != version)
                    throw new CatalogAssetUnavailable("The experimental package does not match its verified DLL version.");
                string canonicalId = VerifiedDraftId(entry, draft, selected.File, alternative.HasValue);
                if (draft.Package?.Content != null)
                    return draft with { ReleaseAsset = selected.File, TestedLoader = entry.Loader, CatalogGameStatus = entry.Status,
                        CatalogPreviewTag = preview ? draft.OriginalReleaseTag ?? entry.Tag : null,
                        CanonicalDependencyId = canonicalId, PackageSource = InstallSource(entry, draft, selected.File, selected.Asset, canonicalId) };
                bool matches = entry.Custom
                    ? SameName(entry.Name, draft.Identity.Name) || SameName(entry.Name, draft.Identity.Assembly)
                    : entry.MatchesNormalizedCatalogName(NormalizeCatalogName(draft.Identity.Name)) ||
                      entry.MatchesNormalizedCatalogName(NormalizeCatalogName(draft.Identity.Assembly));
                bool verifiedAlias = MatchesPublishedCatalogAlias(entry, selected.File, selected.Asset, draft.Identity) ||
                    MatchesPublishedArchiveIdentity(entry, selected.File, selected.Asset,
                        draft.Package?.Main ?? draft.File, draft.Identity);
                if (draft.Identity.Plugin && !VerifiedPluginRelease(entry, selected.File, selected.Asset))
                    throw new CatalogAssetUnavailable("A plugin needs an unambiguous official stable DLL release with a published checksum.");
                if (draft.Identity.Plugin && (!entry.MatchesCatalogName(draft.Identity.Name) ||
                    !SameName(selected.File, draft.Identity.Assembly + ".dll") ||
                    !MatchesCatalogAuthor(entry.Author, draft.Identity.Author)))
                    throw new CatalogIdentityMismatch();
                if ((selected.Asset.Companion.HasValue || alternative.HasValue) && (!matches ||
                    !SameName(selected.File, draft.Identity.Assembly + ".dll") ||
                    !MatchesCatalogAuthor(entry.Author, draft.Identity.Author)))
                    throw new CatalogIdentityMismatch();
                if (!matches && !verifiedAlias || catalogComponent && !SameName(selected.File, draft.Identity.Assembly + ".dll") ||
                    draft.ReviewedExpectedVersion != null && ((!entry.MatchesCatalogName(draft.Identity.Name) && !verifiedAlias) ||
                        !MatchesCatalogAuthor(entry.Author, draft.Identity.Author) ||
                        selected.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                        !SameName(selected.File, draft.Identity.Assembly + ".dll")) ||
                    (catalogComponent || catalogPreview || entry.Custom && !string.IsNullOrEmpty(entry.Author)) &&
                    !MatchesCatalogAuthor(entry.Author, draft.Identity.Author))
                    throw new CatalogIdentityMismatch();
                if (draft.ReviewedExpectedVersion != null && (selected.Asset.CatalogBlocked || entry.Blocked))
                    throw new IOException("The selected release is marked incompatible with this game version.");
                return draft with { Origin = entry.Repository, ReleaseAsset = selected.File, TagPrefix = prefix,
                    CanonicalDependencyId = canonicalId,
                    PackageSource = InstallSource(entry, draft, selected.File, selected.Asset, canonicalId),
                    CatalogPreviewTag = preview ? draft.OriginalReleaseTag ?? entry.Tag : null,
                    TestedLoader = ModVersion.Parse(entry.Version) == ModVersion.Parse(draft.Identity.Version) ? entry.Loader ?? "" : "",
                    CatalogGameStatus = ModVersion.Parse(entry.Version) == ModVersion.Parse(draft.Identity.Version) ? entry.Status : null,
                    AliasTag = catalogComponent || !candidate.HasValue && DllPackage.IsLatestAlias(entry.Tag) ? entry.Tag : null };
            }
            catch (Exception error)
            {
                error.Data["ReleaseAsset"] = selected.Asset;
                if (error.Data["Target game"] is DllPackage.TargetGameStatus.NotDeclared && targetEvidence == null)
                    error.Data["Target game evidence"] = selected.Asset.MissingPublishedChecksum
                        ? "This release has no trusted SHA-256 for the selected asset."
                        : "The selected package could not be bound to the verified catalog release.";
                if (draft.Path != null)
                {
                    if (!draft.MissingPublishedChecksum) error.Data["SHA-256 integrity"] = true;
                    error.Data["Package structure"] = true;
                    error.Data["Target game"] = draft.Identity.TargetGame;
                    error.Data["DLL version"] = draft.ReviewedExpectedVersion == null;
                    error.Data["MelonLoader requirements"] = true;
                    error.Data["Repository identity"] = error is not CatalogIdentityMismatch;
                    if (error is CatalogIdentityMismatch)
                    {
                        error.Data["Declared mod name"] = draft.Identity.Name;
                        error.Data["Declared assembly"] = draft.Identity.Assembly;
                        error.Data["Declared developer"] = draft.Identity.Author;
                    }
                }
                DiscardInstall(draft);
                throw;
            }
        }

        private static bool VerifiedPluginRelease(ReleaseChecks.Entry entry, string file, DllPackage.Asset asset)
        {
            if (entry.Custom || entry.RequiresMultipleFiles || entry.Experimental || entry.HasCatalogError ||
                entry.CatalogError != null || !SameName(entry.File, file) ||
                !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                !DllPackage.IsStableReleaseTag(entry.Tag) || ModVersion.Parse(entry.Tag) != ModVersion.Parse(entry.Version) ||
                string.IsNullOrWhiteSpace(entry.Author) || asset.Digest == null || asset.MissingPublishedChecksum ||
                asset.HashSource == "catalogSha256" || asset.Prerelease || asset.GitHubPrerelease || asset.HasCompanionAssets ||
                asset.Url == null || asset.Url.Scheme != Uri.UriSchemeHttps || !asset.Url.IsDefaultPort || asset.Url.UserInfo.Length != 0)
                return false;
            var source = ReleaseChecks.ParseCatalogDownloadAddress(asset.Url.AbsoluteUri);
            return SameName(source.Repository, entry.Repository) && source.Tag == entry.Tag && source.Asset == file;
        }

        internal static ReleaseChecks.Entry? CatalogTargetEvidence(ReleaseChecks.Entry entry, string file, DllPackage.Asset asset)
        {
            if (entry.Custom || entry.HasCatalogError || entry.CatalogError != null || entry.PackagePlanError != null || entry.Plugin ||
                entry.RequiresMultipleFiles || asset.Digest == null || asset.MissingPublishedChecksum || asset.HasCompanionAssets ||
                asset.Url == null || string.IsNullOrEmpty(entry.Repository) || string.IsNullOrEmpty(entry.Tag) ||
                !SameName(entry.File, file) || ModVersion.Parse(entry.Version) != ModVersion.Parse(asset.Version))
                return null;

            if (asset.HashSource is "catalogSha256" or "publisherSha256")
                return asset.ReleaseIds.Complete && !DllPackage.IsLatestAlias(entry.Tag) &&
                    string.Equals(DllPackage.PublishedReleaseTag(asset), entry.Tag, StringComparison.Ordinal) &&
                    string.Equals(Uri.UnescapeDataString(asset.Url.AbsolutePath),
                        $"/{entry.Repository}/releases/download/{entry.Tag}/{file}", StringComparison.OrdinalIgnoreCase) &&
                    ReleaseChecks.HasUnifiedPackagePlan(entry) && asset == entry.UnifiedReleaseAsset ? entry : null;

            var publishedAsset = new Uri($"https://github.com/{entry.Repository}/releases/download/{Uri.EscapeDataString(entry.Tag)}/{Uri.EscapeDataString(file)}");
            return asset.Url == publishedAsset || (ReleaseChecks.HasUnifiedPackagePlan(entry) &&
                asset == entry.UnifiedReleaseAsset) ? entry : null;
        }

        private async Task<InstallDraft> StageZipInstall(DllPackage.Asset asset, string origin, List<ModRow> inventory,
            CancellationToken token, bool planning, ReleaseChecks.Entry? targetEvidence = null, CatalogDownloadProgress progress = null,
            DllPackage.ArchiveLayout replacement = null)
        {
            if (progress?.Variant != null && asset.Digest != progress.VariantDigest)
                throw new IOException("The release changed after variant selection. Start the installation again.");
            string archive;
            if (progress?.VariantArchive != null)
            {
                progress.BeginVerification();
                archive = await progress.VariantArchive.Take(asset, token);
                progress.BeginStaging();
            }
            else archive = await StageInstallAsset(asset, token, progress);
            string retained = null;
            try
            {
                string originalName = asset.Backup ?? asset.Url?.AbsolutePath;
                string normalized = DllPackage.NormalizePackageArchive(archive, originalName, token);
                try
                {
                    var source = targetEvidence is ReleaseChecks.Entry entry ? CatalogContentSource(entry, entry.File) : null;
                    var content = await DllPackage.TryStageContentArchive(normalized, normalized != archive, asset.Digest,
                        asset.Version, source, replacement?.Main, token);
                    if (content != null)
                    {
                        var member = content.Files[0];
                        if (inventory.Exists(row => SameName(row.File, content.Main)))
                        {
                            if (member.Staged != normalized) DropDraft(member.Staged);
                            throw new IOException("A ModComponent already occupies this file name.");
                        }
                        content.ArchiveHash = asset.Digest;
                        content.PublishedTag = DllPackage.PublishedReleaseTag(asset);
                        retained = member.Staged;
                        return new InstallDraft(content.Main, member.Staged, member.Hash, content.Content.Identity(asset.Version),
                            origin, Package: content) { RemoteArchive = true, OriginalReleaseTag = content.PublishedTag };
                    }
                    var extracted = await DllPackage.StageVariantArchive(normalized, token, replacing: replacement,
                        selectedVariant: replacement?.Variant ?? progress?.Variant,
                        resourceRoot: targetEvidence?.ResourceRoot, normalizedArchive: normalized != archive);
                    var draft = new InstallDraft(extracted.File, extracted.Path, null, default, origin, Package: extracted.Layout);
                    try
                    {
                        var identity = DllPackage.InspectInstallForReview(extracted.Path, asset.Version, inventory, planning, targetEvidence,
                            reviewVersionMismatch: targetEvidence.HasValue);
                        if (extracted.Layout != null)
                        {
                            extracted.Layout.Version = identity.Version;
                            extracted.Layout.ArchiveHash = asset.Url == null ? null : asset.Digest;
                            extracted.Layout.PublishedTag = DllPackage.PublishedReleaseTag(asset);
                        }
                        RejectUnverifiedManager(asset, identity);
                        return draft with { Identity = DllPackage.WithSplitContentDependency(identity, extracted.Layout), Hash = DllPackage.Digest(extracted.Path),
                            MissingPublishedChecksum = asset.MissingPublishedChecksum, RemoteArchive = asset.Url != null, TargetEvidence = targetEvidence,
                            ReviewedExpectedVersion = VersionDifference(asset.Version, identity.Version),
                            StagingStamp = DllPackage.ReadFileStamp(extracted.Path),
                            OriginalReleaseTag = DllPackage.PublishedReleaseTag(asset) };
                    }
                    catch (Exception error)
                    {
                        DllPackage.AddDeclaredModDetails(error, extracted.Path);
                        error.Data["Package structure"] = true;
                        DiscardInstall(draft);
                        throw;
                    }
                }
                finally { if (normalized != archive && normalized != retained) DropDraft(normalized); }
            }
            catch (DllPackage.ArchiveVariantRequired choice)
            {
                if (progress != null && asset.Url != null && !asset.MissingPublishedChecksum)
                {
                    choice.Digest = asset.Digest;
                    if (choice.Instructions == default)
                        choice.Instructions = DllPackage.ParseVariantInstructions(choice.Options, asset.VariantNotes);
                    if (choice.Instructions == default)
                        choice.Instructions = DllPackage.ParseVariantInstructions(choice.Options,
                            await DllPackage.ReadTaggedVariantInstructions(asset, token));
                    token.ThrowIfCancellationRequested();
                    choice.Archive = new DllPackage.VerifiedVariantArchive(archive, asset, shutdown.Token);
                    archive = null;
                }
                throw;
            }
            catch (Exception error)
            {
                if (asset.Url != null && !asset.MissingPublishedChecksum) error.Data["SHA-256 integrity"] = true;
                throw;
            }
            finally { if (archive != null && archive != retained) DropDraft(archive); }
        }

        internal static string NormalizeCatalogName(string value) =>
            string.Concat(Array.FindAll(value.ToCharArray(), char.IsLetterOrDigit)).ToUpperInvariant();

        private void LoadRemoved()
        {
            removedPackages = null;
            AddWork(token => ScanRemovedBackups(DllPackage.Root, token), items => removedPackages = items);
        }

        private static async Task<List<RemovedPackage>> ScanRemovedBackups(string root, CancellationToken token)
        {
            var items = new System.Collections.Concurrent.ConcurrentBag<RemovedPackage>();
            int invalid = 0;
            var folders = new List<(string Path, bool Flat)>();
            foreach (string path in new[] { Path.Combine(root, "Uninstalled"), Path.Combine(root, "FlatBackups") })
            {
                if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                bool flat = Path.GetFileName(path) == "FlatBackups";
                foreach (string folder in Directory.EnumerateDirectories(path))
                    if (!flat || Guid.TryParseExact(Path.GetFileName(folder), "N", out _))
                        folders.Add((folder, flat));
            }

            int next = -1;
            var readers = new Task[Math.Min(4, folders.Count)];
            for (int reader = 0; reader < readers.Length; reader++)
                readers[reader] = Task.Run(() =>
                {
                    int index;
                    while ((index = Interlocked.Increment(ref next)) < folders.Count)
                    {
                        token.ThrowIfCancellationRequested();
                        ReadFolder(folders[index]);
                    }
                }, token);
            await Task.WhenAll(readers).ConfigureAwait(false);
            if (items.IsEmpty && invalid != 0) throw new IOException("No local backup could be verified.");
            var result = new List<RemovedPackage>(items);
            result.Sort((left, right) =>
            {
                int order = right.Archived.CompareTo(left.Archived);
                return order == 0 ? StringComparer.Ordinal.Compare(left.Path, right.Path) : order;
            });
            return result;

            void ReadFolder((string Path, bool Flat) folder)
            {
                try
                {
                    if ((File.GetAttributes(folder.Path) & FileAttributes.ReparsePoint) != 0) return;
                    var archived = Directory.GetCreationTimeUtc(folder.Path);
                    var package = folder.Flat ? DllPackage.ReadFlatBackup(folder.Path) : DllPackage.ReadArchivedLayout(folder.Path);
                    string main = package == null ? null : DllPackage.ArchiveMainPath(folder.Path, package);
                    string expected = folder.Flat ? package.Files.Find(file => file.Relative == package.Main).Hash :
                        File.ReadAllText(Path.Combine(folder.Path, "sha256.txt")).Trim();
                    bool content = folder.Flat && package.Content != null;
                    var files = main == null ? Directory.EnumerateFiles(folder.Path, "*.dll") : new[] { main };
                    foreach (string file in files)
                    {
                        token.ThrowIfCancellationRequested();
                        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                        bool supported = content || (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                            DllPackage.IsSupportedAssetSize(file, new FileInfo(file).Length));
                        if (!supported || DllPackage.Digest(file) != expected)
                        {
                            Interlocked.Exchange(ref invalid, 1);
                            continue;
                        }
                        if (content)
                        {
                            items.Add(new RemovedPackage(package.Main, file, expected, package.Content.Name, package.Version, archived, package));
                            continue;
                        }
                        using var assembly = DllPackage.ReadPackageAssembly(file);
                        foreach (var attribute in assembly.CustomAttributes)
                        {
                            if (attribute.AttributeType.FullName != "MelonLoader.MelonInfoAttribute" ||
                                attribute.ConstructorArguments.Count < 3) continue;
                            var version = attribute.ConstructorArguments[2].Value as string;
                            var parsed = ModVersion.Parse(version);
                            if (parsed == null || folder.Flat && parsed != ModVersion.Parse(package.Version))
                            {
                                Interlocked.Exchange(ref invalid, 1);
                                break;
                            }
                            items.Add(new RemovedPackage(package?.Main ?? Path.GetFileName(file), file, expected,
                                attribute.ConstructorArguments[1].Value as string, version, archived, package));
                            break;
                        }
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or System.Text.Json.JsonException)
                { Interlocked.Exchange(ref invalid, 1); }
            }
        }

        private void PrepareArchiveRestore(RemovedPackage item)
        {
            if (item.Package.Flat)
            {
                PrepareInstallWithDependencies((installed, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    string folder = Path.GetDirectoryName(item.Path);
                    var backup = DllPackage.ReadFlatBackup(folder);
                    if (!SameName(item.File, backup.Main) || backup.Version != item.Version ||
                        backup.Files.Find(file => file.Relative == backup.Main).Hash != item.Hash)
                        throw new IOException("The flat package backup changed.");
                    var staged = DllPackage.StageArchivedLayout(folder, backup);
                    var main = staged.Files.Find(file => file.Relative == staged.Main);
                    var draft = new InstallDraft(item.File, main.Staged, item.Hash, default, "Local backup", Package: staged);
                    try
                    {
                        var identity = staged.Content?.Identity(item.Version) ??
                            DllPackage.InspectInstallForReview(main.Staged, item.Version, installed, true);
                        return Task.FromResult(draft with { Identity = DllPackage.WithSplitContentDependency(identity, staged) });
                    }
                    catch { DiscardInstall(draft); throw; }
                }, item.Name);
                return;
            }
            var inventory = new List<ModRow>(rows);
            AddWork(_ =>
            {
                var package = DllPackage.StageArchivedLayout(Path.GetDirectoryName(Path.GetDirectoryName(item.Path)), item.Package,
                    restoring: true);
                var main = package.Files.Find(file => SameName(file.Relative, package.Main));
                var draft = new InstallDraft(item.File, main.Staged, item.Hash, default, "Local backup", Package: package);
                try
                {
                    var identity = DllPackage.InspectInstall(main.Staged, item.Version, inventory);
                    return Task.FromResult(draft with { Identity = identity });
                }
                catch { DiscardInstall(draft); throw; }
            }, AcceptDraft, DiscardInstall);
        }

        private void PrepareRemovedDllRestore(RemovedPackage item)
        {
            if (DllPackage.HasPluginHistory(item.File, item.Hash))
            {
                PrepareInstallWithDependencies((inventory, token) =>
                {
                    var asset = new DllPackage.Asset(item.Version, item.Hash, null, new FileInfo(item.Path).Length, item.Path);
                    return StageInstall(item.File, asset, "Local backup", inventory, token, planning: true, plugin: true);
                }, item.Name);
                return;
            }
            var inventory = new List<ModRow>(rows);
            AddWork(async token =>
            {
                var asset = new DllPackage.Asset(item.Version, item.Hash, null, new FileInfo(item.Path).Length, item.Path);
                try { return await StageInstall(item.File, asset, "Local backup", inventory, token); }
                catch (IOException error) when (error.Data["Target game"] is DllPackage.TargetGameStatus.NotDeclared)
                {
                    var catalog = await ReadUnifiedCatalog(token);
                    if (catalog.Statistics.Stale || StandaloneBackupEvidence(catalog.Entries, item.Name, item.File,
                        item.Version, item.Hash, asset.Size) is not ReleaseChecks.Entry published) throw;
                    var reviewed = await StageInstall(item.File, asset, "Local backup", inventory, token, targetEvidence: published);
                    return reviewed with { OriginalReleaseTag = published.Tag };
                }
            }, AcceptDraft, DiscardInstall,
                error => ShowInstallFailure(item.Name, error, retry: () => PrepareRemovedDllRestore(item)));
        }

        internal static ReleaseChecks.Entry? StandaloneBackupEvidence(List<ReleaseChecks.Entry> entries,
            string name, string file, string version, string digest, long size)
        {
            ReleaseChecks.Entry? match = null;
            foreach (var entry in entries)
            {
                var asset = entry.UnifiedReleaseAsset;
                if (!entry.SingleDll || entry.Blocked || !entry.Eligible || entry.UnifiedId == null ||
                    !asset.ReleaseIds.Complete || asset.Size != size || !SameName(asset.Digest, digest) ||
                    !entry.MatchesCatalogName(name) || !ReleaseChecks.HasUnifiedPackagePlan(entry) ||
                    ModVersion.Parse(entry.Version) != ModVersion.Parse(version) ||
                    !CatalogTargetEvidence(entry, file, asset).HasValue) continue;
                if (match.HasValue) return null;
                match = entry;
            }
            return match;
        }

        private void PrepareInstall(string file, DllPackage.Asset asset, string origin)
        {
            if (origin != "Local backup")
            {
                PrepareInstallWithDependencies((inventory, token) => StageInstall(file, asset, origin, inventory, token, planning: true), file);
                return;
            }
            var inventory = new List<ModRow>(rows);
            AddWork(token => StageInstall(file, asset, origin, inventory, token), AcceptDraft, DiscardInstall,
                error => ShowInstallFailure(file, error, asset: asset, retry: () => PrepareInstall(file, asset, origin)));
        }

        private void PrepareInstallWithDependencies(Func<List<ModRow>, CancellationToken, Task<InstallDraft>> stage, string name, Func<string> selectedFile = null)
        {
            var entries = new List<ReleaseChecks.Entry>(compatibilityEntries);
            const bool extended = true;
            var inventory = PendingInstallInventory();
            var unavailable = UnavailableInstallDependencies();
            AddWork(async token =>
            {
                var draft = await stage(inventory, token);
                if (draft.Path == null) return null;
                if (DraftDependencyNames(draft, CombineDependencyEntries(entries)).Count == 0)
                {
                    var plan = new InstallPlan();
                    plan.Items.Add(draft);
                    return plan;
                }
                List<ReleaseChecks.Entry> catalogs;
                try { catalogs = await DependencyCatalogEntries(entries, token, extended); }
                catch { DiscardInstall(draft); throw; }
                return await PlanCatalogInstall(default, inventory, catalogs, unavailable, token, preparedRoot: draft);
            }, plan => { if (plan != null) AcceptInstallPlan(plan); },
                plan => { if (plan != null) DiscardInstallPlan(plan); }, error =>
                {
                    string file = selectedFile?.Invoke();
                    if (file != null) error.Data["Selected file"] = file;
                    ShowInstallFailure(error.Data["Declared mod name"] as string ?? file ?? name, error);
                });
        }

        private void ShowInstallFailure(string name, Exception error, ReleaseChecks.Entry? entry = null,
            DllPackage.Asset? asset = null, Action retry = null)
        {
            installErrorEntry = entry;
            installErrorAsset = error.Data["ReleaseAsset"] is DllPackage.Asset released ? released : asset;
            installErrorCause = error;
            installErrorRetry = IsRetryableInstallError(error) ? retry : null;
            installErrorName = name;
            installErrorMessage = FriendlyError(error);
            countInstallFailure = error is not CatalogAssetUnavailable && CountsAsOperationFailure(error);
            ManualDependencyInstall manual = null;
            for (var cause = error; cause != null; cause = cause.InnerException)
                if (cause is ManualDependencyInstall missing) { manual = missing; break; }
            if (manual != null)
            {
                string repo = ReleaseChecks.Repository("https://github.com/" + manual.Entry.Repository);
                var dependency = new ManualDependencyNotice(manual.RequiredName, manual.Entry.File,
                    manual.MinimumAssemblyVersion, manual.Entry.Plugin, repo);
                string version = manual.MinimumAssemblyVersion is string minimum ? " (assembly " + minimum + ")" : "";
                PublishNotification("manual-dependency:" + name + "|" + manual.RequiredName, "Manual dependency installation required",
                    name + " requires " + manual.RequiredName + version + ". " + manual.Message,
                    NotificationLevel.Warning, name, repo == null ? null : "dependency-releases", dependency: dependency);
                dependencyScanRequested = true;
            }
            else if (countInstallFailure)
                PublishNotification("install:" + name, "Mod installation blocked", FriendlyError(error),
                    NotificationLevel.Error, name, rows.Exists(row => row.Name == name) ? "manage" : null);
            if (error is not OperationCanceledException)
                ReportLauncherMessage(installErrorMessage, manual != null || !countInstallFailure ? MessageKind.Warning : MessageKind.Error);
            errorDialogScroll = UnityEngine.Vector2.zero;
            addMessage = default;
        }

        private static async Task<string> StageInstallAsset(DllPackage.Asset asset, CancellationToken token,
            CatalogDownloadProgress progress)
        {
            if (progress == null)
                return await DllPackage.Stage(null, asset, (_, _) => { }, () => { }, token, reviewMissingChecksum: true);
            string path = await DllPackage.Stage(null, asset, progress.Report, progress.BeginVerification, token, reviewMissingChecksum: true);
            progress.BeginStaging();
            return path;
        }

        private async Task<InstallDraft> StageInstall(string file, DllPackage.Asset asset, string origin, List<ModRow> inventory, CancellationToken token, bool planning = false,
            ReleaseChecks.Entry? targetEvidence = null, bool plugin = false, CatalogDownloadProgress progress = null,
            ModRow replacement = null, bool detectCatalogPlugin = false, DllPackage.Asset? alternative = null)
        {
            if (replacement == null) DllPackage.InstallTarget(file);
            else DllPackage.VerifyDependencyReplacementTarget(file, replacement);
            if (asset.HasCompanionAssets && (asset.Companion == null && alternative == null || plugin))
                throw new IOException("Manual package structure: the release includes separate game assets that cannot be matched safely.");
            DllPackage.ArchiveLayout package = null;
            string path;
            if (asset.Companion.HasValue)
            {
                package = await DllPackage.StageSplitRelease(file, asset,
                    (received, total) => progress?.Report(received, total), () => progress?.BeginVerification(), token,
                    replacement == null ? null : DllPackage.ReadInstalledFlat(replacement));
                progress?.BeginStaging();
                path = package.Files.Find(member => member.Relative == file).Staged;
            }
            else path = await StageInstallAsset(asset, token, progress);
            try
            {
                var identity = plugin ? DllPackage.InspectPluginForReview(path, asset.Version, inventory, planning) : detectCatalogPlugin ?
                    DllPackage.InspectCatalogInstall(path, asset.Version, inventory, planning, targetEvidence) :
                    DllPackage.InspectInstallForReview(path, asset.Version, inventory, planning, targetEvidence,
                    reviewVersionMismatch: targetEvidence.HasValue);
                if (replacement != null && replacement.ManagedPlugin != identity.Plugin)
                    throw new IOException("The release changes the installed dependency's Mods or Plugins target.");
                if (alternative is DllPackage.Asset possibleAlternative)
                    await DllPackage.VerifyReleaseAlternative(possibleAlternative, file, path, identity, token);
                RejectUnverifiedManager(asset, identity);
                if (package != null && !SameName(file, identity.Assembly + ".dll"))
                    throw new CatalogIdentityMismatch();
                if (package != null) package.Version = identity.Version;
                identity = DllPackage.WithSplitContentDependency(identity, package);
                return new InstallDraft(file, path, asset.Digest ?? DllPackage.Digest(path), identity, origin, Package: package,
                    MissingPublishedChecksum: asset.MissingPublishedChecksum) { TargetEvidence = identity.Plugin ? null : targetEvidence,
                        ReviewedExpectedVersion = VersionDifference(asset.Version, identity.Version),
                        StagingStamp = DllPackage.ReadFileStamp(path),
                        OriginalReleaseTag = DllPackage.PublishedReleaseTag(asset) };
            }
            catch (Exception error)
            {
                if (asset.Url != null && !asset.MissingPublishedChecksum) error.Data["SHA-256 integrity"] = true;
                if (asset.Url != null) DllPackage.AddDeclaredModDetails(error, path);
                DiscardPreparedFiles(path, package);
                throw;
            }
        }

        private static string VersionDifference(string expected, string actual) =>
            ModVersion.Parse(expected) is ModVersion version && version != ModVersion.Parse(actual) ? expected : null;

        private static void RejectUnverifiedManager(DllPackage.Asset asset, DllPackage.PackageIdentity identity)
        {
            if (!SameName(identity.Name, "TLD Mod Manager") && !SameName(identity.Assembly, "TldModManager")) return;
            if (asset.MissingPublishedChecksum || asset.HashSource == "catalogSha256")
                throw new IOException("Mod Manager requires a published SHA-256 checksum.");
            if (VersionDifference(asset.Version, identity.Version) != null)
                throw new IOException("Mod Manager requires an exact release DLL version match.");
            if (identity.RuntimeWarnings != null)
                throw new IOException("Mod Manager requires compatible runtime assemblies.");
        }

        private bool QueuedDependencyEnable(ModRow row)
        {
            foreach (var plan in transferDependencyPlans.Values)
                if (plan.Enable.Contains(row)) return true;
            foreach (var plan in queuedPlans.Values)
                if (plan.Enable.Contains(row)) return true;
            return false;
        }

        private void CancelInstall(InstallDraft item)
        {
            if (queuedPlans.TryGetValue(item, out var plan))
            {
                foreach (var member in plan.Items)
                {
                    queuedPlans.Remove(member);
                    newInstalls.Remove(member);
                    DiscardInstall(member);
                }
            }
            else
            {
                newInstalls.Remove(item);
                DropDraft(item.Path);
            }
            RefreshInventory();
        }

        private void DiscardInstall(InstallDraft item)
        {
            if (item.Package != null)
            {
                foreach (var file in item.Package.Files) DropDraft(file.Staged);
                if (item.Package.Settings is DllPackage.ArchiveFile settings) DropDraft(settings.Staged);
            }
            else if (item.Path != null) DropDraft(item.Path);
        }

        private void AcceptDraft(InstallDraft item)
        {
            if (item.Path == null) return;
            try { EnsureCatalogAllowsInstall(item); }
            catch (IOException error)
            {
                DiscardInstall(item);
                addMessage = OperationError(error);
                return;
            }
            if (newInstalls.Exists(other => SameName(other.File, item.File) ||
                SameName(other.Identity.Assembly, item.Identity.Assembly) || SameName(other.Identity.Name, item.Identity.Name)))
            {
                DropDraft(item.Path);
                addMessage = new("An installation is already queued for this mod.", MessageKind.Warning);
                return;
            }
            reviewReturn = addPage;
            if (reviewReturn == AddPage.Catalog) wheelMotion[(int)ScrollSurface.Browse] = default;
            ShowAdd(AddPage.Review);
            draftInstall = item;
        }

        private static void ValidateInstallPlan(InstallPlan plan, List<ModRow> inventory, Dictionary<ModRow, bool> activation,
            List<ReleaseChecks.Entry> catalog)
        {
            var candidates = new List<ModRow>();
            foreach (var row in inventory)
                candidates.Add(plan.Enable.Contains(row) || (activation.TryGetValue(row, out bool enabled) && enabled)
                    ? WithDependencyState(row, ModState.Enabled) :
                    activation.TryGetValue(row, out _) ? WithDependencyState(row, ModState.Disabled) : row);
            foreach (var item in plan.Items)
                AddStagedInstall(candidates, item);
            var selected = new Dictionary<(string Consumer, DependencyRequirement Requirement), ModRow>();
            foreach (var dependency in plan.Dependencies)
            {
                var provider = candidates.Find(row => SameName(row.Path, dependency.ProviderPath));
                if (provider == null && dependency.CanonicalId != null)
                {
                    var equivalent = candidates.FindAll(row =>
                        ReleaseChecks.VerifiedDependencyId(row, catalog, dependency.CanonicalId) == dependency.CanonicalId &&
                        SameName(DllPackage.DiscoveryDigest(row.Path), dependency.Hash));
                    if (equivalent.Count == 1) provider = equivalent[0];
                }
                if (provider == null || provider.State != ModState.Enabled ||
                    !SameName(DllPackage.DiscoveryDigest(provider.Path), dependency.Hash) ||
                    dependency.CanonicalId != null &&
                        ReleaseChecks.VerifiedDependencyId(provider, catalog, dependency.CanonicalId) != dependency.CanonicalId ||
                    !SatisfiesBoundDependency(provider, dependency))
                    throw new IOException("The verified dependency changed or is no longer enabled: " + dependency.Requirement.Name);
                if (selected.TryGetValue((dependency.Consumer, dependency.Requirement), out var prior) && prior != provider)
                    throw new IOException("The queued plans select different providers for: " + dependency.Requirement.Name);
                selected[(dependency.Consumer, dependency.Requirement)] = provider;
            }
            var graph = DllPackage.ReadDependencies(candidates, catalog,
                (row, requirement) => selected.GetValueOrDefault((row.Path, requirement)));
            foreach (var item in plan.Items)
            {
                var peers = candidates.FindAll(row => row.Path != item.Path);
                ValidateDependencyReplacement(item, candidates);
                var identity = RecheckReviewedInstall(item, peers, catalog);
                if (identity.Plugin) VerifyPluginDependencyOrder(identity, peers);
                VerifyGraphDependencies(item.Path);
            }
            foreach (var row in plan.Enable)
            {
                var peers = candidates.FindAll(candidate => candidate.Path != row.Path);
                if (row.ManagedPlugin) VerifyPluginDependencyOrder(DllPackage.InspectPluginForReview(row.Path, row.Version, peers, false), peers);
                else if (row.ContentOnly) DllPackage.VerifyContentDependencies(DllPackage.ReadInstalledFlat(row), peers, catalog, row);
                else DllPackage.InspectInstall(row.Path, row.Version, peers);
                VerifyGraphDependencies(row.Path);
            }

            void VerifyGraphDependencies(string path)
            {
                var row = candidates.Find(candidate => SameName(candidate.Path, path));
                foreach (var dependency in graph.Closure(row, true))
                {
                    if (dependency.State != ModState.Enabled)
                        throw new IOException(row.Name + " requires " + dependency.Name + " to be enabled.");
                    var missing = graph.Missing(dependency);
                    if (missing.Count > 0)
                        throw new IOException(dependency.Name + " has unavailable required dependencies: " + string.Join(", ", missing));
                }
            }
        }

        private static bool SatisfiesBoundDependency(ModRow provider, DependencySelection selection)
        {
            var requirement = selection.Requirement;
            if (requirement.ContentMember) return selection.MemberHash != null &&
                SameName(DllPackage.VerifiedContentMemberDigest(provider, requirement.Name), selection.MemberHash);
            if (requirement.AssemblyVersion == null) return !provider.ContentOnly;
            var metadata = provider.Dependencies ?? Inventory.ReadDependencyMetadata(provider.Path);
            return SameName(metadata?.Name, requirement.Name) &&
                AssemblyEnvironment.MeetsAssemblyReferenceVersion(metadata?.Version, requirement.AssemblyVersion);
        }

        private List<ModRow> UnavailableInstallDependencies() =>
            rows.FindAll(row => removalPlans.ContainsKey(row) ||
                (toggles.TryGetValue(row, out var motion) && !motion.Target) ||
                (staged.ContainsKey(row) && !PlannedEnabled(row)));

        private List<ModRow> PendingInstallInventory(bool includeQueuedInstalls = true, bool excludeUnavailable = false)
        {
            var inventory = new List<ModRow>(rows.Count + newInstalls.Count);
            var unavailable = UnavailableInstallDependencies();
            foreach (var row in rows)
            {
                // Pending Restart rows are display-only. Their verified staged counterparts are added below.
                if (row.State == ModState.PendingRestart) continue;
                if (unavailable.Contains(row))
                {
                    if (!excludeUnavailable) inventory.Add(row);
                    continue;
                }
                bool enabled = PlannedEnabled(row) || (includeQueuedInstalls && QueuedDependencyEnable(row));
                if (staged.TryGetValue(row, out var replacement))
                {
                    inventory.Add(new ModRow(row.Name, replacement.Version, row.File,
                        enabled ? ModState.Enabled : ModState.Disabled, replacement.Path)
                        { ManagedPlugin = row.ManagedPlugin, ContentOnly = row.ContentOnly, PendingPackageChange = true });
                }
                else if (enabled && row.State == ModState.Disabled)
                    inventory.Add(WithDependencyState(row, ModState.Enabled));
                else inventory.Add(row);
            }
            foreach (var plan in transferDependencyPlans.Values)
            {
                foreach (var dependency in plan.Items)
                    AddStagedInstall(inventory, dependency);
                foreach (var row in plan.Enable)
                    EnableDependencyInInventory(inventory, row);
            }
            if (includeQueuedInstalls)
                foreach (var item in newInstalls)
                    AddStagedInstall(inventory, item);
            return inventory;
        }

        private static void AddStagedInstall(List<ModRow> inventory, InstallDraft item)
        {
            if (inventory.Exists(row => SameName(row.File, item.File) && SameName(row.Path, item.Path))) return;
            if (item.ReplacedDependency is ModRow replaced)
                inventory.RemoveAll(row => SameName(row.Path, replaced.Path));
            inventory.Add(StagedInstallRow(item));
        }

        private static ModRow StagedInstallRow(InstallDraft item) =>
            new(item.Identity.Name, item.Identity.Version, item.File, ModState.Enabled, item.Path)
            {
                ManagedPlugin = item.Identity.Plugin, ContentOnly = item.Package?.Content != null, PendingPackageChange = true,
                Content = item.Package?.Content,
                PreparedDependencyId = item.CanonicalDependencyId, PreparedPackage = item.Package,
                RepositoryIdentity = new Inventory.RepositoryIdentity(item.Identity.Assembly, item.Identity.Author),
                PreparedSource = new ReleaseChecks.SourceOptions(ReleaseChecks.Repository("https://github.com/" + item.Origin),
                    item.ReleaseAsset ?? item.File, item.TagPrefix, item.Prereleases, item.AliasTag)
            };

        private static string VerifiedDraftId(ReleaseChecks.Entry entry, InstallDraft draft, string asset,
            bool verifiedAlternative = false) =>
            (ReleaseChecks.HasUnifiedPackagePlan(entry) || verifiedAlternative) && SameName(entry.Repository, draft.Origin) &&
                SameName(entry.File, asset) && entry.Tag == draft.OriginalReleaseTag &&
                ModVersion.Parse(entry.Version) == ModVersion.Parse(draft.Identity.Version) &&
                (entry.InspectedAssetAssembly == null || SameName(entry.InspectedAssetAssembly, draft.Identity.Assembly)) &&
                SameName(entry.UnifiedReleaseAsset.PackageDigest, draft.Package?.ArchiveHash ?? draft.Hash)
                    ? entry.UnifiedId : null;

        private static DllPackage.PackageSourceReceipt InstallSource(ReleaseChecks.Entry entry, InstallDraft draft,
            string file, DllPackage.Asset asset, string canonicalId)
        {
            string digest = draft.Package?.ArchiveHash ?? draft.Hash;
            var source = ReleaseChecks.VerifiedPackageSource(entry, asset, entry.Repository, file, digest, canonicalId);
            if (source != null || asset.ReleaseIds.Release <= 0 || asset.ReleaseIds.Asset <= 0 ||
                asset.ReleaseIds.Repository > 0 || asset.Digest == null) return source;
            // An explicit install can still start from an older repository URL in Browse.
            // Only the exact verified GitHub release and asset IDs can link that URL to the snapshot.
            foreach (var candidate in ReadCachedUnifiedCatalog())
            {
                var matched = ReleaseChecks.VerifiedPackageSource(candidate, asset, entry.Repository, file, digest);
                if (matched == null) continue;
                if (source != null && !source.SameRelease(matched)) return null;
                source = matched;
            }
            return source;
        }

        private static HashSet<string> DraftDependencyNames(InstallDraft item, List<ReleaseChecks.Entry> catalog)
        {
            var required = new HashSet<string>(item.Identity.RequiredMods, StringComparer.OrdinalIgnoreCase);
            if (item.Components != null)
                foreach (var component in item.Components)
                    required.UnionWith(component.Dependencies);
            if (item.Package?.Content != null || catalog == null || catalog.Count == 0) return required;
            var metadata = Inventory.ReadDependencyMetadata(item.Path);
            if (metadata == null) return required;
            var supplemental = ReleaseChecks.CatalogRequirements(catalog, StagedInstallRow(item));
            if (supplemental != null)
                foreach (string name in supplemental)
                    if (!string.IsNullOrWhiteSpace(name) && !metadata.Optional.Contains(name)) required.Add(name);
            return required;
        }

        private static void EnableDependencyInInventory(List<ModRow> inventory, ModRow row)
        {
            int index = inventory.IndexOf(row);
            if (index >= 0)
                inventory[index] = WithDependencyState(row, ModState.Enabled);
        }

        private static ModRow WithDependencyState(ModRow row, ModState state) =>
            new(row.Name, row.Version, row.File, state, row.Path)
            {
                ManagedPlugin = row.ManagedPlugin, ContentOnly = row.ContentOnly, Content = row.Content,
                RepositoryIdentity = row.RepositoryIdentity, Dependencies = row.Dependencies,
                ManagedFlatPackage = row.ManagedFlatPackage, ManagedSplitRelease = row.ManagedSplitRelease,
                PreparedSource = row.PreparedSource, PendingPackageChange = row.PendingPackageChange,
                PreparedDependencyId = row.PreparedDependencyId, PreparedPackage = row.PreparedPackage,
                ComponentActivationMismatch = row.ComponentActivationMismatch,
                HasUnverifiedGeneratedComponents = row.HasUnverifiedGeneratedComponents
            };

        private static void VerifyPluginDependencyOrder(DllPackage.PackageIdentity plugin, List<ModRow> inventory)
        {
            foreach (string dependency in plugin.RequiredMods)
                if (!inventory.Exists(row => row.State == ModState.Enabled && row.Path != null &&
                    (row.ManagedPlugin || Inventory.IsPluginPath(row.Path)) && DllPackage.HasAssemblyName(row, dependency)))
                    throw new IOException(plugin.Name + " requires " + dependency + ", which is not an available early-load plugin.");
        }

        private static DllPackage.PackageIdentity RecheckReviewedInstall(InstallDraft item, List<ModRow> inventory,
            List<ReleaseChecks.Entry> catalog = null)
        {
            if ((item.TargetEvidence.HasValue || item.Identity.Plugin) && DllPackage.Digest(item.Path) != item.Hash)
                throw new IOException("The verified package changed. Prepare the installation again.");
            if (item.Package?.Content != null)
            {
                if (DllPackage.Digest(item.Path) != item.Hash) throw new IOException("The verified ModComponent changed.");
                DllPackage.VerifyContentDependencies(item.Package, inventory, catalog);
                if (item.Package.AdoptExistingPath != null && DllPackage.Digest(item.Package.AdoptExistingPath) != item.Hash)
                    throw new IOException("The manual ModComponent changed after verification.");
                return item.Identity;
            }
            var identity = item.Identity.Plugin ? DllPackage.InspectPluginForReview(item.Path, item.Identity.Version, inventory, false) :
                DllPackage.InspectInstallForReview(item.Path, item.Identity.Version, inventory, false, item.TargetEvidence);
            DllPackage.VerifySplitContentDependency(item.Package, inventory);
            if (identity.RuntimeWarnings != null && Array.Exists(identity.RuntimeWarnings, warning =>
                item.Identity.RuntimeWarnings == null || !Array.Exists(item.Identity.RuntimeWarnings, prior => prior == warning)))
                throw new IOException("Runtime compatibility changed. Cancel and review the package again.");
            return identity;
        }

        private void CollectInstallOperations(List<object> operations, Dictionary<ModRow, bool> activation)
        {
            if (newInstalls.Count == 0) return;
            var collected = new HashSet<InstallPlan>();
            var inventory = PendingInstallInventory(includeQueuedInstalls: false, excludeUnavailable: true);
            foreach (var item in newInstalls)
            {
                if (queuedPlans.TryGetValue(item, out var plan))
                {
                    if (!collected.Add(plan)) continue;
                    try
                    {
                        EnsureCatalogAllowsPlan(plan);
                        foreach (var row in plan.Enable)
                            if (IsRemovalQueued(row) || staged.ContainsKey(row) || activation.ContainsKey(row))
                                throw new IOException("A required mod has a conflicting pending change: " + row.Name);
                        // An installation may use a provider only if it is in this group or an earlier operation.
                        ValidateInstallPlan(plan, inventory, activation, DependencyEntries);
                        var installs = new List<object>();
                        var packageActivations = new List<object>();
                        var moves = new List<object>();
                        foreach (var member in plan.Items)
                        {
                            VerifyNoPendingReplacementConflict(member, activation);
                            if (member.ReplacedDependency != null) AddDependencyReplacementOperations(installs, member);
                            else installs.Add(DllPackage.InstallOperation(member.File, member.Path, member.Hash,
                                ReleaseChecks.Repository("https://github.com/" + member.Origin),
                                member.ReleaseAsset, member.TagPrefix, member.Prereleases, member.Package, member.AliasTag,
                                member.Identity, member.OriginalReleaseTag, member.PackageSource));
                        }
                        foreach (var row in plan.Enable)
                            CollectActivationMove(packageActivations, moves, row, true);
                        if (packageActivations.Count > 0 ||
                            plan.Items.Exists(member => member.Package?.Flat == true || member.ReplacedDependency != null))
                        {
                            // One sealed batch covers the dependency changes and all files of each flat package.
                            operations.AddRange(installs);
                            operations.AddRange(packageActivations);
                            FlushActivationMoves(operations, moves);
                        }
                        else operations.Add(new { Kind = "InstallGroup", Installs = installs, Moves = moves });
                        foreach (var member in plan.Items) AddStagedInstall(inventory, member);
                        foreach (var row in plan.Enable) EnableDependencyInInventory(inventory, row);
                    }
                    catch (Exception error)
                    {
                        throw new IOException("Installation plan could not be prepared: " + error.Message, error);
                    }
                    continue;
                }
                try
                {
                    EnsureCatalogAllowsInstall(item);
                    var identity = RecheckReviewedInstall(item, inventory);
                    if (Array.Exists(identity.RequiredMods, dependency => rows.Exists(row =>
                        (IsRemovalQueued(row) || (activation.TryGetValue(row, out bool target) && !target)) &&
                        DllPackage.HasAssemblyName(row, dependency))))
                        throw new IOException("A required mod is pending removal or disable.");
                    string repo = ReleaseChecks.Repository("https://github.com/" + item.Origin);
                    operations.Add(DllPackage.InstallOperation(item.File, item.Path, item.Hash, repo,
                        item.ReleaseAsset, item.TagPrefix, item.Prereleases, item.Package, item.AliasTag, identity,
                        item.OriginalReleaseTag, item.PackageSource));
                    AddStagedInstall(inventory, item);
                }
                catch (Exception error)
                {
                    throw new IOException($"{item.Identity.Name}: {error.Message}", error);
                }
            }
        }

        private static void EnsureCatalogAllowsInstall(List<ReleaseChecks.Entry> entries, string name, string file,
            string version, string repository)
        {
            var candidate = ModVersion.Parse(version);
            if (candidate == null) return;
            foreach (var entry in entries)
            {
                if (!entry.Blocked || ModVersion.Parse(entry.Version) != candidate) continue;
                bool sameName = entry.MatchesNormalizedCatalogName(NormalizeCatalogName(name));
                bool sameFile = !string.IsNullOrWhiteSpace(file) && SameName(file, entry.File);
                if (repository == null ? !sameName || !sameFile :
                    !SameName(repository, entry.Repository) || (!sameName && !sameFile)) continue;
                throw new IOException($"{name} is marked Not Working for The Long Dark {ReleaseChecks.GameVersion} in the community catalog.");
            }
        }

        private void EnsureCatalogAllowsInstall(InstallDraft item) =>
            EnsureCatalogAllowsInstall(compatibilityEntries, item.Identity.Name, item.File, item.Identity.Version,
                ReleaseChecks.Repository("https://github.com/" + item.Origin));

        private void EnsureCatalogAllowsPlan(InstallPlan plan)
        {
            foreach (var member in plan.Items) EnsureCatalogAllowsInstall(member);
            foreach (var row in plan.Enable)
                EnsureCatalogAllowsInstall(compatibilityEntries, row.Name, row.File, row.Version,
                    ReleaseChecks.Options(row).Repository);
        }
    }
}

