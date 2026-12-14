using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private void AddWork<T>(Func<CancellationToken, Task<T>> work, Action<T> finish, Action<T> discard = null, Action<Exception> onFailure = null)
        {
            int request = ++addRequest;
            var token = shutdown.Token;
            addBusy = true;
            addMessage = "";
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await work(token);
                    operationEvents.Enqueue(() =>
                    {
                        if (request != addRequest) { discard?.Invoke(result); return; }
                        addBusy = false;
                        finish(result);
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        if (request != addRequest) return;
                        addBusy = false;
                        addMessage = FriendlyError(error);
                        onFailure?.Invoke(error);
                        LoggerInstance.Warning("Add Mod: " + error.Message);
                    });
                }
            });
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
                    if (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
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
                !SameName(entry.Name?.Trim(), draft.Identity.Name?.Trim()) ||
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
            if (repo == null) { addMessage = "Enter a GitHub repository URL."; return; }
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
                if (releases.Count == 0) addMessage = "No verifiable stable release for this DLL.";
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
                : entry.Custom
                ? SameName(row.Name, entry.Name) && (!entry.SingleDll || SameName(row.File, entry.File))
                : NormalizeCatalogName(row.Name) == NormalizeCatalogName(entry.Name) ||
                  (!string.IsNullOrEmpty(entry.File) && SameName(row.File, entry.File));


        private sealed class CatalogAssetUnavailable : IOException
        {
            internal CatalogAssetUnavailable(string reason) : base(reason) { }
        }

        private static string CatalogKey(ReleaseChecks.Entry entry) => entry.Repository + "|" + entry.File + "|" + entry.Version;

        private string CatalogUnavailableReason(ReleaseChecks.Entry entry) =>
            CatalogUnavailable(entry);

        private static string PresentCatalogVersion(string version) =>
            string.IsNullOrWhiteSpace(version) ? "Unknown" : version.Trim();

        internal static string CatalogUnavailable(ReleaseChecks.Entry entry) =>
            SameName(entry.File, "TldModManager.dll") ? "TLD Mod Manager updates through its verified self-update channel." :
            entry.Blocked ? $"{entry.Name} is marked Not Working for The Long Dark {ReleaseChecks.GameVersion} in the community catalog." :
            entry.Repository == null ? "No GitHub release source is listed." :
            ModVersion.Parse(entry.Version) == null ? "No verifiable release version is listed." :
            KnownUnsupportedCatalogPackage(entry.File) ?? (entry.RequiresMultipleFiles ? "Catalog metadata lists multiple download files, but no single verified package archive is available." : null);

        internal static string KnownUnsupportedCatalogPackage(string file)
        {
            string extension = Path.GetExtension(file)?.ToLowerInvariant();
            return extension is ".modcomponent" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" or ".xz"
                ? $"Manual package structure: Standalone {extension} packages are not supported. Follow the publisher's installation instructions."
                : null;
        }

        private void PrepareCatalogInstall(ReleaseChecks.Entry entry)
        {
            var inventory = new List<ModRow>(rows);
            var entries = new List<ReleaseChecks.Entry>(compatibilityEntries);
            const bool extended = true;
            var planned = rows.FindAll(row => !PlannedEnabled(row) || removals.Contains(row));
            AddWork(async token => await FindCatalogInstallPlans(entry, inventory,
                await DependencyCatalogEntries(entries, token, extended), planned, token), options =>
                {
                    catalogInstallChoices = options.Choices;
                    catalogBlockedRelease = options.Blocked;
                    if (catalogInstallChoices.Count == 1 && options.Blocked == null)
                        SelectCatalogInstall(catalogInstallChoices[0].Plan);
                }, options => DiscardCatalogChoices(options.Choices),
                error =>
                {
                    ShowInstallFailure(entry.Name, error, entry, retry: () => PrepareCatalogInstall(entry));
                });
        }

        private readonly record struct CatalogInstallChoice(InstallPlan Plan, string Label, string Compatibility);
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

        private async Task<(List<CatalogInstallChoice> Choices, BlockedCatalogRelease? Blocked)> FindCatalogInstallPlans(
            ReleaseChecks.Entry entry, List<ModRow> inventory, List<ReleaseChecks.Entry> entries,
            List<ModRow> planned, CancellationToken token)
        {
            var choices = new List<CatalogInstallChoice>();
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
                if (DllPackage.HasSeparateCatalogVersion(entry) || DllPackage.HasCatalogPreviewTag(entry))
                {
                    var plan = await PlanCatalogInstall(entry, inventory, entries, planned, token);
                    choices.Add(new CatalogInstallChoice(plan, "Catalog Version",
                        CatalogCompatibility.Display(entry.Status, ReleaseChecks.GameVersion)));
                    return (choices, null);
                }
                if (!explicitTrack && catalogVersion != null && string.IsNullOrEmpty(file))
                {
                    var names = await DllPackage.AssetNames(entry.Repository, "", false, token);
                    var matching = names.FindAll(name => NormalizeCatalogName(Path.GetFileNameWithoutExtension(name)) ==
                        NormalizeCatalogName(entry.Name));
                    if (matching.Count == 1) file = matching[0];
                }
                if (!explicitTrack && catalogVersion != null &&
                    (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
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
                            var plan = await PlanCatalogInstall(entry, inventory, entries, planned, token, rootAsset: release);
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
                            if (error is CatalogIdentityMismatch) throw;
                        }
                    }
                }

                if (attempts < 3 && catalogRejection == null &&
                    (choices.Count == 0 || ModVersion.Parse(choices[0].Plan.Items[^1].Identity.Version) > catalogVersion))
                {
                    try
                    {
                        var plan = await PlanCatalogInstall(entry, inventory, entries, planned, token, rootAsset: catalogAsset);
                        choices.Add(new CatalogInstallChoice(plan, "Catalog Version",
                            CatalogCompatibility.Display(entry.Status, ReleaseChecks.GameVersion)));
                    }
                    catch (Exception error) when (error is IOException or BadImageFormatException or
                        InvalidDataException or System.Text.Json.JsonException or Mono.Cecil.AssemblyResolutionException)
                    {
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
        }
        private InstallPlan draftPlan;
        private readonly Dictionary<InstallDraft, InstallPlan> queuedPlans = new();

        private async Task<InstallPlan> PlanCatalogInstall(ReleaseChecks.Entry root, List<ModRow> inventory,
            List<ReleaseChecks.Entry> entries, List<ModRow> disabled, CancellationToken token, ModRow enableRoot = null,
            DllPackage.Asset? rootAsset = null, string[] repairRequirements = null, InstallDraft preparedRoot = default,
            string repairConsumer = null)
        {
            var plan = new InstallPlan();
            var staged = new List<InstallDraft>();
            var checking = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var graph = DllPackage.ReadDependencies(inventory, entries);
            try
            {
                if (preparedRoot.Path != null)
                {
                    staged.Add(preparedRoot);
                    EnsureCatalogAllowsInstall(entries, preparedRoot.Identity.Name, preparedRoot.File,
                        preparedRoot.Identity.Version, ReleaseChecks.Repository("https://github.com/" + preparedRoot.Origin));
                    foreach (string name in preparedRoot.Identity.RequiredMods) await Require(name, preparedRoot.Path);
                    plan.Items.Add(preparedRoot);
                }
                else if (repairRequirements != null)
                {
                    foreach (string name in repairRequirements) await Require(name, repairConsumer);
                }
                else if (enableRoot == null) await Visit(root);
                else
                {
                    foreach (var dependency in graph.Dependencies(enableRoot)) await Require(dependency.Name);
                    foreach (var missing in graph.Missing(enableRoot)) await Require(missing);
                    plan.Enable.Add(enableRoot);
                }
                if (plan.Items.Count == 0 && (repairRequirements == null || plan.Enable.Count == 0))
                    throw new IOException("No missing dependency could be linked to a verified catalog package.");
                ValidateInstallPlan(plan, inventory, new Dictionary<ModRow, bool>());
                return plan;
            }
            catch
            {
                foreach (var item in staged) DiscardInstall(item);
                throw;
            }

            async Task Visit(ReleaseChecks.Entry entry, string requiredIdentity = null)
            {
                string key = entry.Repository + "|" + entry.File + "|" + entry.Version;
                if (!checking.Add(key)) throw new IOException("Circular installation dependency: " + entry.Name);
                if (plan.Items.Exists(item => NormalizeCatalogName(item.Identity.Name) == NormalizeCatalogName(entry.Name)))
                {
                    checking.Remove(key);
                    return;
                }
                EnsureCatalogAllowsInstall(entries, entry.Name, entry.File,
                    entry.Equals(root) && rootAsset.HasValue ? rootAsset.Value.Version : entry.Version, entry.Repository);
                var draft = await StageCatalogPackage(entry, inventory, token, planning: true,
                    candidate: entry.Equals(root) ? rootAsset : null);
                staged.Add(draft);
                EnsureCatalogAllowsInstall(entries, draft.Identity.Name, draft.File, draft.Identity.Version, entry.Repository);
                if (requiredIdentity != null && !MatchesRequiredPackage(entry, requiredIdentity, draft))
                    throw new CatalogIdentityMismatch();
                try
                {
                    var requirements = new HashSet<string>(draft.Identity.RequiredMods, StringComparer.OrdinalIgnoreCase);
                    if (entry.Dependencies != null && ModVersion.Parse(entry.Version) == ModVersion.Parse(draft.Identity.Version))
                    {
                        if (entry.Custom && Array.Exists(entry.Dependencies, name => !requirements.Contains(name)))
                            throw new IOException("The custom catalog lists a dependency not declared as required by the verified DLL.");
                        requirements.UnionWith(entry.Dependencies);
                    }
                    foreach (string name in requirements)
                        if (!string.IsNullOrWhiteSpace(name)) await Require(name.Trim(), draft.Path);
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
            }

            async Task Require(string name, string consumer = null)
            {
                string normalized = NormalizeCatalogName(name);
                var installed = inventory.FindAll(row => SameName(row.Name, name) ||
                    (row.Path != null && DllPackage.HasAssemblyName(row.Path, name)));
                if (installed.Count == 0 && !entries.Exists(entry => entry.Custom &&
                    (SameName(entry.Name, name) || SameName(Path.GetFileNameWithoutExtension(entry.File ?? ""), name))))
                    installed = inventory.FindAll(row => NormalizeCatalogName(row.Name) == normalized ||
                        NormalizeCatalogName(Path.GetFileNameWithoutExtension(row.File ?? "")) == normalized);
                if (installed.Count > 1) throw new IOException("Multiple installed mods match required mod: " + name);
                var local = installed.Count == 1 ? installed[0] : null;
                if (local?.State is ModState.FailedToLoad or ModState.PendingRestart)
                    throw new IOException("Required mod is failed or already pending in a separate plan: " + name);
                if (local != null)
                {
                    EnsureCatalogAllowsInstall(entries, local.Name, local.File, local.Version, ReleaseChecks.Options(local).Repository);
                    if (disabled.Contains(local) && local.State != ModState.Disabled)
                        throw new IOException("Required mod has a pending disable or uninstall: " + name);
                    if (local.State == ModState.Enabled) plan.AlreadyInstalled.Add(local.Name);
                    if (local.State == ModState.Disabled && plan.Enable.Add(local))
                    {
                        foreach (var dependency in graph.Dependencies(local))
                            await Require(dependency.Name);
                        foreach (var missing in graph.Missing(local))
                            await Require(missing);
                    }
                    return;
                }
                var candidate = ResolveDependencyCatalogEntry(entries, name);
                string minimum = consumer == null ? null : DllPackage.DependencyAssemblyVersion(consumer, name);
                if (candidate.Plugin)
                    throw new ManualDependencyInstall(candidate, name, minimum,
                        "This required plugin must be installed manually in Plugins.");
                try { await Visit(candidate, name); }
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
            }
        }

        private static bool MatchesRequiredPackage(ReleaseChecks.Entry entry, string required, InstallDraft draft)
        {
            if (SameName(draft.Identity.Name, required) || SameName(draft.Identity.Assembly, required))
                return true;

            // Community dependencies can use the catalog display name (e.g. with spaces).
            // An actual CLR assembly reference must still match its exact assembly identity
            // during final plan validation.
            if (entry.Custom || !SameName(entry.Name, required) ||
                !MatchesCatalogAuthor(entry.Author, draft.Identity.Author) ||
                !SameName(draft.File, draft.Identity.Assembly + ".dll"))
                return false;

            string normalized = NormalizeCatalogName(required);
            return normalized.Length != 0 && normalized == NormalizeCatalogName(draft.Identity.Assembly);
        }

        internal static ReleaseChecks.Entry ResolveDependencyCatalogEntry(List<ReleaseChecks.Entry> entries, string name)
        {
            string normalized = NormalizeCatalogName(name);
            var candidates = entries.FindAll(entry => entry.CatalogError == null && entry.Repository != null &&
                (entry.Custom
                    ? SameName(entry.Name, name) || SameName(Path.GetFileNameWithoutExtension(entry.File ?? ""), name)
                    : NormalizeCatalogName(entry.Name) == normalized ||
                      NormalizeCatalogName(Path.GetFileNameWithoutExtension(entry.File ?? "")) == normalized));
            if (candidates.Count == 0)
                throw new IOException("No verified catalog source for required mod: " + name);
            var first = candidates.Find(entry => SameName(entry.Name, name));
            if (first.Repository == null) first = candidates[0];
            if (candidates.Exists(entry => !SameName(entry.Repository, first.Repository) ||
                !SameName(entry.File, first.File) ||
                (!SameName(entry.Name, first.Name) && (entry.Custom || first.Custom ||
                    NormalizeCatalogName(entry.Name) != NormalizeCatalogName(first.Name))) ||
                entry.Plugin != first.Plugin || entry.RequiresMultipleFiles != first.RequiresMultipleFiles ||
                entry.SingleDll != first.SingleDll || entry.LatestAsset != first.LatestAsset ||
                ModVersion.Parse(entry.Version) != ModVersion.Parse(first.Version) ||
                !SameName(entry.Tag ?? "", first.Tag ?? "") || entry.Beta != first.Beta))
                throw new IOException("Conflicting catalog sources for required mod: " + name);
            if (candidates.Exists(entry => entry.Blocked))
                throw new IOException("The community catalog marks this required mod Not Working: " + name);
            return first;
        }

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
            var inventory = new List<ModRow>(rows);
            var unavailable = rows.FindAll(item => removals.Contains(item) || (!PlannedEnabled(item) && IsEnabled(item)));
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
                        var targets = DllPackage.ReadDependencies(rows, compatibilityEntries)
                            .Plan(intent, IsEnabled, CanMoveActivation, removals.Contains);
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
                    if (DllPackage.Digest(item.Path) != item.Hash)
                        throw new IOException("A prepared package changed. Cancel and prepare the operation again.");
                    ReleaseChecks.RememberReviewedVersion(item.File, item.Identity.Name, item.Hash, item.Origin,
                        item.ReleaseAsset, item.ReviewedExpectedVersion, item.Identity.Version);
                }
        }

        private void QueueInstall()
        {
            var plan = draftPlan;
            try
            {
                if (plan == null) EnsureCatalogAllowsInstall(draftInstall);
                else EnsureCatalogAllowsPlan(plan);
            }
            catch (IOException error)
            {
                addMessage = error.Message;
                return;
            }
            if (plan != null)
            {
                foreach (var dependency in plan.Enable)
                    if (QueuedDependencyEnable(dependency) || QueuedRemovalDisable(dependency) ||
                        removals.Contains(dependency) || IsPendingPreview(dependency))
                    {
                        addMessage = "Cancel the conflicting pending change for " + dependency.Name + " first.";
                        return;
                    }
                foreach (var item in plan.Items)
                    if (newInstalls.Exists(other => SameName(other.File, item.File) || SameName(other.Identity.Assembly, item.Identity.Assembly)))
                    {
                        addMessage = "A dependency already belongs to another pending installation. Cancel that plan first.";
                        return;
                    }
                try
                {
                    if (plan.Items.Exists(item => item.ReviewedExpectedVersion != null))
                        ValidateInstallPlan(plan, rows.FindAll(row => !removals.Contains(row)), new Dictionary<ModRow, bool>());
                    RememberReviewedVersions(plan.Items);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    addMessage = FriendlyError(error);
                    return;
                }
                foreach (var item in plan.Items)
                {
                    newInstalls.Add(item);
                    queuedPlans[item] = plan;
                }
            }
            else
            {
                try { RememberReviewedVersions(new[] { draftInstall }); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    addMessage = FriendlyError(error);
                    return;
                }
                newInstalls.Add(draftInstall);
            }
            draftPlan = null;
            draftInstall = default;
            RefreshInventory();
            ShowAdd(AddPage.Closed);
        }

        internal static bool MatchesCatalogAuthor(string expected, string verified)
        {
            if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(verified)) return false;
            var authors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in verified.Split(',')) authors.Add(name.Trim());
            foreach (string name in expected.Split(','))
                if (name.Trim().Length == 0 || !authors.Contains(name.Trim())) return false;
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
            DllPackage.Asset? candidate = null)
        {
            string unavailable = CatalogUnavailable(entry);
            if (unavailable != null) throw new IOException(unavailable);
            var version = ModVersion.Parse(entry.Version);
            bool catalogComponent = DllPackage.HasSeparateCatalogVersion(entry);
            bool catalogPreview = DllPackage.HasCatalogPreviewTag(entry);
            string prefix = candidate.HasValue || catalogComponent || catalogPreview ? "" : DllPackage.ReleasePrefix(entry, version);
            if (catalogPreview)
                candidate = await DllPackage.CatalogPreviewRelease(entry, token);
            string expected = entry.File ?? "";
            var files = new List<string>();
            if (expected.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                expected.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) files.Add(expected);
            else
            {
                var names = await DllPackage.AssetNames(entry.Repository, prefix, entry.Tag != null, token);
                string normalizedName = NormalizeCatalogName(entry.Name);
                files.AddRange(names.FindAll(name => NormalizeCatalogName(Path.GetFileNameWithoutExtension(name)) == normalizedName));
                if (files.Count == 0 && names.Count == 1) files.Add(names[0]);
            }

            var verified = new List<(string File, DllPackage.Asset Asset)>();
            string rejectedAsset = null;
            if (catalogComponent)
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
                rejectedAsset ?? $"No matching DLL or ZIP release asset was found for version {entry.Version}.");
            var selected = verified[0];
            InstallDraft draft = default;
            try
            {
                if (selected.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    draft = await StageInstall(selected.File, selected.Asset, entry.Repository, inventory, token, planning,
                        CatalogTargetEvidence(entry, selected.File, selected.Asset));
                else
                    draft = await StageZipInstall(selected.Asset, entry.Repository, inventory, token, planning,
                        CatalogTargetEvidence(entry, selected.File, selected.Asset));
                string name = NormalizeCatalogName(entry.Name);
                bool matches = entry.Custom
                    ? SameName(entry.Name, draft.Identity.Name) || SameName(entry.Name, draft.Identity.Assembly)
                    : name == NormalizeCatalogName(draft.Identity.Name) || name == NormalizeCatalogName(draft.Identity.Assembly);
                bool verifiedAlias = MatchesPublishedCatalogAlias(entry, selected.File, selected.Asset, draft.Identity);
                if (!matches && !verifiedAlias || catalogComponent && !SameName(selected.File, draft.Identity.Assembly + ".dll") ||
                    draft.ReviewedExpectedVersion != null && ((!SameName(entry.Name, draft.Identity.Name) && !verifiedAlias) ||
                        !MatchesCatalogAuthor(entry.Author, draft.Identity.Author) ||
                        selected.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                        !SameName(selected.File, draft.Identity.Assembly + ".dll")) ||
                    (catalogComponent || catalogPreview || entry.Custom && !string.IsNullOrEmpty(entry.Author)) &&
                    !MatchesCatalogAuthor(entry.Author, draft.Identity.Author))
                    throw new CatalogIdentityMismatch();
                if (selected.Asset.HasCompanionAssets)
                    throw new IOException("Manual package structure: the release includes separate game assets.");
                if (draft.ReviewedExpectedVersion != null && (selected.Asset.CatalogBlocked || entry.Blocked))
                    throw new IOException("The selected release is marked incompatible with this game version.");
                return draft with { ReleaseAsset = selected.File, TagPrefix = prefix,
                    Prereleases = !catalogPreview && selected.Asset.Prerelease, CatalogPreviewTag = catalogPreview ? entry.Tag : null,
                    TestedLoader = ModVersion.Parse(entry.Version) == ModVersion.Parse(draft.Identity.Version) ? entry.Loader ?? "" : "",
                    CatalogGameStatus = ModVersion.Parse(entry.Version) == ModVersion.Parse(draft.Identity.Version) ? entry.Status : null,
                    AliasTag = catalogComponent || !candidate.HasValue && DllPackage.IsLatestAlias(entry.Tag) ? entry.Tag : null };
            }
            catch (Exception error)
            {
                error.Data["ReleaseAsset"] = selected.Asset;
                if (draft.Path != null)
                {
                    if (!draft.MissingPublishedChecksum) error.Data["SHA-256 integrity"] = true;
                    error.Data["Package structure"] = !selected.Asset.HasCompanionAssets;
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

        private static ReleaseChecks.Entry? CatalogTargetEvidence(ReleaseChecks.Entry entry, string file, DllPackage.Asset asset)
        {
            if (entry.Custom || entry.HasCatalogError || entry.CatalogError != null || entry.Plugin ||
                entry.RequiresMultipleFiles || asset.Digest == null || asset.MissingPublishedChecksum || asset.HasCompanionAssets ||
                asset.Url == null || string.IsNullOrEmpty(entry.Repository) || string.IsNullOrEmpty(entry.Tag) ||
                !SameName(entry.File, file) || ModVersion.Parse(entry.Version) != ModVersion.Parse(asset.Version))
                return null;

            var publishedAsset = new Uri($"https://github.com/{entry.Repository}/releases/download/{Uri.EscapeDataString(entry.Tag)}/{Uri.EscapeDataString(file)}");
            return asset.Url == publishedAsset ? entry : null;
        }

        private async Task<InstallDraft> StageZipInstall(DllPackage.Asset asset, string origin, List<ModRow> inventory,
            CancellationToken token, bool planning, ReleaseChecks.Entry? targetEvidence = null)
        {
            string archive = await DllPackage.Stage(null, asset, (_, _) => { }, () => { }, token, reviewMissingChecksum: true);
            try
            {
                var extracted = await DllPackage.StageArchive(archive, token);
                var draft = new InstallDraft(extracted.File, extracted.Path, null, default, origin, Package: extracted.Layout);
                try
                {
                    var identity = DllPackage.InspectInstallForReview(extracted.Path, asset.Version, inventory, planning, targetEvidence,
                        reviewVersionMismatch: targetEvidence.HasValue);
                    if (extracted.Layout != null)
                    {
                        extracted.Layout.Version = identity.Version;
                        extracted.Layout.ArchiveHash = asset.Url == null ? null : asset.Digest;
                    }
                    RejectUnverifiedManager(asset, identity);
                    return draft with { Identity = identity, Hash = DllPackage.Digest(extracted.Path),
                        MissingPublishedChecksum = asset.MissingPublishedChecksum, RemoteArchive = asset.Url != null, TargetEvidence = targetEvidence,
                        ReviewedExpectedVersion = VersionDifference(asset.Version, identity.Version) };
                }
                catch (Exception error)
                {
                    DllPackage.AddDeclaredModDetails(error, extracted.Path);
                    error.Data["Package structure"] = true;
                    DiscardInstall(draft);
                    throw;
                }
            }
            catch (Exception error)
            {
                if (asset.Url != null && !asset.MissingPublishedChecksum) error.Data["SHA-256 integrity"] = true;
                throw;
            }
            finally { DropDraft(archive); }
        }

        internal static string NormalizeCatalogName(string value) =>
            string.Concat(Array.FindAll(value.ToCharArray(), char.IsLetterOrDigit)).ToUpperInvariant();

        private void LoadRemoved()
        {
            removedPackages = null;
            AddWork(_ =>
            {
                var items = new List<RemovedPackage>();
                string root = Path.Combine(DllPackage.Root, "Uninstalled");
                if (!Directory.Exists(root)) return Task.FromResult(items);
                foreach (string folder in Directory.EnumerateDirectories(root))
                {
                    try
                    {
                        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                        string hash = File.ReadAllText(Path.Combine(folder, "sha256.txt")).Trim();
                        var package = DllPackage.ReadArchivedLayout(folder);
                        string packageDll = package == null ? null : DllPackage.ArchiveMainPath(folder, package);
                        var files = packageDll == null ? Directory.EnumerateFiles(folder, "*.dll") : new[] { packageDll };
                        foreach (string file in files)
                        {
                            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                            var asset = DllPackage.ManualAsset(file);
                            if (asset.Digest != hash) continue;
                            using var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(file);
                            foreach (var attribute in assembly.CustomAttributes)
                                if (attribute.AttributeType.FullName == "MelonLoader.MelonInfoAttribute" &&
                                    attribute.ConstructorArguments.Count >= 3)
                                    items.Add(new RemovedPackage(Path.GetFileName(file), file, hash,
                                        attribute.ConstructorArguments[1].Value as string, asset.Version, Directory.GetCreationTimeUtc(folder), package));
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException or System.Text.Json.JsonException)
                    {
                        // Ignore incomplete or corrupt backups.
                    }
                }
                items.Sort((left, right) => right.Archived.CompareTo(left.Archived));
                return Task.FromResult(items);
            }, items => removedPackages = items);
        }

        private void PrepareArchiveRestore(RemovedPackage item)
        {
            var inventory = new List<ModRow>(rows);
            AddWork(_ =>
            {
                var package = DllPackage.StageArchivedLayout(Path.GetDirectoryName(Path.GetDirectoryName(item.Path)), item.Package);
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
            var inventory = new List<ModRow>(rows);
            AddWork(token =>
            {
                var asset = new DllPackage.Asset(item.Version, item.Hash, null, new FileInfo(item.Path).Length, item.Path);
                return StageInstall(item.File, asset, "Local backup", inventory, token);
            }, AcceptDraft, DiscardInstall,
                error => ShowInstallFailure(item.Name, error, retry: () => PrepareRemovedDllRestore(item)));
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
            var inventory = new List<ModRow>(rows);
            var unavailable = rows.FindAll(row => removals.Contains(row) || (IsEnabled(row) && !PlannedEnabled(row)));
            AddWork(async token =>
            {
                var draft = await stage(inventory, token);
                if (draft.Path == null) return null;
                if (draft.Identity.RequiredMods.Length == 0)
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
            bool manual = false;
            for (var cause = error; cause != null; cause = cause.InnerException)
                if (cause is ManualDependencyInstall) { manual = true; break; }
            if (countInstallFailure || manual)
                PublishNotification("install:" + name, manual ? "Manual dependency installation required" : "Mod installation blocked",
                    FriendlyError(error), manual ? NotificationLevel.Warning : NotificationLevel.Error, name,
                    rows.Exists(row => row.Name == name) ? "manage" : null);
            errorDialogScroll = UnityEngine.Vector2.zero;
            addMessage = "";
        }

        private async Task<InstallDraft> StageInstall(string file, DllPackage.Asset asset, string origin, List<ModRow> inventory, CancellationToken token, bool planning = false,
            ReleaseChecks.Entry? targetEvidence = null)
        {
            DllPackage.InstallTarget(file);
            string path = await DllPackage.Stage(null, asset, (_, _) => { }, () => { }, token, reviewMissingChecksum: true);
            try
            {
                var identity = DllPackage.InspectInstallForReview(path, asset.Version, inventory, planning, targetEvidence,
                    reviewVersionMismatch: targetEvidence.HasValue);
                RejectUnverifiedManager(asset, identity);
                return new InstallDraft(file, path, asset.Digest ?? DllPackage.Digest(path), identity, origin,
                    MissingPublishedChecksum: asset.MissingPublishedChecksum) { TargetEvidence = targetEvidence, ReviewedExpectedVersion = VersionDifference(asset.Version, identity.Version) };
            }
            catch (Exception error)
            {
                if (asset.Url != null && !asset.MissingPublishedChecksum) error.Data["SHA-256 integrity"] = true;
                if (asset.Url != null) DllPackage.AddDeclaredModDetails(error, path);
                DropDraft(path);
                throw;
            }
        }

        private static string VersionDifference(string expected, string actual) =>
            ModVersion.Parse(expected) is ModVersion version && version != ModVersion.Parse(actual) ? expected : null;

        private static void RejectUnverifiedManager(DllPackage.Asset asset, DllPackage.PackageIdentity identity)
        {
            if (!SameName(identity.Name, "TLD Mod Manager") && !SameName(identity.Assembly, "TldModManager")) return;
            if (asset.MissingPublishedChecksum)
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
                addMessage = error.Message;
                return;
            }
            if (newInstalls.Exists(other => SameName(other.File, item.File) ||
                SameName(other.Identity.Assembly, item.Identity.Assembly) || SameName(other.Identity.Name, item.Identity.Name)))
            {
                DropDraft(item.Path);
                addMessage = "An installation is already queued for this mod.";
                return;
            }
            reviewReturn = addPage;
            ShowAdd(AddPage.Review);
            draftInstall = item;
        }

        private static void ValidateInstallPlan(InstallPlan plan, List<ModRow> inventory, Dictionary<ModRow, bool> activation)
        {
            var candidates = new List<ModRow>();
            foreach (var row in inventory)
                candidates.Add(plan.Enable.Contains(row) || (activation.TryGetValue(row, out bool enabled) && enabled)
                    ? new ModRow(row.Name, row.Version, row.File, ModState.Enabled, row.Path) :
                    activation.TryGetValue(row, out _) ? new ModRow(row.Name, row.Version, row.File, ModState.Disabled, row.Path) : row);
            foreach (var item in plan.Items)
                candidates.Add(new ModRow(item.Identity.Name, item.Identity.Version, item.File, ModState.Enabled, item.Path));
            foreach (var item in plan.Items)
                RecheckReviewedInstall(item, candidates.FindAll(row => row.Path != item.Path));
            foreach (var row in plan.Enable)
                DllPackage.InspectInstall(row.Path, row.Version, candidates.FindAll(candidate => candidate.Path != row.Path));
        }

        private static DllPackage.PackageIdentity RecheckReviewedInstall(InstallDraft item, List<ModRow> inventory)
        {
            if (item.TargetEvidence.HasValue && DllPackage.Digest(item.Path) != item.Hash)
                throw new IOException("The verified package changed. Prepare the installation again.");
            var identity = DllPackage.InspectInstallForReview(item.Path, item.Identity.Version, inventory, false, item.TargetEvidence);
            if (identity.RuntimeWarnings != null && Array.Exists(identity.RuntimeWarnings, warning =>
                item.Identity.RuntimeWarnings == null || !Array.Exists(item.Identity.RuntimeWarnings, prior => prior == warning)))
                throw new IOException("Runtime compatibility changed. Cancel and review the package again.");
            return identity;
        }

        private void CollectInstallOperations(List<object> operations, Dictionary<ModRow, bool> activation)
        {
            var collected = new HashSet<InstallPlan>();
            foreach (var item in newInstalls)
            {
                if (queuedPlans.TryGetValue(item, out var plan))
                {
                    if (!collected.Add(plan)) continue;
                    try
                    {
                        EnsureCatalogAllowsPlan(plan);
                        foreach (var row in plan.Enable)
                            if (removals.Contains(row) || staged.ContainsKey(row) || activation.ContainsKey(row))
                                throw new IOException("A required mod has a conflicting pending change: " + row.Name);
                        ValidateInstallPlan(plan, rows.FindAll(row => !removals.Contains(row)), activation);
                        var installs = new List<object>();
                        var moves = new List<object>();
                        foreach (var member in plan.Items)
                            installs.Add(DllPackage.InstallOperation(member.File, member.Path, member.Hash,
                                ReleaseChecks.Repository("https://github.com/" + member.Origin),
                                member.ReleaseAsset, member.TagPrefix, member.Prereleases, member.Package, member.AliasTag));
                        foreach (var row in plan.Enable)
                            moves.Add(DllPackage.CreateOperation(row, false, true, null, null));
                        operations.Add(new { Kind = "InstallGroup", Installs = installs, Moves = moves });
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
                    var identity = RecheckReviewedInstall(item, rows);
                    if (Array.Exists(identity.RequiredMods, dependency => rows.Exists(row =>
                        (removals.Contains(row) || (activation.TryGetValue(row, out bool target) && !target)) &&
                        row.Path != null && DllPackage.HasAssemblyName(row.Path, dependency))))
                        throw new IOException("A required mod is pending removal or disable.");
                    string repo = ReleaseChecks.Repository("https://github.com/" + item.Origin);
                    operations.Add(DllPackage.InstallOperation(item.File, item.Path, item.Hash, repo, package: item.Package));
                }
                catch (Exception error)
                {
                    throw new IOException($"{item.Identity.Name}: {error.Message}", error);
                }
            }
            DiscardInstall(draftInstall);
        }

        private static void EnsureCatalogAllowsInstall(List<ReleaseChecks.Entry> entries, string name, string file,
            string version, string repository)
        {
            var candidate = ModVersion.Parse(version);
            if (candidate == null) return;
            foreach (var entry in entries)
            {
                if (!entry.Blocked || ModVersion.Parse(entry.Version) != candidate) continue;
                bool sameName = !string.IsNullOrWhiteSpace(name) &&
                    NormalizeCatalogName(name) == NormalizeCatalogName(entry.Name);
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

