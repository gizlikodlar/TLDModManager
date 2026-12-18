using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private bool leftMainMenu;
        private bool gameplayModeEntered;
        private bool menuEntryPreparing;
        private bool menuPackageVerificationQueued;
        private const double MenuEntryLauncherTimeoutSeconds = 30;
        private double menuEntryLauncherDeadline;
        private (string Reason, DateTimeOffset EnteredAt, AutomaticCheckInterval Interval)? pendingMenuEntry;
        private Task<UpdateCheckHistory> historyLoad;
        private Task<List<ModRow>> inventoryRefresh;
        private long inventoryActivityId;
        private bool inventoryRefreshFull;
        private DllPackage.PackageVerificationSummary inventoryVerification;
        private IReadOnlySet<string> inventoryPendingPaths;
        private LoadingState inventoryLoading;
        private string pendingCheckReason;
        private HashSet<ModRow> inventoryRows = new();
        private readonly HashSet<ModRow> changedReleaseRows = new();

        public override void OnSceneWasUnloaded(int buildIndex, string sceneName) => HandleMenuTransition(sceneLoad: true);

        public override void OnSceneWasInitialized(int buildIndex, string sceneName)
        {
            if (!menuSeen || gameplayModeEntered || Il2Cpp.GameManager.IsMainMenuActive() ||
                !Il2Cpp.GameManager.GetPlayerObject()) return;
            gameplayModeEntered = true;
            LoggerInstance.Msg(MelonLoader.Logging.ColorARGB.LightBlue, "Gameplay mode entered. Manager idle.");
        }

        private void UpdateAutomaticRefresh()
        {
            if (!menuSeen)
            {
                menuSeen = true;
                ReleaseChecks.GameVersion = Application.version;
                ReleaseChecks.LoaderVersion = typeof(MelonLoader.MelonMod).Assembly.GetName().Version.ToString();
                StartMenuEntryRefresh("startup");
            }
            if (leftMainMenu)
            {
                leftMainMenu = false;
                if (gameplayModeEntered)
                {
                    gameplayModeEntered = false;
                    LoggerInstance.Msg(MelonLoader.Logging.ColorARGB.LightBlue, "Main menu restored. Manager active.");
                }
                StartMenuEntryRefresh("return to main menu");
            }
            CompleteInventoryRefresh();
            if (menuPackageVerificationQueued && inventoryRefresh == null)
            {
                menuPackageVerificationQueued = false;
                RequestInventoryRefresh();
            }
            if (inventoryRefresh != null || releaseCheck != null) return;
            if (pendingCheckReason != null)
            {
                var reason = pendingCheckReason;
                pendingCheckReason = null;
                pendingMenuEntry = null;
                BeginReleaseCheck(reason);
            }
            else if (TakeAutomaticMenuCheck() is string reason) BeginReleaseCheck(reason);
            else if (pendingMenuEntry == null && changedReleaseRows.Count != 0)
            {
                var targets = rows.FindAll(changedReleaseRows.Contains);
                changedReleaseRows.Clear();
                if (targets.Count != 0) BeginReleaseCheck("inventory changes", targets);
            }
        }

        private void StartMenuEntryRefresh(string reason)
        {
            if (reason == "startup") Notifications.SuppressToast(PackageVerificationNotification);
            menuEntryPreparing = true;
            menuEntryLauncherDeadline = Time.realtimeSinceStartupAsDouble + MenuEntryLauncherTimeoutSeconds;
            menuPackageVerificationQueued = inventoryRefresh != null;
            if (!menuPackageVerificationQueued) RequestInventoryRefresh();
            if (!automaticUpdateChecks) return;
            pendingMenuEntry = (reason, DateTimeOffset.UtcNow, automaticInterval);
            historyLoad ??= Task.Run(() => UpdateCheckHistory.Session, shutdown.Token);
        }

        private string TakeAutomaticMenuCheck()
        {
            if (pendingMenuEntry is not { } entry || !historyLoad.IsCompleted) return null;
            pendingMenuEntry = null;
            if (historyLoad.IsFaulted) LoggerInstance.Warning(historyLoad.Exception.GetBaseException().Message);
            return historyLoad.IsCompletedSuccessfully && historyLoad.Result.IsDue(entry.Interval, entry.EnteredAt)
                ? entry.Reason : null;
        }

        private void LeaveMainMenu()
        {
            if (menuSeen) leftMainMenu = true;
            menuEntryPreparing = false;
            pendingMenuEntry = null;
        }

        private void RequestInventoryRefresh(bool fullVerification = false)
        {
            if (inventoryRefresh != null) return;
            inventoryActivityId = StartLauncherActivity(VerificationActivity);
            try
            {
                var loaded = Inventory.CaptureLoaded();
                var token = shutdown.Token;
                var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows)
                    if (row.Path != null && IsRowPendingRestart(row)) pending.Add(row.Path);
                inventoryLoading = LoadingState.Begin();
                inventoryRefreshFull = fullVerification;
                inventoryPendingPaths = pending;
                inventoryRefresh = Task.Run(() =>
                {
                    var fresh = Inventory.ReadFiles(loaded, token);
                    try { DllPackage.MigratePackageStore(fresh, token); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    {
                        operationEvents.Enqueue(() => LoggerInstance.Warning("Package migration will retry: " + error.Message));
                    }
                    inventoryVerification = DllPackage.VerifyInstalledPackages(DllPackage.PackageDirectories.Current,
                        fresh, pending, fullVerification, token);
                    return fresh;
                }, token);
            }
            catch (Exception error) { InventoryFailed(error); }
        }

        private void CompleteInventoryRefresh()
        {
            if (inventoryRefresh == null || !inventoryRefresh.IsCompleted) return;
            var task = inventoryRefresh;
            inventoryRefresh = null;
            if (task.IsCompletedSuccessfully)
            {
                dependencyInventory = new List<ModRow>(task.Result);
                dependencyVerification = inventoryVerification;
                dependencyPendingPaths = inventoryPendingPaths;
                manualPackageVerificationRequested |= inventoryRefreshFull;
                dependencyScanRequested = true;
                AdoptInventory(task.Result, queueReleaseChecks: !inventoryRefreshFull);
                bool succeeded = !inventoryVerification.Deferred && inventoryVerification.Damaged == 0 && inventoryVerification.Unverified == 0;
                FinishLauncherActivity(inventoryActivityId, succeeded);
                if (!succeeded) ReportLauncherMessage(inventoryVerification.Message, MessageKind.Warning);
            }
            else if (task.IsFaulted) InventoryFailed(task.Exception.GetBaseException());
            else FinishLauncherActivity(inventoryActivityId, false);
        }

        private void RefreshInventory()
        {
            if (visible) AdoptInventory(rows.FindAll(row => row.State != ModState.PendingRestart));
            else InvalidateExitPlan();
            RequestInventoryRefresh();
        }

        private void AdoptInventory(List<ModRow> fresh, bool queueReleaseChecks = true)
        {
            var byPath = new Dictionary<string, List<ModRow>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                string path = row.Path ?? "";
                if (!byPath.TryGetValue(path, out var matches)) byPath[path] = matches = new();
                matches.Add(row);
            }
            for (int i = 0; i < fresh.Count; i++)
            {
                var item = fresh[i];
                if (!byPath.TryGetValue(item.Path ?? "", out var candidates))
                {
                    if (queueReleaseChecks && item.PackageIntegrity?.CanRepair != true) changedReleaseRows.Add(item);
                    continue;
                }
                var previous = candidates.Find(row => row.Name == item.Name && row.Version == item.Version &&
                    row.State == item.State && row.ManagedFlatPackage == item.ManagedFlatPackage &&
                    row.ContentOnly == item.ContentOnly && row.ComponentActivationMismatch == item.ComponentActivationMismatch &&
                    row.HasUnverifiedGeneratedComponents == item.HasUnverifiedGeneratedComponents);
                if (previous != null)
                {
                    if (!Equals(previous.FileStamp, item.FileStamp))
                    {
                        releases.Remove(previous);
                        sources.Remove(previous);
                        sourceErrors.Remove(previous);
                        checkedWithoutSource.Remove(previous);
                        previous.FileStamp = item.FileStamp;
                        if (queueReleaseChecks && item.PackageIntegrity?.CanRepair != true) changedReleaseRows.Add(previous);
                    }
                    previous.Dependencies = item.Dependencies;
                    previous.RepositoryIdentity = item.RepositoryIdentity;
                    previous.ManagedPlugin = item.ManagedPlugin;
                    previous.PackageIntegrity = item.PackageIntegrity;
                    fresh[i] = previous;
                }
                else if (queueReleaseChecks && item.PackageIntegrity?.CanRepair != true) changedReleaseRows.Add(item);
            }
            foreach (var item in newInstalls)
                if (item.ReplacedDependency == null)
                    fresh.Add(new ModRow(item.Identity.Name, item.Identity.Version, item.File, ModState.PendingRestart, null));
            fresh.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            inventoryRows = new HashSet<ModRow>(fresh);
            changedReleaseRows.IntersectWith(inventoryRows);
            foreach (var previous in rows)
                if (!inventoryRows.Contains(previous))
                {
                    releases.Remove(previous);
                    sources.Remove(previous);
                    sourceErrors.Remove(previous);
                    checkedWithoutSource.Remove(previous);
                }
            if (history != null && !inventoryRows.Contains(history))
            {
                string path = history.Path;
                history = fresh.Find(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
                if (history != null) LoadHistory(history);
            }
            rows = fresh;
            InvalidateExitPlan();
            InvalidateDependencyDetails();
            inventoryError = null;
        }

        private void InventoryFailed(Exception error)
        {
            // A failed refresh cannot certify the previous inventory as current.
            dependencyInventory = null;
            dependencyScanRequested = true;
            inventoryError = FileAccessIssue(error, "installed mod files", "read");
            FinishLauncherActivity(inventoryActivityId, false);
            ReportLauncherMessage(inventoryError, MessageKind.Error);
            LoggerInstance.Warning(error.Message);
        }

        private static string PendingLabel(string action) => action + " Pending (Restart Required)";

        private void PendingText(Rect area, string action) =>
            Text(area, PendingLabel(action), 18, Pending, alignment: TextAnchor.MiddleRight);

        private bool CloseButton(Rect popup) =>
            HeaderIcon(new Rect(popup.xMax - 65, popup.y + 13, 42, 42), addMenuClose, "Close");
    }
}
