using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private bool leftMainMenu;
        private (string Reason, DateTimeOffset EnteredAt, AutomaticCheckInterval Interval)? pendingMenuEntry;
        private Task<UpdateCheckHistory> historyLoad;
        private Task<List<ModRow>> inventoryRefresh;
        private string pendingCheckReason;
        private HashSet<ModRow> inventoryRows = new();

        private void UpdateAutomaticRefresh()
        {
            if (!visible) return;
            if (!menuSeen)
            {
                menuSeen = true;
                ReleaseChecks.GameVersion = Application.version;
                ReleaseChecks.LoaderVersion = typeof(MelonLoader.MelonMod).Assembly.GetName().Version.ToString();
                RequestInventoryRefresh();
                ConsiderMenuEntry("startup", DateTimeOffset.UtcNow);
            }
            if (leftMainMenu)
            {
                leftMainMenu = false;
                RequestInventoryRefresh();
                ConsiderMenuEntry("return to main menu", DateTimeOffset.UtcNow);
            }
            CompleteInventoryRefresh();
            if (inventoryRefresh != null || releaseCheck != null) return;
            if (pendingCheckReason != null)
            {
                var reason = pendingCheckReason;
                pendingCheckReason = null;
                pendingMenuEntry = null;
                BeginReleaseCheck(reason);
            }
            else if (TakeAutomaticMenuCheck() is string reason) BeginReleaseCheck(reason);
        }

        private void ConsiderMenuEntry(string reason, DateTimeOffset enteredAt)
        {
            if (!automaticUpdateChecks || releaseCheck != null) return;
            pendingMenuEntry = (reason, enteredAt, automaticInterval);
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
            pendingMenuEntry = null;
        }

        private void RequestInventoryRefresh()
        {
            if (inventoryRefresh != null) return;
            try
            {
                var loaded = Inventory.CaptureLoaded();
                var token = shutdown.Token;
                inventoryRefresh = Task.Run(() => Inventory.ReadFiles(loaded, token), token);
            }
            catch (Exception error) { InventoryFailed(error); }
        }

        private void CompleteInventoryRefresh()
        {
            if (inventoryRefresh == null || !inventoryRefresh.IsCompleted) return;
            var task = inventoryRefresh;
            inventoryRefresh = null;
            if (task.IsCompletedSuccessfully) AdoptInventory(task.Result);
            else if (task.IsFaulted) InventoryFailed(task.Exception.GetBaseException());
        }

        private void RefreshInventory()
        {
            if (visible) AdoptInventory(rows.FindAll(row => row.State != ModState.PendingRestart));
            RequestInventoryRefresh();
        }

        private void AdoptInventory(List<ModRow> fresh)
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
                if (!byPath.TryGetValue(item.Path ?? "", out var candidates)) continue;
                var previous = candidates.Find(row => row.Name == item.Name && row.Version == item.Version &&
                    row.State == item.State);
                if (previous != null)
                {
                    if (!Equals(previous.FileStamp, item.FileStamp))
                    {
                        releases.Remove(previous);
                        sources.Remove(previous);
                        sourceErrors.Remove(previous);
                        checkedWithoutSource.Remove(previous);
                        previous.FileStamp = item.FileStamp;
                    }
                    fresh[i] = previous;
                }
            }
            foreach (var item in newInstalls)
                fresh.Add(new ModRow(item.Identity.Name, item.Identity.Version, item.File, ModState.PendingRestart, null));
            fresh.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            inventoryRows = new HashSet<ModRow>(fresh);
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
            dependencyGraph = null;
            inventoryError = null;
        }

        private void InventoryFailed(Exception error)
        {
            inventoryError = "Could not read the installed mod list.";
            LoggerInstance.Warning(error.Message);
        }

        private static string PendingLabel(string action) => action + " Pending (Restart Required)";

        private void PendingText(Rect area, string action) =>
            Text(area, PendingLabel(action), 18, Pending, alignment: TextAnchor.MiddleRight);

        private bool CloseButton(Rect popup) =>
            HeaderIcon(new Rect(popup.xMax - 65, popup.y + 13, 42, 42), addMenuClose, "Close");
    }
}
