using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private enum AddPage { Closed, Menu, GitHub, Catalog, Removed, Review }
        private readonly record struct InstallDraft(string File, string Path, string Hash, DllPackage.PackageIdentity Identity, string Origin);
        private readonly record struct RemovedPackage(string File, string Path, string Hash, string Name, string Version, DateTime Archived);
        private static readonly Color RemoveColor = new Color32(228, 119, 119, 255);
        private AddPage addPage;
        private Vector2 addScroll;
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

        private Rect AddRect()
        {
            var panel = Logical(RevealedPanel());
            float width = Mathf.Min(760, Screen.width / Scale - 36);
            float height = Mathf.Min(560, Screen.height / Scale - 36);
            return new Rect(Mathf.Clamp(panel.xMax - width, 9, Screen.width / Scale - width - 9),
                Mathf.Clamp(panel.yMax - height, 9, Screen.height / Scale - height - 9), width, height);
        }

        private void ShowAdd(AddPage page)
        {
            if (draftInstall.Path != null) DropDraft(draftInstall.Path);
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

        private bool AddLink(Rect area, string label, Color color, bool enabled = true)
        {
            bool hover = enabled && area.Contains(Event.current.mousePosition);
            if (hover) Rounded(area, ChipColor, radius: 5);
            Text(area, label, 20, enabled ? (hover ? Color.Lerp(color, Ink, .45f) : color) : Muted);
            return enabled && Click(area, label);
        }

        private static string AddTitle(AddPage page) => page switch
        {
            AddPage.GitHub => "Install from GitHub",
            AddPage.Catalog => "Browse Mods",
            AddPage.Removed => "Restore Uninstalled Mods",
            AddPage.Review => "Review Installation",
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
            Text(new Rect(x, rect.y + 5, w - 70, 54), AddTitle(addPage), 27, Ink, true);
            var close = new Rect(rect.xMax - 56, rect.y + 10, 36, 40);
            if (AddLink(close, "\u00d7", Muted)) { ShowAdd(AddPage.Closed); return; }
            if (addPage != AddPage.Menu)
            {
                if (AddLink(new Rect(x, y, 90, 32), "Back", Muted)) { ShowAdd(AddPage.Menu); return; }
                y += 39;
            }

            switch (addPage)
            {
                case AddPage.Menu: DrawAddMenu(x, y, w); break;
                case AddPage.GitHub: DrawGitHub(x, y, w, rect.yMax - 60); break;
                case AddPage.Catalog: DrawCatalog(x, y, w, rect.yMax - 60); break;
                case AddPage.Removed: DrawRemoved(x, y, w, rect.yMax - 60); break;
                case AddPage.Review: DrawInstallReview(x, y, w); break;
            }
            DrawMessage(new Rect(x, rect.yMax - 54, w, 42), addBusy ? "Preparing package..." : addMessage,
                addBusy ? Muted : Pending);
        }

        private void DrawAddMenu(float x, float y, float w)
        {
            if (AddLink(new Rect(x, y, w, 42), "Install from File", Green, !addBusy))
                ReadFileForInstall();
            if (AddLink(new Rect(x, y + 48, w, 42), "Install from GitHub", Ink, !addBusy))
            {
                ShowAdd(AddPage.GitHub);
                addAssets = null;
                addReleases = null;
            }
            if (AddLink(new Rect(x, y + 96, w, 42), "Browse Mods", Ink, !addBusy))
            {
                ShowAdd(AddPage.Catalog);
                LoadCatalog();
            }
            if (AddLink(new Rect(x, y + 144, w, 42), "Restore Uninstalled Mods", Ink, !addBusy))
            {
                ShowAdd(AddPage.Removed);
                LoadRemoved();
            }
            var view = new Rect(x, y + 199, w, AddRect().yMax - y - 259);
            addScroll = GUI.BeginScrollView(view, addScroll, new Rect(0, 0, w - 16, newInstalls.Count * 38));
            try
            {
                for (int i = 0; i < newInstalls.Count; i++)
                {
                    var queued = newInstalls[i];
                    Text(new Rect(0, i * 38, w - 105, 36), queued.Identity.Name + " - Pending Restart", 17, Pending);
                    if (AddLink(new Rect(w - 95, i * 38, 72, 36), "Cancel", Muted))
                    {
                        newInstalls.RemoveAt(i);
                        DropDraft(queued.Path);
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
            addScroll = GUI.BeginScrollView(viewport, addScroll, new Rect(0, 0, w - 17, addReleases.Count * 43));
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
            if (search != catalogSearch) { catalogSearch = search; addScroll = Vector2.zero; }
            y += 48;
            if (catalog == null) return;
            var results = catalog.FindAll(entry => entry.Name.Contains(catalogSearch, StringComparison.OrdinalIgnoreCase) ||
                (entry.Author ?? "").Contains(catalogSearch, StringComparison.OrdinalIgnoreCase));
            if (results.Count == 0) Text(new Rect(x, y, w, 39), "No matching catalog entries.", 19, Muted);
            var viewport = new Rect(x, y, w, Mathf.Max(1, bottom - y));
            addScroll = GUI.BeginScrollView(viewport, addScroll, new Rect(0, 0, w - 16, results.Count * 111));
            try
            {
                int first = Math.Max(0, (int)(addScroll.y / 111));
                for (int i = first; i < results.Count && i * 111 < addScroll.y + viewport.height; i++)
                {
                    var entry = results[i];
                    float rowY = i * 111;
                    bool installed = rows.Exists(row => SameName(row.Name, entry.Name) || SameName(row.File, entry.File));
                    bool missing = Array.Exists(entry.Dependencies, dep => !rows.Exists(row =>
                        IsEnabled(row) && (SameName(row.Name, dep) || SameName(row.File, dep + ".dll"))));
                    bool compatible = entry.Eligible &&
                        ReleaseChecks.Parse(entry.Game) == ReleaseChecks.Parse(ReleaseChecks.GameVersion) &&
                        ReleaseChecks.Parse(entry.Loader) == ReleaseChecks.Parse(ReleaseChecks.LoaderVersion);
                    string status = installed ? "Installed" : !entry.SingleDll ? "Requires manual installation" :
                        entry.Blocked ? "Unavailable" : missing ? "Required dependency missing" :
                        compatible ? "Tested on this game and loader" : "Compatibility unconfirmed";
                    Text(new Rect(0, rowY, w - 135, 33), entry.Name, 21, Ink, true);
                    Text(new Rect(0, rowY + 32, w - 20, 28), $"{entry.Author}  |  v{entry.Version}  |  {status}", 16, Muted);
                    string tested = string.IsNullOrEmpty(entry.Game) ? "No recorded game version" : "Tested: TLD " + entry.Game + " / ML " + entry.Loader;
                    Text(new Rect(0, rowY + 59, w - 20, 26), tested, 16, Muted);
                    Text(new Rect(0, rowY + 82, w - 20, 26), "Dependencies: " +
                        (entry.Dependencies.Length == 0 ? "None listed" : string.Join(", ", entry.Dependencies)), 16, Muted);
                    if (AddLink(new Rect(w - 115, rowY, 93, 35), "Review", Green, !addBusy && !installed &&
                        entry.SingleDll && !entry.Blocked && !missing && ReleaseChecks.Parse(entry.Version) != null))
                        PrepareCatalogInstall(entry);
                    Rule(0, rowY + 109, w - 18);
                }
            }
            finally { GUI.EndScrollView(); }
        }

        private void DrawRemoved(float x, float y, float w, float bottom)
        {
            if (removedPackages == null) return;
            var available = removedPackages.FindAll(item => !rows.Exists(row => SameName(row.File, item.File) || SameName(row.Name, item.Name)));
            if (available.Count == 0) Text(new Rect(x, y, w, 38), "No uninstalled mods with local backups.", 19, Muted);
            var viewport = new Rect(x, y, w, Mathf.Max(1, bottom - y));
            addScroll = GUI.BeginScrollView(viewport, addScroll, new Rect(0, 0, w - 16, available.Count * 65));
            try
            {
                for (int i = 0; i < available.Count; i++)
                {
                    var item = available[i];
                    Text(new Rect(0, i * 65, w - 155, 32), item.Name, 21, Ink);
                    Text(new Rect(0, i * 65 + 29, w - 155, 27), $"v{item.Version}  |  Local backup", 17, Muted);
                    if (AddLink(new Rect(w - 130, i * 65, 110, 36), "Restore", Green, !addBusy))
                        PrepareInstall(item.File, new DllPackage.Asset(item.Version, item.Hash, null, new FileInfo(item.Path).Length, item.Path), "Local backup");
                }
            }
            finally { GUI.EndScrollView(); }
        }

        private void DrawInstallReview(float x, float y, float w)
        {
            var item = draftInstall;
            Text(new Rect(x, y, w, 40), item.Identity.Name + "  v" + item.Identity.Version, 24, Ink, true);
            Text(new Rect(x, y + 43, w, 32), "Publisher: " + item.Identity.Author, 18, Muted);
            Text(new Rect(x, y + 77, w, 32), "Source: " + item.Origin, 18, Muted);
            Text(new Rect(x, y + 111, w, 32), "Target: Mods/" + item.File, 18, Muted);
            Text(new Rect(x, y + 145, w, 32), "Required mods: " +
                (item.Identity.RequiredMods.Length == 0 ? "None declared" : string.Join(", ", item.Identity.RequiredMods)), 18, Muted);
            Text(new Rect(x, y + 179, w, 36), "Verified metadata. Gameplay compatibility can vary.", 18, Muted);
            if (AddLink(new Rect(x, y + 233, w, 46), "Queue Installation", Green))
            {
                newInstalls.Add(item);
                draftInstall = default;
                ShowAdd(AddPage.Menu);
            }
        }

        private void DrawRemove(ModRow row, Rect popup)
        {
            if (!CanManage(row) || IsManager(row)) return;
            float x = popup.x + 26, w = popup.width - 52, y = popup.yMax - 53;
            Rule(x, y, w);
            if (removals.Contains(row))
            {
                Text(new Rect(x, y + 5, w - 115, 36), "Uninstall pending restart", 18, Pending);
                if (AddLink(new Rect(popup.xMax - 109, y + 5, 85, 36), "Cancel", Muted)) removals.Remove(row);
                return;
            }
            if (confirmRemoval == row)
            {
                Text(new Rect(x, y - 39, w, 37), "Keep backup, settings and repository link?", 18, Muted);
                if (AddLink(new Rect(x, y + 5, 230, 36), "Confirm Uninstall", RemoveColor))
                {
                    if (CanQueueDisable(row) && !Busy(row) && !staged.ContainsKey(row)) removals.Add(row);
                    else connectionMessage = "Pending work or an enabled dependency blocks removal.";
                    confirmRemoval = null;
                }
                if (AddLink(new Rect(popup.xMax - 109, y + 5, 85, 36), "Cancel", Muted)) confirmRemoval = null;
                return;
            }
            DrawTrash(x, y + 14);
            if (AddLink(new Rect(x + 27, y + 5, 215, 36), "Uninstall Mod", RemoveColor, !Busy(row) && !staged.ContainsKey(row)))
                confirmRemoval = row;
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
