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

        private void ReadFileForInstall()
        {
            var inventory = new List<ModRow>(rows);
            AddWork(async token =>
            {
                string path = DllPackage.PickDll(includeZip: true, cancellation: token);
                if (path.Length == 0) return default;
                if (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    return await StageZipInstall(DllPackage.LocalArchive(path), "Local file", inventory, token, planning: false);
                return await StageInstall(Path.GetFileName(path), DllPackage.ManualAsset(path), "Local file", inventory, token);
            }, AcceptDraft, DiscardInstall, error => ShowInstallFailure("Install from File", error));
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

        private void LoadCatalog()
        {
            if (catalogLoading) return;
            var cached = ReleaseChecks.GetFreshCatalogEntries();
            if (cached != null)
            {
                if (!HasBrowseCatalog || !ReferenceEquals(cached, compatibilityEntries)) SetBrowseCatalog(cached);
                compatibilityEntries = cached;
                return;
            }
            if (!HasBrowseCatalog && compatibilityEntries.Exists(entry => entry.CatalogError == null))
                SetBrowseCatalog(compatibilityEntries);

            catalogLoading = true;
            var token = shutdown.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    var report = await ReleaseChecks.ReadCatalogReport(token);
                    operationEvents.Enqueue(() =>
                    {
                        catalogLoading = false;
                        LogCatalogStatistics(report.Statistics);
                        if (!HasBrowseCatalog || !ReferenceEquals(compatibilityEntries, report.Entries))
                            SetBrowseCatalog(report.Entries);
                        if (report.Entries.Exists(entry => entry.CatalogError == null))
                            compatibilityEntries = report.Entries;
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        catalogLoading = false;
                        LoggerInstance.Warning("Community catalog: " + error.Message);
                    });
                }
            });
        }

        private static bool MatchesCatalog(ModRow row, ReleaseChecks.Entry entry) =>
            NormalizeCatalogName(row.Name) == NormalizeCatalogName(entry.Name) ||
            (!string.IsNullOrEmpty(entry.File) && SameName(row.File, entry.File));

        private readonly Dictionary<string, string> unavailableCatalog = new(StringComparer.OrdinalIgnoreCase);

        private sealed class CatalogAssetUnavailable : IOException
        {
            internal CatalogAssetUnavailable(string reason) : base(reason) { }
        }

        private static string CatalogKey(ReleaseChecks.Entry entry) => entry.Repository + "|" + entry.File + "|" + entry.Version;

        private string CatalogUnavailableReason(ReleaseChecks.Entry entry) =>
            unavailableCatalog.TryGetValue(CatalogKey(entry), out string reason) ? reason : CatalogUnavailable(entry);

        private static string PresentCatalogVersion(string version) =>
            string.IsNullOrWhiteSpace(version) ? "Unknown" : version.Trim();

        private static string CatalogUnavailable(ReleaseChecks.Entry entry) =>
            entry.Blocked ? $"{entry.Name} is marked Not Working for The Long Dark {ReleaseChecks.GameVersion} in the community catalog." :
            entry.Repository == null ? "No GitHub release source is listed." :
            ModVersion.Parse(entry.Version) == null ? "No verifiable release version is listed." :
            entry.RequiresMultipleFiles ? "Catalog metadata lists multiple download files, but no single verified package archive is available." : null;

        private void PrepareCatalogInstall(ReleaseChecks.Entry entry)
        {
            var inventory = new List<ModRow>(rows);
            var entries = new List<ReleaseChecks.Entry>(compatibilityEntries);
            var planned = rows.FindAll(row => !PlannedEnabled(row) || removals.Contains(row));
            AddWork(token => FindCatalogInstallPlans(entry, inventory, entries, planned, token), options =>
                {
                    catalogInstallChoices = options.Choices;
                    catalogInstallNotice = options.Notice;
                    if (catalogInstallChoices.Count == 1 && options.Notice == null)
                        SelectCatalogInstall(catalogInstallChoices[0].Plan);
                }, options => DiscardCatalogChoices(options.Choices),
                error =>
                {
                    ShowInstallFailure(entry.Name, error, entry, retry: () => PrepareCatalogInstall(entry));
                    if (error is CatalogAssetUnavailable)
                    {
                        unavailableCatalog[CatalogKey(entry)] = FriendlyError(error);
                        addMessage = "";
                    }
                });
        }

        private readonly record struct CatalogInstallChoice(InstallPlan Plan, string Label, string Compatibility);
        private List<CatalogInstallChoice> catalogInstallChoices;
        private string catalogInstallNotice;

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

        private async Task<(List<CatalogInstallChoice> Choices, string Notice)> FindCatalogInstallPlans(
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
                        checkCompanionAssets: true, rejectedCandidate: (asset, reason) =>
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
                return (choices, rejected != null ? "A release passed validation and is available for installation. Blocked " +
                    (blockedVersion == null ? "release: " : $"release v{blockedVersion}: ") + FriendlyError(rejected) : null);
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
            DllPackage.Asset? rootAsset = null)
        {
            var plan = new InstallPlan();
            var staged = new List<InstallDraft>();
            var checking = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var graph = DllPackage.ReadDependencies(inventory);
            try
            {
                if (enableRoot == null) await Visit(root);
                else
                {
                    foreach (var dependency in graph.Dependencies(enableRoot)) await Require(dependency.Name);
                    foreach (var missing in graph.Missing(enableRoot)) await Require(missing);
                    plan.Enable.Add(enableRoot);
                }
                if (plan.Items.Count == 0)
                    throw new IOException("No missing dependency could be linked to a verified catalog package.");
                ValidateInstallPlan(plan, inventory, new Dictionary<ModRow, bool>());
                return plan;
            }
            catch
            {
                foreach (var item in staged) DiscardInstall(item);
                throw;
            }

            async Task Visit(ReleaseChecks.Entry entry)
            {
                string key = entry.Repository + "|" + entry.File + "|" + entry.Version;
                if (!checking.Add(key)) throw new IOException("Circular installation dependency: " + entry.Name);
                if (plan.Items.Exists(item => NormalizeCatalogName(item.Identity.Name) == NormalizeCatalogName(entry.Name)))
                {
                    checking.Remove(key);
                    return;
                }
                var draft = await StageCatalogPackage(entry, inventory, token, planning: true,
                    candidate: entry.Equals(root) ? rootAsset : null);
                staged.Add(draft);
                try
                {
                    var requirements = new HashSet<string>(draft.Identity.RequiredMods, StringComparer.OrdinalIgnoreCase);
                    if (entry.Dependencies != null) requirements.UnionWith(entry.Dependencies);
                    foreach (string name in requirements)
                        if (!string.IsNullOrWhiteSpace(name)) await Require(name.Trim());
                }
                catch (IOException error)
                {
                    var failure = new IOException(draft.Identity.Name + " requires a dependency: " + error.Message, error);
                    failure.Data["Dependencies"] = false;
                    throw failure;
                }
                if (plan.Items.Exists(item => SameName(item.File, draft.File) || SameName(item.Identity.Assembly, draft.Identity.Assembly)))
                    throw new IOException("Two catalog entries resolve to the same DLL: " + draft.File);
                plan.Items.Add(draft);
                checking.Remove(key);
            }

            async Task Require(string name)
            {
                string normalized = NormalizeCatalogName(name);
                var local = inventory.Find(row => NormalizeCatalogName(row.Name) == normalized ||
                    NormalizeCatalogName(Path.GetFileNameWithoutExtension(row.File ?? "")) == normalized ||
                    (row.Path != null && DllPackage.HasAssemblyName(row.Path, name)));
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
                var candidates = entries.FindAll(entry => NormalizeCatalogName(entry.Name) == normalized ||
                    NormalizeCatalogName(Path.GetFileNameWithoutExtension(entry.File ?? "")) == normalized);
                if (candidates.Count == 0 || candidates.Exists(entry => entry.Repository != candidates[0].Repository ||
                    entry.File != candidates[0].File || entry.Version != candidates[0].Version))
                    throw new IOException("Missing or incompatible dependency with no unique verified catalog source: " + name);
                await Visit(candidates[0]);
            }
        }

        private void AcceptInstallPlan(InstallPlan plan)
        {
            var root = plan.Items[plan.Items.Count - 1];
            AcceptDraft(root);
            if (draftInstall != root) { DiscardInstallPlan(plan); return; }
            draftPlan = plan;
        }

        private void DiscardInstallPlan(InstallPlan plan)
        {
            foreach (var item in plan.Items) DiscardInstall(item);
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
                foreach (var item in plan.Items)
                {
                    newInstalls.Add(item);
                    queuedPlans[item] = plan;
                }
            }
            else newInstalls.Add(draftInstall);
            draftPlan = null;
            draftInstall = default;
            RefreshInventory();
            ShowAdd(AddPage.Closed);
        }

        private async Task<InstallDraft> StageCatalogPackage(ReleaseChecks.Entry entry, List<ModRow> inventory, CancellationToken token, bool planning = false,
            DllPackage.Asset? candidate = null)
        {
            string unavailable = CatalogUnavailable(entry);
            if (unavailable != null) throw new IOException(unavailable);
            var version = ModVersion.Parse(entry.Version);
            string prefix = candidate.HasValue ? "" : DllPackage.ReleasePrefix(entry, version);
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
            if (candidate.HasValue)
                verified.Add((Uri.UnescapeDataString(candidate.Value.Url.Segments[^1]), candidate.Value));
            else foreach (string file in files)
            {
                var releases = await DllPackage.History(entry.Repository, file, token, prefix, entry.Tag != null, entry.Tag, entry.LatestAsset, entry.Version, rejectedAsset: reason => rejectedAsset = reason, checkCompanionAssets: true);
                foreach (var asset in releases)
                    if (ModVersion.Parse(asset.Version) == version) verified.Add((file, asset));
            }
            if (verified.Count != 1 && entry.LatestAsset)
            {
                var sameFile = files.Count == 1 ? files[0] : null;
                if (sameFile != null)
                {
                    var exact = await DllPackage.History(entry.Repository, sameFile, token,
                        rejectedAsset: reason => rejectedAsset ??= reason, checkCompanionAssets: true);
                    verified.Clear();
                    foreach (var asset in exact)
                        if (!asset.Prerelease && ModVersion.Parse(asset.Version) == version) verified.Add((sameFile, asset));
                }
            }
            if (verified.Count != 1) throw new CatalogAssetUnavailable(
                rejectedAsset ?? $"No unique SHA-256 verified release asset was found for version {entry.Version}.");
            var selected = verified[0];
            InstallDraft draft = default;
            try
            {
                if (selected.File.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    draft = await StageInstall(selected.File, selected.Asset, entry.Repository, inventory, token, planning);
                else
                    draft = await StageZipInstall(selected.Asset, entry.Repository, inventory, token, planning);
                string name = NormalizeCatalogName(entry.Name);
                if (name != NormalizeCatalogName(draft.Identity.Name) && name != NormalizeCatalogName(draft.Identity.Assembly))
                    throw new CatalogIdentityMismatch();
                if (selected.Asset.HasCompanionAssets)
                    throw new IOException("Manual package structure: the release includes separate game assets.");
                return draft with { ReleaseAsset = selected.File, TagPrefix = prefix, Prereleases = selected.Asset.Prerelease,
                    AliasTag = !candidate.HasValue && DllPackage.IsLatestAlias(entry.Tag) ? entry.Tag : null };
            }
            catch (Exception error)
            {
                error.Data["ReleaseAsset"] = selected.Asset;
                if (draft.Path != null)
                {
                    error.Data["SHA-256 integrity"] = true;
                    error.Data["Package structure"] = !selected.Asset.HasCompanionAssets;
                    error.Data["Target game"] = true;
                    error.Data["DLL version"] = true;
                    error.Data["MelonLoader requirements"] = true;
                    error.Data["Repository identity"] = error is not CatalogIdentityMismatch;
                }
                DiscardInstall(draft);
                throw;
            }
        }

        private async Task<InstallDraft> StageZipInstall(DllPackage.Asset asset, string origin, List<ModRow> inventory,
            CancellationToken token, bool planning)
        {
            string archive = await DllPackage.Stage(null, asset, (_, _) => { }, () => { }, token);
            try
            {
                var extracted = await DllPackage.StageArchive(archive, token);
                var draft = new InstallDraft(extracted.File, extracted.Path, null, default, origin, Package: extracted.Layout);
                try
                {
                    var identity = DllPackage.InspectInstall(extracted.Path, asset.Version, inventory, planning);
                    if (extracted.Layout != null)
                    {
                        extracted.Layout.Version = identity.Version;
                        extracted.Layout.ArchiveHash = asset.Url == null ? null : asset.Digest;
                    }
                    return draft with { Identity = identity, Hash = DllPackage.Digest(extracted.Path) };
                }
                catch (Exception error)
                {
                    error.Data["Package structure"] = true;
                    DiscardInstall(draft);
                    throw;
                }
            }
            catch (Exception error)
            {
                if (asset.Url != null) error.Data["SHA-256 integrity"] = true;
                throw;
            }
            finally { DropDraft(archive); }
        }

        private static string NormalizeCatalogName(string value) =>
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
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                items.RemoveAll(item => !seen.Add(item.File + "|" + item.Version + "|" + item.Hash));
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

        private void PrepareInstall(string file, DllPackage.Asset asset, string origin)
        {
            var inventory = new List<ModRow>(rows);
            AddWork(token => StageInstall(file, asset, origin, inventory, token), AcceptDraft, DiscardInstall,
                error => ShowInstallFailure(file, error, asset: asset, retry: () => PrepareInstall(file, asset, origin)));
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
            errorDialogScroll = UnityEngine.Vector2.zero;
            addMessage = "";
        }

        private async Task<InstallDraft> StageInstall(string file, DllPackage.Asset asset, string origin, List<ModRow> inventory, CancellationToken token, bool planning = false)
        {
            DllPackage.InstallTarget(file);
            string path = await DllPackage.Stage(null, asset, (_, _) => { }, () => { }, token);
            try
            {
                var identity = DllPackage.InspectInstall(path, asset.Version, inventory, planning);
                return new InstallDraft(file, path, asset.Digest, identity, origin);
            }
            catch (Exception error)
            {
                if (asset.Url != null) error.Data["SHA-256 integrity"] = true;
                DropDraft(path);
                throw;
            }
        }

        private bool QueuedDependencyEnable(ModRow row)
        {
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
                DllPackage.InspectInstall(item.Path, item.Identity.Version, candidates.FindAll(row => row.Path != item.Path));
            foreach (var row in plan.Enable)
                DllPackage.InspectInstall(row.Path, row.Version, candidates.FindAll(candidate => candidate.Path != row.Path));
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
                            installs.Add(DllPackage.InstallOperation(member.File, member.Path, member.Hash, member.Origin,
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
                    var identity = DllPackage.InspectInstall(item.Path, item.Identity.Version, rows);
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

