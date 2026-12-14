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
            string ReleaseAsset = null, string TagPrefix = null, bool Prereleases = false, DllPackage.ArchiveLayout Package = null, string AliasTag = null,
            bool MissingPublishedChecksum = false, string TestedLoader = null)
        {
            internal string SelectedFile { get; init; } = null;
            internal string CachedVersion { get; init; } = null;
            internal string CatalogGameStatus { get; init; } = null;
            internal string CatalogPreviewTag { get; init; } = null;
            internal bool RemoteArchive { get; init; } = false;
            internal ReleaseChecks.Entry? TargetEvidence { get; init; } = null;
            internal string ReviewedExpectedVersion { get; init; } = null;
        }
        private readonly record struct RemovedPackage(string File, string Path, string Hash, string Name, string Version, DateTime Archived, DllPackage.ArchiveLayout Package = null, string AliasTag = null);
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
        private bool HasBrowseCatalog => catalog != null &&
            (selectedSource != CommunitySource || catalog.Count > 0 && catalog[0].CatalogError == null);
        private List<RemovedPackage> removedPackages;
        private List<RemovedPackage> deleteBackupReview;
        private bool deleteAllBackups;
        private Vector2 deleteBackupScroll;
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
            if (addPage == AddPage.Menu) return AddMenuRect();
            var panel = Logical(PanelRect);
            float height = addPage == AddPage.Catalog ? panel.height - 52 : panel.height - 96;
            float desired = Mathf.Max(panel.height * .78f, height);
            if (addPage == AddPage.Removed) desired = Mathf.Min(desired, Screen.height / Scale * .90f);
            return DialogBounds(desired);
        }

        private void ShowAdd(AddPage page)
        {
            deleteBackupReview = null;
            CloseCatalogChoices();
            browseMenu = -1;
            if (addPage == AddPage.Uninstall && page != AddPage.Uninstall)
            {
                confirmRemoval = null;
                removalReview = null;
            }
            if (draftPlan != null) DiscardInstallPlan(draftPlan);
            else DiscardInstall(draftInstall);
            draftPlan = null;
            draftInstall = default;
            if (page == AddPage.Closed) catalogSearch = "";
            addPage = page;
            ++addRequest;
            addBusy = false;
            addMessage = "";
            addScroll = Vector2.zero;
            repositoryField = 0;
            if (page != AddPage.Uninstall && page != AddPage.Closed) history = null;
        }

        private void DropDraft(string path)
        {
            try { File.Delete(path); }
            catch (IOException error) { LoggerInstance.Warning(error.Message); }
            catch (UnauthorizedAccessException error) { LoggerInstance.Warning(error.Message); }
        }

        private bool AddLink(Rect area, string label, Color color, bool enabled = true) =>
            Control(area, label, color, enabled, primary: true, alignment: TextAnchor.MiddleLeft);

        private bool Control(Rect area, string label, Color color, bool enabled = true,
            bool selected = false, bool primary = false, TextAnchor alignment = TextAnchor.MiddleCenter, int size = 18,
            Color? hoverColor = null, Texture2D icon = null, bool trash = false, bool destructive = false,
            bool dialogButton = false)
        {
            bool hovered = enabled && area.Contains(Event.current.mousePosition);
            Color fill = !enabled ? Palette.Row : destructive ?
                Color.Lerp(ChipColor, Palette.Disabled, hovered ? .50f : .32f) :
                primary ? (hovered ? Palette.AccentHover : Palette.AccentFill) :
                hovered ? Palette.Hover : ChipColor;
            if (dialogButton)
            {
                float scale = Scale;
                var frame = Rect.MinMaxRect(Mathf.Round(area.xMin * scale) / scale, Mathf.Round(area.yMin * scale) / scale,
                    Mathf.Round(area.xMax * scale) / scale, Mathf.Round(area.yMax * scale) / scale);
                Rounded(frame, fill, selected ? Green : Border, 7, Mathf.Max(1, 1.5f / scale));
            }
            else Rounded(area, fill, selected ? Green : Border, 7);
            Color ink = !enabled ? Muted : hovered ? hoverColor ?? color : color;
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
            if (addPage == AddPage.Menu) { DrawAddMenu(); return; }
            if (addPage == AddPage.Review) { DrawInstallReview(); return; }
            if (addPage == AddPage.Uninstall) { DrawUninstallReview(); return; }
            var rect = AddRect();
            if (Event.current.type == EventType.MouseDown && !rect.Contains(Event.current.mousePosition))
            {
                ShowAdd(AddPage.Closed);
                Event.current.Use();
                return;
            }
            DrawModalSurface(rect, AddTitle(addPage), 17);
            float x = rect.x + 24, y = rect.y + 68, w = rect.width - 48;
            Text(new Rect(x, rect.y + 5, w - 70, 54), (addPage == AddPage.Review && draftInstall.Origin == "Local backup" ? "Review Restoration" : AddTitle(addPage)), 27, Ink, true);
            if (CloseButton(rect)) { ShowAdd(AddPage.Closed); return; }
            Rule(x, y - 8, w);
            if (addPage != AddPage.Menu && addPage != AddPage.Catalog)
            {
                if (DrawNavigationBack(new Rect(x, y, 108, 32))) { ShowAdd(addPage == AddPage.Review ? reviewReturn : AddPage.Menu); return; }
                y += 39;
            }

            switch (addPage)
            {
                case AddPage.GitHub: DrawGitHub(x, y, w, rect.yMax - 60); break;
                case AddPage.Catalog: DrawCatalog(x, y, w, rect.yMax - 60); break;
                case AddPage.Removed: DrawRemoved(x, y, w, rect.yMax - 60); break;
            }
            DrawMessage(new Rect(x, rect.yMax - 54, w, 42), addBusy ? "Preparing package..." : addMessage,
                addBusy ? Muted : Pending);
        }

        private const float AddMenuReferenceWidth = 1152;
        private const float AddMenuInset = 25;
        private const float AddMenuCardsTop = 129;
        private const float AddMenuCardHeight = 89;
        private const float AddMenuCardGap = 18;
        private static readonly string[] AddMenuLabels =
        {
            "Install from File", "Install from GitHub", "Browse Mods", "Restore Uninstalled Mods"
        };

        private float AddMenuScale()
        {
            float available = Screen.height / Scale - 32;
            return Mathf.Min(DialogBounds(0).width / AddMenuReferenceWidth, available / 615);
        }

        private static Rect AddButtonRect(Rect panel) =>
            new(panel.xMax - Inset - 164, panel.yMax - 107, 164, 37);

        private Rect AddMenuRect()
        {
            float unit = AddMenuScale();
            var panel = Logical(PanelRect);
            float cardsHeight = AddMenuLabels.Length * AddMenuCardHeight + (AddMenuLabels.Length - 1) * AddMenuCardGap;
            float statusHeight = addBusy || !string.IsNullOrWhiteSpace(addMessage) ? 50 : 0;
            float height = (AddMenuCardsTop + cardsHeight + AddMenuInset + statusHeight) * unit;
            return DialogBounds(height, AddButtonRect(panel).yMin - 10 * unit);
        }

        private void DrawAddMenu()
        {
            var popup = AddMenuRect();
            if (Event.current.type == EventType.MouseDown && !popup.Contains(Event.current.mousePosition))
            {
                ShowAdd(AddPage.Closed);
                Event.current.Use();
                return;
            }

            float unit = AddMenuScale();
            DrawModalSurface(popup, "Add Mod", 24 * unit);
            float x = popup.x + AddMenuInset * unit;
            float width = popup.width - 2 * AddMenuInset * unit;
            Text(new Rect(x, popup.y + 17 * unit, width - 68 * unit, 59 * unit),
                "Add Mod", Mathf.RoundToInt(30 * unit), Ink, true);
            if (CloseButton(popup)) { ShowAdd(AddPage.Closed); return; }

            Rounded(new Rect(x, popup.y + 97 * unit, width, 2 * unit), Palette.SectionDivider, radius: 0);
            float top = popup.y + AddMenuCardsTop * unit;
            for (int i = 0; i < AddMenuLabels.Length; i++)
            {
                var card = new Rect(x, top + i * (AddMenuCardHeight + AddMenuCardGap) * unit, width, AddMenuCardHeight * unit);
                if (!DrawNavigationCard(card, AddMenuLabels[i], i, unit)) continue;
                switch (i)
                {
                    case 0: ReadFileForInstall(); break;
                    case 1:
                        ShowAdd(AddPage.GitHub);
                        addAssets = null;
                        addReleases = null;
                        break;
                    case 2:
                        ShowAdd(AddPage.Catalog);
                        SelectBrowseSource(selectedSource);
                        break;
                    case 3:
                        ShowAdd(AddPage.Removed);
                        LoadRemoved();
                        break;
                }
                return;
            }
            if (addBusy || !string.IsNullOrWhiteSpace(addMessage))
                DrawMessage(new Rect(x, popup.yMax - 62 * unit, width, 42 * unit),
                    addBusy ? "Preparing package..." : addMessage, addBusy ? Muted : Pending);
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

        private string lastCatalogFrame;
        private int catalogFrameSamples;

        private void DrawCatalog(float x, float y, float w, float bottom)
        {
            long frameStart = System.Diagnostics.Stopwatch.GetTimestamp();
            y = DrawCatalogSources(x, y, w);
            if (!HasBrowseCatalog)
            {
                float centerX = x + w / 2;
                float centerY = (y + bottom) / 2;
                if (loadingSources.Contains(selectedSource))
                {
                    if (Event.current.type == EventType.Repaint)
                        DrawSpinner(new Rect(centerX - 15, centerY - 50, 30, 30));
                    Text(new Rect(x, centerY - 10, w, 30), "Loading mod catalog...", 22, Ink, true, TextAnchor.MiddleCenter);
                    Text(new Rect(x, centerY + 22, w, 28), "Fetching the latest mod information.", 17, Muted,
                        alignment: TextAnchor.MiddleCenter);
                }
                else
                {
                    Text(new Rect(x, centerY - 44, w, 32), "Community catalog unavailable", 22, Ink, true,
                        TextAnchor.MiddleCenter);
                    Text(new Rect(x, centerY - 10, w, 30), "Could not load the mod catalog. Try again shortly.", 17, Muted,
                        alignment: TextAnchor.MiddleCenter);
                    if (Control(new Rect(centerX - 56, centerY + 28, 112, 36), "Retry", Green, primary: true))
                        SelectBrowseSource(selectedSource);
                }
                return;
            }
            string search = RepositoryField(1, new Rect(x, y, w, 35), catalogSearch, 90, "Search mods...");
            if (search != catalogSearch) { catalogSearch = search; catalogScroll = Vector2.zero; }
            y += 48;
            float filterY = y;
            var choices = BrowseChoices();
            DrawBrowseFilters(x, filterY, w, choices);
            y += 65;
            var results = BrowseResults();
            Text(new Rect(x, bottom - 32, w, 30), $"Showing {results.Count} of {catalog.Count} mods", 17, Muted);
            bottom -= 36;
            if (results.Count == 0) Text(new Rect(x, y, w, 39), "No mods match your filters.", 19, Muted);
            var viewport = new Rect(x, y, w, Mathf.Max(1, bottom - y));
            var rowHeights = new float[results.Count];
            float listHeight = 0;
            var nameStyle = new GUIStyle(LabelStyle(21, true, TextAnchor.MiddleLeft)) { wordWrap = true };
            for (int i = 0; i < results.Count; i++)
            {
                float nameWidth = CatalogNameWidth(results[i], w);
                rowHeights[i] = Mathf.Max(33, nameStyle.CalcHeight(new GUIContent(results[i].Name), nameWidth)) + 84 +
                    (CatalogPublisherLink(results[i]) != null ? 24 : 0);
                listHeight += rowHeights[i];
            }
            if (browseMenu >= 0 && Event.current.type != EventType.Repaint)
            {
                DrawBrowseFilterMenu(x, filterY, w, bottom, choices);
                return;
            }
            var scroll = GUI.BeginScrollView(viewport, catalogScroll, new Rect(0, 0, w - 16, listHeight));
            if (browseMenu < 0) catalogScroll = scroll;
            try
            {
                float top = 0;
                for (int i = 0; i < results.Count && top < catalogScroll.y + viewport.height; i++)
                {
                    var entry = results[i];
                    float rowY = top;
                    top += rowHeights[i];
                    if (top <= catalogScroll.y) continue;
                    string publisherLink = CatalogPublisherLink(entry);
                    float labelHeight = rowHeights[i] - 84 - (publisherLink != null ? 24 : 0);
                    var local = rows.Find(row => MatchesCatalog(row, entry));
                    bool uninstalling = local != null && removals.Contains(local);
                    bool pending = local?.State == ModState.PendingRestart || CatalogInstallPending(entry);
                    bool installed = local != null && !pending;
                    string status = entry.Status ?? "Unknown";
                    string unavailable = CatalogUnavailableReason(entry);
                    if (status == "Unknown" && entry.CatalogError != null) unavailable = entry.CatalogError;
                    string displayName = entry.CatalogError != null ? "Community catalog unavailable" : entry.Name;
                    string action = uninstalling ? PendingLabel("Uninstall") : pending ? PendingLabel("Install") : installed ? "Installed" :
                        entry.Blocked ? "Not Working" : unavailable != null ? "Unavailable" : "Install";
                    if (status == "Unknown" && entry.CatalogError != null && !installed && !pending) action = "Unavailable";
                    Color actionColor = pending || uninstalling ? Pending : installed ? Green : entry.Blocked ? ErrorColor :
                        unavailable != null ? Muted : Green;
                    nameStyle.normal.textColor = Ink;
                    GUI.Label(new Rect(0, rowY, CatalogNameWidth(entry, w), labelHeight), displayName, nameStyle);
                    if (!string.IsNullOrEmpty(entry.Description) &&
                        new Rect(0, rowY, CatalogNameWidth(entry, w), labelHeight).Contains(Event.current.mousePosition))
                        hoverExplanation = entry.Description;
                    string compatibility = CatalogCompatibility.Display(status, ReleaseChecks.GameVersion);
                    if (entry.GitHubStable != null && ModVersion.Parse(entry.GitHubStable) != ModVersion.Parse(entry.Version))
                        compatibility += " (community version)";
                    string versionLabels = entry.GitHubStable == null ? $"v{entry.Version}" :
                        $"Community v{entry.Version} / GitHub v{entry.GitHubStable}";
                    Text(new Rect(0, rowY + labelHeight, w - 20, 25), $"{entry.Author}  |  {versionLabels}  |  {compatibility}", 16, CompatibilityColor(status));
                    string tested = entry.CatalogError ?? (string.IsNullOrEmpty(entry.Game) && string.IsNullOrEmpty(entry.Loader)
                        ? "Last tested version not listed"
                        : $"Last tested: TLD {PresentCatalogVersion(entry.Game)} / ML {DisplayMelonLoaderVersion(entry.Loader)}");
                    Text(new Rect(0, rowY + labelHeight + 25, w - 20, 25), tested, 16, Muted);
                    Text(new Rect(0, rowY + labelHeight + 50, w - 20, 25), entry.CatalogError != null ? "" :
                        "Dependencies: " +
                        (entry.Dependencies.Length == 0 ? "None listed" : string.Join(", ", entry.Dependencies)), 16, Muted);
                    float actionWidth = LabelStyle(18, false, TextAnchor.MiddleCenter).CalcSize(new GUIContent(action)).x + 26;
                    var actionArea = new Rect(w - 22 - actionWidth, rowY, actionWidth, 33);
                    if (action == "Install")
                    {
                        if (Control(actionArea, action, actionColor, !addBusy,
                            primary: true, alignment: TextAnchor.MiddleCenter, hoverColor: Green)) PrepareCatalogInstall(entry);
                    }
                    else
                    {
                        Text(actionArea, action, 18, actionColor, alignment: TextAnchor.MiddleCenter);
                        if (installed && IsManagerCatalogEntry(entry))
                        {
                            if (!addBusy && Click(actionArea, "Manage Mod"))
                            {
                                ShowAdd(AddPage.Closed);
                                OpenHistory(local, Logical(RevealedPanel()).position);
                            }
                            if (actionArea.Contains(Event.current.mousePosition)) hoverExplanation = "Manage Mod";
                        }
                        else if (unavailable != null && actionArea.Contains(Event.current.mousePosition))
                            hoverExplanation = unavailable;
                    }
                    if (publisherLink != null)
                    {
                        DrawPublisherLink(new Rect(0, top - 28, 210, 24), publisherLink, browse: true);
                        if ((entry.RequiresMultipleFiles || KnownUnsupportedCatalogPackage(entry.File) != null) &&
                            ReleaseChecks.PublisherReleases(entry) is string releasesLink)
                            DrawPublisherLink(new Rect(215, top - 28, 210, 24), releasesLink);
                    }
                    Rule(0, top - 2, w - 18);
                }
            }
            finally
            {
                GUI.EndScrollView();
            }
            DrawBrowseFilterMenu(x, filterY, w, bottom, choices);
            if (catalogFrameSamples < 40 && Event.current.type == EventType.Repaint)
            {
                string frameKey = selectedSource + "|" + catalog.Count + "|" + catalogSearch + "|" + string.Join(",", browseSelections);
                if (frameKey != lastCatalogFrame)
                {
                    lastCatalogFrame = frameKey;
                    catalogFrameSamples++;
                    double elapsed = 1000d * (System.Diagnostics.Stopwatch.GetTimestamp() - frameStart) /
                        System.Diagnostics.Stopwatch.Frequency;
                    LoggerInstance.Msg($"Browse repaint: {results.Count}/{catalog.Count}, search length {catalogSearch?.Length ?? 0}, " +
                        $"filters [{string.Join(",", browseSelections)}], {elapsed:F2} ms.");
                }
            }
        }

        private static string CatalogPublisherLink(ReleaseChecks.Entry entry)
        {
            string repo = ReleaseChecks.Repository("https://github.com/" + entry.Repository);
            return repo == null ? entry.Website : "https://github.com/" + repo + "#readme";
        }

        private void DrawPublisherLink(Rect area, string url, bool browse = false)
        {
            var uri = new Uri(url);
            string label = uri.IdnHost switch
            {
                "github.com" => uri.Fragment == "#readme" ? "GitHub README" : "View GitHub Releases",
                "nexusmods.com" or "www.nexusmods.com" => "Nexus Mods Page",
                _ => "Mod Website"
            };
            Color color = browse && label == "GitHub README" ? BrowseReadmeColor : Green;
            Text(area, label, 17, area.Contains(Event.current.mousePosition) ? Ink : color);
            if (Click(area, label)) OpenDocumentation(url);
        }
        private Color BrowseReadmeColor
        {
            get
            {
                if (preferences.Palette != PaletteChoice.Custom) return Rgb(0x93B4D8);
                var surface = Surface.linear;
                float luminance = .2126f * surface.r + .7152f * surface.g + .0722f * surface.b;
                return luminance < .18f ? Rgb(0x93B4D8) : Rgb(0x173557);
            }
        }

        private float CatalogNameWidth(ReleaseChecks.Entry entry, float width)
        {
            var local = rows.Find(row => MatchesCatalog(row, entry));
            string action = local != null && removals.Contains(local) ? PendingLabel("Uninstall") :
                local?.State == ModState.PendingRestart || CatalogInstallPending(entry) ? PendingLabel("Install") :
                local != null ? "Installed" : entry.Blocked ? "Not Working" :
                CatalogUnavailableReason(entry) != null || (entry.Status == "Unknown" && entry.CatalogError != null) ? "Unavailable" : "Install";
            return Mathf.Max(80, width - 60 -
                LabelStyle(18, false, TextAnchor.MiddleCenter).CalcSize(new GUIContent(action)).x);
        }

        private bool CancelButton(Rect area, bool enabled = true) =>
            Control(area, "Cancel", RemoveColor, enabled, size: 18, destructive: true);

        private void DrawRemoved(float x, float y, float w, float bottom)
        {
            var all = removedPackages?.FindAll(CanOfferBackupDeletion);
            if (Control(new Rect(x + w - 205, y, 205, 34), "Delete All Backups", RemoveColor,
                !addBusy && all?.Count > 0, destructive: true))
                OpenBackupDeletion(all, true);
            y += 43;
            if (removedPackages == null) return;
            if (removedPackages.Count == 0) Text(new Rect(x, y, w, 38), "No uninstalled mods with local backups.", 19, Muted);
            var viewport = new Rect(x, y, w, Mathf.Max(1, bottom - y));
            addScroll = GUI.BeginScrollView(viewport, addScroll, new Rect(0, 0, w - 16, removedPackages.Count * 65));
            try
            {
                for (int i = 0; i < removedPackages.Count; i++)
                {
                    var item = removedPackages[i];
                    bool installed = rows.Exists(row => SameName(row.File, item.File) || SameName(row.Name, item.Name));
                    Text(new Rect(0, i * 65, w - 238, 32), item.Name, 21, Ink);
                    Text(new Rect(0, i * 65 + 29, w - 238, 27), $"v{item.Version}  |  Local backup", 17, Muted);
                    Rule(0, i * 65 + 63, w - 20);
                    if (Control(new Rect(w - 216, i * 65, 110, 36), "Restore", Green, !addBusy && !installed, primary: true))
                    {
                        if (item.Package != null) PrepareArchiveRestore(item);
                        else PrepareRemovedDllRestore(item);
                    }
                    var delete = new Rect(w - 98, i * 65, 78, 36);
                    bool canDelete = CanOfferBackupDeletion(item);
                    if (!canDelete && delete.Contains(Event.current.mousePosition))
                        hoverExplanation = "This backup is protected by a pending operation or contains archived settings.";
                    if (Control(delete, "Delete", RemoveColor, !addBusy && canDelete, destructive: true))
                        OpenBackupDeletion(new List<RemovedPackage> { item }, false);
                }
            }
            finally { GUI.EndScrollView(); }
        }

        private void DrawInstallReview()
        {
            var item = draftInstall;
            bool restoring = item.Origin == "Local backup";
            var packages = draftPlan?.Items ?? new List<InstallDraft> { item };
            bool localFile = item.SelectedFile != null;
            bool review = packages.Exists(candidate =>
                candidate.CatalogPreviewTag != null || candidate.Identity.RuntimeWarnings != null || candidate.ReviewedExpectedVersion != null ||
                RequiresPackageReview(candidate.MissingPublishedChecksum, candidate.TestedLoader));
            var details = new List<DialogRow>
            {
                new("Source", localFile ? "Local file" : item.Origin),
                new("Target", item.Package == null ? "Mods/" + item.File : "Mods/" + item.Package.Folder + "/"),
                new("Required mods", item.Identity.RequiredMods.Length == 0 ? "None declared" : string.Join(", ", item.Identity.RequiredMods), Divider: true)
            };
            if (!string.IsNullOrWhiteSpace(item.Identity.Author))
                details.Insert(0, new DialogRow("Publisher", item.Identity.Author));
            if (localFile) details.Insert(0, new DialogRow("Selected file", item.SelectedFile));
            if (item.CachedVersion != null)
                details.Add(new DialogRow("Latest version (cached)", "v" + item.CachedVersion));
            if (!review && !localFile)
            {
                details.Insert(0, new DialogRow("Version", "v" + item.Identity.Version, Green));
                details.Insert(0, new DialogRow(item.Identity.Name, Heading: true));
            }
            if (!review && !localFile && item.ReleaseAsset != null && !restoring)
                details.Add(new DialogRow(item.RemoteArchive ? "Published ZIP checksum" : "Published DLL checksum", "Verified", Green));
            if (item.CatalogGameStatus is "Working" or "Still Working")
                details.Add(new DialogRow("Catalog game compatibility",
                    CatalogCompatibility.Display(item.CatalogGameStatus, ReleaseChecks.GameVersion), Green));
            if (item.Package != null)
            {
                details.Add(new DialogRow("Main DLL", item.Package.Main));
                details.Add(new DialogRow("Package files", item.Package.Files.Count.ToString()));
            }
            if (draftPlan != null)
            {
                details.Add(new DialogRow("Installation Plan", Heading: true));
                foreach (var dependency in draftPlan.Items)
                    if (!review && !localFile)
                        details.Add(new DialogRow(dependency.Identity.Name, "Install v" + dependency.Identity.Version, Green, Divider: true));
                foreach (var dependency in draftPlan.Enable)
                    details.Add(new DialogRow(dependency.Name, "Enable", Green, Divider: true));
                foreach (var dependency in draftPlan.AlreadyInstalled)
                    details.Add(new DialogRow(dependency, "Already installed", Green, Divider: true));
            }
            if (!string.IsNullOrWhiteSpace(addMessage)) details.Add(new DialogRow(addMessage, Tint: ErrorColor));
            var warnings = new List<DialogNotice>();
            if (review || localFile)
                foreach (var candidate in packages)
                    AddPackageVerification(candidate.Identity.Name, candidate.Identity.Version, candidate.Origin,
                        candidate.Hash, candidate.MissingPublishedChecksum, candidate.TestedLoader, details, warnings,
                        includeVerified: true, remote: candidate.ReleaseAsset != null || candidate.MissingPublishedChecksum, archive: candidate.RemoteArchive);
            foreach (var candidate in packages)
            {
                AddRuntimeReviewRows(candidate.Identity, details);
                AddVersionReviewRows(candidate.Identity.Name, candidate.ReviewedExpectedVersion, candidate.Identity.Version, details, warnings);
            }
            foreach (var candidate in packages)
                if (candidate.CatalogPreviewTag is string tag)
                {
                    details.Add(new DialogRow(candidate.Identity.Name + " GitHub release", tag, Pending));
                    warnings.Add(new DialogNotice("This is a pre-release. Installing it does not enable pre-release updates.", Pending));
                }
            if (packages.Exists(candidate => candidate.CatalogGameStatus is not ("Working" or "Still Working")))
                warnings.Add(new DialogNotice("Game compatibility is unconfirmed for one or more packages.", Pending));
            warnings.Add(new DialogNotice("Restart required to apply changes.", Pending));
            DrawDialog(review || localFile ? "Package Verification" : restoring ? "Review Restoration" : "Review Installation", details,
                warnings.ToArray(),
                ref addScroll, review ? "Install Anyway" : restoring ? "Confirm Restore" : "Confirm Installation", false,
                () => ShowAdd(reviewReturn), QueueInstall);
        }

        private bool AddRuntimeReviewRows(DllPackage.PackageIdentity identity, List<DialogRow> details)
        {
            if (identity.RuntimeWarnings == null) return false;
            foreach (string warning in identity.RuntimeWarnings)
                details.Add(new DialogRow(identity.Name + " / " + warning, Tint: Pending));
            return true;
        }

        private bool AddVersionReviewRows(string name, string expected, string actual,
            List<DialogRow> details, List<DialogNotice> warnings)
        {
            if (expected == null) return false;
            details.Add(new DialogRow(name + " expected DLL version", expected, Pending));
            details.Add(new DialogRow(name + " detected DLL version", actual, Pending));
            string message = ModVersion.Parse(actual)?.IsPrerelease == true
                ? "This verified package contains a pre-release DLL (see detected version). Compatibility is unconfirmed."
                : "This verified package contains a different DLL version. Compatibility is unconfirmed.";
            var warning = new DialogNotice(message, Pending);
            if (!warnings.Contains(warning)) warnings.Add(warning);
            return true;
        }

        internal static bool RequiresPackageReview(bool missingChecksum, string testedLoader) =>
            missingChecksum || testedLoader != null &&
                !CatalogCompatibility.SameLoaderVersion(testedLoader, ReleaseChecks.LoaderVersion);

        private bool AddPackageVerification(string name, string version, string repository, string digest,
            bool missingChecksum, string testedLoader, List<DialogRow> details, List<DialogNotice> warnings,
            bool includeVerified = false, bool remote = true, bool archive = false)
        {
            bool loaderUnconfirmed = RequiresPackageReview(false, testedLoader);
            if (!includeVerified && !RequiresPackageReview(missingChecksum, testedLoader)) return false;
            details.Add(new DialogRow(name, "v" + version, Heading: true));
            if (repository != "Local file") details.Add(new DialogRow("Repository", repository));
            if (remote)
                details.Add(new DialogRow(archive ? "Published ZIP checksum" : "Published checksum", missingChecksum ? "Unavailable" : "Verified",
                    missingChecksum ? Pending : Green));
            details.Add(new DialogRow("DLL identity", "Verified", Green));
            details.Add(new DialogRow("Staged DLL SHA-256 (local)", digest));
            details.Add(new DialogRow("Installed MelonLoader", DisplayMelonLoaderVersion(ReleaseChecks.LoaderVersion)));
            details.Add(new DialogRow("Last Tested MelonLoader", DisplayMelonLoaderVersion(testedLoader)));
            if (missingChecksum)
            {
                var notice = new DialogNotice("This release does not provide a verifiable checksum. Install only if you trust the publisher.", Pending);
                if (!warnings.Contains(notice)) warnings.Add(notice);
            }
            if (loaderUnconfirmed)
            {
                var notice = new DialogNotice("MelonLoader compatibility is unconfirmed. The mod may still work with your installed version.", Pending);
                if (!warnings.Contains(notice)) warnings.Add(notice);
            }
            return missingChecksum || loaderUnconfirmed;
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

            if (Control(new Rect(center - 106, y + 5, 212, 36), "Uninstall Mod", RemoveColor, !Busy(row) && !IsRowPendingRestart(row),
                trash: true, destructive: true))
            {
                try
                {
                    dependencyGraph ??= DllPackage.ReadDependencies(rows, compatibilityEntries);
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

        private void DrawUninstallReview()
        {
            var row = confirmRemoval;
            if (row == null) return;
            var package = DllPackage.OwnedArchive(row);
            var details = new List<DialogRow>
            {
                new(row.Name, Heading: true),
                new("Installed version", row.Version),
                new("Uninstall", package == null ? row.File : package.Folder + " (" + package.Files.Count + " files)", Divider: true),
                new("Dependent mods", Heading: true)
            };
            var dependents = new List<ModRow>(removalReview);
            dependents.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            if (dependents.Count == 0) details.Add(new DialogRow("None", Tint: Muted));
            foreach (var item in dependents)
                details.Add(new DialogRow(item.Name, IsEnabled(item) ? "Will be disabled" : "Already disabled",
                    IsEnabled(item) ? Pending : Muted, Divider: true));
            DrawDialog("Review Uninstallation", details,
                new[] { new DialogNotice("A verified backup, settings and repository link are retained.", Green, Shield: true),
                    new DialogNotice("Restart required to apply changes.", Pending) },
                ref addScroll, "Confirm Uninstallation", true, () => ShowAdd(AddPage.Closed),
                () =>
                {
                    if (!CanManage(row)) return;
                    removalDependents[row] = new HashSet<ModRow>(dependents.FindAll(IsEnabled));
                    removals.Add(row);
                    history = null;
                    RefreshInventory();
                    ShowAdd(AddPage.Closed);
                });
        }

        private void DrawTrash(float x, float y)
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
