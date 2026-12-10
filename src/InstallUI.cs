using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private enum AddPage { Closed, Menu, GitHub, Catalog, Removed, Review, Uninstall }
        private readonly record struct InstallDraft(string File, string Path, string Hash, DllPackage.PackageIdentity Identity, string Origin,
            string ReleaseAsset = null, string TagPrefix = null, bool Prereleases = false, DllPackage.ArchiveLayout Package = null, string AliasTag = null);
        private readonly record struct RemovedPackage(string File, string Path, string Hash, string Name, string Version, DateTime Archived, DllPackage.ArchiveLayout Package = null, string AliasTag = null);
        private static readonly Color RemoveColor = new Color32(228, 119, 119, 255);
        private AddPage addPage;
        private Vector2 addScroll;
        private Vector2 catalogScroll;
        private AddPage reviewReturn;
        private string addMessage = "";
        private string addRepository = "", catalogSearch = "";
        private bool addBusy;
        private int addRequest;
        private List<string> addAssets;
        private List<DllPackage.Asset> addReleases;
        private string selectedAsset, fetchedRepository;
        private List<ReleaseChecks.Entry> catalog;
        private List<RemovedPackage> removedPackages;
        private InstallDraft draftInstall;
        private readonly List<InstallDraft> newInstalls = new();
        private readonly HashSet<ModRow> removals = new();
        private ModRow confirmRemoval;
        private readonly Dictionary<ModRow, HashSet<ModRow>> removalDependents = new();
        private HashSet<ModRow> removalReview;

        private bool QueuedRemovalDisable(ModRow row)
        {
            foreach (var group in removalDependents.Values)
                if (group.Contains(row)) return true;
            return false;
        }

        private void CancelRemoval(ModRow row)
        {
            removals.Remove(row);
            removalDependents.Remove(row);
            RefreshInventory();
        }

        private Rect AddRect()
        {
            var panel = Logical(RevealedPanel());
            bool browsing = addPage == AddPage.Catalog;
            if (!browsing) return Logical(PanelRect);
            float width = panel.width;
            float height = Mathf.Min(browsing ? Mathf.Max(900, panel.height) : 560, Screen.height / Scale - 36);
            return new Rect(Mathf.Clamp(panel.xMax - width, 9, Screen.width / Scale - width - 9),
                Mathf.Clamp(panel.y, 9, Screen.height / Scale - height - 9), width, height);
        }

        private void ShowAdd(AddPage page)
        {
            if (addPage == AddPage.Uninstall && page != AddPage.Uninstall)
            {
                confirmRemoval = null;
                removalReview = null;
            }
            if (draftPlan != null) DiscardInstallPlan(draftPlan);
            else DiscardInstall(draftInstall);
            draftPlan = null;
            draftInstall = default;
            addPage = page;
            ++addRequest;
            addBusy = false;
            addMessage = "";
            addScroll = Vector2.zero;
            repositoryField = 0;
            history = null;
        }

        private void DropDraft(string path)
        {
            try { File.Delete(path); }
            catch (IOException error) { LoggerInstance.Warning(error.Message); }
            catch (UnauthorizedAccessException error) { LoggerInstance.Warning(error.Message); }
        }

        private bool AddLink(Rect area, string label, Color color, bool enabled = true) =>
            Control(area, label, color, enabled, alignment: TextAnchor.MiddleLeft);

        private bool Control(Rect area, string label, Color color, bool enabled = true,
            bool selected = false, bool primary = false, TextAnchor alignment = TextAnchor.MiddleCenter, int size = 18, Color? hoverColor = null, Texture2D icon = null, bool trash = false)
        {
            bool hovered = enabled && area.Contains(Event.current.mousePosition);
            bool positive = color.Equals(Green) || primary;
            bool negative = color.Equals(RemoveColor) || label == "Disconnect";
            Color fill = !enabled ? ChipColor : positive ?
                (hovered ? new Color32(39, 76, 58, 255) : new Color32(29, 50, 41, 255)) : negative ?
                (hovered ? new Color32(83, 45, 45, 255) : new Color32(53, 34, 34, 255)) :
                hovered ? Border : ChipColor;
            Rounded(area, fill, selected ? Border : null, 6);
            Color ink = !enabled ? Muted : negative ? RemoveColor : hovered ? hoverColor ?? color : color;
            if (icon || trash)
            {
                const float iconWidth = 18, gap = 8;
                float textWidth = LabelStyle(size, false, TextAnchor.MiddleLeft).CalcSize(new GUIContent(label)).x;
                float left = area.center.x - (iconWidth + gap + textWidth) / 2;
                if (trash) DrawTrash(left, area.center.y - 9);
                else Icon(icon, new Rect(left, area.center.y - 9, iconWidth, iconWidth), ink);
                Text(new Rect(left + iconWidth + gap, area.y, textWidth + 2, area.height), label, size, ink);
            }
            else Text(area, label, size, ink, alignment: alignment);
            return enabled && Click(area, label);
        }

        private static string AddTitle(AddPage page) => page switch
        {
            AddPage.GitHub => "Install from GitHub",
            AddPage.Catalog => "Browse Mods",
            AddPage.Removed => "Restore Uninstalled Mods",
            AddPage.Review => "Review Installation",
            AddPage.Uninstall => "Review Uninstallation",
            _ => "Add Mod"
        };

        private void DrawAdd()
        {
            var rect = AddRect();
            if (Event.current.type == EventType.MouseDown && !rect.Contains(Event.current.mousePosition))
            {
                ShowAdd(AddPage.Closed);
                Event.current.Use();
                return;
            }
            Rounded(rect, Surface, Border, 22);
            float x = rect.x + 24, y = rect.y + 68, w = rect.width - 48;
            Text(new Rect(x, rect.y + 5, w - 70, 54), (addPage == AddPage.Review && draftInstall.Origin == "Local backup" ? "Review Restoration" : AddTitle(addPage)), 27, Ink, true);
            if (CloseButton(rect)) { ShowAdd(AddPage.Closed); return; }
            if (addPage is not (AddPage.Menu or AddPage.Uninstall))
            {
                if (AddLink(new Rect(x, y, 90, 32), "Back", Muted)) { ShowAdd(addPage == AddPage.Review ? reviewReturn : AddPage.Menu); return; }
                y += 39;
            }

            switch (addPage)
            {
                case AddPage.Menu: DrawAddMenu(x, y, w); break;
                case AddPage.GitHub: DrawGitHub(x, y, w, rect.yMax - 60); break;
                case AddPage.Catalog: DrawCatalog(x, y, w, rect.yMax - 60); break;
                case AddPage.Removed: DrawRemoved(x, y, w, rect.yMax - 60); break;
                case AddPage.Review: DrawInstallReview(x, y, w); break;
                case AddPage.Uninstall: DrawUninstallReview(x, y, w, rect.yMax); break;
            }
            DrawMessage(new Rect(x, rect.yMax - 54, w, 42), addBusy ? "Preparing package..." : addMessage,
                addBusy ? Muted : Pending);
        }

        private void DrawAddMenu(float x, float y, float w)
        {
            if (Control(new Rect(x, y, w, 42), "Install from File", Ink, !addBusy, alignment: TextAnchor.MiddleLeft, hoverColor: Green))
                ReadFileForInstall();
            if (Control(new Rect(x, y + 48, w, 42), "Install from GitHub", Ink, !addBusy, alignment: TextAnchor.MiddleLeft, hoverColor: Green))
            {
                ShowAdd(AddPage.GitHub);
                addAssets = null;
                addReleases = null;
            }
            if (Control(new Rect(x, y + 96, w, 42), "Browse Mods", Ink, !addBusy, alignment: TextAnchor.MiddleLeft, hoverColor: Green))
            {
                catalogSearch = "";
                catalogScroll = Vector2.zero;
                ShowAdd(AddPage.Catalog);
                LoadCatalog();
            }
            if (Control(new Rect(x, y + 144, w, 42), "Restore Uninstalled Mods", Ink, !addBusy, alignment: TextAnchor.MiddleLeft, hoverColor: Green))
            {
                ShowAdd(AddPage.Removed);
                LoadRemoved();
            }
            var view = new Rect(x, y + 199, w, AddRect().yMax - y - 259);
            addScroll = BeginManagerScroll(view, addScroll, new Rect(0, 0, w - 16, newInstalls.Count * 38));
            try
            {
                for (int i = 0; i < newInstalls.Count; i++)
                {
                    var queued = newInstalls[i];
                    Text(new Rect(0, i * 38, w - 435, 36), queued.Identity.Name, 17, Ink);
                    PendingText(new Rect(w - 415, i * 38, 312, 36), queued.Origin == "Local backup" ? "Restore" : "Install");
                    if (CancelButton(new Rect(w - 95, i * 38, 72, 36)))
                    {
                        CancelInstall(queued);
                        break;
                    }
                }
            }
            finally { GUI.EndScrollView(); }
        }

        private void DrawGitHub(float x, float y, float w, float bottom)
        {
            addRepository = RepositoryField(1, new Rect(x, y, w - 130, 36), addRepository, 200);
            if (AddLink(new Rect(x + w - 117, y, 115, 36), "Find DLLs", Green, !addBusy))
                FindInstallAssets();
            y += 48;
            if (addAssets == null || fetchedRepository != ReleaseChecks.Repository(addRepository)) return;
            if (addAssets.Count == 0)
            {
                Text(new Rect(x, y, w, 37), "No stable releases with DLL assets were found.", 19, Muted);
                return;
            }
            int assetIndex = selectedAsset == null ? -1 : addAssets.IndexOf(selectedAsset);
            if (AddLink(new Rect(x, y, w, 36), "Release DLL: " + (selectedAsset ?? "Choose asset"), Green, !addBusy))
            {
                selectedAsset = addAssets[(assetIndex + 1) % addAssets.Count];
                FindInstallReleases();
            }
            y += 48;
            if (addReleases == null) return;
            var viewport = new Rect(x, y, w, Mathf.Max(1, bottom - y));
            addScroll = BeginManagerScroll(viewport, addScroll, new Rect(0, 0, w - 17, addReleases.Count * 43));
            try
            {
                for (int i = 0; i < addReleases.Count; i++)
                {
                    var asset = addReleases[i];
                    Text(new Rect(0, i * 43, w - 135, 42), "v" + asset.Version, 20, Ink);
                    if (AddLink(new Rect(w - 118, i * 43, 100, 42), "Review", Green, !addBusy))
                        PrepareInstall(selectedAsset, asset, fetchedRepository);
                }
            }
            finally { GUI.EndScrollView(); }
        }

        private void DrawCatalog(float x, float y, float w, float bottom)
        {
            Text(new Rect(x, y, 80, 35), "Search", 19, Muted);
            string search = RepositoryField(1, new Rect(x + 82, y, w - 82, 35), catalogSearch, 90);
            if (search != catalogSearch) { catalogSearch = search; catalogScroll = Vector2.zero; }
            y += 48;
            if (catalog == null) return;
            var results = catalog.FindAll(entry => entry.Name.Contains(catalogSearch, StringComparison.OrdinalIgnoreCase) ||
                (entry.Author ?? "").Contains(catalogSearch, StringComparison.OrdinalIgnoreCase));
            Text(new Rect(x, bottom - 32, w, 30), results.Count == catalog.Count && catalogSearch.Length == 0 ?
                $"{catalog.Count} mods" : $"{results.Count} of {catalog.Count} mods", 17, Muted);
            bottom -= 36;
            if (results.Count == 0) Text(new Rect(x, y, w, 39), "No matching catalog entries.", 19, Muted);
            var viewport = new Rect(x, y, w, Mathf.Max(1, bottom - y));
            var rowHeights = new float[results.Count];
            float listHeight = 0;
            var nameStyle = new GUIStyle(LabelStyle(21, true, TextAnchor.MiddleLeft)) { wordWrap = true };
            for (int i = 0; i < results.Count; i++)
            {
                float nameWidth = CatalogNameWidth(results[i], w);
                rowHeights[i] = Mathf.Max(33, nameStyle.CalcHeight(new GUIContent(results[i].Name), nameWidth)) + 78;
                listHeight += rowHeights[i];
            }
            catalogScroll = BeginManagerScroll(viewport, catalogScroll, new Rect(0, 0, w - 16, listHeight));
            try
            {
                float top = 0;
                for (int i = 0; i < results.Count && top < catalogScroll.y + viewport.height; i++)
                {
                    var entry = results[i];
                    float rowY = top;
                    top += rowHeights[i];
                    if (top <= catalogScroll.y) continue;
                    float labelHeight = rowHeights[i] - 78;
                    var local = rows.Find(row => MatchesCatalog(row, entry));
                    bool pending = local?.State == ModState.PendingRestart;
                    bool installed = local != null && !pending;
                    string status = CompatibilityFor(entry, ReleaseChecks.Parse(entry.Version));
                    string unavailable = CatalogUnavailableReason(entry);
                    string action = pending ? PendingLabel("Install") : installed ? "Installed" :
                        entry.Blocked ? "Not Working" : unavailable != null ? "Unavailable" : "Install";
                    Color actionColor = pending ? Pending : installed ? Green : entry.Blocked ? ErrorColor :
                        unavailable != null ? Muted : Green;
                    nameStyle.normal.textColor = Ink;
                    GUI.Label(new Rect(0, rowY, CatalogNameWidth(entry, w), labelHeight), entry.Name, nameStyle);
                    Text(new Rect(0, rowY + labelHeight, w - 20, 25), $"{entry.Author}  |  v{entry.Version}  |  {status}", 16, CompatibilityColor(status));
                    string tested = string.IsNullOrEmpty(entry.Game) ? "No recorded game version" : "Tested: TLD " + entry.Game + " / ML " + entry.Loader;
                    Text(new Rect(0, rowY + labelHeight + 25, w - 20, 25), tested, 16, Muted);
                    Text(new Rect(0, rowY + labelHeight + 50, w - 20, 25), "Dependencies: " +
                        (entry.Dependencies.Length == 0 ? "None listed" : string.Join(", ", entry.Dependencies)), 16, Muted);
                    float actionWidth = LabelStyle(18, false, TextAnchor.MiddleCenter).CalcSize(new GUIContent(action)).x + 26;
                    var actionArea = new Rect(w - 22 - actionWidth, rowY, actionWidth, 33);
                    if (action == "Install")
                    {
                        if (Control(actionArea, action, actionColor, !addBusy,
                            alignment: TextAnchor.MiddleCenter, hoverColor: Green)) PrepareCatalogInstall(entry);
                    }
                    else
                    {
                        Text(actionArea, action, 18, actionColor, alignment: TextAnchor.MiddleCenter);
                        if (unavailable != null && actionArea.Contains(Event.current.mousePosition)) hoverExplanation = unavailable;
                    }
                    Rule(0, top - 2, w - 18);
                }
            }
            finally { GUI.EndScrollView(); }
        }

        private float CatalogNameWidth(ReleaseChecks.Entry entry, float width)
        {
            var local = rows.Find(row => MatchesCatalog(row, entry));
            string action = local?.State == ModState.PendingRestart ? PendingLabel("Install") :
                local != null ? "Installed" : entry.Blocked ? "Not Working" :
                CatalogUnavailableReason(entry) != null ? "Unavailable" : "Install";
            return Mathf.Max(80, width - 60 -
                LabelStyle(18, false, TextAnchor.MiddleCenter).CalcSize(new GUIContent(action)).x);
        }

        private bool CancelButton(Rect area, bool enabled = true) =>
            Control(area, "Cancel", RemoveColor, enabled, size: 18, hoverColor: RemoveColor);

        private void DrawRemoved(float x, float y, float w, float bottom)
        {
            if (removedPackages == null) return;
            var available = removedPackages.FindAll(item => !rows.Exists(row => SameName(row.File, item.File) || SameName(row.Name, item.Name)));
            if (available.Count == 0) Text(new Rect(x, y, w, 38), "No uninstalled mods with local backups.", 19, Muted);
            var viewport = new Rect(x, y, w, Mathf.Max(1, bottom - y));
            addScroll = BeginManagerScroll(viewport, addScroll, new Rect(0, 0, w - 16, available.Count * 65));
            try
            {
                for (int i = 0; i < available.Count; i++)
                {
                    var item = available[i];
                    Text(new Rect(0, i * 65, w - 155, 32), item.Name, 21, Ink);
                    Text(new Rect(0, i * 65 + 29, w - 155, 27), $"v{item.Version}  |  Local backup", 17, Muted);
                    Rule(0, i * 65 + 63, w - 20);
                    if (Control(new Rect(w - 130, i * 65, 110, 36), "Restore", Green, !addBusy))
                    {
                        if (item.Package != null) PrepareArchiveRestore(item);
                        else PrepareInstall(item.File, new DllPackage.Asset(item.Version, item.Hash, null, new FileInfo(item.Path).Length, item.Path), "Local backup");
                    }
                }
            }
            finally { GUI.EndScrollView(); }
        }

        private void DrawInstallReview(float x, float y, float w)
        {
            var item = draftInstall;
            Text(new Rect(x, y, w, 40), $"{item.Identity.Name}  v{item.Identity.Version}", 24, Ink, true);
            Text(new Rect(x, y + 43, w, 32), "Publisher: " + item.Identity.Author, 18, Muted);
            Text(new Rect(x, y + 77, w, 32), "Source: " + item.Origin, 18, Muted);
            Text(new Rect(x, y + 111, w, 32), "Target: Mods/" + (item.Package == null ? item.File : item.Package.Folder + "/" + item.Package.Main + $" ({item.Package.Files.Count} files)"), 18, Muted);
            Text(new Rect(x, y + 145, w, 32), "Required mods: " +
                (item.Identity.RequiredMods.Length == 0 ? "None declared" : string.Join(", ", item.Identity.RequiredMods)), 18, Muted);
            if (draftPlan == null)
                Text(new Rect(x, y + 179, w, 36), "Verified metadata. Gameplay compatibility can vary.", 18, Muted);
            else
            {
                var lines = new List<string> { "Review the plan. Game compatibility may be unconfirmed." };
                foreach (var dependency in draftPlan.Items)
                    lines.Add("Install: " + dependency.Identity.Name + " v" + dependency.Identity.Version);
                foreach (var dependency in draftPlan.Enable) lines.Add("Enable: " + dependency.Name);
                foreach (var dependency in draftPlan.AlreadyInstalled) lines.Add("Already Installed: " + dependency);
                var viewport = new Rect(x, y + 179, w, Mathf.Max(35, AddRect().yMax - y - 289));
                addScroll = BeginManagerScroll(viewport, addScroll, new Rect(0, 0, w - 16, lines.Count * 25));
                try
                {
                    for (int i = 0; i < lines.Count; i++)
                        Text(new Rect(0, i * 25, w - 20, 25), lines[i], 17, Muted);
                }
                finally { GUI.EndScrollView(); }
            }
            if (Control(new Rect(x, AddRect().yMax - 103, w, 42), item.Origin == "Local backup" ? "Confirm Restore" : "Confirm Installation", Green)) QueueInstall();
        }

        private void DrawRemove(ModRow row, Rect popup)
        {
            if ((!CanManage(row) && DllPackage.OwnedArchive(row) == null) || IsManager(row)) return;
            float x = popup.x + 26, w = popup.width - 52, y = popup.yMax - 53;
            Rule(x, y, w);
            if (removals.Contains(row))
            {
                Text(new Rect(x, y + 5, w - 115, 36), PendingLabel("Uninstall"), 18, Pending);
                if (CancelButton(new Rect(popup.xMax - 109, y + 5, 85, 36))) CancelRemoval(row);
                return;
            }
            float center = popup.center.x;

            if (Control(new Rect(center - 106, y + 5, 212, 36), "Uninstall Mod", RemoveColor, !Busy(row) && !staged.ContainsKey(row), trash: true))
            {
                try
                {
                    dependencyGraph ??= DllPackage.ReadDependencies(rows);
                    var affected = dependencyGraph.Closure(row, false);
                    affected.Remove(row);
                    
                    foreach (var item in affected)
                        if ((IsEnabled(item) && !CanMoveActivation(item)) || Busy(item) || staged.ContainsKey(item) ||
                            IsPendingPreview(item) || QueuedDependencyEnable(item) || QueuedRemovalDisable(item) || removals.Contains(item))
                            throw new IOException("Cancel the conflicting operation before uninstalling. Affected mod: " + item.Name);
                    removalReview = affected;
                    confirmRemoval = row;
                    ShowAdd(AddPage.Uninstall);
                }
                catch (Exception error) { connectionMessage = FriendlyError(error); }
            }
        }

        private void DrawUninstallReview(float x, float y, float width, float bottom)
        {
            var row = confirmRemoval;
            if (row == null) return;
            Text(new Rect(x, y, width, 36), $"{row.Name}  v{row.Version}", 23, Ink, true);
            var package = DllPackage.OwnedArchive(row);
            Text(new Rect(x, y + 39, width, 32), "Uninstall: " +
                (package == null ? row.File : package.Folder + " (" + package.Files.Count + " files)"), 18, RemoveColor);
            Text(new Rect(x, y + 73, width, 32), "A verified backup, settings and repository link are retained.", 17, Muted);
            Text(new Rect(x, y + 110, width, 31), "Dependent mods", 18, Ink, true);
            var dependents = new List<ModRow>(removalReview);
            dependents.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            var viewport = new Rect(x, y + 143, width, Mathf.Max(32, bottom - y - 252));
            addScroll = BeginManagerScroll(viewport, addScroll, new Rect(0, 0, width - 18, Math.Max(32, dependents.Count * 35)));
            try
            {
                if (dependents.Count == 0) Text(new Rect(0, 0, width - 25, 35), "None", 17, Muted);
                for (int i = 0; i < dependents.Count; i++)
                {
                    var item = dependents[i];
                    Text(new Rect(0, i * 35, width - 177, 35), item.Name, 17, Ink);
                    Text(new Rect(width - 172, i * 35, 148, 35), IsEnabled(item) ? "Will be disabled" : "Already disabled", 17,
                        IsEnabled(item) ? Pending : RemoveColor, alignment: TextAnchor.MiddleRight);
                }
            }
            finally { GUI.EndScrollView(); }
            if (CancelButton(new Rect(x, bottom - 100, 105, 38))) { ShowAdd(AddPage.Closed); return; }
            if (Control(new Rect(x + width - 220, bottom - 100, 220, 38), "Confirm Uninstallation",
                RemoveColor, hoverColor: RemoveColor))
            {
                removalDependents[row] = new HashSet<ModRow>(dependents.FindAll(IsEnabled));
                removals.Add(row);
                RefreshInventory();
                ShowAdd(AddPage.Closed);
            }
        }

        private static void DrawTrash(float x, float y)
        {
            Rounded(new Rect(x + 1, y + 3, 16, 1.5f), RemoveColor, radius: 0);
            Rounded(new Rect(x + 6, y, 6, 1.5f), RemoveColor, radius: 0);
            Rounded(new Rect(x + 3, y + 6, 12, 12), Surface, RemoveColor, 2);
            Rounded(new Rect(x + 7, y + 8, 1, 7), RemoveColor, radius: 0);
            Rounded(new Rect(x + 10, y + 8, 1, 7), RemoveColor, radius: 0);
        }

        private static bool SameName(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
