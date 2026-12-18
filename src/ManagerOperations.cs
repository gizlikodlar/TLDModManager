using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private readonly Dictionary<ModRow, string> rowMessages = new();
        private readonly ConcurrentQueue<Action> operationEvents = new();
        private readonly Dictionary<ModRow, ReleaseChecks.Result> sources = new();
        private readonly Queue<(ModRow Row, DllPackage.Asset Asset)> queuedTransfers = new();
        private readonly Dictionary<ModRow, (string Path, string Hash, string Version, string PublishedTag)> staged = new();
        private readonly Dictionary<ModRow, DllPackage.ArchiveLayout> stagedArchives = new();
        private readonly Dictionary<ModRow, DllPackage.Asset> attempts = new();
        private Task activeTransfer;
        private int? restartStartFrame;
        private VersionItem[] historyVersions;
        private int historyRequest;
        private ModRow connectionRow;
        private string connectionInput = "";
        private OperationMessage connectionMessage;
        private int connections;
        private string assetInput = "", prefixInput = "";
        private bool connectionPrereleases, editing, picking;
        private ReleaseChecks.SourceOptions displayedOptions;
        private Dictionary<string, string> assetChoices;
        private bool assetSelected;
        private Vector2 assetScroll;
        private (ModRow Row, DllPackage.Asset Asset, string Kind)? transferReview;
        private sealed class PreparedTransfer
        {
            internal readonly ModRow Row;
            internal readonly DllPackage.Asset Asset;
            internal readonly string Path, Digest;
            internal readonly string ReviewedExpectedVersion, Repository, ReleaseAsset;
            internal readonly DllPackage.ArchiveLayout Archive;
            internal readonly (ReleaseChecks.SourceOptions Options, string Original, long Revision)? DiscoveredSource;
            internal readonly InstallPlan Dependencies;
            internal readonly bool RequiresDlc;
            internal readonly DllPackage.FileStamp? StagingStamp;

            internal PreparedTransfer(ModRow row, DllPackage.Asset asset, string path, string digest,
                DllPackage.ArchiveLayout archive, InstallPlan dependencies, string reviewedExpectedVersion = null,
                string repository = null, string releaseAsset = null,
                (ReleaseChecks.SourceOptions Options, string Original, long Revision)? discoveredSource = null,
                bool requiresDlc = false)
            {
                Row = row;
                Asset = asset;
                Path = path;
                Digest = digest;
                Archive = archive;
                Dependencies = dependencies;
                ReviewedExpectedVersion = reviewedExpectedVersion;
                Repository = repository;
                ReleaseAsset = releaseAsset;
                DiscoveredSource = discoveredSource;
                RequiresDlc = requiresDlc;
                StagingStamp = DllPackage.ReadFileStamp(path);
            }
        }
        private PreparedTransfer transferDependencyReview;
        private List<PreparedTransfer> preparedUpdateBatch;
        private readonly Dictionary<ModRow, InstallPlan> transferDependencyPlans = new();
        private Vector2 transferDependencyScroll;
        private readonly Dictionary<ModRow, (ReleaseChecks.SourceOptions Options, string Original, long Revision)> stagedDiscovery = new();

        private static List<ModRow> DependencyPlanInventory(InstallPlan plan, List<ModRow> inventory)
        {
            var projected = inventory.ConvertAll(item => plan.Enable.Contains(item)
                ? WithDependencyState(item, ModState.Enabled) : item);
            foreach (var item in plan.Items)
                AddStagedInstall(projected, item);
            return projected;
        }

        private void AcceptPreparedTransfer(PreparedTransfer prepared)
        {
            var row = prepared.Row;
            staged.Add(row, (prepared.Path, prepared.Digest, prepared.Asset.Version, DllPackage.PublishedReleaseTag(prepared.Asset)));
            if (prepared.DiscoveredSource is { } discovery) stagedDiscovery.Add(row, discovery);
            if (prepared.Archive != null) stagedArchives.Add(row, prepared.Archive);
            if (prepared.Dependencies != null) transferDependencyPlans.Add(row, prepared.Dependencies);
            if (fileTransfers.Remove(row)) fileMessages[row] = new(PendingLabel("Update"), MessageKind.Warning);
            transfers[row] = new TransferView(TransferPhase.Ready, prepared.Asset.Size, prepared.Asset.Size, null);
            PublishNotification("failure:" + row.File, null, null, default);
            PublishNotification("file-update:" + row.File, null, null, default);
            RefreshInventory();
            LoggerInstance.Msg($"{row.Name}: verified SHA-256 {prepared.Digest}. Pending Restart.");
        }

        private void CancelPreparedTransfer()
        {
            var prepared = transferDependencyReview;
            if (prepared == null) return;
            transferDependencyReview = null;
            if (preparedUpdateBatch != null)
            {
                CancelPreparedBatch();
                return;
            }
            DiscardTransfer(prepared);
        }

        private void DiscardTransfer(PreparedTransfer prepared)
        {
            transfers.Remove(prepared.Row);
            fileTransfers.Remove(prepared.Row);
            attempts.Remove(prepared.Row);
            DiscardInstallPlan(prepared.Dependencies);
            DiscardPreparedFiles(prepared.Path, prepared.Archive);
        }

        private void CancelPreparedBatch()
        {
            foreach (var prepared in preparedUpdateBatch) DiscardTransfer(prepared);
            preparedUpdateBatch = null;
            while (queuedTransfers.TryDequeue(out var skipped))
            {
                transfers.Remove(skipped.Row);
                attempts.Remove(skipped.Row);
            }
        }

        private void DiscardPreparedFiles(string path, DllPackage.ArchiveLayout archive)
        {
            if (archive != null)
            {
                foreach (var file in archive.Files) DropDraft(file.Staged);
                if (archive.Settings is DllPackage.ArchiveFile settings) DropDraft(settings.Staged);
            }
            else if (path != null) DropDraft(path);
        }

        private string TransferTestedLoader(ModRow row, DllPackage.Asset asset) =>
            fileTransfers.Contains(row) ? "" :
                PublisherCompatibility(row, ReleaseChecks.Options(row).Repository, asset.Version).Loader ?? asset.TestedLoader;

        private void DrawTransferDependencyReview()
        {
            var prepared = transferDependencyReview;
            var packages = preparedUpdateBatch ?? new List<PreparedTransfer> { prepared };
            var details = new List<DialogRow>();
            var warnings = new List<DialogNotice>();
            bool review = false;
            foreach (var package in packages)
            {
                var repository = ReleaseChecks.Options(package.Row).Repository;
                var publisherTest = PublisherCompatibility(package.Row, repository, package.Asset.Version);
                bool fromFile = fileTransfers.Contains(package.Row);
                review |= AddPackageVerification(package.Row.Name, package.Asset.Version, fromFile ? "Local file" : repository ?? "Local backup",
                    package.Digest, package.Asset.MissingPublishedChecksum, TransferTestedLoader(package.Row, package.Asset), details, warnings,
                    includeVerified: true, remote: package.Asset.Url != null);
                review |= AddVersionReviewRows(package.Row.Name, package.ReviewedExpectedVersion, package.Asset.Version, details, warnings);
                review |= AddDlcReview(package.Row.Name, package.RequiresDlc, warnings);
                if (fromFile) details.Add(new DialogRow("Source", "Local file"));
                if (!fromFile && publisherTest.Repository != null)
                {
                    details.Add(new DialogRow("Compatibility Source", "gizlikodlar's collection"));
                    details.Add(new DialogRow("Last Tested Game Version", publisherTest.Game));
                }
                AddSplitReleaseFiles(package.Archive, details);
                if (package.Dependencies == null) continue;
                foreach (var item in package.Dependencies.Items)
                {
                    if (item.ReplacedDependency is ModRow replaced)
                        details.Add(new DialogRow(item.Identity.Name,
                            $"Update v{replaced.Version} → v{item.Identity.Version}", Green));
                    review |= AddPackageVerification(item.Identity.Name, item.Identity.Version, item.Origin, item.Hash,
                        item.MissingPublishedChecksum, item.TestedLoader, details, warnings,
                        includeVerified: true, remote: item.ReleaseAsset != null, archive: item.RemoteArchive);
                    review |= AddRuntimeReviewRows(item.Identity, details);
                    review |= AddVersionReviewRows(item.Identity.Name, item.ReviewedExpectedVersion, item.Identity.Version, details, warnings);
                    review |= AddDlcReview(item.Identity.Name, item.RequiresDlc, warnings);
                }
                foreach (var row in package.Dependencies.Enable)
                    details.Add(new DialogRow(row.Name, "Enable", Green));
            }
            warnings.Add(new DialogNotice("Queue these packages and their required dependencies together.", Pending));
            string reviewError = rowMessages.TryGetValue(prepared.Row, out var explanation) ? explanation : null;
            if (reviewError != null) warnings.Add(new DialogNotice(reviewError, ErrorColor));
            string action = preparedUpdateBatch != null ? "Update All" : transferKinds[prepared.Row];
            DrawDialog("Package Verification", details, warnings.ToArray(), ref transferDependencyScroll,
                review ? action + " Anyway" : "Confirm", false, CancelPreparedTransfer, () =>
                {
                    try
                    {
                        foreach (var package in packages)
                        {
                            if (!CanManage(package.Row) || IsRemovalQueued(package.Row) || staged.ContainsKey(package.Row) ||
                                !IsPreparedStagingFile(package.Path, package.StagingStamp))
                                throw new IOException("A prepared package changed. Cancel and prepare the operation again.");
                            if (package.Dependencies == null) continue;
                            EnsureCatalogAllowsPlan(package.Dependencies);
                            foreach (var item in package.Dependencies.Items)
                            {
                                VerifyNoPendingReplacementConflict(item);
                                if (!IsPreparedStagingFile(item.Path, item.StagingStamp))
                                    throw new IOException("A prepared dependency changed. Cancel and prepare the operation again.");
                            }
                        }
                        foreach (var package in packages)
                        {
                            if (package.ReviewedExpectedVersion != null)
                                ReleaseChecks.RememberReviewedVersion(package.Row.File, package.Row.Name, package.Digest,
                                    package.Repository, package.ReleaseAsset, package.ReviewedExpectedVersion, package.Asset.Version);
                            if (package.Dependencies != null) RememberReviewedVersions(package.Dependencies.Items);
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        rowMessages[prepared.Row] = FriendlyError(error);
                        return;
                    }
                    rowMessages.Remove(prepared.Row);
                    transferDependencyReview = null;
                    preparedUpdateBatch = null;
                    foreach (var package in packages) AcceptPreparedTransfer(package);
                });
        }

        private void CollectTransferDependencyOperations(List<object> operations, Dictionary<ModRow,bool> activation)
        {
            if (transferDependencyPlans.Count == 0) return;
            var combined = new InstallPlan();
            foreach (var plan in transferDependencyPlans.Values)
            {
                EnsureCatalogAllowsPlan(plan);
                foreach (var item in plan.Items)
                {
                    VerifyNoPendingReplacementConflict(item, activation);
                    var existing = combined.Items.Find(other => SameName(item.File, other.File) ||
                        SameName(item.Identity.Assembly, other.Identity.Assembly));
                    if (existing.Path != null && SameName(existing.File, item.File) &&
                        SameName(existing.Identity.Assembly, item.Identity.Assembly) &&
                        SameName(existing.Origin, item.Origin) && SameName(existing.Hash, item.Hash) &&
                        ((existing.Package == null && item.Package == null) ||
                            (!string.IsNullOrEmpty(item.Package?.ArchiveHash) &&
                             SameName(existing.Package?.ArchiveHash, item.Package.ArchiveHash))))
                        continue;
                    if (existing.Path != null || newInstalls.Exists(other => SameName(item.File, other.File) ||
                        SameName(item.Identity.Assembly, other.Identity.Assembly)))
                        throw new IOException("A required package is already queued in another plan: " + item.Identity.Name);
                    combined.Items.Add(item);
                }
                combined.Enable.UnionWith(plan.Enable);
                combined.Dependencies.AddRange(plan.Dependencies);
            }
            var inventory = rows.FindAll(row => !IsRemovalQueued(row));
            foreach (var row in combined.Enable)
                if (!inventory.Contains(row) || staged.ContainsKey(row) || activation.ContainsKey(row) ||
                    !CanMoveActivation(row) || IsEnabled(row))
                    throw new IOException("A required mod has a conflicting pending change: " + row.Name);
            ValidateInstallPlan(combined, inventory, activation, DependencyEntries);
            var projected = DependencyPlanInventory(combined, inventory);
            foreach (var entry in activation)
            {
                int index = projected.FindIndex(row => SameName(row.Path, entry.Key.Path));
                if (index >= 0)
                    projected[index] = WithDependencyState(projected[index], entry.Value ? ModState.Enabled : ModState.Disabled);
            }
            foreach (var entry in transferDependencyPlans)
            {
                var row = entry.Key;
                var version = stagedArchives.TryGetValue(row, out var archive) ? archive.Version : DllPackage.ReadModVersion(staged[row].Path);
                DllPackage.VerifyContentDependencies(archive, projected, DependencyEntries);
                if (archive?.Content == null) DllPackage.VerifyTransfer(row, staged[row].Path, version, projected, false);
            }
            foreach (var item in combined.Items)
                if (item.ReplacedDependency != null) AddDependencyReplacementOperations(operations, item);
                else operations.Add(DllPackage.InstallOperation(item.File, item.Path, item.Hash, item.Origin,
                    item.ReleaseAsset, item.TagPrefix, item.Prereleases, item.Package, item.AliasTag,
                    item.Identity, item.OriginalReleaseTag, item.PackageSource));
            var dependencyMoves = new List<object>();
            foreach (var row in combined.Enable)
                CollectActivationMove(operations, dependencyMoves, row, true);
            FlushActivationMoves(operations, dependencyMoves);
        }

        private void CompleteOperations()
        {
            while (operationEvents.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception error) { LoggerInstance.Error("Mod operation completion: " + error); }
            }
            if (activeTransfer == null && transferDependencyReview == null && queuedTransfers.Count > 0)
            {
                var job = queuedTransfers.Dequeue();
                StartTransfer(job.Row, job.Asset);
            }
        }

        private readonly Dictionary<ModRow, string> sourceErrors = new();
        private int CheckedReleaseCount => releases.Count - CountUncheckedReleases();

        private int CountUncheckedReleases()
        {
            int count = 0;
            foreach (var row in sourceErrors.Keys)
                if (releases.ContainsKey(row)) count++;
            return count;
        }
        private void RecordSource(ReleaseChecks.Result result)
        {
            var row = result.Row;
            if (result.Repository != null && ReleaseChecks.IsDisconnected(row)) return;
            if (result.Error != null)
            {
                sourceErrors[row] = result.Error;
                if (result.Method == "Unified Catalog" && result.CatalogIdentity.HasValue)
                {
                    // Detection-only results carry no executable assets.
                    sources[row] = result;
                    releases.Remove(row);
                    checkedWithoutSource.Remove(row);
                    installedSourcesChanged = true;
                    return;
                }
                if (result.Method == "Unified Catalog" && sources.TryGetValue(row, out var detection) && detection.Error != null)
                {
                    sources.Remove(row);
                    releases.Remove(row);
                    installedSourcesChanged = true;
                }
                if (!ReleaseChecks.IsDiscoveryStatus(result.Error))
                    LoggerInstance.Warning($"{row.Name}: {result.Error}");
                if (sources.TryGetValue(row, out var old) && old.CatalogDiscovery.HasValue &&
                    result.Error is ReleaseChecks.NoDiscoverySource or ReleaseChecks.DiscoveryConflict or ReleaseChecks.DiscoveryMismatch)
                {
                    sources.Remove(row);
                    releases.Remove(row);
                    installedSourcesChanged = true;
                }
                if (!result.CatalogDiscovery.HasValue && (result.Assets.Count == 0 || sources.ContainsKey(row))) return;
            }
            else sourceErrors.Remove(row);
            if (result.Repository == null)
            {
                if (result.Error == null) checkedWithoutSource.Add(row);
                if (sources.Remove(row)) installedSourcesChanged = true;
                releases.Remove(row);
                return;
            }
            checkedWithoutSource.Remove(row);
            if (!sources.TryGetValue(row, out var priorSource) ||
                !string.Equals(priorSource.Repository, result.Repository, StringComparison.OrdinalIgnoreCase))
                installedSourcesChanged = true;
            if (!result.CatalogDiscovery.HasValue && !result.UnifiedPackage.HasValue && result.CatalogVersion != null && priorSource.Repository == result.Repository &&
                priorSource.Revision == result.Revision && priorSource.ObservedFile == result.ObservedFile &&
                priorSource.Assets != null && result.Assets.Count == 0)
                result = result with { Assets = priorSource.Assets, InstalledDigest = priorSource.InstalledDigest };
            sources[row] = result;
            if (result.CatalogVersion != null)
            {
                if (result.Method == "Community Catalog")
                    LoggerInstance.Msg($"{row.Name}: Community Catalog compared installed {row.Version} with GitHub stable {result.CatalogVersion}.");
                bool catalogAvailable = ModVersion.Parse(result.CatalogVersion) > ModVersion.Parse(row.Version) &&
                    !ReleaseChecks.IsReviewedVersion(row, DllPackage.DiscoveryDigest(row.Path), result.Repository,
                        ReleaseChecks.Options(row, result.Repository).Asset, result.CatalogVersion);
                var catalogVersions = catalogAvailable ? new[]
                {
                    new VersionItem(result.CatalogVersion, result.Method, false, true),
                    new VersionItem(row.Version, "", true, false)
                } : new[] { new VersionItem(row.Version, "", true, true) };
                releases[row] = new ReleaseInfo(catalogAvailable ? ReleaseStatus.Available : ReleaseStatus.Current, catalogVersions);
                return;
            }
            if (connectionRow == row && !editing) displayedOptions = ReleaseChecks.Options(row);
            if (result.Assets.Count == 0) return;
            ModVersion installed = ModVersion.Parse(row.Version);
            ModVersion latest = installed;
            string available = row.Version;
            foreach (var item in result.Assets)
                if (!item.Prerelease && ModVersion.Parse(item.Version) is ModVersion version && !version.IsPrerelease && version > latest)
                {
                    latest = version;
                    available = item.Version;
                }
            var versions = latest > installed ? new[]
            {
                new VersionItem(available, "GitHub release", false, true), new VersionItem(row.Version, "", true, false)
            } : new[] { new VersionItem(row.Version, "", true, true) };
            releases[row] = new ReleaseInfo(latest > installed ? ReleaseStatus.Available : ReleaseStatus.Current, versions);
            LoggerInstance.Msg($"{row.Name}: {result.Method} ({result.Repository}), {result.Assets.Count} verified-metadata release assets.");
        }

        private const string ManualPackageMessage =
            "This package was installed outside Mod Manager. Follow the publisher's instructions to update or remove it.";

        private ReleaseChecks.Entry ManualPackage(ModRow row, bool recheckOwnership = false)
        {
            if (sources.TryGetValue(row, out var discovery) && discovery.CatalogDiscovery is ReleaseChecks.Entry entryHint &&
                (entryHint.RequiresMultipleFiles || DllPackage.IsPackageArchive(entryHint.File)))
                return ReleaseChecks.OwnsReviewedStandalone(entryHint, row, recheckOwnership) || DllPackage.OwnedArchive(row) != null
                    ? default : entryHint;
            if (!sources.TryGetValue(row, out var source) || source.Assets == null ||
                !source.Assets.Exists(asset => asset.MatchesInstalled))
                return default;
            foreach (var entry in compatibilityEntries)
                if (ReleaseChecks.MatchesManualPackage(entry, row, source.Repository, recheckOwnership))
                    return DllPackage.OwnedArchive(row) == null ? entry : default;
            return default;
        }

        private bool CanManage(ModRow row, bool recheckOwnership = false) => row.ManagedFlatPackage ? !row.ComponentActivationMismatch && IsEnabled(row) :
            row.HasGeneratedComponents ? IsEnabled(row) && !row.HasUnverifiedGeneratedComponents && !row.ComponentActivationMismatch :
            ManualPackage(row, recheckOwnership).Repository == null && (DllPackage.Supports(row) || DllPackage.OwnedArchive(row) != null);

        private static List<DllPackage.Asset> LocalBackups(ModRow row) =>
            row.ManagedFlatPackage ? DllPackage.FlatBackups(row) :
                DllPackage.OwnedArchive(row) == null ? DllPackage.Backups(row) : DllPackage.ArchiveBackups(row);

        private bool CanQueueDisable(ModRow row)
        {
            try
            {
                dependencyGraph ??= DllPackage.ReadDependencies(rows, DependencyEntries);
                foreach (var dependent in dependencyGraph.Closure(row, false))
                    if (dependent != row && PlannedEnabled(dependent)) return false;
                if (!IsPendingPreview(row) && DllPackage.CanDisable(row, rows)) return true;
                LoggerInstance.Warning($"{row.Name} is required by an enabled mod.");
            }
            catch (Exception error) { LoggerInstance.Warning(error.Message); }
            return false;
        }

        private bool findingAssets;
        private float suggestAt;
        private void PrepareConnection(ModRow row)
        {
            if (connectionRow != row)
            {
                connectionRow = row;
                displayedOptions = ReleaseChecks.Options(row);
                suggestAt = 0;
                assetChoices = null;
                editing = false;
                connectionMessage = default;
            }
        }

        private LoadingState connectionLoading;
        private ModRow connectionLoadingRow;
        private bool ConnectionLoading(ModRow row) => connections > 0 && connectionLoadingRow == row;

        private float DrawConnection(ModRow row, float x, float y, float width)
        {
            bool linked = displayedOptions.Repository != null;
            var edit = new Rect(x, y, linked ? width - 291 : width, 36);
            bool changeAsset = linked && Control(new Rect(x + width - 279, y, 130, 36), "Change Asset", Green,
                connections == 0 && !Busy(row), primary: true, dialogButton: true);
            var disconnect = new Rect(x + width - 137, y, 137, 36);

            if (Control(edit, linked ? "Edit Repository" : "Connect Repository", Green, connections == 0,
                primary: true, dialogButton: true) || changeAsset)
            {
                var settings = linked ? displayedOptions : ReleaseChecks.RememberedOptions(row);
                if (settings.Repository == null && sources.TryGetValue(row, out var source) &&
                    source.CatalogDiscovery is ReleaseChecks.Entry discovered)
                    settings = new ReleaseChecks.SourceOptions(discovered.Repository, discovered.File, "", false);
                connectionInput = settings.Repository == null ? "" : "https://github.com/" + settings.Repository;
                if (settings.AliasTag != null) connectionInput += "/releases/tag/" + Uri.EscapeDataString(settings.AliasTag);
                assetInput = settings.Asset;
                prefixInput = settings.TagPrefix;
                connectionPrereleases = settings.Prereleases;
                editing = changeAsset || !editing; repositoryField = 0; assetChoices = null; suggestAt = 0;
                assetSelected = !changeAsset && settings.Repository != null && !string.IsNullOrWhiteSpace(settings.Asset);
                connectionMessage = default;
                if (changeAsset) SelectAsset(forceSelection: true, allPrefixes: true);
            }
            if (linked)
            {

                if (Control(disconnect, "Disconnect", RemoveColor, connections == 0 && !Busy(row),
                    destructive: true, dialogButton: true))
                {
                    disconnectReview = row;
                    disconnectScroll = Vector2.zero;
                }
            }
            if (!editing)
            {
                if (ConnectionLoading(row))
                {
                    DrawLoadingState(new Rect(x, y + 36, width, 66), connectionLoading, "Verifying repository...");
                    return 106;
                }
                if (string.IsNullOrEmpty(connectionMessage.Text)) return 41;
                DrawMessage(new Rect(x, y + 36, width, 42), connectionMessage);
                return 76;
            }

            y += 40;
            Text(new Rect(x, y, 150, 33), "GitHub URL", 18, Muted);
            string previousUrl = connectionInput, previousPrefix = prefixInput;
            connectionInput = RepositoryField(1, new Rect(x + 150, y, width - 150, 33), connectionInput, 200);
            y += 37;
            Text(new Rect(x, y, 150, 33), "Release Asset", 18, Muted);
            string previousAsset = assetInput;
            assetInput = RepositoryField(2, new Rect(x + 150, y, width - 266, 33), assetInput, 150);
            if (assetInput != previousAsset) assetSelected = !string.IsNullOrWhiteSpace(assetInput);
            var browse = new Rect(x + width - 108, y, 108, 33);

            if (Control(browse, findingAssets ? "Searching..." : "Find Assets", Green,
                connections == 0, primary: true)) SelectAsset(forceSelection: true);
            y += 37;
            Text(new Rect(x, y, 150, 33), "Tag prefix", 18, Muted);
            prefixInput = RepositoryField(3, new Rect(x + 150, y, width - 150, 33), prefixInput, 80);
            y += 37;
            if (connectionInput != previousUrl || prefixInput != previousPrefix)
            {
                assetChoices = null;
                if (connectionInput != previousUrl) assetSelected = false;
            }
            if (connectionInput != previousUrl)
                suggestAt = ReleaseChecks.ParseReleaseAddress(connectionInput).Tag == null ? 0 : Time.unscaledTime + .65f;
            if (suggestAt > 0 && Time.unscaledTime >= suggestAt && connections == 0 && Event.current.type == EventType.Repaint)
                SelectAsset();
            var save = new Rect(x + width / 2, y, width / 2, 36);
            if (Control(save, connections > 0 && !findingAssets ? "Verifying..." : "Verify & Save", Green,
                connections == 0 && releaseCheck == null && suggestAt == 0 && assetChoices == null, primary: true))
            {
                if (assetSelected) Connect(row, connectionInput, assetInput, prefixInput, connectionPrereleases);
                else SelectAsset(saveAfterMatch: true);
            }
            if (ConnectionLoading(row))
            {
                DrawLoadingState(new Rect(x, y + 37, width, 66), connectionLoading,
                    findingAssets ? "Finding release assets..." : "Verifying repository...");
                return 249;
            }
            DrawMessage(new Rect(x, y + 37, width, 42), connectionMessage);
            if (assetChoices == null) return 225;
            y += 76;
            Text(new Rect(x, y, width, 28), "Asset Selection", 18, Muted);
            var choices = assetChoices;
            float height = Math.Min(113, choices.Count * 37);
            assetScroll = BeginSmoothScrollView(ScrollSurface.Assets, new Rect(x, y + 28, width, height), assetScroll,
                new Rect(0, 0, width - 18, choices.Count * 37));
            int index = 0;
            foreach (var choice in choices)
            {
                if (Control(new Rect(0, index++ * 37, width - 20, 33), choice.Key, Green, connections == 0,
                    primary: true))
                {
                    assetInput = choice.Key;
                    if (choice.Value != null) prefixInput = choice.Value;
                    assetSelected = true;
                    assetChoices = null;
                    connectionMessage = choice.Value == null
                        ? new("This asset has multiple tag prefixes. Enter the intended prefix before verifying.", MessageKind.Warning)
                        : new("Asset selected. Select Verify & Save to check the repository and release asset.", MessageKind.Success);
                }
            }
            EndSmoothScrollView();
            return 253 + height;
        }

        private void SelectAsset(bool forceSelection = false, bool saveAfterMatch = false, bool allPrefixes = false)
        {
            suggestAt = 0;
            var (repo, tag) = ReleaseChecks.ParseReleaseAddress(connectionInput);
            if (repo == null) { connectionMessage = new("Enter a GitHub repository or release URL first.", MessageKind.Warning); return; }
            string prefix = prefixInput.Trim();
            var row = connectionRow;
            bool includeInstalledPreview = ModVersion.Parse(row.Version)?.IsPrerelease == true;
            var token = shutdown.Token;
            string input = connectionInput;
            string currentAsset = assetInput;
            findingAssets = true;
            connectionMessage = default;
            connectionLoadingRow = row;
            connectionLoading = LoadingState.Begin();
            connections++;
            long activityId = StartLauncherActivity(RepositoryActivity);
            _ = Task.Run(async () =>
            {
                try
                {
                    var catalog = await ReadUnifiedCatalog(token).ConfigureAwait(false);
                    string requestedAsset = string.IsNullOrWhiteSpace(currentAsset) ? ReleaseChecks.InstallReceipt(row).Asset : currentAsset.Trim();
                    var catalogMatch = catalog.Statistics.Stale || requestedAsset == null ? default :
                        ReleaseChecks.MatchCatalogOnlyConnection(row, new(repo, requestedAsset, prefix, false), tag, catalog.Entries, out _);
                    bool catalogOnly = catalogMatch.UnifiedId != null;
                    var suggestion = tag == null || catalogOnly ? default : await DllPackage.SuggestRelease(row, repo, tag, token);
                    var choices = tag == null && (!catalogOnly || allPrefixes)
                        ? await DllPackage.ConnectionAssets(row, repo, allPrefixes ? "" : prefix, includeInstalledPreview, token)
                        : new Dictionary<string, string>(StringComparer.Ordinal);
                    if (catalogOnly) choices[catalogMatch.File] = prefix;
                    else if (tag != null)
                        foreach (string file in suggestion.Assets) choices[file] = suggestion.Prefix;
                    string match = catalogOnly ? catalogMatch.File : suggestion.Asset ?? ExactConnectionAsset(choices, row.File);
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        findingAssets = false;
                        FinishLauncherActivity(activityId, choices.Count != 0);
                        if (row != connectionRow || !editing || input != connectionInput ||
                            prefix != prefixInput.Trim() || currentAsset != assetInput) return;
                        if (tag != null && !catalogOnly)
                        {
                            connectionInput = DllPackage.IsLatestAlias(tag) ? input : "https://github.com/" + repo;
                            prefixInput = suggestion.Prefix;
                        }
                        if (choices.Count == 0)
                        {
                            connectionMessage = new("No verifiable release assets match this repository or filter.", MessageKind.Warning);
                            ReportLauncherMessage(connectionMessage.Text, connectionMessage.Kind);
                            return;
                        }
                        if (match != null && (!forceSelection || choices.Count == 1) &&
                            choices.TryGetValue(match, out var matchedPrefix) && matchedPrefix != null)
                        {
                            assetInput = match;
                            prefixInput = matchedPrefix;
                            assetSelected = true;
                            connectionMessage = catalogOnly
                                ? new("Catalog identity matched. Verify & Save connects for version checks. The published SHA-256 is unavailable.", MessageKind.Warning)
                                : new("Release asset found. Select Verify & Save to connect.", MessageKind.Success);
                            if (saveAfterMatch) Connect(row, connectionInput, assetInput, prefixInput, connectionPrereleases);
                            return;
                        }
                        assetChoices = choices;
                        assetScroll = Vector2.zero;
                        connectionMessage = new("Select the release asset for this mod.");
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        findingAssets = false;
                        FinishLauncherActivity(activityId, false);
                        if (row == connectionRow && input == connectionInput) connectionMessage = OperationError(error);
                    });
                }
            });
        }

        internal static string ExactConnectionAsset(Dictionary<string, string> choices, string installedFile)
        {
            string exact = null;
            foreach (var choice in choices.Keys)
            {
                if (choices.Count == 1) return choice;
                if (!string.Equals(choice, installedFile, StringComparison.OrdinalIgnoreCase)) continue;
                if (exact != null) return null;
                exact = choice;
            }
            return exact;
        }

        private ModRow disconnectReview;
        private Vector2 disconnectScroll;

        private void DrawDisconnectReview()
        {
            var row = disconnectReview;
            if (row == null) return;
            var details = new List<DialogRow>
            {
                new(row.Name, Heading: true),
                new("Repository", displayedOptions.Repository),
                new("GitHub updates and Reinstall will be unavailable until a repository is connected."),
                new("Local backups and Update from File remain available.")
            };
            DrawDialog("Confirm Disconnect", details, System.Array.Empty<DialogNotice>(), ref disconnectScroll,
                "Confirm Disconnect", true, () => disconnectReview = null, () =>
                {
                    disconnectReview = null;
                    Disconnect(row);
                });
        }

        private void Disconnect(ModRow row)
        {
            try
            {
                ReleaseChecks.Disconnect(row, displayedOptions);
                dependencyScanRequested = true;
                InvalidateDependencyDetails();
                displayedOptions = ReleaseChecks.Options(row);
                checkedWithoutSource.Add(row);
                if (sources.Remove(row)) installedSourcesChanged = true;
                sourceErrors[row] = ReleaseChecks.SourceDisconnected;
                if (attempts.TryGetValue(row, out var prior) && prior.Url != null) attempts.Remove(row);
                reinstallMessages.Remove(row);
                historyVersions = null;
                releases.Remove(row);
                editing = false;
                LoadHistory(row);
                LoggerInstance.Msg($"{row.Name}: repository disconnected.");
            }
            catch (Exception error) { connectionMessage = OperationError(error); }
        }

        private readonly Dictionary<ModRow, OperationMessage> fileMessages = new();
        private readonly HashSet<ModRow> fileTransfers = new();

        private void BeginManual(ModRow row, string path)
        {
            if (IsManager(row) || !CanManage(row) || IsRowPendingRestart(row) || Busy(row) || picking) return;
            var token = shutdown.Token;
            picking = true;
            fileMessages.Remove(row);
            _ = Task.Run(() =>
            {
                try
                {
                    bool archive = row.ManagedFlatPackage || DllPackage.OwnedArchive(row) != null;
                    string selected = path ?? DllPackage.PickDll(cancellation: token, zipOnly: archive);
                    if (archive && selected.Length > 0 && !DllPackage.IsPackageArchive(selected))
                        throw new IOException("Choose an archive containing the complete installed package.");
                    var asset = selected.Length == 0 ? default : archive ? DllPackage.LocalArchive(selected) : DllPackage.ManualAsset(selected);
                    operationEvents.Enqueue(() =>
                    {
                        picking = false;
                        if (!asset.HasPayload || !CanManage(row) || Busy(row) || staged.ContainsKey(row)) return;
                        fileTransfers.Add(row);
                        QueueTransfer(row, asset);
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        picking = false;
                        fileMessages[row] = OperationError(error);
                        if (CountsAsOperationFailure(error))
                            PublishNotification("file-update:" + row.File, "Mod update blocked", fileMessages[row].Text,
                                NotificationLevel.Error, row.Name, "manage");
                    });
                }
            });
        }

        private ReleaseChecks.ConnectionReview? repositoryReview;
        private Vector2 repositoryReviewScroll;

        private void DrawRepositoryReview()
        {
            if (repositoryReview is not { } review) return;
            var row = review.Result.Row;
            var details = new List<DialogRow>
            {
                new(row.Name, Heading: true),
                new("Repository", review.Options.Repository),
                new("Release asset", review.Options.Asset),
                new("Installed version", row.Version),
                new("Verified release DLL", review.Candidate.Version),
                new("The installed version was not found in this release stream. The downloaded DLL matches the mod name, assembly, author, and published SHA-256.")
            };
            DrawDialog("Confirm Repository Connection", details,
                new[] { new DialogNotice("Continue only if you trust this repository as the mod's publisher.", Pending) },
                ref repositoryReviewScroll, "Connect Repository", false, () => repositoryReview = null, () =>
                {
                    repositoryReview = null;
                    ApproveRepository(review);
                });
        }

        private void ApproveRepository(ReleaseChecks.ConnectionReview review)
        {
            connectionLoadingRow = review.Result.Row;
            connectionLoading = LoadingState.Begin();
            connections++;
            long activityId = StartLauncherActivity(RepositoryActivity);
            _ = Task.Run(() =>
            {
                try
                {
                    var result = ReleaseChecks.ApproveConnection(review);
                    operationEvents.Enqueue(() => { connections--; FinishLauncherActivity(activityId, ReleaseChecks.IsCurrent(result)); CompleteConnection(result); });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        FinishLauncherActivity(activityId, false);
                        if (connectionRow == review.Result.Row) connectionMessage = OperationError(error);
                    });
                }
            });
        }

        private void CompleteConnection(ReleaseChecks.Result result)
        {
            if (!ReleaseChecks.IsCurrent(result)) return;
            var row = result.Row;
            editing = false;
            RecordSource(result);
            RequestInventoryRefresh();
            if (connectionRow == row)
            {
                displayedOptions = ReleaseChecks.Options(row);
                connectionMessage = result.Error == null ? new("Repository verified and saved.", MessageKind.Success) :
                    new("Repository identity matched and saved. " + result.Error, MessageKind.Warning);
                if (result.UnifiedPackage.HasValue && ModVersion.Parse(result.CatalogVersion) > ModVersion.Parse(row.Version))
                    connectionMessage = new($"Installed release verified. Update v{result.CatalogVersion} is available.", MessageKind.Success);
            }
            if (history == row) LoadHistory(row);
        }

        private void Connect(ModRow row, string address, string asset, string prefix, bool prereleases)
        {
            connectionMessage = default;
            connectionLoadingRow = row;
            connectionLoading = LoadingState.Begin();
            connections++;
            long activityId = StartLauncherActivity(RepositoryActivity);
            var token = shutdown.Token;
            var entries = new List<ReleaseChecks.Entry>(compatibilityEntries);
            const bool extended = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    ReleaseChecks.ConnectionReview? review = null;
                    var unified = await ReadUnifiedCatalog(token).ConfigureAwait(false);
                    entries.RemoveAll(entry => entry.UnifiedId != null);
                    if (!unified.Statistics.Stale)
                        entries.InsertRange(0, unified.Entries);
                    else if (entries.Count == 0)
                        entries = (await ReadSelectedCatalogReport(extended, token).ConfigureAwait(false)).Entries
                            .FindAll(entry => entry.UnifiedId == null);
                    var result = await ReleaseChecks.Connect(row, address, asset, prefix, prereleases,
                        entries, candidate => review = candidate, token);
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        FinishLauncherActivity(activityId, ReleaseChecks.IsCurrent(result) && (result.Error == null || result.CatalogIdentity.HasValue));
                        if (entries.Exists(entry => entry.CatalogError == null) && compatibilityEntries.Count == 0)
                        {
                            compatibilityEntries = entries;
                            compatibilityEntriesSource = ReleaseChecks.SameDependencyCatalog(entries, unified.Entries)
                                ? UnifiedCatalogUrl : null;
                        }
                            InvalidateExitPlan();
                        if (review.HasValue)
                        {
                            if (history == row && connectionRow == row && editing)
                            {
                                repositoryReviewScroll = Vector2.zero;
                                repositoryReview = review;
                            }
                        }
                        else CompleteConnection(result);
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        FinishLauncherActivity(activityId, false);
                        if (connectionRow == row) connectionMessage = OperationError(error);
                        LoggerInstance.Warning($"{row.Name} source: {error.Message}");
                    });
                }
            });
        }
        private LoadingState remoteHistoryLoading;
        private ModRow remoteHistoryRow;

        private void LoadCatalogReleaseHistory(ModRow row, string reviewUpdate = null)
        {
            if (!sources.TryGetValue(row, out var source) || source.CatalogDiscovery.HasValue || source.CatalogVersion == null ||
                (reviewUpdate == null && source.Assets.Count != 0) ||
                (remoteHistoryRow == row && remoteHistoryLoading.Phase == LoadingPhase.Pending)) return;
            var revision = ReleaseChecks.SourceRevision(row);
            var catalog = new List<ReleaseChecks.Entry>(compatibilityEntries);
            var loading = remoteHistoryLoading = LoadingState.Begin();
            remoteHistoryRow = row;
            long activityId = StartLauncherActivity(DetailsActivity);
            TrackLauncherWork(Task.Run(async () =>
            {
                ReleaseChecks.Result verified;
                try { verified = await ReleaseChecks.VerifyOnDemand(row, source.Repository, catalog, revision, shutdown.Token); }
                catch (OperationCanceledException) { operationEvents.Enqueue(() => FinishLauncherActivity(activityId, false)); return; }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        FinishLauncherActivity(activityId, false);
                        if (remoteHistoryLoading == loading && remoteHistoryRow == row)
                            remoteHistoryLoading = LoadingState.Failed;
                        LoggerInstance.Warning("Release history: " + error.Message);
                    });
                    return;
                }
                operationEvents.Enqueue(() =>
                {
                    FinishLauncherActivity(activityId, verified.Error == null && verified.Assets.Count != 0);
                    if (remoteHistoryLoading != loading || remoteHistoryRow != row) return;
                    remoteHistoryLoading = LoadingState.Complete();
                    if ((reviewUpdate == null ? history != row : !inventoryRows.Contains(row)) || !ReleaseChecks.IsCurrent(verified) ||
                        !sources.TryGetValue(row, out var current) || current.CatalogVersion == null ||
                        current.Repository != source.Repository) return;
                    if (verified.Error != null || verified.Assets.Count == 0)
                    {
                        reinstallMessages[row] = new(verified.Error ?? "No verified releases were found.", MessageKind.Warning);
                        return;
                    }
                    reinstallMessages.Remove(row);
                    RecordSource(verified with
                    {
                        CatalogVersion = current.CatalogVersion,
                        VersionSource = current.VersionSource,
                        InstalledPrereleaseOnly = current.InstalledPrereleaseOnly,
                        ObservedFile = row.FileStamp
                    });
                    if (reviewUpdate != null && Latest(row) == reviewUpdate) BeginTransfer(row, reviewUpdate, false);
                    else if (history == row) LoadHistory(row);
                });
            }, shutdown.Token));
        }

        private static VersionItem[] BuildHistoryVersions(string installedVersion, List<DllPackage.Asset> remote,
            List<DllPackage.Asset> backups)
        {
            var installed = ModVersion.Parse(installedVersion);
            var latest = installed;
            foreach (var item in remote)
                if (ModVersion.Parse(item.Version) > latest) latest = ModVersion.Parse(item.Version);
            var versions = new SortedDictionary<ModVersion, VersionItem>();
            foreach (var item in remote)
                versions[ModVersion.Parse(item.Version)] = new VersionItem(item.Version,
                    item.CatalogCompatible ? "GitHub release" : "GitHub release / compatibility unconfirmed", false,
                    ModVersion.Parse(item.Version) == latest);
            var local = new HashSet<ModVersion>();
            var legacy = new List<VersionItem>();
            var legacyVersions = new HashSet<string>(StringComparer.Ordinal);
            VersionItem sameVersionBackup = null;
            foreach (var item in backups)
            {
                var version = ModVersion.Parse(item.Version);
                var entry = new VersionItem(item.Version, "Local backup", false, version != null && version != installed && version == latest, item);
                if (version == null)
                {
                    if (!legacyVersions.Add(item.Version)) continue;
                    if (item.Version == installedVersion) sameVersionBackup = entry;
                    else legacy.Add(entry);
                }
                else if (local.Add(version))
                {
                    if (version == installed) sameVersionBackup = entry;
                    else versions[version] = entry;
                }
            }
            var current = new VersionItem(installedVersion, "", true, installed != null && installed == latest);
            if (installed != null) versions[installed] = current;
            var result = new List<VersionItem>(versions.Values);
            result.Reverse();
            if (installed == null) result.Insert(0, current);
            if (sameVersionBackup != null) result.Insert(result.IndexOf(current) + 1, sameVersionBackup);
            result.AddRange(legacy);
            return result.ToArray();
        }

        private LoadingState historyLoading;
        private ModRow historyLoadingRow;

        private void LoadHistory(ModRow row)
        {
            LoadBrowseSource(Collection);
            int request = ++historyRequest;
            historyLoadingRow = row;
            historyLoading = LoadingState.Begin();
            sources.TryGetValue(row, out var source);
            var remote = source.Assets ?? new List<DllPackage.Asset>();
            long activityId = StartLauncherActivity(DetailsActivity);
            TrackLauncherWork(Task.Run(() =>
            {
                try
                {
                    var backups = LocalBackups(row);
                    backups.Sort((left, right) => File.GetLastWriteTimeUtc(right.Backup ?? right.ArchiveBackup)
                        .CompareTo(File.GetLastWriteTimeUtc(left.Backup ?? left.ArchiveBackup)));
                    var result = BuildHistoryVersions(row.Version, remote, backups);
                    operationEvents.Enqueue(() =>
                    {
                        FinishLauncherActivity(activityId, request == historyRequest && history == row);
                        if (request != historyRequest || history != row) return;
                        historyVersions = result;
                        historyLoading = LoadingState.Complete(result.Length == 0);
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        FinishLauncherActivity(activityId, false);
                        if (request == historyRequest && history == row) historyLoading = LoadingState.Failed;
                        LoggerInstance.Warning("Version history: " + error.Message);
                    });
                }
            }));
        }

        private string Latest(ModRow row)
        {
            if (sources.TryGetValue(row, out var detected) && detected.CatalogIdentity.HasValue &&
                detected.Error != null && sourceErrors.TryGetValue(row, out string reason) && reason == detected.Error)
                return ModVersion.Parse(detected.CatalogVersion) > ModVersion.Parse(row.Version) ? detected.CatalogVersion : null;
            return releases.TryGetValue(row, out var info) && info.Status == ReleaseStatus.Available
                ? info.Versions[0].Version : null;
        }

        private bool CanReviewDetectedUpdate(ModRow row) =>
            !IsManager(row) && sources.TryGetValue(row, out var source) && source.Error != null &&
            source.CatalogIdentity is ReleaseChecks.Entry candidate && !candidate.Experimental &&
            candidate.Eligible && !candidate.Blocked && candidate.PackagePlanError == null &&
            candidate.UnverifiedRelease == null && Latest(row) != null;

        private bool HasUpdate()
        {
            foreach (var row in rows)
                if (CanUpdateAll(row)) return true;
            return false;
        }

        private bool CanDownload(ModRow row, string version) =>
            version != null && CanManage(row) && sources.TryGetValue(row, out var source) && source.Assets.Exists(asset =>
                !asset.CatalogBlocked && ModVersion.Parse(asset.Version) == ModVersion.Parse(version));

        private bool CanUpdateAll(ModRow row)
        {
            if (!CanManage(row) || sourceErrors.ContainsKey(row) || IsRowPendingRestart(row) || Busy(row)) return false;
            var candidate = UpdateCandidate(row, Latest(row));
            return !candidate.MissingPublishedChecksum && (candidate.Url == null || candidate.Digest != null) &&
                !candidate.Prerelease && ModVersion.Parse(candidate.Version) is ModVersion version && !version.IsPrerelease &&
                version > ModVersion.Parse(row.Version) && (!IsManager(row) || !IsCatalogCandidate(candidate));
        }

        private static bool IsCatalogCandidate(DllPackage.Asset asset) =>
            asset.Version != null && asset.Digest == null && asset.Url == null;

        private bool CanVerifyManagerUpdate(ModRow row) =>
            IsManager(row) && !sourceErrors.ContainsKey(row) && !IsRowPendingRestart(row) && !Busy(row) &&
            IsCatalogCandidate(UpdateCandidate(row, Latest(row)));

        private DllPackage.Asset UpdateCandidate(ModRow row, string version)
        {
            if (version == null || !sources.TryGetValue(row, out var source)) return default;
            if (source.Error != null && source.CatalogIdentity.HasValue)
                return CanReviewDetectedUpdate(row) && ModVersion.Parse(version) == ModVersion.Parse(source.CatalogVersion)
                    ? new DllPackage.Asset(version, null, null, 0, null) : default;
            if (source.CatalogDiscovery is ReleaseChecks.Entry discovery &&
                (!ReleaseChecks.CanUpdateDiscovered(row, discovery) || ReleaseChecks.IsDisconnected(row) ||
                 ReleaseChecks.Options(row).Repository != null || !Equals(source.ObservedFile, row.FileStamp) ||
                 source.Revision != ReleaseChecks.SourceRevision(row))) return default;
            var desired = ModVersion.Parse(version);
            if (IsManager(row) && source.Assets.Find(item => item.Url != null && item.Digest != null &&
                !item.MissingPublishedChecksum && !item.Prerelease && !item.CatalogBlocked &&
                ModVersion.Parse(item.Version) == desired) is { Version: not null } official) return official;
            if (source.CatalogVersion != null && ModVersion.Parse(source.CatalogVersion) == desired &&
                desired > ModVersion.Parse(row.Version))
            {
                if (DllPackage.OwnedArchive(row) != null &&
                    ReleaseChecks.ImportCatalogEntry(row, compatibilityEntries).Blocked) return default;
                if (compatibilityEntries.Exists(entry => entry.Blocked &&
                    string.Equals(entry.Repository, source.Repository, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(entry.File, row.File, StringComparison.OrdinalIgnoreCase) &&
                    ModVersion.Parse(entry.Version) == desired))
                    return default;
                if (source.UnifiedPackage is ReleaseChecks.Entry selected &&
                    ModVersion.Parse(selected.Version) == desired && !row.ContentOnly)
                    return selected.UnifiedReleaseAsset;
                return new DllPackage.Asset(version, null, null, 0, null);
            }
            return source.Assets.Find(item => !item.CatalogBlocked && ModVersion.Parse(item.Version) == desired);
        }

        private readonly List<(ModRow Row, DllPackage.Asset Asset)> updateReview = new();
        private readonly List<string> updateReviewLines = new();

        private void UpdateAll()
        {
            foreach (var row in rows)
            {
                if (!CanUpdateAll(row)) continue;
                var asset = UpdateCandidate(row, Latest(row));
                updateReview.Add((row, asset));
                updateReviewLines.Add($"{row.Name}  {row.Version} -> {asset.Version}" +
                    (asset.CatalogCompatible ? "" : " / Compatibility unconfirmed"));
            }
            activationScroll = Vector2.zero;
            if (updateReview.Count == 0) ClearUpdateReview();
        }

        private void ConfirmUpdateAll()
        {
            try
            {
                dependencyGraph ??= DllPackage.ReadDependencies(rows, DependencyEntries);
                var candidates = new Dictionary<ModRow, DllPackage.Asset>();
                foreach (var item in updateReview)
                    if (CanUpdateAll(item.Row) && UpdateCandidate(item.Row, Latest(item.Row)) == item.Asset) candidates[item.Row] = item.Asset;
                var ordered = new List<ModRow>();
                var visiting = new HashSet<ModRow>();
                var visited = new HashSet<ModRow>();
                foreach (var row in candidates.Keys) Visit(row);
                if (ordered.Count == 0 || activeTransfer != null || queuedTransfers.Count != 0 || transferDependencyReview != null) return;
                preparedUpdateBatch = new List<PreparedTransfer>();
                foreach (var row in ordered) QueueTransfer(row, candidates[row]);

                void Visit(ModRow row)
                {
                    if (visited.Contains(row)) return;
                    if (!visiting.Add(row)) throw new IOException("Update All has a circular dependency at " + row.Name);
                    foreach (var dependency in dependencyGraph.Dependencies(row))
                        if (candidates.ContainsKey(dependency)) Visit(dependency);
                    visiting.Remove(row);
                    visited.Add(row);
                    ordered.Add(row);
                }
            }
            catch (IOException error)
            {
                if (updateReview.Count > 0) rowMessages[updateReview[0].Row] = error.Message;
                LoggerInstance.Warning(error.Message);
            }
            ClearUpdateReview();
        }

        private void ClearUpdateReview()
        {
            transferReview = null;
            updateReview.Clear();
            updateReviewLines.Clear();
        }

        private bool Busy(ModRow row) =>
            IsPreparingRepair(row) ||
            (transfers.TryGetValue(row, out var transfer) && transfer.Phase is TransferPhase.Downloading or TransferPhase.Verifying);

        private void BeginTransfer(ModRow row, string version, bool localFirst, DllPackage.Asset? selectedBackup = null)
        {
            if (version == null || (localFirst && IsManager(row)) || !CanManage(row) || IsRowPendingRestart(row) || Busy(row)) return;
            if (!localFirst && (!sourceErrors.ContainsKey(row) || CanReviewDetectedUpdate(row)))
            {
                var candidate = UpdateCandidate(row, version);
                if (IsCatalogCandidate(candidate))
                {
                    if (IsManager(row)) LoadCatalogReleaseHistory(row, version);
                    else ReviewTransfer(row, candidate, "Update");
                    return;
                }
            }
            var desired = ModVersion.Parse(version);
            string installedHash = localFirst && !selectedBackup.HasValue ? DllPackage.Digest(row.Path) : null;
            DllPackage.Asset asset = selectedBackup ?? default;
            if (!selectedBackup.HasValue && !asset.HasPayload && desired != null && !sourceErrors.ContainsKey(row) && sources.TryGetValue(row, out var source)) asset = source.Assets.Find(item => (desired == null ? string.Equals(item.Version, version, StringComparison.Ordinal) : ModVersion.Parse(item.Version) == desired) && item.Digest != installedHash);
            if (!asset.HasPayload || (asset.Backup == null && asset.CatalogBlocked)) return;
            ReviewTransfer(row, asset, localFirst ? "Restore" : "Update");
        }

        private readonly Dictionary<ModRow, OperationMessage> reinstallMessages = new();
        private readonly Dictionary<ModRow, CancellationTokenSource> checkingReinstall = new();

        private DllPackage.Asset ReinstallAsset(ModRow row) =>
            CanManage(row) && !sourceErrors.ContainsKey(row) && sources.TryGetValue(row, out var source) ?
                source.Assets.Find(asset => asset.MatchesInstalled && !asset.CatalogBlocked && asset.Url != null) : default;

        private void Reinstall(ModRow row)
        {
            if (IsManager(row) || !CanManage(row) || Busy(row) || IsRowPendingRestart(row)) return;
            var asset = ReinstallAsset(row);
            if (asset.Digest != null)
            {
                reinstallMessages.Remove(row);
                ReviewTransfer(row, asset, "Reinstall");
                return;
            }
            string repository = ReleaseChecks.Options(row).Repository;
            if (repository == null || checkingReinstall.ContainsKey(row)) return;
            var preparation = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            checkingReinstall.Add(row, preparation);
            string message = "No verified GitHub asset matches the installed version.";
            reinstallMessages[row] = new("Verifying the installed version against GitHub...");
            long revision = ReleaseChecks.SourceRevision(row);
            var catalog = new List<ReleaseChecks.Entry>(compatibilityEntries);
            var stamp = row.FileStamp;
            var token = preparation.Token;
            long activityId = StartLauncherActivity(RepositoryActivity);
            _ = Task.Run(async () =>
            {
                try
                {
                    var verified = await ReleaseChecks.VerifyOnDemand(row, repository, catalog, revision, token);
                    operationEvents.Enqueue(() =>
                    {
                        if (FinishReinstallCheck(row, preparation, token)) { FinishLauncherActivity(activityId, false); return; }
                        if (!inventoryRows.Contains(row) || !Equals(stamp, row.FileStamp) ||
                            !ReleaseChecks.IsCurrent(verified) || ReleaseChecks.SourceRevision(row) != revision ||
                            !string.Equals(ReleaseChecks.Options(row).Repository, repository, StringComparison.OrdinalIgnoreCase))
                        {
                            FinishLauncherActivity(activityId, false);
                            reinstallMessages[row] = new("The installed mod or its repository changed. Try again.", MessageKind.Warning);
                            return;
                        }
                        var match = verified.Assets.Find(item => item.MatchesInstalled && !item.CatalogBlocked &&
                            item.Url != null && item.Digest != null);
                        if (verified.Error != null || match.Digest == null || verified.InstalledDigest == null)
                        {
                            FinishLauncherActivity(activityId, false);
                            reinstallMessages[row] = new(verified.Error ?? message, MessageKind.Warning);
                            return;
                        }
                        RecordSource(verified with { ObservedFile = stamp });
                        FinishLauncherActivity(activityId, true);
                        reinstallMessages.Remove(row);
                        if (history == row && CanManage(row) && !Busy(row) && !staged.ContainsKey(row) && !IsRemovalQueued(row))
                            ReviewTransfer(row, match, "Reinstall");
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        FinishLauncherActivity(activityId, false);
                        if (!FinishReinstallCheck(row, preparation, token)) reinstallMessages[row] = OperationError(error);
                    });
                }
            });
        }

        private bool FinishReinstallCheck(ModRow row, CancellationTokenSource preparation, CancellationToken token)
        {
            checkingReinstall.Remove(row);
            preparation.Dispose();
            if (!token.IsCancellationRequested) return false;
            reinstallMessages.Remove(row);
            return true;
        }

        private void ReviewTransfer(ModRow row, DllPackage.Asset asset, string action)
        {
            if (IsRowPendingRestart(row) || Busy(row)) return;
            transferReview = (row, asset, action);
            updateReviewLines.Clear();
            updateReviewLines.Add(row.Name);
            updateReviewLines.Add($"Installed {row.Version} -> target {asset.Version}");
            var sourceLabel = sources.TryGetValue(row, out var reviewSource) ? reviewSource.VersionSource : null;
            updateReviewLines.Add(IsCatalogCandidate(asset) ? "Version source: " + (sourceLabel ?? "Catalog") + " / GitHub verification required" :
                asset.Url != null ? "Download source: " + asset.Url.Host : "Source: local backup");
            updateReviewLines.Add(asset.CatalogCompatible ? "Compatibility: Working" : "Compatibility: unconfirmed");
            updateReviewLines.Add("Restart required to apply changes.");
            activationScroll = Vector2.zero;

        }

        private void RetryTransfer(ModRow row)
        {
            if (attempts.TryGetValue(row, out var asset)) QueueTransfer(row, asset, transferKinds[row]);
        }

        private readonly Dictionary<ModRow, string> transferKinds = new();
        private void QueueTransfer(ModRow row, DllPackage.Asset asset, string kind = "Update")
        {
            if (!CanManage(row) || (IsCatalogCandidate(asset) && UpdateCandidate(row, asset.Version) != asset)) return;
            if (IsManager(row) && (kind != "Update" || asset.Url == null || asset.Digest == null ||
                !sources.TryGetValue(row, out var officialSource) ||
                !SameName(officialSource.Repository, "gizlikodlar/TLDModManager") ||
                !officialSource.Assets.Contains(asset))) return;
            transferKinds[row] = kind;
            attempts[row] = asset;
            bool priorFailure = transfers.TryGetValue(row, out var previous) && previous.CountFailure;
            transfers[row] = new TransferView(TransferPhase.Downloading, -1, null, null, priorFailure);
            queuedTransfers.Enqueue((row, asset));
        }

        private ModRow preparingTransferRow;
        private CancellationTokenSource transferPreparation;

        private CancellationTokenSource TransferPreparation(ModRow row) => preparingTransferRow == row ? transferPreparation : null;

        private void FinishTransferPreparation(CancellationTokenSource preparation)
        {
            activeTransfer = null;
            preparingTransferRow = null;
            transferPreparation = null;
            preparation?.Dispose();
        }

        private void ClearCancelledTransfer(ModRow row)
        {
            transfers.Remove(row);
            attempts.Remove(row);
            transferKinds.Remove(row);
        }

        private long transferActivityId;

        private void StartTransfer(ModRow row, DllPackage.Asset asset)
        {
            if ((!row.ManagedFlatPackage && !row.HasGeneratedComponents && ManualPackage(row).Repository != null) || (IsCatalogCandidate(asset) && UpdateCandidate(row, asset.Version) != asset))
            {
                transfers.Remove(row);
                attempts.Remove(row);
                fileTransfers.Remove(row);
                if (preparedUpdateBatch != null) CancelPreparedBatch();
                return;
            }
            string verifiedInstalledDigest = asset.Url != null && sources.TryGetValue(row, out var verifiedSource) &&
                verifiedSource.Assets.Contains(asset) ? verifiedSource.InstalledDigest : null;
            bool priorFailure = transfers.TryGetValue(row, out var previous) && previous.CountFailure;
            var inventory = rows.FindAll(item => !IsRemovalQueued(item));
            for (int i = 0; i < inventory.Count; i++)
            {
                var item = inventory[i];
                if (item == row || item.Path == null) continue;
                bool enabled = VisualEnabled(item);
                if (item.State == ModState.FailedToLoad) continue;
                if (staged.TryGetValue(item, out var planned) || enabled != IsEnabled(item))
                    inventory[i] = new ModRow(item.Name, planned.Version ?? item.Version, item.File,
                        enabled ? ModState.Enabled : ModState.Disabled, planned.Path ?? item.Path)
                    {
                        ContentOnly = item.ContentOnly, Content = item.Content, ManagedPlugin = item.ManagedPlugin,
                        RepositoryIdentity = item.RepositoryIdentity, PreparedSource = item.PreparedSource,
                        PendingPackageChange = planned.Path != null
                    };
            }
            if (preparedUpdateBatch != null)
                foreach (var prepared in preparedUpdateBatch)
                {
                    int index = inventory.FindIndex(item => item.File == prepared.Row.File);
                    if (index >= 0)
                        inventory[index] = new ModRow(prepared.Row.Name, prepared.Asset.Version, prepared.Row.File,
                            inventory[index].State, prepared.Path) { ManagedPlugin = prepared.Row.ManagedPlugin,
                                ContentOnly = prepared.Row.ContentOnly, PendingPackageChange = true };
                    if (prepared.Dependencies != null)
                        inventory = DependencyPlanInventory(prepared.Dependencies, inventory);
                }
            bool catalogCandidate = IsCatalogCandidate(asset);
            string kind = transferKinds[row];
            const bool extended = true;
            string catalogRepository = catalogCandidate && sources.TryGetValue(row, out var catalogSource)
                ? catalogSource.Repository : null;
            ReleaseChecks.Entry? discovered = catalogCandidate && sources.TryGetValue(row, out var discoveredSource) ? discoveredSource.CatalogDiscovery : null;
            ReleaseChecks.Entry? detected = catalogCandidate && sources.TryGetValue(row, out var detectedSource) &&
                detectedSource.Error != null ? detectedSource.CatalogIdentity : null;
            long revision = ReleaseChecks.SourceRevision(row);
            var currentCatalog = new List<ReleaseChecks.Entry>(compatibilityEntries);
            string boundRepository = ReleaseChecks.Options(row).Repository;
            var boundOptions = ReleaseChecks.Options(row);
            var pinnedPackage = sources.TryGetValue(row, out var pinnedSource) &&
                pinnedSource.UnifiedPackage is ReleaseChecks.Entry pinned && asset == pinned.UnifiedReleaseAsset
                ? pinnedSource.UnifiedPackage : null;
            var preparation = preparedUpdateBatch == null && !fileTransfers.Contains(row) && kind is ("Update" or "Reinstall")
                ? CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token) : null;
            preparingTransferRow = row;
            transferPreparation = preparation;
            var token = preparation?.Token ?? shutdown.Token;
            long activityId = transferActivityId = StartLauncherActivity(TransferActivityLabels(row));
            activeTransfer = Task.Run(async () =>
            {
                string path = null;
                DllPackage.ArchiveLayout newPackage = null;
                InstallPlan requirements = null;
                (ReleaseChecks.SourceOptions Options, string Original, long Revision)? discoveryReceipt = null;
                try
                {
                    if (pinnedPackage is ReleaseChecks.Entry reviewed)
                    {
                        var unified = await ReadUnifiedCatalog(token).ConfigureAwait(false);
                        var mapping = ReleaseChecks.MatchUnifiedUpdate(row, boundOptions, unified.Entries, out var exact, out var installedSource);
                        bool reinstall = kind == "Reinstall";
                        if (reinstall) mapping = exact;
                        var currentAsset = mapping.UnifiedReleaseAsset with { MatchesInstalled = reinstall };
                        if (unified.Statistics.Stale || revision != ReleaseChecks.SourceRevision(row) ||
                            ReleaseChecks.IsDisconnected(row) || !Equals(row.FileStamp, DllPackage.ReadFileStamp(row.Path)) ||
                            !(reinstall ? ReleaseChecks.HasVerifiedReinstallPackage(mapping, installedSource) :
                                ReleaseChecks.HasUnifiedPackagePlan(mapping)) || mapping.UnifiedId != reviewed.UnifiedId ||
                            asset != currentAsset)
                            throw new IOException("The catalog asset changed. Refresh and review the update again.");
                        ReleaseChecks.VerifyUnifiedGameTarget(mapping, ReleaseChecks.GameVersion);
                        verifiedInstalledDigest = DllPackage.Digest(row.Path);
                        discoveryReceipt = (boundOptions with { Repository = mapping.Repository, Asset = mapping.File,
                            PreviousRepository = boundOptions.Repository },
                            verifiedInstalledDigest, revision);
                    }
                    if (catalogCandidate)
                    {
                        if (catalogRepository == null) throw new IOException("The catalog update source is no longer available.");
                        var latestCatalog = await ReadSelectedCatalogReport(extended, token).ConfigureAwait(false);
                        if (extended && latestCatalog.Statistics.Stale) throw new IOException("Community Catalog is unavailable. Retry before applying this catalog update.");
                        if (!latestCatalog.Statistics.Stale && latestCatalog.Entries.Exists(entry => entry.CatalogError == null))
                            currentCatalog = latestCatalog.Entries;
                        if (discovered is ReleaseChecks.Entry mapping)
                        {
                            if (!Equals(row.FileStamp, DllPackage.ReadFileStamp(row.Path)))
                                throw new IOException("The installed DLL changed after catalog discovery. Refresh before updating.");
                            string original = DllPackage.Digest(row.Path);
                            var discoveryCatalog = currentCatalog;
                            var collection = new List<ReleaseChecks.Entry>();
                            if (mapping.UnifiedId != null)
                            {
                                var unified = await ReadUnifiedCatalog(token).ConfigureAwait(false);
                                if (unified.Statistics.Stale) throw new IOException("Unified Catalog is unavailable. Retry before updating.");
                                discoveryCatalog = unified.Entries;
                            }
                            else
                            {
                                await CustomUpdateEntries(token).ConfigureAwait(false);
                                collection = ReadCachedCollection();
                            }
                            asset = await ReleaseChecks.VerifyDiscoveredUpdate(row, mapping, asset.Version, discoveryCatalog,
                                collection, revision, token).ConfigureAwait(false);
                            discoveryReceipt = (new ReleaseChecks.SourceOptions(mapping.Repository, mapping.File,
                                DllPackage.ReleasePrefix(mapping, ModVersion.Parse(mapping.Version)), false,
                                DllPackage.CanUseCatalogComponentRelease(mapping) || DllPackage.IsLatestAlias(mapping.Tag) ? mapping.Tag : null),
                                original, revision);
                        }
                        else
                        {
                            if (detected is ReleaseChecks.Entry requested)
                            {
                                var latest = await ReadUnifiedCatalog(token).ConfigureAwait(false);
                                var resolved = ReleaseChecks.ResolveUnified(row, latest, null);
                                if (resolved.CatalogIdentity is not ReleaseChecks.Entry currentIdentity ||
                                    currentIdentity.UnifiedId != requested.UnifiedId || currentIdentity.Tag != requested.Tag ||
                                    currentIdentity.UnifiedReleaseAsset.ReleaseIds != requested.UnifiedReleaseAsset.ReleaseIds ||
                                    currentIdentity.UnifiedReleaseAsset.Url != requested.UnifiedReleaseAsset.Url ||
                                    currentIdentity.Blocked || !currentIdentity.Eligible || currentIdentity.PackagePlanError != null ||
                                    currentIdentity.UnverifiedRelease != null || ReleaseChecks.IsDisconnected(row) ||
                                    revision != ReleaseChecks.SourceRevision(row) ||
                                    !Equals(row.FileStamp, DllPackage.ReadFileStamp(row.Path)))
                                    throw new IOException("The catalog identity or installed package changed. Check the update again.");
                            }
                            var verified = await ReleaseChecks.VerifyOnDemand(row, catalogRepository, currentCatalog, revision, token)
                                .ConfigureAwait(false);
                            if (verified.Error != null || verified.Repository == null || verified.InstalledDigest == null ||
                                !ReleaseChecks.IsCurrent(verified) ||
                                (!row.ManagedFlatPackage && DllPackage.OwnedArchive(row) == null &&
                                currentCatalog.Exists(entry => ReleaseChecks.MatchesManualPackage(entry, row, catalogRepository))))
                                throw new IOException(verified.Error ?? "The catalog source could not be verified.");
                            var desired = ModVersion.Parse(asset.Version);
                            asset = verified.Assets.Find(item => item.Url != null && !item.CatalogBlocked &&
                                ModVersion.Parse(item.Version) == desired &&
                                (!detected.HasValue || item.Url == detected.Value.UnifiedReleaseAsset.Url &&
                                    item.ReleaseIds.Release == detected.Value.UnifiedReleaseAsset.ReleaseIds.Release &&
                                    item.ReleaseIds.Asset == detected.Value.UnifiedReleaseAsset.ReleaseIds.Asset));
                            if (!asset.HasPayload)
                                throw new IOException("GitHub has no verified, compatible asset for the catalog version.");
                            verifiedInstalledDigest = verified.InstalledDigest;
                        }
                    }
                    if (row.ManagedPlugin && (asset.Digest == null || asset.MissingPublishedChecksum ||
                        asset.Url == null && !DllPackage.HasPluginHistory(row.File, asset.Digest)))
                        throw new IOException("A managed plugin requires a verified release SHA-256 or a Manager-owned backup.");
                    if (asset.MissingPublishedChecksum && (IsManager(row) || verifiedInstalledDigest == null))
                        throw new IOException("This release needs a previously verified publisher connection.");
                    if (verifiedInstalledDigest != null && DllPackage.Digest(row.Path) != verifiedInstalledDigest)
                        throw new IOException("The installed DLL changed after its release check. Refresh releases and review the update again.");
                    var installedPackage = DllPackage.OwnedArchive(row) ?? DllPackage.ReadInstalledFlat(row);
                    if (installedPackage?.Flat == true && (asset.Backup != null ||
                        (asset.Url != null && (asset.Digest == null || asset.MissingPublishedChecksum))))
                        throw new IOException("A verified complete package is required to replace this multi-file package.");
                    string repository = discoveryReceipt?.Options.Repository ?? catalogRepository ?? boundRepository ?? row.Content?.Repository;
                    string releaseAsset = asset.Url == null ? null : Uri.UnescapeDataString(asset.Url.Segments[^1]);
                    if (asset.HasCompanionAssets && (asset.Companion == null || installedPackage?.SplitRelease != true) ||
                        installedPackage?.SplitRelease == true && asset.Url != null && asset.Companion == null)
                        throw new IOException("Manual package structure: a verified complete set of release files is required.");
                    bool canReviewVersion = !IsManager(row) && verifiedInstalledDigest != null &&
                        asset.Url != null && asset.Digest != null && !asset.MissingPublishedChecksum &&
                        !asset.HasCompanionAssets && !asset.CatalogBlocked &&
                        asset.Url.AbsolutePath.StartsWith("/" + repository + "/releases/download/", StringComparison.OrdinalIgnoreCase);
                    ReleaseChecks.Entry? targetEvidence = null;
                    if (canReviewVersion || discoveryReceipt.HasValue)
                        foreach (var entry in currentCatalog)
                            if (SameName(entry.Repository, repository) && entry.MatchesCatalogName(row.Name) &&
                                CatalogTargetEvidence(entry, releaseAsset, asset) is ReleaseChecks.Entry evidence)
                            {
                                targetEvidence = evidence;
                                break;
                            }
                    if (asset.ArchiveBackup != null)
                    {
                        operationEvents.Enqueue(() => transfers[row] = new TransferView(TransferPhase.Verifying, 0, null, null, priorFailure));
                        newPackage = installedPackage?.Flat == true ? DllPackage.StageFlatRollback(row, asset.ArchiveBackup) :
                            DllPackage.StageArchivedLayout(asset.ArchiveBackup, DllPackage.ReadArchivedLayout(asset.ArchiveBackup));
                        path = newPackage.Files.Find(file => file.Relative == newPackage.Main).Staged;
                    }
                    else
                    {
                        int lastPercent = DownloadInactive;
                        void Report(long received, long total)
                        {
                            int percent = DownloadPercent(received, total);
                            if (percent == lastPercent) return;
                            lastPercent = percent;
                            operationEvents.Enqueue(() =>
                                transfers[row] = new TransferView(TransferPhase.Downloading, received, total, null, priorFailure));
                        }
                        void Verifying() => operationEvents.Enqueue(() =>
                            transfers[row] = new TransferView(TransferPhase.Verifying, 0, null, null, priorFailure));
                        if (asset.Companion.HasValue)
                        {
                            if (!SameName(releaseAsset, discoveryReceipt?.Options.Asset ?? ReleaseChecks.Options(row).Asset))
                                throw new IOException("The release does not match the installed package asset.");
                            newPackage = await DllPackage.StageSplitRelease(releaseAsset, asset, Report, Verifying, token, installedPackage);
                            path = newPackage.Files.Find(file => file.Relative == newPackage.Main).Staged;
                        }
                        else path = await DllPackage.Stage(installedPackage == null && !asset.MissingPublishedChecksum && !canReviewVersion ? row : null,
                            asset, Report, Verifying, token, reviewMissingChecksum: asset.MissingPublishedChecksum);
                    }
                    string digest = asset.Digest ?? DllPackage.Digest(path);
                    if (installedPackage != null)
                    {
                        try
                        {
                            if (newPackage == null && installedPackage.Content != null)
                            {
                                if (!SameName(releaseAsset, installedPackage.Content.ArchiveAsset ?? row.File) ||
                                    !SameName(repository, installedPackage.Content.Repository))
                                    throw new IOException("The release does not match the managed ModComponent publisher and asset.");
                                var content = installedPackage.Content;
                                newPackage = content.ArchiveAsset == null
                                    ? await DllPackage.StageContent(path, row.File, asset.Digest, asset.Version, content, token)
                                    : await DllPackage.StageRecordedContentArchive(path, row.File, asset, content, token);
                                string payload = newPackage.Files[0].Staged;
                                if (payload != path)
                                {
                                    DropDraft(path);
                                    path = payload;
                                }
                                newPackage.ArchiveHash = asset.Digest;
                                newPackage.PublishedTag = DllPackage.PublishedReleaseTag(asset);
                            }
                            else if (newPackage == null)
                            {
                                var extracted = await DllPackage.StagePackageArchive(path, releaseAsset ?? asset.Backup ?? ".zip", token,
                                    installedPackage, resourceRoot: pinnedPackage?.ResourceRoot);
                                File.Delete(path);
                                path = extracted.Path;
                                newPackage = extracted.Layout;
                                newPackage.ArchiveHash = asset.Url == null ? null : asset.Digest;
                                newPackage.PublishedTag = DllPackage.PublishedReleaseTag(asset);
                                if (installedPackage.Flat && (!newPackage.Flat || (asset.Url != null &&
                                    !SameName(releaseAsset, discoveryReceipt?.Options.Asset ?? ReleaseChecks.Options(row).Asset))))
                                    throw new IOException("The release does not match the installed package asset and layout.");
                            }
                            if (newPackage.Content == null)
                                newPackage.Version = DllPackage.ValidateArchiveReplacement(row, path, canReviewVersion ? null : asset.Version, null);
                            digest = DllPackage.Digest(path);
                        }
                        catch
                        {
                            if (newPackage != null)
                            {
                                foreach (var file in newPackage.Files) DropDraft(file.Staged);
                                if (newPackage.Settings is DllPackage.ArchiveFile settings) DropDraft(settings.Staged);
                            }
                            else DropDraft(path);
                            path = null;
                            newPackage = null;
                            throw;
                        }
                    }
                    string version = newPackage?.Version ?? (canReviewVersion ? DllPackage.ReadModVersion(path) : asset.Version);
                    string expectedVersion = canReviewVersion && newPackage?.Content == null ? VersionDifference(asset.Version, version) : null;
                    if (canReviewVersion && ModVersion.Parse(version) == null)
                        throw new IOException("The package declares an invalid DLL version.");
                    if (asset.Url != null && newPackage?.Content == null)
                        DllPackage.VerifyReleaseChannel(version, asset.Version, asset.Prerelease);
                    if (discoveryReceipt is { } receipt)
                    {
                        if (receipt.Original != DllPackage.Digest(row.Path) || receipt.Revision != ReleaseChecks.SourceRevision(row) ||
                            ReleaseChecks.IsDisconnected(row))
                            throw new IOException("The installed DLL or catalog source changed during verification.");
                        if (pinnedPackage is ReleaseChecks.Entry successor &&
                            ReleaseChecks.MatchesOwnedStandalonePredecessor(row, successor,
                                ReleaseChecks.InstallReceipt(row, receipt.Original), receipt.Original))
                            DllPackage.VerifyCatalogPublisher(path, successor);
                        else
                            DllPackage.VerifyPublisher(row.Path, path);
                        EnsureCatalogAllowsInstall(currentCatalog, row.Name, releaseAsset, version, repository);
                        if (pinnedPackage is ReleaseChecks.Entry published)
                            discoveryReceipt = (receipt.Options with
                            {
                                PackageSource = ReleaseChecks.VerifiedPackageSource(published, asset, repository, releaseAsset,
                                    newPackage?.ArchiveHash ?? digest, published.UnifiedId)
                            }, receipt.Original, receipt.Revision);
                    }
                    if (expectedVersion != null)
                    {
                        DllPackage.VerifyPublisher(row.Path, path);
                        EnsureCatalogAllowsInstall(currentCatalog, row.Name, releaseAsset, version, repository);
                    }
                    if ((installedPackage?.Flat == true || row.HasGeneratedComponents) && expectedVersion == null && newPackage?.Content == null)
                        DllPackage.VerifyPublisher(row.Path, path);
                    if (row.ManagedPlugin) DllPackage.VerifyPublisher(row.Path, path);
                    try
                    {
                        VerifyPreparedPackage(inventory);
                        DllPackage.VerifySplitContentDependency(newPackage, inventory);
                    }
                    catch (IOException error) when ((kind is "Update" or "Reinstall") &&
                        (error is DllPackage.MissingModDependencies || error is DllPackage.AssemblyRequirementFailure failure &&
                            inventory.Exists(peer => peer != row && DllPackage.HasAssemblyName(peer, failure.Name))))
                    {
                        var requirementsToResolve = new HashSet<string>(error is DllPackage.MissingModDependencies missing
                            ? missing.Names : new[] { ((DllPackage.AssemblyRequirementFailure)error).Name }, StringComparer.OrdinalIgnoreCase);
                        var versioned = newPackage?.Content == null ? Inventory.ReadDependencyMetadata(path) : null;
                        if (versioned != null)
                            foreach (var peer in inventory)
                            {
                                if (peer == row || peer.ContentOnly || peer.Path == null) continue;
                                var provider = peer.Dependencies ?? Inventory.ReadDependencyMetadata(peer.Path);
                                if (provider != null && versioned.Required.TryGetValue(provider.Name, out var required) &&
                                    !AssemblyEnvironment.MeetsAssemblyReferenceVersion(provider.Version, required))
                                    requirementsToResolve.Add(provider.Name);
                            }
                        var catalogs = await DependencyCatalogEntries(currentCatalog, token, extended).ConfigureAwait(false);
                        requirements = await PlanCatalogInstall(default, inventory, catalogs, new(), token,
                            repairRequirements: new List<string>(requirementsToResolve).ToArray(),
                            repairConsumer: path, repairPackage: newPackage).ConfigureAwait(false);
                        var projected = DependencyPlanInventory(requirements, inventory);
                        VerifyPreparedPackage(projected);
                        DllPackage.VerifySplitContentDependency(newPackage, projected);
                    }
                    void VerifyPreparedPackage(List<ModRow> peers)
                    {
                        var catalog = CombineDependencyEntries(currentCatalog);
                        DllPackage.VerifyContentDependencies(newPackage, peers, catalog);
                        if (newPackage?.Content == null) DllPackage.VerifyTransfer(row, path, version, peers, asset.Backup != null, targetEvidence);
                        if (pinnedPackage is not ReleaseChecks.Entry declared ||
                            ModVersion.Parse(declared.Version) != ModVersion.Parse(version) || newPackage?.Content != null)
                            return;
                        var optional = Inventory.ReadDependencyMetadata(path)?.Optional;
                        var unavailable = new List<string>();
                        foreach (string dependency in ReleaseChecks.CatalogRequiredNames(declared))
                        {
                            if (string.IsNullOrWhiteSpace(dependency) || optional?.Contains(dependency) == true) continue;
                            var matches = ResolveDependencyRows(catalog, peers, dependency, allowAlias: true);
                            if (matches.Count != 1 || matches[0].State != ModState.Enabled) unavailable.Add(dependency);
                        }
                        if (unavailable.Count > 0) throw new DllPackage.MissingModDependencies(unavailable.ToArray());
                    }
                    if (row.ManagedPlugin)
                    {
                        var peers = (requirements == null ? inventory : DependencyPlanInventory(requirements, inventory))
                            .FindAll(other => other != row && !SameName(other.Path, row.Path));
                        VerifyPluginDependencyOrder(DllPackage.InspectPluginForReview(path, version, peers, false), peers);
                    }
                    bool requiresDlc = pinnedPackage?.RequiresDlc == true || DllPackage.PackageRequiresDlc(newPackage, token);
                    operationEvents.Enqueue(() =>
                    {
                        FinishTransferPreparation(preparation);
                        if (preparation != null && token.IsCancellationRequested)
                        {
                            FinishLauncherActivity(activityId, false);
                            if (requirements != null) DiscardInstallPlan(requirements);
                            DiscardPreparedFiles(path, newPackage);
                            ClearCancelledTransfer(row);
                            return;
                        }
                        var reviewedAsset = expectedVersion == null ? asset with { Version = version } :
                            asset with { Version = version, TestedLoader = "", CatalogCompatible = false };
                        var prepared = new PreparedTransfer(row, reviewedAsset, path, digest, newPackage, requirements,
                            expectedVersion, repository, releaseAsset, discoveryReceipt, requiresDlc);
                        FinishLauncherActivity(activityId, true);
                        if (preparedUpdateBatch != null)
                        {
                            preparedUpdateBatch.Add(prepared);
                            if (queuedTransfers.Count == 0) transferDependencyReview = prepared;
                        }
                        else if (requirements == null && expectedVersion == null && !requiresDlc &&
                            !asset.Companion.HasValue && !RequiresPackageReview(asset.MissingPublishedChecksum, TransferTestedLoader(row, asset)))
                            AcceptPreparedTransfer(prepared);
                        else transferDependencyReview = prepared;
                    });
                }
                catch (Exception error)
                {
                    if (requirements != null) DiscardInstallPlan(requirements);
                    DiscardPreparedFiles(path, newPackage);
                    operationEvents.Enqueue(() =>
                    {
                        FinishLauncherActivity(activityId, false);
                        FinishTransferPreparation(preparation);
                        if (preparation != null && token.IsCancellationRequested)
                        {
                            ClearCancelledTransfer(row);
                            return;
                        }
                        if (preparedUpdateBatch != null) CancelPreparedBatch();
                        transfers[row] = new TransferView(TransferPhase.Failed, 0, null, FriendlyError(error),
                            priorFailure || CountsAsOperationFailure(error), error);
                        if (fileTransfers.Remove(row))
                        {
                            fileMessages[row] = OperationError(error);
                            attempts.Remove(row);
                        }
                        if (transferKinds[row] == "Reinstall") reinstallMessages[row] = OperationError(error);
                        if (error.Message == DllPackage.WrongMod) attempts.Remove(row);
                        LoggerInstance.Warning($"{row.Name} transfer: {error.Message}");
                        var message = OperationError(error);
                        ReportLauncherMessage(message.Text, message.Kind);
                        if (CountsAsOperationFailure(error))
                            PublishNotification("failure:" + row.File, "Mod operation failed", FriendlyError(error),
                                NotificationLevel.Error, row.Name, "details");
                    });
                }
            });
        }

        private void CancelTransfer(ModRow row)
        {
            if (!staged.TryGetValue(row, out var item)) return;
            try
            {
                if (stagedArchives.TryGetValue(row, out var package))
                {
                    foreach (var file in package.Files) File.Delete(file.Staged);
                    if (package.Settings is DllPackage.ArchiveFile settings) File.Delete(settings.Staged);
                }
                else File.Delete(item.Path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ReportInteractionError("Could not remove the staged files. The pending change is still queued.", error);
                return;
            }
            staged.Remove(row);
            stagedDiscovery.Remove(row);
            if (transferDependencyPlans.Remove(row, out var dependencies)) DiscardInstallPlan(dependencies);
            stagedArchives.Remove(row);
            transfers.Remove(row);
            attempts.Remove(row);
            fileMessages.Remove(row);
            RefreshInventory();
        }

        private bool exitPlanHandled;
        private Task<List<object>> exitPlanPreparation;
        private List<object> preparedExitOperations;
        private Exception exitPreparationError;
        private bool exitPlanDirty;
        private bool restartAfterPreparation;
        private long restartActivityId;
        private bool CanRequestRestart => !exitPlanHandled && !restartStartFrame.HasValue && !PreparingOperations;
        private bool HasExitOperations => staged.Count != 0 || removalPlans.Count != 0 ||
            queuedPackageRepairs.Count != 0 || activationIntent.Count != 0 || newInstalls.Count != 0;

        private void InvalidateExitPlan()
        {
            preparedExitOperations = null;
            exitPreparationError = null;
            exitPlanDirty = HasExitOperations;
        }

        private void StartExitPlanPreparation()
        {
            // UI callbacks stop changing the reviewed queue while the worker reads it. Game updates keep running.
            exitPlanDirty = false;
            if (!restartAfterPreparation) restartActivityId = StartLauncherActivity(RestartActivity);
            exitPlanPreparation = Task.Run(BuildExitOperations, shutdown.Token);
        }

        private void CompleteExitPlanPreparation()
        {
            if (exitPlanPreparation is not { IsCompleted: true } task) return;
            exitPlanPreparation = null;
            if (task.IsCompletedSuccessfully) preparedExitOperations = task.Result;
            else if (task.IsFaulted) exitPreparationError = task.Exception.GetBaseException();
            if (!restartAfterPreparation)
            {
                FinishLauncherActivity(restartActivityId, task.IsCompletedSuccessfully);
                return;
            }
            restartAfterPreparation = false;
            PrepareRestart();
        }

        private void RestartGame()
        {
            if (!CanRequestRestart) return;
            restartActivityId = StartLauncherActivity(RestartActivity);
            restartStartFrame = Time.frameCount + 2;
        }

        private void PrepareRestart()
        {
            if (!CanRequestRestart || TryOpenPendingRecovery()) { FinishLauncherActivity(restartActivityId, false); return; }
            if (HasExitOperations && preparedExitOperations == null && exitPreparationError == null)
            {
                restartAfterPreparation = true;
                StartExitPlanPreparation();
                return;
            }
            try { PrepareExitPlan(restart: true); }
            catch (Exception error)
            {
                interactionError = "Restart could not be prepared. " + FriendlyError(error);
                FinishLauncherActivity(restartActivityId, false);
                ReportLauncherMessage(interactionError, MessageKind.Warning);
                LoggerInstance.Error("Could not prepare Mod Manager restart: " + error);
                return;
            }
            exitPlanHandled = true;
            FinishLauncherActivity(restartActivityId, true);
            RequestGameExit();
        }

        private void ApplyOnExit()
        {
            if (exitPlanHandled) return;
            // Unity can raise wantsToQuit again and MelonLoader also calls deinitialization.
            exitPlanHandled = true;
            CompleteExitPlanPreparation();
            string deferredReason;
            try
            {
                if (!PreparingOperations)
                {
                    PrepareExitPlan(restart: false);
                    return;
                }
                deferredReason = "A mod operation was still being prepared or reviewed.";
            }
            catch (Exception error)
            {
                deferredReason = FriendlyError(error);
                LogExitWarning("Could not schedule mod changes on exit: " + error);
            }
            try
            {
                PublishNotification(NotificationStore.DeferredExitKey, "Mod changes deferred", deferredReason +
                    " Review the affected packages before queuing the changes again.", NotificationLevel.Warning);
                SaveNotifications();
            }
            catch (Exception error) { LogExitWarning("Could not save the deferred mod changes notice: " + error.Message); }
        }

        private void LogExitWarning(string message)
        {
            try { LoggerInstance?.Warning(message); }
            catch (Exception)
            {
                // Reporting must not veto Unity's quit when the loader's logger is unavailable.
            }
        }

        private void PrepareExitPlan(bool restart)
        {
            if (!restart && !HasExitOperations) return;
            EnsureNoPendingTransaction();
            if (exitPreparationError != null) throw new IOException(exitPreparationError.Message, exitPreparationError);
            var operations = preparedExitOperations;
            if (HasExitOperations && operations == null)
                throw new IOException("Package verification was still in progress. Review the queued changes again.");
            string transaction = DllPackage.Schedule(operations ?? new List<object>(), restart);
            try
            {
                if (restart || operations?.Count > 0)
                {
                    Notifications.Set("transaction:" + transaction, restart ? "Restart requested" : "Mod changes queued",
                        "Waiting for the transaction helper to verify the approved changes.", NotificationLevel.Information);
                    SaveNotifications();
                }
                LoggerInstance?.Msg($"{operations?.Count ?? 0} package operations scheduled for after game exit.");
            }
            catch (Exception error) { LogExitWarning("Could not report the scheduled transaction: " + error.Message); }
        }

        private static void EnsureNoPendingTransaction()
        {
            if (FindRetainedPlan(DllPackage.Root) != null)
                throw new IOException("An interrupted transaction must be resolved before scheduling more operations.");
        }

        private List<object> BuildExitOperations()
        {
            EnsureNoPendingTransaction();
            var operations = new List<object>();
            var activation = CollectActivationOperations(operations);
            CollectTransferDependencyOperations(operations, activation);
            CollectQueuedRemovals(operations);
            foreach (var row in staged.Keys)
            {
                if (!row.ManagedFlatPackage && !row.HasGeneratedComponents && ManualPackage(row).Repository != null)
                    throw new IOException($"{row.Name}: the package must be managed manually.");
                var item = staged[row];
                bool current = IsEnabled(row);
                bool target = activation.TryGetValue(row, out bool planned) ? planned : current;
                try
                {
                    if (stagedArchives.TryGetValue(row, out var archive))
                    {
                        var options = ReleaseChecks.Options(row);
                        if (stagedDiscovery.TryGetValue(row, out var archiveSource))
                        {
                            string previousRepository = archiveSource.Options.PreviousRepository;
                            if (previousRepository == null && archiveSource.Options.PackageSource == null)
                                previousRepository = archiveSource.Options.Repository;
                            if (archiveSource.Revision != ReleaseChecks.SourceRevision(row) || ReleaseChecks.IsDisconnected(row) ||
                                !SameName(options.Repository, previousRepository) ||
                                DllPackage.Digest(row.Path) != archiveSource.Original)
                                throw new IOException("The installed package or its repository changed.");
                            options = archiveSource.Options;
                        }
                        options = options with { PublishedTag = item.PublishedTag ?? archive.PublishedTag };
                        if (archive.Flat)
                        {
                            if (!current || !target || activation.ContainsKey(row))
                                throw new IOException("Enable the package and finish pending activation changes before updating it.");
                            operations.AddRange(transferKinds.TryGetValue(row, out string operation) && operation == "Restore" &&
                                DllPackage.FlatRestoreRepair(row, archive, item.Path, item.Hash) is object repair
                                ? new[] { repair } : DllPackage.FlatReplacementOperations(row, archive, item.Path, item.Hash, options));
                        }
                        else operations.Add(DllPackage.ReplaceArchiveOperation(row, DllPackage.OwnedArchive(row), archive,
                            item.Path, item.Hash, options, target));
                    }
                    else if (row.HasGeneratedComponents)
                    {
                        if (!current || !target || activation.ContainsKey(row))
                            throw new IOException("Resolve pending activation before replacing this generated package.");
                        var options = ReleaseChecks.Options(row);
                        if (stagedDiscovery.TryGetValue(row, out var generatedSource))
                        {
                            if (generatedSource.Revision != ReleaseChecks.SourceRevision(row) || ReleaseChecks.IsDisconnected(row) ||
                                (generatedSource.Options.PreviousRepository is string previous &&
                                    !SameName(options.Repository, previous)) ||
                                DllPackage.Digest(row.Path) != generatedSource.Original)
                                throw new IOException("The installed package or its repository changed.");
                            options = generatedSource.Options;
                        }
                        operations.AddRange(DllPackage.GeneratedReplacementOperations(row, item.Path, item.Hash,
                            options with { PublishedTag = item.PublishedTag }));
                    }
                    else if (stagedDiscovery.TryGetValue(row, out var discovery))
                    {
                        if (discovery.Revision != ReleaseChecks.SourceRevision(row) || ReleaseChecks.IsDisconnected(row) ||
                            (ReleaseChecks.Options(row).Repository is string connected &&
                                !SameName(connected, discovery.Options.PreviousRepository ?? discovery.Options.Repository)))
                            throw new IOException("The repository changed after the catalog update was prepared.");
                        operations.Add(DllPackage.CreateFileOperation(row, current, target, item.Path, item.Hash, target,
                            discovery.Options with { PublishedTag = item.PublishedTag }, discovery.Original));
                    }
                    else if (item.PublishedTag != null)
                        operations.Add(DllPackage.CreateFileOperation(row, current, target, item.Path, item.Hash, target,
                            ReleaseChecks.Options(row) with { PublishedTag = item.PublishedTag }));
                    else operations.Add(DllPackage.CreateOperation(row, current, target, item.Path, item.Hash, target));
                }
                catch (Exception error) { throw new IOException($"{row.Name}: could not prepare file operation: {error.Message}", error); }
            }
            CollectInstallOperations(operations, activation);
            foreach (var repair in queuedPackageRepairs.Values) operations.Add(repair);
            return operations;
        }

        private void CollectQueuedRemovals(List<object> operations)
        {
            if (removalPlans.Count == 0) return;
            var graph = DllPackage.ReadDependencies(rows, DependencyEntries);
            var collectedGroups = new HashSet<QueuedRemovalGroup>();
            foreach (var group in removalPlans.Values)
            {
                if (!collectedGroups.Add(group)) continue;
                var planned = new HashSet<ModRow>();
                foreach (var request in group.Requests)
                {
                    var current = RecheckRemovalPlan(graph, request);
                    // Each request has already ordered its required dependents before its root.
                    if (!planned.Add(current.Root)) continue;
                    var remaining = current.Dependents.FindAll(planned.Add);
                    CollectRemovalOperations(operations, new RemovalPlan(current.Root, remaining, current.RemoveDependents));
                }
            }
        }

        private RemovalPlan RecheckRemovalPlan(DependencyGraph graph, RemovalPlan plan)
        {
            if (!rows.Contains(plan.Root)) throw new IOException($"{plan.Root.Name} changed. Review the uninstall again.");
            var current = CreateRemovalPlan(plan.Root, graph.DependentsInRemovalOrder(plan.Root), plan.RemoveDependents);
            if (!new HashSet<ModRow>(plan.Dependents).SetEquals(current.Dependents))
                throw new IOException($"The dependents of {plan.Root.Name} changed. Review the uninstall again.");
            ValidateRemovalPlan(current, recheckOwnership: true);
            return current;
        }

        private static object CreateUninstallOperation(ModRow row) =>
            row.HasGeneratedComponents ? DllPackage.GeneratedRemoveOperation(row) :
                row.ManagedFlatPackage ? DllPackage.FlatRemoveOperation(row) : DllPackage.RemoveOperation(row);

        private void CollectRemovalOperations(List<object> operations, RemovalPlan plan)
        {
            var row = plan.Root;
            if (plan.RemoveDependents)
            {
                foreach (var dependent in plan.Dependents)
                    operations.Add(CreateUninstallOperation(dependent));
                operations.Add(CreateUninstallOperation(row));
                return;
            }
            var dependentOperations = new List<object>();
            var moves = new List<object>();
            foreach (var dependent in plan.Dependents)
            {
                if (!IsEnabled(dependent)) continue;
                try { CollectActivationMove(dependentOperations, moves, dependent, false); }
                catch (Exception error)
                {
                    throw new IOException($"Could not prepare uninstall of {row.Name}. Required disable of {dependent.Name}: {error.Message}", error);
                }
            }
            object removal;
            try
            {
                removal = CreateUninstallOperation(row);
            }
            catch (Exception error) { throw new IOException($"{row.Name}: {error.Message}", error); }

            if (dependentOperations.Count > 0 || row.ManagedFlatPackage || row.HasGeneratedComponents)
            {
                FlushActivationMoves(dependentOperations, moves);
                operations.AddRange(dependentOperations);
                operations.Add(removal);
            }
            else if (moves.Count == 0) operations.Add(removal);
            else operations.Add(new { Kind = "UninstallGroup", Removal = removal, Moves = moves });
        }
    }
}



