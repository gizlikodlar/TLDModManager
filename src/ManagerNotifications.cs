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
        private Task<(List<DllPackage.DependencyNotice> Issues, double Milliseconds)> dependencyScan;
        private List<ModRow> dependencyInventory;
        private List<ReleaseChecks.Entry> dependencyCatalog;
        private bool dependencyScanRequested;
        private Task<Dictionary<string, string>> journalScan;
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
            string mod = null, string action = null, HashSet<string> targets = null)
        {
            if (detail == null && notificationStore == null) return;
            Notifications.Set(key, title, detail, level, mod, action, targets);
        }

        private void ReconcileDependencyNotices(List<DllPackage.DependencyNotice> issues)
        {
            var groups = new Dictionary<string, List<DllPackage.DependencyNotice>>(StringComparer.Ordinal);
            foreach (var issue in issues)
            {
                string key = "dependency:" + issue.Key;
                if (!groups.TryGetValue(key, out var group)) groups[key] = group = new();
                group.Add(issue);
            }
            foreach (var item in new List<ManagerNotification>(Notifications.Items))
                if (item.Key.StartsWith("dependency:", StringComparison.Ordinal) && !groups.ContainsKey(item.Key))
                    Notifications.Set(item.Key, null, null, default);
            foreach (var item in groups)
            {
                var group = item.Value;
                var first = group[0];
                var lines = group.ConvertAll(issue => issue.Consumer + (issue.Version == null ? "" :
                    " (assembly reference: " + issue.Version + (issue.InstalledVersion == null ? "" :
                    ", installed: " + issue.InstalledVersion) + ")"));
                lines.Sort(StringComparer.OrdinalIgnoreCase);
                PublishNotification(item.Key, first.Name + " - " + first.State, "Required by " + string.Join(", ", lines),
                    NotificationLevel.Warning, first.Consumer, "manage");
            }
        }

        private void UpdateNotifications()
        {
            if (Time.unscaledTime < nextNotificationTick) return;
            nextNotificationTick = Time.unscaledTime + 1;
            if (dependencyScan != null && dependencyScan.IsCompleted)
            {
                if (dependencyScan.IsCompletedSuccessfully)
                {
                    var result = dependencyScan.Result;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    ReconcileDependencyNotices(result.Issues);
                    LoggerInstance.Msg($"Local dependency check: {result.Issues.Count} issues, scan {result.Milliseconds:F1} ms, notification update {clock.Elapsed.TotalMilliseconds:F1} ms.");
                }
                else if (dependencyScan.IsFaulted)
                    LoggerInstance.Warning("Dependency scan failed: " + dependencyScan.Exception.GetBaseException().Message);
                dependencyScan = null;
            }
            var cached = compatibilityEntries;
            if (!ReferenceEquals(cached, dependencyCatalog))
            {
                dependencyCatalog = cached;
                dependencyScanRequested = true;
            }
            if (dependencyScanRequested && dependencyInventory != null && dependencyScan == null)
            {
                dependencyScanRequested = false;
                var inventory = dependencyInventory;
                var token = shutdown.Token;
                dependencyScan = Task.Run(() =>
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var issues = DllPackage.InspectActiveDependencies(inventory, cached, token);
                    return (issues, clock.Elapsed.TotalMilliseconds);
                }, token);
            }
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
                else if (removals.Contains(row)) changes.Add(row.Name + " - Uninstall");
                else if (staged.ContainsKey(row))
                    changes.Add(row.Name + " - " + (transferKinds.TryGetValue(row, out var kind) ? kind : "Update"));
                else
                    changes.Add(row.Name + (QueuedRemovalDisable(row) || !PlannedEnabled(row) && !QueuedDependencyEnable(row)
                        ? " - Disable" : " - Enable"));
            }
            if (changes.Count == 0) Notifications.Remove("pending");
            else PublishNotification("pending", "Restart required",
                $"{changes.Count} pending {(changes.Count == 1 ? "change requires" : "changes require")} a game restart. " +
                string.Join("; ", changes), NotificationLevel.Information, action: "pending");
            PublishNotification("recovery", "Recovery required", unresolvedRecoveryPlan == null || !File.Exists(unresolvedRecoveryPlan)
                ? null : "Review the interrupted transaction before applying new changes.",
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

        private void UpdateTransactionNotices()
        {
            const string prefix = "transaction:";
            if (journalScan != null)
            {
                if (!journalScan.IsCompleted) return;
                if (journalScan.IsCompletedSuccessfully)
                    foreach (var result in journalScan.Result)
                    {
                        Notifications.Remove(result.Key);
                        string title = result.Value == "success" ? "Mod changes applied" : "Transaction requires review";
                        string detail = result.Value == "success" ? "The helper verified the queued changes." : "The helper reported an incomplete transaction.";
                        PublishNotification("outcome:" + result.Key, title, detail, result.Value == "success"
                            ? NotificationLevel.Success : NotificationLevel.Error, action: result.Value == "success" ? "updates" : "recovery");
                        if (result.Value == "success") Notifications.Set("outcome:" + result.Key, null, null, default);
                    }
                journalScan = null;
            }
            if (Time.unscaledTime < nextJournalScan) return;
            nextJournalScan = Time.unscaledTime + 10;
            var pending = Notifications.Items.FindAll(item => !item.Resolved && item.Key.StartsWith(prefix, StringComparison.Ordinal));
            if (pending.Count == 0) return;
            string root = DllPackage.Root;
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
                        foreach (string line in File.ReadLines(journal))
                        {
                            using var record = System.Text.Json.JsonDocument.Parse(line);
                            if (!record.RootElement.TryGetProperty("Phase", out var phase)) continue;
                            if (phase.GetString() == "FilesVerified") results[item.Key] = "success";
                        }
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
                }
                return results;
            });
        }

        private void SaveNotifications()
        {
            try { notificationStore?.Save(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { LoggerInstance.Warning("Could not save notifications: " + error.Message); }
        }

        private void DrawNotificationBell(Rect area, bool enabled)
        {
            if (enabled && HeaderIcon(area, bellIcon, "Notifications")) OpenGlobalPage(GlobalPage.Notifications);
            else if (!enabled) DrawHeaderMark(area, bellIcon);
            int unread = Notifications.Items.FindAll(item => !item.Read).Count;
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
            var entries = Notifications.Items;
            if (entries.Count == 0)
                Text(new Rect(x, popup.y + 70, width, 40), "No notifications.", 19, Muted);
            var view = new Rect(x, popup.y + 68, width, popup.height - 142);
            const float pitch = 130;
            float contentWidth = view.width - 24;
            notificationScroll = GUI.BeginScrollView(view, notificationScroll,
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
                        (item.Resolved ? "  |  Resolved" : "  |  Active"), 15, Muted);
                    var text = item.Detail.Length > 255 ? item.Detail.Substring(0, 254) + "..." : item.Detail;
                    Note(new Rect(0, y + 53, contentWidth, 44), text, Ink);
                    if (!item.Read && Control(new Rect(0, y + 98, 130, 28), "Mark as read", Muted, size: 15))
                        Notifications.MarkRead(item);
                    string action = item.Action switch
                    {
                        "manage" => "Manage Mod", "updates" => "View Updates", "restart" => "Restart Game",
                        "pending" => "View Pending Changes",
                        "recovery" => "View Recovery", "settings" => "API Quota", "details" => "View Details", _ => null
                    };
                    if (!item.Resolved && action != null && Control(new Rect(contentWidth - 164, y + 98, 164, 28),
                        action, Green, size: 15)) OpenNotification(item);
                    if (item.Resolved && Control(new Rect(contentWidth - 110, y + 98, 110, 28), "Dismiss", Muted, size: 15))
                    {
                        Notifications.Dismiss(item);
                        break;
                    }
                    Rule(0, y + 129, contentWidth);
                }
            }
            finally { GUI.EndScrollView(); }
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
            CloseGlobalPage();
            if (item.Action == "manage")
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
            else if (item.Action == "recovery" && unresolvedRecoveryPlan != null) recoveryPlan = unresolvedRecoveryPlan;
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
