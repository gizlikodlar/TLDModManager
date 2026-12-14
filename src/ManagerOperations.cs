using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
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
        private readonly Dictionary<ModRow, (string Path, string Hash)> staged = new();
        private readonly Dictionary<ModRow, DllPackage.ArchiveLayout> stagedArchives = new();
        private readonly Dictionary<ModRow, DllPackage.Asset> attempts = new();
        private Task activeTransfer;
        private bool restartRequested;
        private int? restartStartFrame;
        private VersionItem[] historyVersions;
        private int historyRequest;
        private ModRow connectionRow;
        private string connectionInput = "";
        private string connectionMessage = "";
        private int connections;
        private string assetInput = "", prefixInput = "";
        private bool prereleaseInput, editing, picking;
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
            internal readonly InstallPlan Dependencies;

            internal PreparedTransfer(ModRow row, DllPackage.Asset asset, string path, string digest,
                DllPackage.ArchiveLayout archive, InstallPlan dependencies, string reviewedExpectedVersion = null,
                string repository = null, string releaseAsset = null)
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
            }
        }
        private PreparedTransfer transferDependencyReview;
        private List<PreparedTransfer> preparedUpdateBatch;
        private readonly Dictionary<ModRow, InstallPlan> transferDependencyPlans = new();
        private Vector2 transferDependencyScroll;

        private static List<ModRow> DependencyPlanInventory(InstallPlan plan, List<ModRow> inventory)
        {
            var projected = inventory.ConvertAll(item => plan.Enable.Contains(item)
                ? new ModRow(item.Name, item.Version, item.File, ModState.Enabled, item.Path) : item);
            foreach (var item in plan.Items)
                projected.Add(new ModRow(item.Identity.Name, item.Identity.Version, item.File, ModState.Enabled, item.Path));
            return projected;
        }

        private void AcceptPreparedTransfer(PreparedTransfer prepared)
        {
            var row = prepared.Row;
            staged.Add(row, (prepared.Path, prepared.Digest));
            if (prepared.Archive != null) stagedArchives.Add(row, prepared.Archive);
            if (prepared.Dependencies != null) transferDependencyPlans.Add(row, prepared.Dependencies);
            if (fileTransfers.Remove(row)) fileMessages[row] = PendingLabel("Update");
            transfers[row] = new TransferView(TransferPhase.Ready, prepared.Asset.Size, prepared.Asset.Size, null);
            PublishNotification("failure:" + row.File, null, null, default);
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
                if (fromFile) details.Add(new DialogRow("Source", "Local file"));
                if (!fromFile && publisherTest.Repository != null)
                {
                    details.Add(new DialogRow("Compatibility Source", "gizlikodlar's collection"));
                    details.Add(new DialogRow("Last Tested Game Version", publisherTest.Game));
                }
                if (package.Dependencies == null) continue;
                foreach (var item in package.Dependencies.Items)
                {
                    review |= AddPackageVerification(item.Identity.Name, item.Identity.Version, item.Origin, item.Hash,
                        item.MissingPublishedChecksum, item.TestedLoader, details, warnings,
                        includeVerified: true, remote: item.ReleaseAsset != null, archive: item.RemoteArchive);
                    review |= AddRuntimeReviewRows(item.Identity, details);
                    review |= AddVersionReviewRows(item.Identity.Name, item.ReviewedExpectedVersion, item.Identity.Version, details, warnings);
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
                            if (!CanManage(package.Row) || removals.Contains(package.Row) || staged.ContainsKey(package.Row) ||
                                DllPackage.Digest(package.Path) != package.Digest)
                                throw new IOException("A prepared package changed. Cancel and prepare the operation again.");
                            if (package.Dependencies == null) continue;
                            EnsureCatalogAllowsPlan(package.Dependencies);
                            foreach (var item in package.Dependencies.Items)
                                if (DllPackage.Digest(item.Path) != item.Hash)
                                    throw new IOException("A prepared dependency changed. Cancel and prepare the operation again.");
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
            }
            var inventory = rows.FindAll(row => !removals.Contains(row));
            foreach (var row in combined.Enable)
                if (!inventory.Contains(row) || staged.ContainsKey(row) || activation.ContainsKey(row) ||
                    !CanMoveActivation(row) || IsEnabled(row))
                    throw new IOException("A required mod has a conflicting pending change: " + row.Name);
            ValidateInstallPlan(combined, inventory, activation);
            var projected = DependencyPlanInventory(combined, inventory);
            foreach (var entry in activation)
                for (int index = 0; index < inventory.Count; index++)
                    if (inventory[index] == entry.Key)
                        projected[index] = new ModRow(entry.Key.Name, entry.Key.Version, entry.Key.File,
                            entry.Value ? ModState.Enabled : ModState.Disabled, entry.Key.Path);
            foreach (var entry in transferDependencyPlans)
            {
                var row = entry.Key;
                var version = stagedArchives.TryGetValue(row, out var archive) ? archive.Version : DllPackage.ReadModVersion(staged[row].Path);
                DllPackage.VerifyTransfer(row, staged[row].Path, version, projected, false);
            }
            foreach (var item in combined.Items)
                operations.Add(DllPackage.InstallOperation(item.File, item.Path, item.Hash, item.Origin,
                    item.ReleaseAsset, item.TagPrefix, item.Prereleases, item.Package, item.AliasTag));
            foreach (var row in combined.Enable)
                operations.Add(DllPackage.CreateOperation(row, false, true, null, null));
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
            if (!result.CatalogDiscovery.HasValue && result.CatalogVersion != null && priorSource.Repository == result.Repository &&
                priorSource.Revision == result.Revision && priorSource.ObservedFile == result.ObservedFile &&
                priorSource.Assets != null)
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
                if (ModVersion.Parse(item.Version) > latest)
                {
                    latest = ModVersion.Parse(item.Version);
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

        private ReleaseChecks.Entry ManualPackage(ModRow row)
        {
            if (sources.TryGetValue(row, out var discovery) && discovery.CatalogDiscovery is ReleaseChecks.Entry entryHint &&
                (entryHint.RequiresMultipleFiles || entryHint.File.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) &&
                DllPackage.OwnedArchive(row) == null) return entryHint;
            if (!sources.TryGetValue(row, out var source) || source.Assets == null ||
                !source.Assets.Exists(asset => asset.MatchesInstalled))
                return default;
            foreach (var entry in compatibilityEntries)
                if (ReleaseChecks.MatchesManualPackage(entry, row, source.Repository))
                    return DllPackage.OwnedArchive(row) == null ? entry : default;
            return default;
        }

        private bool CanManage(ModRow row) => ManualPackage(row).Repository == null &&
            (DllPackage.Supports(row) || DllPackage.OwnedArchive(row) != null);

        private static List<DllPackage.Asset> LocalBackups(ModRow row) =>
            DllPackage.OwnedArchive(row) == null ? DllPackage.Backups(row) : DllPackage.ArchiveBackups(row);

        private bool CanQueueDisable(ModRow row)
        {
            try
            {
                dependencyGraph ??= DllPackage.ReadDependencies(rows, compatibilityEntries);
                foreach (var dependent in dependencyGraph.Closure(row, false))
                    if (dependent != row && PlannedEnabled(dependent)) return false;
                if (!IsPendingPreview(row) && DllPackage.CanDisable(row, rows)) return true;
                LoggerInstance.Warning($"{row.Name} is required by an enabled mod.");
            }
            catch (Exception error) { LoggerInstance.Warning(error.Message); }
            return false;
        }

        private bool findingAssets;
        private bool connectionSucceeded;
        private float suggestAt;
        private void PrepareConnection(ModRow row)
        {
            if (connectionRow != row)
            {
                connectionRow = row;
                displayedOptions = ReleaseChecks.Options(row);
                connectionSucceeded = false;
                suggestAt = 0;
                assetChoices = null;
                editing = false;
                connectionMessage = "";
            }
        }

        private float DrawConnection(ModRow row, float x, float y, float width)
        {
            bool linked = displayedOptions.Repository != null;
            var edit = new Rect(x, y, linked ? width - 291 : width, 36);
            bool changeAsset = linked && Control(new Rect(x + width - 279, y, 130, 36), "Change Asset", Green,
                connections == 0 && !Busy(row), primary: true, dialogButton: true);
            var disconnect = new Rect(x + width - 137, y, 137, 36);

            if (Control(edit, linked ? "Edit Repository" : "Connect Repository", Green, connections == 0,
                selected: true, primary: true, dialogButton: true) || changeAsset)
            {
                var settings = linked ? displayedOptions : ReleaseChecks.RememberedOptions(row);
                if (settings.Repository == null && sources.TryGetValue(row, out var source) &&
                    source.CatalogDiscovery is ReleaseChecks.Entry discovered)
                    settings = new ReleaseChecks.SourceOptions(discovered.Repository, discovered.File, "", false);
                connectionInput = settings.Repository == null ? "" : "https://github.com/" + settings.Repository;
                if (settings.AliasTag != null) connectionInput += "/releases/tag/" + Uri.EscapeDataString(settings.AliasTag);
                assetInput = settings.Asset;
                prefixInput = settings.TagPrefix;
                prereleaseInput = settings.Prereleases;
                editing = changeAsset || !editing; repositoryField = 0; assetChoices = null; suggestAt = 0; connectionSucceeded = false;
                assetSelected = linked && !changeAsset;
                connectionMessage = "";
                if (changeAsset) SelectAsset(forceSelection: true, allPrefixes: true);
            }
            if (linked)
            {

                if (Control(disconnect, "Disconnect", RemoveColor, connections == 0 && !Busy(row),
                    selected: true, destructive: true, dialogButton: true))
                {
                    disconnectReview = row;
                    disconnectScroll = Vector2.zero;
                }
            }
            if (!editing)
            {
                string message = connectionMessage;
                if (message.Length == 0) return 41;
                DrawMessage(new Rect(x, y + 36, width, 42), message, connectionSucceeded ? Green : ErrorColor);
                return 76;
            }

            y += 40;
            Text(new Rect(x, y, 150, 33), "GitHub URL", 18, Muted);
            string previousUrl = connectionInput, previousPrefix = prefixInput;
            bool previousPrereleases = prereleaseInput;
            connectionInput = RepositoryField(1, new Rect(x + 150, y, width - 150, 33), connectionInput, 200);
            y += 37;
            Text(new Rect(x, y, 150, 33), "Release Asset", 18, Muted);
            string previousAsset = assetInput;
            assetInput = RepositoryField(2, new Rect(x + 150, y, width - 266, 33), assetInput, 150);
            if (assetInput != previousAsset) assetSelected = !string.IsNullOrWhiteSpace(assetInput);
            var browse = new Rect(x + width - 108, y, 108, 33);

            if (Control(browse, findingAssets ? "Searching..." : "Find Assets", Green,
                connections == 0, selected: true, primary: true)) SelectAsset(forceSelection: true);
            y += 37;
            Text(new Rect(x, y, 150, 33), "Tag prefix", 18, Muted);
            prefixInput = RepositoryField(3, new Rect(x + 150, y, width - 150, 33), prefixInput, 80);
            y += 37;
            prereleaseInput = GUI.Toggle(new Rect(x, y, width / 2, 36), prereleaseInput, "Include pre-releases");
            if (connectionInput != previousUrl || prefixInput != previousPrefix || prereleaseInput != previousPrereleases)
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
                if (assetSelected) Connect(row, connectionInput, assetInput, prefixInput, prereleaseInput);
                else SelectAsset(saveAfterMatch: true);
            }
            DrawMessage(new Rect(x, y + 37, width, 42), connectionMessage, connectionSucceeded ? Green : ErrorColor);
            if (assetChoices == null) return 225;
            y += 76;
            Text(new Rect(x, y, width, 28), "Asset Selection", 18, Muted);
            var choices = assetChoices;
            float height = Math.Min(113, choices.Count * 37);
            assetScroll = GUI.BeginScrollView(new Rect(x, y + 28, width, height), assetScroll,
                new Rect(0, 0, width - 18, choices.Count * 37));
            int index = 0;
            foreach (var choice in choices)
            {
                if (Control(new Rect(0, index++ * 37, width - 20, 33), choice.Key, Green, connections == 0,
                    selected: true, primary: true))
                {
                    assetInput = choice.Key;
                    if (choice.Value != null) prefixInput = choice.Value;
                    assetSelected = true;
                    assetChoices = null;
                    connectionMessage = choice.Value == null
                        ? "This asset has multiple tag prefixes. Enter the intended prefix before verifying."
                        : "Asset selected. Select Verify & Save to check the DLL and save the connection.";
                }
            }
            GUI.EndScrollView();
            return 253 + height;
        }

        private void SelectAsset(bool forceSelection = false, bool saveAfterMatch = false, bool allPrefixes = false)
        {
            suggestAt = 0;
            var (repo, tag) = ReleaseChecks.ParseReleaseAddress(connectionInput);
            if (repo == null) { connectionMessage = "Enter a GitHub repository or release URL first."; return; }
            string prefix = prefixInput.Trim();
            bool prereleases = prereleaseInput;
            var row = connectionRow;
            var token = shutdown.Token;
            string input = connectionInput;
            string currentAsset = assetInput;
            findingAssets = true;
            connectionSucceeded = false;
            connectionMessage = "";
            connections++;
            _ = Task.Run(async () =>
            {
                try
                {
                    var suggestion = tag == null ? default : await DllPackage.SuggestRelease(row, repo, tag, token);
                    var choices = tag == null ? await DllPackage.ConnectionAssets(row, repo, allPrefixes ? "" : prefix, prereleases, token) :
                        new Dictionary<string, string>(StringComparer.Ordinal);
                    if (tag != null)
                        foreach (string file in suggestion.Assets) choices[file] = suggestion.Prefix;
                    string match = suggestion.Asset ?? ExactConnectionAsset(choices, row.File);
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        findingAssets = false;
                        if (row != connectionRow || !editing || input != connectionInput ||
                            prefix != prefixInput.Trim() || prereleases != prereleaseInput || currentAsset != assetInput) return;
                        if (tag != null)
                        {
                            connectionInput = DllPackage.IsLatestAlias(tag) ? input : "https://github.com/" + repo;
                            prefixInput = suggestion.Prefix;
                            prereleaseInput = suggestion.Prerelease;
                        }
                        if (choices.Count == 0)
                        {
                            connectionMessage = "No verifiable release assets match this repository or filter.";
                            return;
                        }
                        if (match != null && (!forceSelection || choices.Count == 1) &&
                            choices.TryGetValue(match, out var matchedPrefix) && matchedPrefix != null)
                        {
                            assetInput = match;
                            prefixInput = matchedPrefix;
                            assetSelected = true;
                            connectionMessage = "Release asset found. Select Verify & Save to connect.";
                            if (saveAfterMatch) Connect(row, connectionInput, assetInput, prefixInput, prereleaseInput);
                            return;
                        }
                        assetChoices = choices;
                        assetScroll = Vector2.zero;
                        connectionMessage = "Select the release asset for this mod.";
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        findingAssets = false;
                        if (row == connectionRow && input == connectionInput) connectionMessage = FriendlyError(error);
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
                displayedOptions = ReleaseChecks.Options(row);
                checkedWithoutSource.Add(row);
                if (sources.Remove(row)) installedSourcesChanged = true;
                sourceErrors.Remove(row);
                if (attempts.TryGetValue(row, out var prior) && prior.Url != null) attempts.Remove(row);
                reinstallMessages.Remove(row);
                historyVersions = null;
                releases.Remove(row);
                editing = false;
                LoadHistory(row);
                LoggerInstance.Msg($"{row.Name}: repository disconnected.");
            }
            catch (Exception error) { connectionMessage = FriendlyError(error); }
        }

        private readonly Dictionary<ModRow, string> fileMessages = new();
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
                    bool archive = DllPackage.OwnedArchive(row) != null;
                    string selected = path ?? DllPackage.PickDll(cancellation: token, zipOnly: archive);
                    if (archive && selected.Length > 0 && !selected.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Choose a ZIP containing the complete installed package.");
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
                        fileMessages[row] = FriendlyError(error);
                        if (CountsAsOperationFailure(error))
                            PublishNotification("file-update:" + row.File, "Mod update blocked", fileMessages[row],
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
            connections++;
            _ = Task.Run(() =>
            {
                try
                {
                    var result = ReleaseChecks.ApproveConnection(review);
                    operationEvents.Enqueue(() => { connections--; CompleteConnection(result); });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        if (connectionRow == review.Result.Row) connectionMessage = FriendlyError(error);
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
                connectionSucceeded = true;
                connectionMessage = "Repository verified and saved.";
            }
            if (history == row) LoadHistory(row);
        }

        private void Connect(ModRow row, string address, string asset, string prefix, bool prereleases)
        {
            connectionSucceeded = false;
            connectionMessage = "";
            connections++;
            var token = shutdown.Token;
            var entries = new List<ReleaseChecks.Entry>(compatibilityEntries);
            const bool extended = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    ReleaseChecks.ConnectionReview? review = null;
                    if (entries.Count == 0)
                        entries = (await ReadSelectedCatalogReport(extended, token).ConfigureAwait(false)).Entries;
                    var result = await ReleaseChecks.Connect(row, address, asset, prefix, prereleases,
                        entries, candidate => review = candidate, token);
                    operationEvents.Enqueue(() =>
                    {
                        connections--;
                        if (entries.Exists(entry => entry.CatalogError == null) && compatibilityEntries.Count == 0)
                            compatibilityEntries = entries;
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
                        if (connectionRow == row) connectionMessage = FriendlyError(error);
                        LoggerInstance.Warning($"{row.Name} source: {error.Message}");
                    });
                }
            });
        }
        private void LoadCatalogReleaseHistory(ModRow row)
        {
            if (!sources.TryGetValue(row, out var source) || source.CatalogDiscovery.HasValue || source.CatalogVersion == null || source.Assets.Count != 0) return;
            var revision = ReleaseChecks.SourceRevision(row);
            var catalog = new List<ReleaseChecks.Entry>(compatibilityEntries);
            TrackLauncherWork(Task.Run(async () =>
            {
                var verified = await ReleaseChecks.VerifyOnDemand(row, source.Repository, catalog, revision, shutdown.Token);
                operationEvents.Enqueue(() =>
                {
                    if (history != row || !ReleaseChecks.IsCurrent(verified) ||
                        !sources.TryGetValue(row, out var current) || current.CatalogVersion == null ||
                        current.Repository != source.Repository) return;
                    if (verified.Error != null || verified.Assets.Count == 0)
                    {
                        reinstallMessages[row] = verified.Error ?? "No verified releases were found.";
                        return;
                    }
                    reinstallMessages.Remove(row);
                    RecordSource(verified with
                    {
                        CatalogVersion = current.CatalogVersion,
                        VersionSource = current.VersionSource,
                        ObservedFile = row.FileStamp
                    });
                    LoadHistory(row);
                });
            }, shutdown.Token));
        }

        private void LoadHistory(ModRow row)
        {
            LoadBrowseSource(Collection);
            int request = ++historyRequest;
            sources.TryGetValue(row, out var source);
            var remote = source.Assets ?? new List<DllPackage.Asset>();
            TrackLauncherWork(Task.Run(() =>
            {
                try
                {
                    var installed = ModVersion.Parse(row.Version);
                    ModVersion latest = installed;
                    foreach (var item in remote)
                        if (ModVersion.Parse(item.Version) > latest) latest = ModVersion.Parse(item.Version);
                    var versions = new SortedDictionary<ModVersion, VersionItem>();
                    foreach (var item in remote)
                        versions[ModVersion.Parse(item.Version)] = new VersionItem(item.Version,
                            item.CatalogCompatible ? "GitHub release" : "GitHub release / compatibility unconfirmed", false,
                            ModVersion.Parse(item.Version) == latest);
                    var backups = LocalBackups(row);
                    foreach (var item in backups)
                    {
                        var version = ModVersion.Parse(item.Version);
                        if (version != null)
                            versions[version] = new VersionItem(item.Version, "Local backup", false, version == latest);
                    }
                    if (installed != null) versions[installed] = new VersionItem(row.Version, "", true, installed == latest);
                    var result = new List<VersionItem>(versions.Values);
                    result.Reverse();
                    if (installed == null) result.Insert(0, new VersionItem(row.Version, "", true, false));
                    string installedHash = DllPackage.Digest(row.Path);
                    var legacyVersions = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var item in backups)
                    {
                        var version = ModVersion.Parse(item.Version);
                        if (item.Digest == installedHash) continue;
                        if (version == null && legacyVersions.Add(item.Version))
                            result.Add(new VersionItem(item.Version, "Local backup", false, false));
                        else if (version != null && version == installed && legacyVersions.Add(row.Version))
                            result.Insert(1, new VersionItem(item.Version, "Local backup", false, false));
                    }
                    operationEvents.Enqueue(() =>
                    {
                        if (request == historyRequest && history == row) historyVersions = result.ToArray();
                    });
                }
                catch (Exception error) { operationEvents.Enqueue(() => LoggerInstance.Warning("Version history: " + error.Message)); }
            }));
        }

        private string Latest(ModRow row) => releases.TryGetValue(row, out var info) && info.Status == ReleaseStatus.Available
            ? info.Versions[0].Version : null;

        private bool HasUpdate()
        {
            foreach (var row in rows)
                if (CanUpdateAll(row)) return true;
            return false;
        }

        private bool CanDownload(ModRow row, string version) =>
            version != null && CanManage(row) && sources.TryGetValue(row, out var source) && source.Assets.Exists(asset =>
                !asset.CatalogBlocked && ModVersion.Parse(asset.Version) == ModVersion.Parse(version));

        private bool CanUpdateAll(ModRow row) =>
            CanManage(row) && !sourceErrors.ContainsKey(row) && !IsRowPendingRestart(row) && !Busy(row) &&
            UpdateCandidate(row, Latest(row)).Version != null;

        private static bool IsCatalogCandidate(DllPackage.Asset asset) =>
            asset.Version != null && asset.Digest == null && asset.Url == null;

        private DllPackage.Asset UpdateCandidate(ModRow row, string version)
        {
            if (version == null || !sources.TryGetValue(row, out var source) || source.CatalogDiscovery.HasValue) return default;
            var desired = ModVersion.Parse(version);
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
                dependencyGraph ??= DllPackage.ReadDependencies(rows, compatibilityEntries);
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
            transfers.TryGetValue(row, out var transfer) && transfer.Phase is TransferPhase.Downloading or TransferPhase.Verifying;

        private void BeginTransfer(ModRow row, string version, bool localFirst)
        {
            if (version == null || (localFirst && IsManager(row)) || !CanManage(row) || IsRowPendingRestart(row) || Busy(row)) return;
            if (!localFirst && !sourceErrors.ContainsKey(row))
            {
                var candidate = UpdateCandidate(row, version);
                if (IsCatalogCandidate(candidate))
                {
                    ReviewTransfer(row, candidate, "Update");
                    return;
                }
            }
            var desired = ModVersion.Parse(version);
            string installedHash = localFirst ? DllPackage.Digest(row.Path) : null;
            DllPackage.Asset asset = localFirst
                ? LocalBackups(row).Find(item => (desired == null ? string.Equals(item.Version, version, StringComparison.Ordinal) : ModVersion.Parse(item.Version) == desired) && item.Digest != installedHash)
                : default;
            if (!asset.HasPayload && desired != null && !sourceErrors.ContainsKey(row) && sources.TryGetValue(row, out var source)) asset = source.Assets.Find(item => (desired == null ? string.Equals(item.Version, version, StringComparison.Ordinal) : ModVersion.Parse(item.Version) == desired) && item.Digest != installedHash);
            if (!asset.HasPayload || (asset.Backup == null && asset.CatalogBlocked)) return;
            ReviewTransfer(row, asset, localFirst ? "Restore" : "Update");
        }

        private readonly Dictionary<ModRow, string> reinstallMessages = new();
        private readonly HashSet<ModRow> checkingReinstall = new();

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
            if (repository == null || !checkingReinstall.Add(row)) return;
            string message = "No verified GitHub asset matches the installed version.";
            reinstallMessages[row] = "Verifying the installed version against GitHub...";
            long revision = ReleaseChecks.SourceRevision(row);
            var catalog = new List<ReleaseChecks.Entry>(compatibilityEntries);
            var stamp = row.FileStamp;
            var token = shutdown.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    var verified = await ReleaseChecks.VerifyOnDemand(row, repository, catalog, revision, token);
                    operationEvents.Enqueue(() =>
                    {
                        checkingReinstall.Remove(row);
                        if (!inventoryRows.Contains(row) || !Equals(stamp, row.FileStamp) ||
                            !ReleaseChecks.IsCurrent(verified) || ReleaseChecks.SourceRevision(row) != revision ||
                            !string.Equals(ReleaseChecks.Options(row).Repository, repository, StringComparison.OrdinalIgnoreCase))
                        {
                            reinstallMessages[row] = "The installed mod or its repository changed. Try again.";
                            return;
                        }
                        var match = verified.Assets.Find(item => item.MatchesInstalled && !item.CatalogBlocked &&
                            item.Url != null && item.Digest != null);
                        if (verified.Error != null || match.Digest == null || verified.InstalledDigest == null)
                        {
                            reinstallMessages[row] = verified.Error ?? message;
                            return;
                        }
                        RecordSource(verified with { ObservedFile = stamp });
                        reinstallMessages.Remove(row);
                        if (history == row && CanManage(row) && !Busy(row) && !staged.ContainsKey(row) && !removals.Contains(row))
                            ReviewTransfer(row, match, "Reinstall");
                    });
                }
                catch (Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        checkingReinstall.Remove(row);
                        reinstallMessages[row] = FriendlyError(error);
                    });
                }
            });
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
            transfers[row] = new TransferView(TransferPhase.Downloading, 0, asset.Size, null, priorFailure);
            queuedTransfers.Enqueue((row, asset));
        }

        private void StartTransfer(ModRow row, DllPackage.Asset asset)
        {
            if (ManualPackage(row).Repository != null || (IsCatalogCandidate(asset) && UpdateCandidate(row, asset.Version) != asset))
            {
                transfers.Remove(row);
                attempts.Remove(row);
                fileTransfers.Remove(row);
                if (preparedUpdateBatch != null) CancelPreparedBatch();
                return;
            }
            var token = shutdown.Token;
            string verifiedInstalledDigest = asset.Url != null && sources.TryGetValue(row, out var verifiedSource) &&
                verifiedSource.Assets.Contains(asset) ? verifiedSource.InstalledDigest : null;
            bool priorFailure = transfers.TryGetValue(row, out var previous) && previous.CountFailure;
            var inventory = rows.FindAll(item => !removals.Contains(item));
            for (int i = 0; i < inventory.Count; i++)
            {
                var item = inventory[i];
                if (item == row || item.Path == null) continue;
                bool enabled = VisualEnabled(item);
                if (item.State == ModState.FailedToLoad) continue;
                if (staged.TryGetValue(item, out var planned) || enabled != IsEnabled(item))
                    inventory[i] = new ModRow(item.Name, item.Version, item.File,
                        enabled ? ModState.Enabled : ModState.Disabled, planned.Path ?? item.Path);
            }
            if (preparedUpdateBatch != null)
                foreach (var prepared in preparedUpdateBatch)
                {
                    int index = inventory.FindIndex(item => item.File == prepared.Row.File);
                    if (index >= 0)
                        inventory[index] = new ModRow(prepared.Row.Name, prepared.Asset.Version, prepared.Row.File,
                            inventory[index].State, prepared.Path);
                    if (prepared.Dependencies != null)
                        inventory = DependencyPlanInventory(prepared.Dependencies, inventory);
                }
            bool catalogCandidate = IsCatalogCandidate(asset);
            string kind = transferKinds[row];
            const bool extended = true;
            string catalogRepository = catalogCandidate && sources.TryGetValue(row, out var catalogSource)
                ? catalogSource.Repository : null;
            long revision = ReleaseChecks.SourceRevision(row);
            var currentCatalog = new List<ReleaseChecks.Entry>(compatibilityEntries);
            string boundRepository = ReleaseChecks.Options(row).Repository;
            activeTransfer = Task.Run(async () =>
            {
                string path = null;
                DllPackage.ArchiveLayout newPackage = null;
                InstallPlan requirements = null;
                try
                {
                    if (catalogCandidate)
                    {
                        if (catalogRepository == null) throw new IOException("The catalog update source is no longer available.");
                        var latestCatalog = await ReadSelectedCatalogReport(extended, token).ConfigureAwait(false);
                        if (extended && latestCatalog.Statistics.Stale) throw new IOException("Community Catalog is unavailable. Retry before applying this catalog update.");
                        if (!latestCatalog.Statistics.Stale && latestCatalog.Entries.Exists(entry => entry.CatalogError == null))
                            currentCatalog = latestCatalog.Entries;
                        var verified = await ReleaseChecks.VerifyOnDemand(row, catalogRepository, currentCatalog, revision, token)
                            .ConfigureAwait(false);
                        if (verified.Error != null || verified.Repository == null || verified.InstalledDigest == null ||
                            !ReleaseChecks.IsCurrent(verified) ||
                            (DllPackage.OwnedArchive(row) == null &&
                            currentCatalog.Exists(entry => ReleaseChecks.MatchesManualPackage(entry, row, catalogRepository))))
                            throw new IOException(verified.Error ?? "The catalog source could not be verified.");
                        var desired = ModVersion.Parse(asset.Version);
                        asset = verified.Assets.Find(item => item.Url != null && !item.CatalogBlocked &&
                            ModVersion.Parse(item.Version) == desired);
                        if (!asset.HasPayload)
                            throw new IOException("GitHub has no verified, compatible asset for the catalog version.");
                        verifiedInstalledDigest = verified.InstalledDigest;
                    }
                    if (asset.MissingPublishedChecksum && (IsManager(row) || verifiedInstalledDigest == null))
                        throw new IOException("This release needs a previously verified publisher connection.");
                    if (verifiedInstalledDigest != null && DllPackage.Digest(row.Path) != verifiedInstalledDigest)
                        throw new IOException("The installed DLL changed after its release check. Refresh releases and review the update again.");
                    var installedPackage = DllPackage.OwnedArchive(row);
                    string repository = catalogRepository ?? boundRepository;
                    string releaseAsset = asset.Url == null ? null : Uri.UnescapeDataString(asset.Url.Segments[^1]);
                    bool canReviewVersion = !IsManager(row) && verifiedInstalledDigest != null &&
                        asset.Url != null && asset.Digest != null && !asset.MissingPublishedChecksum &&
                        !asset.HasCompanionAssets && !asset.CatalogBlocked &&
                        asset.Url.AbsolutePath.StartsWith("/" + repository + "/releases/download/", StringComparison.OrdinalIgnoreCase);
                    ReleaseChecks.Entry? targetEvidence = null;
                    if (canReviewVersion)
                        foreach (var entry in currentCatalog)
                            if (SameName(entry.Repository, repository) && SameName(entry.Name, row.Name) &&
                                CatalogTargetEvidence(entry, releaseAsset, asset) is ReleaseChecks.Entry evidence)
                            {
                                targetEvidence = evidence;
                                break;
                            }
                    if (asset.ArchiveBackup != null)
                    {
                        newPackage = DllPackage.StageArchivedLayout(asset.ArchiveBackup, DllPackage.ReadArchivedLayout(asset.ArchiveBackup));
                        path = newPackage.Files.Find(file => file.Relative == newPackage.Main).Staged;
                    }
                    else path = await DllPackage.Stage(installedPackage == null && !asset.MissingPublishedChecksum && !canReviewVersion ? row : null, asset, (received, total) => operationEvents.Enqueue(() =>
                    {
                        transfers[row] = new TransferView(TransferPhase.Downloading, received, total, null, priorFailure);
                    }), () => operationEvents.Enqueue(() =>
                    {
                        transfers[row] = new TransferView(TransferPhase.Verifying, 0, null, null, priorFailure);
                    }), token, reviewMissingChecksum: asset.MissingPublishedChecksum);
                    string digest = asset.Digest ?? DllPackage.Digest(path);
                    if (installedPackage != null)
                    {
                        try
                        {
                            if (newPackage == null)
                            {
                                var extracted = await DllPackage.StageArchive(path, token, installedPackage);
                                File.Delete(path);
                                path = extracted.Path;
                                newPackage = extracted.Layout;
                                newPackage.ArchiveHash = asset.Url == null ? null : asset.Digest;
                            }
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
                    string expectedVersion = canReviewVersion ? VersionDifference(asset.Version, version) : null;
                    if (canReviewVersion && ModVersion.Parse(version) == null)
                        throw new IOException("The package declares an invalid DLL version.");
                    if (expectedVersion != null)
                    {
                        DllPackage.VerifyPublisher(row.Path, path);
                        EnsureCatalogAllowsInstall(currentCatalog, row.Name, releaseAsset, version, repository);
                    }
                    try { DllPackage.VerifyTransfer(row, path, version, inventory, asset.Backup != null, targetEvidence); }
                    catch (DllPackage.MissingModDependencies missing) when (kind is "Update" or "Reinstall")
                    {
                        var catalogs = await DependencyCatalogEntries(currentCatalog, token, extended).ConfigureAwait(false);
                        requirements = await PlanCatalogInstall(default, inventory, catalogs, new(), token,
                            repairRequirements: missing.Names, repairConsumer: path).ConfigureAwait(false);
                        var projected = DependencyPlanInventory(requirements, inventory);
                        DllPackage.VerifyTransfer(row, path, version, projected, asset.Backup != null, targetEvidence);
                    }
                    operationEvents.Enqueue(() =>
                    {
                        activeTransfer = null;
                        var reviewedAsset = expectedVersion == null ? asset with { Version = version } :
                            asset with { Version = version, TestedLoader = "", CatalogCompatible = false };
                        var prepared = new PreparedTransfer(row, reviewedAsset, path, digest, newPackage, requirements,
                            expectedVersion, repository, releaseAsset);
                        if (preparedUpdateBatch != null)
                        {
                            preparedUpdateBatch.Add(prepared);
                            if (queuedTransfers.Count == 0) transferDependencyReview = prepared;
                        }
                        else if (requirements == null && expectedVersion == null &&
                            !RequiresPackageReview(asset.MissingPublishedChecksum, TransferTestedLoader(row, asset)))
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
                        activeTransfer = null;
                        if (preparedUpdateBatch != null) CancelPreparedBatch();
                        transfers[row] = new TransferView(TransferPhase.Failed, 0, null, FriendlyError(error),
                            priorFailure || CountsAsOperationFailure(error), error);
                        if (fileTransfers.Remove(row))
                        {
                            fileMessages[row] = FriendlyError(error);
                            attempts.Remove(row);
                        }
                        if (transferKinds[row] == "Reinstall") reinstallMessages[row] = FriendlyError(error);
                        if (error.Message == DllPackage.WrongMod) attempts.Remove(row);
                        LoggerInstance.Warning($"{row.Name} transfer: {error.Message}");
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
            if (transferDependencyPlans.Remove(row, out var dependencies)) DiscardInstallPlan(dependencies);
            stagedArchives.Remove(row);
            transfers.Remove(row);
            attempts.Remove(row);
            fileMessages.Remove(row);
            RefreshInventory();
        }

        private void RestartGame()
        {
            if (restartRequested) return;
            restartRequested = true;
            restartStartFrame = Time.frameCount + 2;
        }

        private bool exitPlanPrepared;
        private void ApplyOnExit()
        {
            if (exitPlanPrepared) return;
            try { PrepareExitPlan(); }
            catch (Exception error) { LoggerInstance.Error("No package operations were scheduled: " + error.Message); }
        }

        private void PrepareExitPlan()
        {
            if (!restartRequested && staged.Count == 0 && removals.Count == 0 &&
                toggles.Count == 0 && newInstalls.Count == 0) return;
            if (Directory.Exists(DllPackage.Root))
                foreach (string path in Directory.EnumerateFiles(DllPackage.Root, "*.json"))
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _))
                        throw new IOException("An interrupted transaction must be resolved before scheduling more operations.");
            var operations = new List<object>();
            var activation = CollectActivationOperations(operations);
            CollectTransferDependencyOperations(operations, activation);
            var exitOrder = rows.FindAll(row => !staged.ContainsKey(row));
            exitOrder.AddRange(staged.Keys);
            foreach (var row in exitOrder)
            {
                if ((removals.Contains(row) || staged.ContainsKey(row)) && ManualPackage(row).Repository != null)
                    throw new IOException($"{row.Name}: the package must be managed manually.");
                if (removals.Contains(row))
                {
                    try
                    {
                        var moves = new List<object>();
                        foreach (var dependent in removalDependents[row])
                            if (IsEnabled(dependent)) moves.Add(DllPackage.CreateOperation(dependent, true, false, null, null));
                        var removal = DllPackage.RemoveOperation(row);
                        if (moves.Count == 0) operations.Add(removal);
                        else operations.Add(new { Kind = "UninstallGroup", Removal = removal, Moves = moves });
                    }
                    catch (Exception error) { throw new IOException(row.Name + ": " + error.Message, error); }
                    continue;
                }
                if (!staged.TryGetValue(row, out var item)) continue;
                bool current = IsEnabled(row);
                bool target = activation.TryGetValue(row, out bool planned) ? planned : current;
                try
                {
                    if (stagedArchives.TryGetValue(row, out var archive))
                    {
                        var options = ReleaseChecks.Options(row);
                        operations.Add(DllPackage.ReplaceArchiveOperation(row, DllPackage.OwnedArchive(row), archive,
                            item.Path, item.Hash, options.Repository, options.Asset, options.TagPrefix, options.Prereleases, target));
                    }
                    else operations.Add(DllPackage.CreateOperation(row, current, target, item.Path, item.Hash, target));
                }
                catch (Exception error) { throw new IOException($"{row.Name}: could not prepare file operation: {error.Message}", error); }
            }
            CollectInstallOperations(operations, activation);
            if (operations.Count == 0 && !restartRequested) return;
            string transaction = DllPackage.Schedule(operations, restartRequested);
            if (operations.Count != 0)
            {
                Notifications.Set("transaction:" + transaction, "Restart required", "Waiting for the transaction helper to verify the approved changes.",
                    NotificationLevel.Information);
                SaveNotifications();
            }
            LoggerInstance.Msg($"{operations.Count} package operations scheduled for after game exit.");
        }
    }
}



