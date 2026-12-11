using System;
using UnityEngine;
using Il2Cpp;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private bool leftMainMenu;
        private bool sourceRefreshRequested;
        private float nextRemoteRefresh;

        private void UpdateAutomaticRefresh()
        {
            if (checkStarted && !visible && !reportedMenuFailure)
            {
                try { if (!GameManager.IsMainMenuActive()) leftMainMenu = true; }
                catch (Exception error)
                {
                    reportedMenuFailure = true;
                    LoggerInstance.Warning("Main-menu refresh hook unavailable: " + error.Message);
                }
            }
            if (!visible) return;
            if (!checkStarted)
            {
                StartReleaseCheck("startup");
                return;
            }
            if (leftMainMenu)
            {
                leftMainMenu = false;
                RefreshInventory();
                returnRefreshRequested = true;
                sourceRefreshRequested = true;
                if (releaseCheck != null || Time.realtimeSinceStartup < nextRemoteRefresh)
                    LoggerInstance.Msg("Return-to-menu refresh queued until the current check and refresh cooldown finish.");
            }
            if (sourceRefreshRequested && releaseCheck == null && Time.realtimeSinceStartup >= nextRemoteRefresh)
                StartReleaseCheck(returnRefreshRequested ? "return to main menu" : "source change");
        }

        private bool returnRefreshRequested;

        private void RequestSourceRefresh()
        {
            RefreshInventory();
            sourceRefreshRequested = true;
            nextRemoteRefresh = Mathf.Min(nextRemoteRefresh, Time.realtimeSinceStartup + 3);
        }

        private void RefreshInventory()
        {
            try
            {
                var fresh = Inventory.Read();
                for (int i = 0; i < fresh.Count; i++)
                {
                    var item = fresh[i];
                    var previous = rows.Find(existing => string.Equals(existing.Path, item.Path, StringComparison.OrdinalIgnoreCase) &&
                        existing.Name == item.Name && existing.Version == item.Version && existing.State == item.State);
                    if (previous != null) fresh[i] = previous;
                }
                foreach (var item in newInstalls)
                    fresh.Add(new ModRow(item.Identity.Name, item.Identity.Version, item.File, ModState.PendingRestart, null));
                fresh.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
                if (history != null && !fresh.Contains(history))
                {
                    string path = history.Path;
                    history = fresh.Find(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
                    if (history != null) LoadHistory(history);
                }
                rows = fresh;
                dependencyGraph = null;
                inventoryError = null;
            }
            catch (Exception error)
            {
                inventoryError = "Could not read the installed mod list.";
                LoggerInstance.Warning(error.Message);
            }
        }

        private static string PendingLabel(string action) => action + " Pending (Restart Required)";

        private void PendingText(Rect area, string action) =>
            Text(area, PendingLabel(action), 18, Pending, alignment: TextAnchor.MiddleRight);

        private bool CloseButton(Rect popup) =>
            Control(new Rect(popup.xMax - 76, popup.y + 10, 56, 52), "\u00d7", Muted, size: 32, hoverColor: Green);
    }
}
