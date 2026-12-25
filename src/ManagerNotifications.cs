using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private NotificationStore notificationStore;
        private Texture2D bellIcon;
        private Vector2 notificationScroll;
        private Task<(List<DllPackage.DependencyNotice> Issues, PackageVerificationReport Verification,
            double Milliseconds)> dependencyScan;
        private List<ModRow> scannedDependencyInventory;
        private List<ModRow> dependencyInventory;
        private DllPackage.PackageVerificationSummary dependencyVerification;
        private IReadOnlySet<string> dependencyPendingPaths;
        private List<ReleaseChecks.Entry> dependencyCatalog;
        private bool dependencyScanRequested;
        private long dependencyActivityId, journalActivityId;
        private Task<Dictionary<string, string>> journalScan;
        private bool restartMenuReported;
        private float nextJournalScan;
        private float nextNotificationTick, nextNotificationSave;

        private NotificationStore Notifications => notificationStore ??=
            new NotificationStore(Path.Combine(DllPackage.Root, "Notifications.json"));

        private Color NotificationColor(NotificationLevel level) => level switch
        {
            NotificationLevel.Error => ErrorColor,
            NotificationLevel.Warning => Pending,
            NotificationLevel.Success => SuccessColor,
            _ => UpdateBlue
        };

        private void PublishNotification(string key, string title, string detail, NotificationLevel level,
            string mod = null, string action = null, HashSet<string> targets = null, ManualDependencyNotice? dependency = null)
        {
            if (detail == null && notificationStore == null) return;
            Notifications.Set(key, title, detail, level, mod, action, targets, dependency);
        }

        internal static void ReconcileDependencyNotices(NotificationStore notifications, List<DllPackage.DependencyNotice> issues)
        {
            var groups = new Dictionary<string, List<DllPackage.DependencyNotice>>(StringComparer.Ordinal);
            foreach (var issue in issues)
            {
                if (issue.State == DllPackage.MissingDependency) continue;
                string key = "dependency:" + issue.Key;
                if (!groups.TryGetValue(key, out var group)) groups[key] = group = new();
                group.Add(issue);
            }
            foreach (var item in new List<ManagerNotification>(notifications.Items))
                if (item.Key.StartsWith("dependency:", StringComparison.Ordinal) && !groups.ContainsKey(item.Key))
                {
                    if (item.Key.EndsWith("|" + DllPackage.MissingDependency, StringComparison.Ordinal)) notifications.Remove(item.Key);
                    else
                    {
                        notifications.Set(item.Key, null, null, default);
                        notifications.SuppressToast(item.Key);
                    }
                }
            foreach (var item in groups)
            {
                var group = item.Value;
                var first = group[0];
                var lines = group.ConvertAll(issue => issue.Consumer + (issue.Version == null ? "" :
                    " (assembly reference: " + issue.Version + (issue.InstalledVersion == null ? "" :
                    ", installed: " + issue.InstalledVersion) + ")"));
                lines.Sort(StringComparer.OrdinalIgnoreCase);
                notifications.Set(item.Key, first.Name + " - " + first.State, "Required by " + string.Join(", ", lines),
                    NotificationLevel.Warning, first.Consumer, "manage");
            }
        }

        private void UpdateDependencyScan()
        {
            // Refresh publishes inventory and catalog in separate stages. Wait for both
            // before starting a scan or accepting a previously completed result.
            if (inventoryRefresh != null || menuPackageVerificationQueued || pendingCheckReason != null ||
                pendingMenuEntry != null || releaseCheck != null || changedReleaseRows.Count != 0 ||
                loadingSources.Count != 0 || connections != 0 || CatalogRequests.ContainsKey(UnifiedCatalogUrl))
                return;

            var cached = DependencyEntries;
            if (!ReferenceEquals(cached, dependencyCatalog))
            {
                if (!ReleaseChecks.SameDependencyCatalog(dependencyCatalog, cached))
                    dependencyScanRequested = true;
                dependencyCatalog = cached;
            }

            if (dependencyScan != null && dependencyScan.IsCompleted)
            {
                bool current = !dependencyScanRequested &&
                    ReferenceEquals(scannedDependencyInventory, dependencyInventory);
                FinishLauncherActivity(dependencyActivityId, current && dependencyScan.IsCompletedSuccessfully);
                if (dependencyScan.IsCompletedSuccessfully && current)
                {
                    var result = dependencyScan.Result;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    ReconcileDependencyNotices(Notifications, result.Issues);
                    if (!result.Verification.Summary.Deferred)
                        Notifications.ReconcileRemovedOperationFailures(scannedDependencyInventory);
                    ApplyPackageVerificationReport(result.Verification);
                    LoggerInstance.Msg($"Local dependency check: {result.Issues.Count} issues, scan {result.Milliseconds:F1} ms, notification update {clock.Elapsed.TotalMilliseconds:F1} ms.");
                }
                else if (dependencyScan.IsFaulted)
                {
                    var message = "Dependency scan failed: " + dependencyScan.Exception.GetBaseException().Message;
                    LoggerInstance.Warning(message);
                    if (current) ReportLauncherMessage(message, MessageKind.Warning);
                    if (current)
                        ApplyPackageVerificationReport(PackageVerificationReport.Create(dependencyVerification,
                            dependencyInventory, dependencyPendingPaths, null));
                }
                dependencyScan = null;
            }
            if (dependencyScanRequested && dependencyInventory != null && dependencyScan == null)
            {
                dependencyScanRequested = false;
                var inventory = scannedDependencyInventory = dependencyInventory;
                var verification = dependencyVerification;
                var pending = dependencyPendingPaths;
                var token = shutdown.Token;
                dependencyActivityId = StartLauncherActivity(DependencyActivity);
                dependencyScan = Task.Run(() =>
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var issues = DllPackage.InspectActiveDependencies(inventory, cached, token);
                    return (issues, PackageVerificationReport.Create(verification, inventory, pending, issues),
                        clock.Elapsed.TotalMilliseconds);
                }, token);
            }
        }

        private void UpdateNotifications()
        {
            if (Time.unscaledTime < nextNotificationTick) return;
            nextNotificationTick = Time.unscaledTime + 1;
            UpdateDependencyScan();
            UpdateTransactionNotices();
            var updates = new List<string>();
            var updateTargets = new HashSet<string>(StringComparer.Ordinal);
            string managerVersion = null;
            foreach (var row in rows)
            {
                if (IsRowPendingRestart(row) || Latest(row) is not string version) continue;
                if (IsManager(row)) managerVersion = version;
                else
                {
                    updates.Add(row.Name + " v" + version);
                    updateTargets.Add(row.Path + "|" + version);
                }
            }
            if (hasVerifiedUpdateSnapshot || updates.Count > 0 || managerVersion != null)
            {
                updates.Sort(StringComparer.OrdinalIgnoreCase);
                PublishNotification("updates", "Mod updates available", updates.Count > 0 ?
                    $"{updates.Count} {(updates.Count == 1 ? "mod has an update" : "mods have updates")}. " + string.Join(", ", updates) : null,
                    NotificationLevel.Information, action: "updates", targets: updateTargets);
                PublishNotification("manager-update", "Mod Manager update available", managerVersion == null ? null : "Version " + managerVersion,
                    NotificationLevel.Information, "TLD Mod Manager", "manage");
            }
            var changes = new List<string>();
            foreach (var row in rows)
            {
                if (!IsRowPendingRestart(row)) continue;
                if (row.State == ModState.PendingRestart)
                    changes.Add(row.Name + " - Install / Restore");
                else if (IsRemovalQueued(row)) changes.Add(row.Name + " - Uninstall");
                else if (staged.ContainsKey(row))
                    changes.Add(row.Name + " - " + (transferKinds.TryGetValue(row, out var kind) ? kind : "Update"));
                else
                    changes.Add(row.Name + (QueuedRemovalDisable(row) || !PlannedEnabled(row) && !QueuedDependencyEnable(row)
                        ? " - Disable" : " - Enable"));
            }
            if (changes.Count == 0 || exitPlanHandled) Notifications.Remove("pending");
            else PublishNotification("pending", "Restart required",
                $"{changes.Count} pending {(changes.Count == 1 ? "change requires" : "changes require")} a game restart. " +
                string.Join("; ", changes), NotificationLevel.Information, action: "pending");
            if (recoveryChecked && recoveryInspection == null)
                PublishNotification("recovery", RecoveryTitle, !HasPendingRecovery || recoveryReport?.Status == "Completed"
                ? null : recoveryReport?.Status == "PreflightFailed"
                    ? "Validation stopped before any mod files were applied. Review the retained transaction."
                    : "Review the transaction before applying new changes.",
                NotificationLevel.Error, action: "recovery");
            var quota = DllPackage.QuotaSnapshot();
            PublishNotification("quota", "GitHub API rate limit reached", quota.WaitUntil is DateTimeOffset reset
                ? "GitHub requests resume after " + reset.ToLocalTime().ToString("g") + "." : null,
                NotificationLevel.Warning, action: "settings");
            if (Time.unscaledTime >= nextNotificationSave)
            {
                nextNotificationSave = Time.unscaledTime + 5;
                SaveNotifications();
            }
        }

        private void ReportRestartMenuReady()
        {
            if (restartMenuReported) return;
            restartMenuReported = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var game = System.Diagnostics.Process.GetCurrentProcess();
                    await WriteMenuReady(DllPackage.Root, FormattableString.Invariant($"{game.Id}|{game.StartTime.ToUniversalTime().Ticks}"));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
                    System.ComponentModel.Win32Exception)
                { operationEvents.Enqueue(() => LoggerInstance.Warning("Restart menu acknowledgement: " + error.Message)); }
            });
        }

        internal static async Task WriteMenuReady(string root, string session)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(root);
                    string draft = Path.Combine(root, Guid.NewGuid().ToString("N") + ".ready.tmp");
                    try
                    {
                        File.WriteAllText(draft, session);
                        File.Move(draft, Path.Combine(root, "MainMenuReady.txt"), overwrite: true);
                    }
                    finally { File.Delete(draft); }
                    return;
                }
                catch (Exception error) when (attempt < 3 && error is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(250 << attempt).ConfigureAwait(false);
                }
            }
        }

        internal static string TransactionOutcome(IEnumerable<string> phases, bool restart)
        {
            bool applied = false, launched = false;
            foreach (string phase in phases)
                switch (phase)
                {
                    case "FilesVerified": applied = true; break;
                    case "RecoveryVerified:Complete":
                    case "MixedRecoveryVerified:Complete": return "success";
                    case "RecoveryVerified:Rollback":
                    case "MixedRecoveryVerified:Rollback": return "rollback";
                    case "Cancelled": return "cancelled";
                    case "RestartDelegated": restart = true; break;
                    case "GameProcessObserved": launched = true; break;
                    case "MainMenuReady" when launched: return applied ? "restart-ready" : "restart-ready-deferred";
                    case "RestartUnconfirmed": return applied ? "restart-unconfirmed-applied" : "restart-unconfirmed";
                    case "RestartFailed": return applied ? "restart-failed-applied" : "restart-failed";
                }
            if (!applied) return null;
            if (!restart) return "success";
            return launched ? "restart-started" : "restart-file-verified";
        }

        private void UpdateTransactionNotices()
        {
            const string prefix = "transaction:";
            if (journalScan != null)
            {
                if (!journalScan.IsCompleted) return;
                FinishLauncherActivity(journalActivityId, journalScan.IsCompletedSuccessfully);
                if (journalScan.IsCompletedSuccessfully)
                    foreach (var result in journalScan.Result)
                    {
                        var (title, detail, level) = result.Value switch
                        {
                            "cancelled" => ("Transaction cancelled", "The plan was archived before any mod files were applied.", NotificationLevel.Information),
                            "rollback" => ("Transaction rolled back", "The helper verified the restored file state.", NotificationLevel.Success),
                            "restart-started" => ("Game process started", "Steam started the game. Waiting for the Manager to reach the main menu.", NotificationLevel.Information),
                            "restart-file-verified" => ("Files verified", "The helper verified the queued changes. Waiting for Steam to start the game.", NotificationLevel.Information),
                            "restart-ready" => ("Game restart complete", "The helper verified the files, Steam started the game, and the Manager reached the main menu.", NotificationLevel.Success),
                            "restart-ready-deferred" => ("Game restarted with changes pending", "The Manager reached the main menu. Review the retained transaction before trying to apply the changes again.", NotificationLevel.Warning),
                            "restart-failed-applied" => ("Game restart failed", "The files were verified. Steam could not start the game or the game exited before the main menu.", NotificationLevel.Warning),
                            "restart-failed" => ("Game restart failed", "Review the retained transaction before trying again.", NotificationLevel.Warning),
                            "restart-unconfirmed-applied" => ("Restart not confirmed", "Files verified. The helper could not confirm the new game session. Check Steam before starting the game again.", NotificationLevel.Warning),
                            "restart-unconfirmed" => ("Restart not confirmed", "The new session could not be confirmed. Check Steam and review any retained transaction.", NotificationLevel.Warning),
                            _ => ("Mod changes applied", "The helper verified the queued changes.", NotificationLevel.Success)
                        };
                        Notifications.UpdateTransaction(result.Key, title, detail, level,
                            result.Value is not ("restart-started" or "restart-file-verified"));
                    }
                journalScan = null;
            }
            if (Time.unscaledTime < nextJournalScan) return;
            nextJournalScan = Time.unscaledTime + 10;
            var pending = Notifications.Items.FindAll(item => !item.Resolved && item.Key.StartsWith(prefix, StringComparison.Ordinal));
            if (pending.Count == 0) return;
            string root = DllPackage.Root;
            journalActivityId = StartLauncherActivity(RecoveryActivity);
            journalScan = Task.Run(() =>
            {
                var results = new Dictionary<string, string>();
                foreach (var item in pending)
                {
                    string id = item.Key.Substring(prefix.Length);
                    if (!Guid.TryParseExact(id, "N", out _)) continue;
                    string journal = Path.Combine(root, id + ".journal");
                    try
                    {
                        if (!File.Exists(journal)) continue;
                        var phases = new List<string>();
                        DateTimeOffset last = default;
                        foreach (string line in File.ReadLines(journal))
                        {
                            using var record = System.Text.Json.JsonDocument.Parse(line);
                            if (record.RootElement.TryGetProperty("Phase", out var phase)) phases.Add(phase.GetString());
                            if (record.RootElement.TryGetProperty("Time", out var time) && time.TryGetDateTimeOffset(out var timestamp))
                                last = timestamp;
                        }
                        string outcome = TransactionOutcome(phases, item.Title is "Restart requested" or "Files verified" or "Game process started");
                        if ((outcome is "restart-started" or "restart-file-verified") && last != default &&
                            DateTimeOffset.UtcNow - last > TimeSpan.FromMinutes(4))
                            outcome = "restart-unconfirmed-applied";
                        if (outcome != null) results[item.Key] = outcome;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    {
                        // The helper may still be writing the last line. Keep the notice active and retry the journal.
                    }
                }
                return results;
            });
        }

        private bool SaveNotifications()
        {
            try { notificationStore?.Save(); return true; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LoggerInstance.Warning("Could not save notifications: " + error.Message);
                return false;
            }
        }

        private void DrawNotificationBell(Rect area, bool enabled)
        {
            if (enabled && HeaderIcon(area, bellIcon, "Notifications")) OpenGlobalPage(GlobalPage.Notifications);
            else if (!enabled) DrawHeaderMark(area, bellIcon);
            int unread = 0;
            foreach (var notification in Notifications.VisibleItems)
                if (!notification.Read) unread++;
            if (unread == 0) return;
            var badge = new Rect(area.xMax - 19, area.y - 5, 28, 21);
            Rounded(badge, Palette.AccentFill, Border, 6);
            Text(badge, unread > 99 ? "99+" : unread.ToString(), 13, Green, true, TextAnchor.MiddleCenter);
        }

        private void DrawNotifications()
        {
            Rect popup = DialogBounds(660);
            if (Event.current.type == EventType.MouseDown && !popup.Contains(Event.current.mousePosition))
            {
                Event.current.Use();
                CloseGlobalPage();
                return;
            }
            DrawModalSurface(popup, "Notifications", 16);
            if (CloseButton(popup)) { CloseGlobalPage(); return; }
            float x = popup.x + 26, width = popup.width - 52;
            Text(new Rect(x, popup.y + 10, width - 60, 42), "Notifications", 24, Ink, true);
            Rule(x, popup.y + 58, width);
            var entries = Notifications.VisibleItems;
            if (entries.Count == 0)
                Text(new Rect(x, popup.y + 70, width, 40), "No notifications.", 19, Muted);
            var view = new Rect(x, popup.y + 68, width, popup.height - 142);
            const float pitch = 130;
            float contentWidth = view.width - 24;
            notificationScroll = BeginSmoothScrollView(ScrollSurface.Notifications, view, notificationScroll,
                new Rect(0, 0, contentWidth, entries.Count * pitch));
            try
            {
                int start = Math.Max(0, (int)(notificationScroll.y / pitch));
                for (int index = start; index < entries.Count && index * pitch < notificationScroll.y + view.height; index++)
                {
                    var item = entries[index];
                    float y = index * pitch;
                    var color = NotificationColor(item.Level);
                    Text(new Rect(0, y, contentWidth - 8, 30), (!item.Read ? "*  " : "") + item.Title, 20, color, true);
                    Text(new Rect(0, y + 28, contentWidth, 23),
                        item.Level + "  |  " + item.Time.ToLocalTime().ToString("g") +
                        (item.Resolved ? NotificationStore.IsAttemptHistoryKey(item.Key) ? "  |  History" : "  |  Resolved" : "  |  Active"), 15, Muted);
                    var text = item.Detail.Length > 255 ? item.Detail.Substring(0, 254) + "..." : item.Detail;
                    Note(new Rect(0, y + 53, contentWidth, 44), text, Ink);
                    if (!item.Read && Control(new Rect(0, y + 98, 130, 28), "Mark as read", Muted, size: 15))
                        Notifications.MarkRead(item);
                    string action = item.Action switch
                    {
                        "manage" => "Manage Mod", "updates" => "View Updates", "restart" => "Restart Game",
                        "pending" => "View Pending Changes",
                        "recovery" => "View Recovery", "settings" => "API Quota", "details" => "View Details",
                        "package-verification" => "View Verification",
                        "dependency-releases" => "Dependency Releases", _ => null
                    };
                    bool canDismiss = NotificationStore.CanDismiss(item);
                    float actionRight = canDismiss ? contentWidth - 118 : contentWidth;
                    if (NotificationStore.CanOpenAction(item) && action != null && Control(new Rect(actionRight - 164, y + 98, 164, 28),
                        action, Green, size: 15)) OpenNotification(item);
                    if (canDismiss && Control(new Rect(contentWidth - 110, y + 98, 110, 28), "Dismiss", Muted, size: 15))
                    {
                        Notifications.Dismiss(item);
                        break;
                    }
                    Rule(0, y + 129, contentWidth);
                }
            }
            finally { EndSmoothScrollView(); }
            float bottom = popup.yMax - 53;
            if (Control(new Rect(x, bottom, 150, 36), "Mark All as Read", Ink, entries.Exists(item => !item.Read), size: 16))
                Notifications.MarkAllRead();
            if (Control(new Rect(x + 160, bottom, 145, 36), "Clear Resolved", Ink, entries.Exists(item => item.Resolved), size: 16))
                Notifications.ClearResolved();
            var clearAll = new Rect(x + 315, bottom, 105, 36);
            if (clearAll.Contains(Event.current.mousePosition))
                hoverExplanation = "Clears notification history and marks active notices as read.";
            if (Control(clearAll, "Clear All", Ink, entries.Exists(item => item.Resolved || !item.Read), size: 16))
                Notifications.ClearAll();
        }

        private void OpenNotification(ManagerNotification item)
        {
            Notifications.MarkRead(item);
            if (item.Action == "dependency-releases")
            {
                var repo = ReleaseChecks.Repository("https://github.com/" + item.Dependency?.Repository);
                if (repo != null) OpenDocumentation("https://github.com/" + repo + "/releases");
                return;
            }
            CloseGlobalPage();
            if (item.Action == "package-verification")
            {
                if (packageVerificationReport != null) OpenPackageVerification();
            }
            else if (item.Action == "manage")
            {
                var row = rows.Find(candidate => candidate.Name == item.Mod);
                if (row != null) { history = row; LoadHistory(row); }
            }
            else if (item.Action == "updates" || item.Action == "pending")
            {
                installedStatus = item.Action == "pending" ? InstalledStatusFilter.Pending : InstalledStatusFilter.Updates;
                installedSearch = "";
                installedFilterChanged = true;
                scroll.y = 0;
            }
            else if (item.Action == "restart") RestartGame();
            else if (item.Action == "recovery") TryOpenPendingRecovery();
            else if (item.Action == "details")
            {
                var row = rows.Find(candidate => candidate.Name == item.Mod);
                if (row != null && transfers.TryGetValue(row, out var transfer) && transfer.Phase == TransferPhase.Failed)
                    failedDetails = row;
                else if (row != null) { history = row; LoadHistory(row); }
            }
            else if (item.Action == "settings")
            {
                OpenGlobalPage(GlobalPage.Settings);
                settingsSection = SettingsSection.GitHubQuota;
            }
        }

        private Rect NotificationToastRect
        {
            get
            {
                var launcher = Logical(LauncherRect);
                return new Rect(launcher.x, launcher.y - 58, launcher.width, 43);
            }
        }

        private void DismissNotificationToast()
        {
            if (notificationStore?.PendingToastCount is not > 0) return;
            notificationStore.DismissToasts();
            SaveNotifications();
        }

        private void DrawNotificationToast()
        {
            if (open || ModalOpen) return;
            int toastCount = Notifications.PendingToastCount;
            if (toastCount == 0) return;
            if (!Control(NotificationToastRect, toastCount == 1 ? "New notification" : toastCount + " new notifications",
                Green, primary: true, icon: bellIcon)) return;
            DismissNotificationToast();
            SetOpen(true);
            OpenGlobalPage(GlobalPage.Notifications);
        }
    }
}
