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
        private const int BrowseSearchField = 6;
        private bool AddDlcReview(string name, bool required, List<DialogNotice> warnings)
        {
            if (required) warnings.Add(new DialogNotice(name +
                " requires Tales from the Far Territory. Confirm that you own this DLC before continuing.", Pending));
            return required;
        }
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
            internal string HashSource { get; init; } = null;
            internal string OriginalReleaseTag { get; init; } = null;
            internal DllPackage.FileStamp? StagingStamp { get; init; } = null;
            internal bool RequiresDlc { get; init; } = false;
            internal List<DllPackage.PackageComponentInfo> Components { get; init; } = null;
            internal ModRow ReplacedDependency { get; init; } = null;
            internal string OriginalDependencyHash { get; init; } = null;
            internal string CanonicalDependencyId { get; init; } = null;
            internal DllPackage.PackageSourceReceipt PackageSource { get; init; } = null;
        }
        private readonly record struct RemovedPackage(string File, string Path, string Hash, string Name, string Version, DateTime Archived, DllPackage.ArchiveLayout Package = null, string AliasTag = null);
        private AddPage addPage;
        private Vector2 addScroll;
        private Vector2 catalogScroll;
        private readonly Dictionary<string, (string Search, Vector2 Scroll)> browseSourceViews = new();
        private AddPage reviewReturn;
        private readonly record struct InstallReviewContent(string Title, List<DialogRow> Details,
            DialogNotice[] Notices, string Confirmation);
        private InstallReviewContent? installReview;
        private Action closeInstallReview, confirmInstallReview;
        private OperationMessage addMessage;
        private string addRepository = "", catalogSearch = "";
        private bool addBusy;
        private LoadingState addLoading;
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
        private int PendingNewInstallCount
        {
            get
            {
                int count = 0;
                foreach (var item in newInstalls)
                    if (item.ReplacedDependency == null) count++;
                return count;
            }
        }
        private sealed class RemovalPlan
        {
            internal RemovalPlan(ModRow root, List<ModRow> dependents, bool removeDependents)
            {
                Root = root;
                Dependents = dependents;
                RemoveDependents = removeDependents;
            }

            internal ModRow Root { get; }
            internal List<ModRow> Dependents { get; }
            internal bool RemoveDependents { get; }
            internal bool Removes(ModRow row) => row == Root || RemoveDependents;
        }

        private sealed class QueuedRemovalGroup
        {
            internal readonly List<RemovalPlan> Requests;
            internal readonly Dictionary<ModRow, bool> Actions = new();

            internal QueuedRemovalGroup(List<RemovalPlan> requests)
            {
                Requests = requests;
                foreach (var request in requests)
                {
                    Add(request.Root, true);
                    foreach (var dependent in request.Dependents) Add(dependent, request.RemoveDependents);
                }
            }

            private void Add(ModRow row, bool remove)
            {
                if (Actions.TryGetValue(row, out bool existing) && existing != remove)
                    throw new IOException($"The linked requests disagree on what to do with {row.Name}.");
                Actions[row] = remove;
            }
        }

        private readonly Dictionary<ModRow, QueuedRemovalGroup> removalPlans = new();
        private ModRow confirmRemoval;
        private List<ModRow> removalReview;
        private RemovalPlan removalConfirmation;
        private List<QueuedRemovalGroup> linkedRemovalConfirmation;
        private string removalReviewError;
        private string removalReviewNotice;

        private bool IsRemovalQueued(ModRow row) =>
            removalPlans.TryGetValue(row, out var group) && group.Actions[row];

        private bool QueuedRemovalDisable(ModRow row) =>
            removalPlans.TryGetValue(row, out var group) && !group.Actions[row];

        private void CancelRemoval(ModRow row)
        {
            if (!removalPlans.TryGetValue(row, out var group)) return;
            foreach (var member in group.Actions.Keys) removalPlans.Remove(member);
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
            CloseArchiveVariants();
            browseMenu = -1;
            if (addPage == AddPage.Uninstall && page != AddPage.Uninstall)
            {
                confirmRemoval = null;
                removalReview = null;
                removalConfirmation = null;
                linkedRemovalConfirmation = null;
                removalReviewError = null;
                removalReviewNotice = null;
            }
            if (draftPlan != null) DiscardInstallPlan(draftPlan);
            else DiscardInstall(draftInstall);
            draftPlan = null;
            draftInstall = default;
            installReview = null;
            addPage = page;
            ++addRequest;
            catalogPreparation?.Cancel();
            catalogPreparation = null;
            catalogDownload = null;
            addBusy = false;
            addLoading = default;
            addMessage = default;
            addScroll = default;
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
            if (!string.IsNullOrEmpty(addMessage.Text) && addPage != AddPage.Removed)
                DrawMessage(new Rect(x, rect.yMax - 54, w, 42), addMessage);
            else if (addPage == AddPage.Catalog && addBusy && catalogDownload != null)
            {
                float statusY = rect.yMax - 53;
                DrawSpinner(new Rect(x, statusY + 8, 18, 18));
                Text(new Rect(x + 26, statusY, w - 26, 34),
                    catalogPreparation?.IsCancellationRequested == true ? "Canceling package preparation..." : catalogDownload.Status,
                    17, Muted);
            }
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
            float statusHeight = addBusy || !string.IsNullOrWhiteSpace(addMessage.Text) ? 50 : 0;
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
            var statusArea = new Rect(x, popup.yMax - 69 * unit, width, 57 * unit);
            if (addBusy && !choosingInstallFile)
                DrawLoadingState(statusArea, addLoading, "Preparing package...");
            else if (!string.IsNullOrWhiteSpace(addMessage.Text))
                DrawMessage(statusArea, addMessage);
        }

        private void DrawGitHub(float x, float y, float w, float bottom)
        {
            addRepository = RepositoryField(1, new Rect(x, y, w - 130, 36), addRepository, 200);
            if (AddLink(new Rect(x + w - 117, y, 115, 36), "Find DLLs", Green, !addBusy))
                FindInstallAssets();
            y += 48;
            if (addBusy && DrawLoadingState(LoadingArea(x, y, w, bottom), addLoading, "Loading GitHub release data...")) return;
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
            addScroll = BeginSmoothScrollView(ScrollSurface.AddReleases, viewport, addScroll, new Rect(0, 0, w - 17, addReleases.Count * 43));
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
            finally { EndSmoothScrollView(); }
        }

        private bool browseLayoutSamplePending;
        private int catalogFrameSamples;

        private void DrawCatalog(float x, float y, float w, float bottom)
        {
            long frameStart = System.Diagnostics.Stopwatch.GetTimestamp();
            y = DrawCatalogSources(x, y, w);
            if (!HasBrowseCatalog || !sourceResults.TryGetValue(selectedSource, out var loaded) || loaded.Entries.Count == 0)
            {
                var state = loadingSources.TryGetValue(selectedSource, out var pending) ? pending :
                    sourceResults.TryGetValue(selectedSource, out var result) && !result.Failed
                        ? LoadingState.Complete(empty: true) : LoadingState.Failed;
                var area = LoadingArea(x, y, w, bottom);
                DrawLoadingState(area, state, "Loading mod catalog...", "No mods are listed in this catalog.",
                    "Could not load the mod catalog.");
                if (state.Phase == LoadingPhase.Failed &&
                    Control(new Rect(area.center.x - 56, area.center.y + 28, 112, 36), "Retry", Green, primary: true))
                    SelectBrowseSource(selectedSource);
                return;
            }
            var searchArea = new Rect(x, y, w, 35);
            if (repositoryField == BrowseSearchField && Event.current.type == EventType.MouseDown &&
                !searchArea.Contains(Event.current.mousePosition)) repositoryField = 0;
            string search = RepositoryField(BrowseSearchField, searchArea, catalogSearch, 90, "Search mods...",
                canFocus: browseMenu < 0, focusOnTyping: open);
            if (search != catalogSearch) { catalogSearch = search; catalogScroll = Vector2.zero; }
            y += 48;
            float filterY = y;
            var choices = BrowseChoices();
            DrawBrowseFilters(x, filterY, w, choices);
            y += 65;
            RefreshBrowseLayout(w);
            Text(new Rect(x, bottom - 32, w, 30), browseCountText, 17, Muted);
            bottom -= 36;
            if (browseRows.Count == 0) Text(new Rect(x, y, w, 39), "No mods match your filters.", 19, Muted);
            var viewport = new Rect(x, y, w, Mathf.Max(1, bottom - y));
            if (browseMenu >= 0 && Event.current.type != EventType.Repaint)
            {
                DrawBrowseFilterMenu(x, filterY, w, bottom, choices);
                return;
            }
            var scroll = BeginSmoothScrollView(ScrollSurface.Browse, viewport, catalogScroll, new Rect(0, 0, w - 16, browseListHeight));
            if (browseMenu < 0 && holidaySnowForeground) catalogScroll = scroll;
            try
            {
                browseNameStyle.normal.textColor = Ink;
                float bottomEdge = scroll.y + viewport.height;
                for (int i = FirstVisibleBrowseRow(scroll.y); i < browseRows.Count; i++)
                {
                    var row = browseRows[i];
                    float rowY = row.Top;
                    if (rowY >= bottomEdge) break;
                    float top = rowY + row.Height;
                    var item = row.Item;
                    var entry = item.Entry;
                    Color actionColor = item.Pending ? Pending : item.Installed ? Green : entry.Blocked ? ErrorColor :
                        item.Unavailable != null ? Muted : Green;
                    var actionArea = new Rect(w - 22 - row.ActionWidth, rowY + (row.Height - 33) / 2, row.ActionWidth, 33);
                    bool installing = item.Action == "Install" && addBusy && catalogDownload?.Matches(entry) == true;
                    Rect firstControl = installing
                        ? DrawPreparationActions(actionArea, catalogDownload.Percent, catalogPreparation) : actionArea;
                    float contentWidth = Mathf.Max(0, firstControl.x - 8);
                    var nameArea = new Rect(0, rowY, Mathf.Min(row.NameWidth, contentWidth), row.NameHeight);
                    GUI.Label(nameArea, entry.Name, browseNameStyle);
                    float detailsY = rowY + row.NameHeight;
                    DrawBrowseDetails(0, detailsY, contentWidth, entry, item.Summary, item.Tested,
                        item.Dependencies, item.Publisher, item.Releases);
                    if (item.Action == "Install")
                    {
                        if (Control(actionArea, item.Action, actionColor, !addBusy,
                            primary: true, alignment: TextAnchor.MiddleCenter, hoverColor: Green, busy: installing)) PrepareCatalogInstall(entry);
                    }
                    else
                    {
                        bool manage = item.Installed && IsManagerCatalogEntry(entry);
                        if (item.Action != "Installed")
                            Text(actionArea, item.Action, 18, actionColor, alignment: TextAnchor.MiddleCenter);
                        else if (Control(actionArea, item.Action, Ink, readOnly: !manage || addBusy))
                        {
                            ShowAdd(AddPage.Closed);
                            OpenHistory(item.Local, Logical(RevealedPanel()).position);
                        }
                        if (manage)
                        {
                            if (item.Action != "Installed" && !addBusy && Click(actionArea, "Manage Mod"))
                            {
                                ShowAdd(AddPage.Closed);
                                OpenHistory(item.Local, Logical(RevealedPanel()).position);
                            }
                            if (actionArea.Contains(Event.current.mousePosition)) hoverExplanation = "Manage Mod";
                        }
                        else if (item.Unavailable != null && actionArea.Contains(Event.current.mousePosition))
                            hoverExplanation = item.Unavailable;
                    }
                    Rule(0, top - 2, w - 18);
                }
            }
            finally
            {
                EndSmoothScrollView();
            }
            DrawBrowseFilterMenu(x, filterY, w, bottom, choices);
            if (browseLayoutSamplePending && catalogFrameSamples < 40 && Event.current.type == EventType.Repaint)
            {
                browseLayoutSamplePending = false;
                catalogFrameSamples++;
                double elapsed = 1000d * (System.Diagnostics.Stopwatch.GetTimestamp() - frameStart) /
                    System.Diagnostics.Stopwatch.Frequency;
                LoggerInstance.Msg($"Browse repaint: {browseRows.Count}/{catalog.Count}, search length {catalogSearch?.Length ?? 0}, " +
                    $"filters [{string.Join(",", browseSelections)}], {elapsed:F2} ms.");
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
                "github.com" => uri.Fragment == "#readme" ? "GitHub README" :
                    browse ? "GitHub Releases" : "View GitHub Releases",
                "nexusmods.com" or "www.nexusmods.com" => "Nexus Mods Page",
                _ => "Mod Website"
            };
            bool hasExternalIcon = label is "GitHub README" or "GitHub Releases";
            Color color = browse && hasExternalIcon ? BrowseReadmeColor : Green;
            DrawCatalogLink(area, label, url, color, external: hasExternalIcon);
        }

        private readonly GUIContent catalogLinkContent = new();

        private float CatalogLinkLabelWidth(string label)
        {
            catalogLinkContent.text = label;
            return LabelStyle(17, false, TextAnchor.MiddleLeft).CalcSize(catalogLinkContent).x;
        }

        private void DrawCatalogLink(Rect area, string label, string url, Color color, bool external = false)
        {
            Color tint = area.Contains(Event.current.mousePosition) ? Ink : color;
            Text(area, label, 17, tint);
            if (external && label is ("GitHub README" or "GitHub Releases"))
                DrawExternalLinkIcon(area.x + CatalogLinkLabelWidth(label) + 4, area.center.y - 5.5f, tint);
            else if (external)
            {
                float x = area.x + CatalogLinkLabelWidth(label) + 5;
                float y = area.center.y - 5;
                Rounded(new Rect(x + 4, y, 6, 1.5f), tint, radius: 0);
                Rounded(new Rect(x + 8.5f, y, 1.5f, 6), tint, radius: 0);
                for (int i = 1; i <= 7; i++)
                    Rounded(new Rect(x + i, y + 9 - i, 2, 2), tint, radius: 0);
            }
            if (Click(area, label)) OpenDocumentation(url);
        }

        private void DrawExternalLinkIcon(float x, float y, Color tint)
        {
            const float stroke = 1.4f;
            Rounded(new Rect(x, y + 2, stroke, 9), tint, radius: 0);
            Rounded(new Rect(x, y + 2, 4.5f, stroke), tint, radius: 0);
            Rounded(new Rect(x, y + 9.6f, 9, stroke), tint, radius: 0);
            Rounded(new Rect(x + 7.6f, y + 6.5f, stroke, 4.5f), tint, radius: 0);
            Rounded(new Rect(x + 6, y, 5, stroke), tint, radius: 0);
            Rounded(new Rect(x + 9.6f, y, stroke, 5), tint, radius: 0);
            for (int i = 0; i < 6; i++)
                Rounded(new Rect(x + 4 + i, y + 5 - i, 1.6f, 1.6f), tint, radius: 0);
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

        private bool CancelButton(Rect area, bool enabled = true) =>
            Control(area, "Cancel", RemoveColor, enabled, size: 18, destructive: true);

        private void DrawRemoved(float x, float y, float w, float bottom)
        {
            if (Control(new Rect(x + w - 205, y, 205, 34), "Delete All Backups", RemoveColor,
                !addBusy && removedPackages?.Exists(CanOfferBackupDeletion) == true, destructive: true))
                OpenBackupDeletion(removedPackages.FindAll(CanOfferBackupDeletion), true);
            y += 43;
            var loadingArea = LoadingArea(x, y, w, bottom);
            if (addBusy && DrawLoadingState(loadingArea, addLoading, removedPackages == null ? "Loading local backups..." : "Preparing backup...")) return;
            var state = removedPackages == null ? addLoading : LoadingState.Complete(removedPackages.Count == 0);
            if (DrawLoadingState(loadingArea, state, "Loading local backups...", "No uninstalled mods with local backups.",
                addMessage.Text ?? "Could not load local backups."))
            {
                if (state.Phase == LoadingPhase.Failed && Control(new Rect(x + w / 2 - 54, loadingArea.center.y + 22, 108, 34),
                    "Retry", Green, primary: true)) LoadRemoved();
                return;
            }
            if (removedPackages == null) return;
            if (!string.IsNullOrWhiteSpace(addMessage.Text))
                DrawMessage(new Rect(x, bottom, w, 42), addMessage);
            var viewport = new Rect(x, y, w, Mathf.Max(1, bottom - y));
            addScroll = BeginSmoothScrollView(ScrollSurface.RemovedBackups, viewport, addScroll, new Rect(0, 0, w - 16, removedPackages.Count * 65));
            try
            {
                int first = Mathf.Max(0, (int)(addScroll.y / 65));
                for (int i = first; i < removedPackages.Count && i * 65 < addScroll.y + viewport.height; i++)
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
            finally { EndSmoothScrollView(); }
        }

        private void AddSplitReleaseFiles(DllPackage.ArchiveLayout package, List<DialogRow> details)
        {
            if (package?.SplitRelease != true) return;
            details.Add(new DialogRow("Release files", Heading: true));
            foreach (var file in package.Files)
                details.Add(new DialogRow("Mods/" + file.Relative, "SHA-256 verified", Green));
        }

        private void DrawInstallReview()
        {
            var review = installReview ??= BuildInstallReview();
            var close = closeInstallReview ??= () => ShowAdd(reviewReturn);
            bool failed = addLoading.Phase == LoadingPhase.Failed;
            DrawDialog(review.Title, review.Details, review.Notices, ref addScroll,
                addBusy ? "Checking staged files..." : failed ? "Close" : review.Confirmation, false,
                addBusy || failed ? null : close, failed ? close : confirmInstallReview ??= QueueInstall,
                confirmBusy: addBusy);
        }

        private InstallReviewContent BuildInstallReview()
        {
            var item = draftInstall;
            bool restoring = item.Origin == "Local backup";
            var packages = draftPlan?.Items ?? new List<InstallDraft> { item };
            bool localFile = item.SelectedFile != null;
            bool review = packages.Exists(candidate =>
                candidate.CatalogPreviewTag != null || candidate.Identity.RuntimeWarnings != null || candidate.ReviewedExpectedVersion != null ||
                candidate.RequiresDlc ||
                RequiresPackageReview(candidate.MissingPublishedChecksum, candidate.TestedLoader));
            var details = new List<DialogRow>
            {
                new("Source", localFile ? "Local file" : item.Origin),
                new("Target", item.Identity.Plugin ? "Plugins/" + item.File :
                    item.Package == null ? "Mods/" + item.File : item.Package.Flat ? "Mods/" : "Mods/" + item.Package.Folder + "/"),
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
            if (!review && !localFile && item.ReleaseAsset != null && !restoring && item.Package?.SplitRelease != true)
                details.Add(new DialogRow(item.Package?.Content != null ? "Published ModComponent checksum" : item.RemoteArchive ? "Published ZIP checksum" : "Published DLL checksum", "Verified", Green));
            if (item.CatalogGameStatus != null)
                details.Add(new DialogRow("Catalog game compatibility",
                    CatalogCompatibility.Display(item.CatalogGameStatus, ReleaseChecks.GameVersion),
                    CompatibilityColor(item.CatalogGameStatus)));
            if (item.Package != null)
            {
                details.Add(new DialogRow(item.Package.Content != null ? "ModComponent file" : "Main DLL", item.Package.Main));
                details.Add(new DialogRow("Package files", item.Package.Files.Count.ToString()));
                if (item.Package.Variant != null)
                    details.Add(new DialogRow("Installation variant", DllPackage.VariantLabel(item.Package.Variant)));
                if (item.Package.AdoptExistingPath != null)
                    details.Add(new DialogRow("Import", "Keep the verified file in its current location"));
            }
            if (draftPlan != null)
            {
                details.Add(new DialogRow("Installation Plan", Heading: true));
                foreach (var dependency in draftPlan.Items)
                    if (dependency.ReplacedDependency is ModRow replaced)
                        details.Add(new DialogRow(dependency.Identity.Name,
                            $"Update v{replaced.Version} → v{dependency.Identity.Version}", Green, Divider: true));
                    else if (!review && !localFile)
                        details.Add(new DialogRow(dependency.Identity.Name, "Install v" + dependency.Identity.Version +
                            (dependency.Identity.Plugin ? " / Plugins" : ""), Green, Divider: true));
                foreach (var dependency in draftPlan.Enable)
                    details.Add(new DialogRow(dependency.Name, "Enable", Green, Divider: true));
                foreach (var dependency in draftPlan.AlreadyInstalled)
                    details.Add(new DialogRow(dependency, "Already installed", Green, Divider: true));
                foreach (var dependency in draftPlan.AlreadyQueued)
                    details.Add(new DialogRow(dependency, "Already queued", Green, Divider: true));
            }
            foreach (var candidate in packages) AddSplitReleaseFiles(candidate.Package, details);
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
                if (candidate.OriginalReleaseTag is string originalTag)
                    details.Add(new DialogRow("GitHub release tag", originalTag));
                if (candidate.Components != null)
                    foreach (var component in candidate.Components)
                        details.Add(new DialogRow(component.File + " version", component.Version ?? "Not specified"));
                if (candidate.HashSource is string hashSource)
                    details.Add(new DialogRow("Package SHA-256 source", hashSource switch
                    {
                        "catalogSha256" => "Central catalog",
                        "publisherSha256" => "Publisher checksum",
                        _ => "GitHub asset digest"
                    }));
                AddDlcReview(candidate.Identity.Name, candidate.RequiresDlc, warnings);
            }
            foreach (var candidate in packages)
                if (candidate.CatalogPreviewTag is string tag)
                {
                    details.Add(new DialogRow(candidate.Identity.Name + " GitHub release", tag, Pending));
                    warnings.Add(new DialogNotice("This is a pre-release. Installing it does not enable pre-release updates.", Pending));
                }
            if (packages.Exists(candidate => candidate.CatalogGameStatus is not ("Working" or "Still Working")))
                warnings.Add(new DialogNotice("Game compatibility is unconfirmed for one or more packages.", Pending));
            warnings.Add(new DialogNotice("Files change when you restart or quit the game.", Pending));
            return new(review || localFile ? "Package Verification" : restoring ? "Review Restoration" : "Review Installation",
                details, warnings.ToArray(), review ? "Install Anyway" : restoring ? "Confirm Restore" : "Confirm Installation");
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
                !CatalogCompatibility.SameTestedLoaderRelease(testedLoader, ReleaseChecks.LoaderVersion);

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
            details.Add(new DialogRow("Last Tested MelonLoader", DisplayTestedMelonLoaderVersion(testedLoader)));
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
            if (!CanUninstallPackage(row) && !IsRemovalQueued(row)) return;
            float x = popup.x + 26, w = popup.width - 52, y = popup.yMax - 53;
            Rule(x, y, w);
            if (IsRemovalQueued(row))
            {
                Text(new Rect(x, y + 5, w - 115, 36), PendingLabel("Uninstall"), 18, Pending);
                if (CancelButton(new Rect(popup.xMax - 109, y + 5, 85, 36))) CancelRemoval(row);
                return;
            }
            float center = popup.center.x;

            if (Control(new Rect(center - 106, y + 5, 212, 36), "Uninstall Mod", RemoveColor, !Busy(row) && !IsRowPendingRestart(row),
                trash: true, destructive: true))
            {
                try { BeginUninstallReview(row); }
                catch (Exception error) { connectionMessage = OperationError(error); }
            }
        }

        private void BeginUninstallReview(ModRow row)
        {
            removalReview = DllPackage.ReadDependencies(rows, DependencyEntries).DependentsInRemovalOrder(row);
            confirmRemoval = row;
            ShowAdd(AddPage.Uninstall);
            if (removalReview.Count == 0) OpenUninstallConfirmation(removeDependents: false);
        }

        private void DrawUninstallReview()
        {
            var row = confirmRemoval;
            if (row == null) return;
            if (removalConfirmation is { } plan)
            {
                DrawUninstallConfirmation(plan);
                return;
            }

            var details = new List<DialogRow> { new(row.Name, row.Version, Divider: true), new("Dependent Mods", Heading: true) };
            foreach (var item in removalReview)
                details.Add(new DialogRow(item.Name, IsRemovalQueued(item) ? "Already queued for uninstall" :
                    IsEnabled(item) ? "Enabled" : "Disabled", Divider: true));
            details.Add(new DialogRow("Uninstalling only this mod will disable any enabled dependents.", Tint: Muted));
            DrawDialog("Review Uninstallation", details, Array.Empty<DialogNotice>(), ref addScroll, null,
                false, BackFromUninstall, null, extraActions: new (string, Action)[]
                {
                    ("Uninstall with Dependent Mods", () => OpenUninstallConfirmation(removeDependents: true)),
                    ("Uninstall Only This Mod", () => OpenUninstallConfirmation(removeDependents: false))
                }, inlinePrimaryActions: true);
        }

        private void DrawUninstallConfirmation(RemovalPlan plan)
        {
            var details = new List<DialogRow>
            {
                new("Mods to Uninstall", Tint: RemoveColor, Heading: true),
                new(plan.Root.Name, Tint: RemoveColor, Divider: true)
            };
            if (plan.RemoveDependents)
                foreach (var dependent in plan.Dependents)
                    details.Add(new DialogRow(IsRemovalQueued(dependent) ? AlreadyQueuedRemoval(dependent, true) :
                        dependent.Name, Tint: RemoveColor, Divider: true));
            else if (plan.Dependents.Count > 0)
            {
                details.Add(new DialogRow("Mods to Disable", Tint: Pending, Heading: true));
                foreach (var dependent in plan.Dependents)
                    details.Add(new DialogRow(dependent.Name, Tint: Pending, Divider: true));
            }

            if (linkedRemovalConfirmation.Count > 0)
            {
                bool listed = false;
                foreach (var group in linkedRemovalConfirmation)
                    foreach (var action in group.Actions)
                    {
                        if (action.Key == plan.Root || plan.Dependents.Contains(action.Key)) continue;
                        if (!listed) details.Add(new DialogRow("Other Linked Queued Changes", Heading: true));
                        listed = true;
                        details.Add(new DialogRow(AlreadyQueuedRemoval(action.Key, action.Value),
                            Tint: action.Value ? RemoveColor : Pending, Divider: true));
                    }
                details.Add(new DialogRow("Cancelling any linked change cancels the whole group.", Tint: Muted));
            }

            string error = PendingUninstallConflict(plan.Root, removalReview, plan.RemoveDependents) ?? removalReviewError;
            if (error != null)
                details.Add(new DialogRow(error, Tint: ErrorColor));
            else if (removalReviewNotice != null)
                details.Add(new DialogRow(removalReviewNotice, Tint: Pending));
            DrawDialog("Confirm Uninstallation", details,
                new[] { new DialogNotice("Files change when you quit or use Restart Game.", Pending),
                    new DialogNotice("Uninstalled packages can be restored from backups.", Green, Shield: true) },
                ref addScroll, "Confirm Uninstall", true, BackFromUninstall, () => QueueReviewedRemoval(plan.Root),
                cancelLabel: "Back", confirmEnabled: error == null);
        }

        private void BackFromUninstall()
        {
            if (removalConfirmation != null && removalReview.Count > 0 && rows.Contains(confirmRemoval))
            {
                try
                {
                    removalReview = DllPackage.ReadDependencies(rows, DependencyEntries).DependentsInRemovalOrder(confirmRemoval);
                    if (removalReview.Count > 0)
                    {
                        removalConfirmation = null;
                        linkedRemovalConfirmation = null;
                        removalReviewError = removalReviewNotice = null;
                        addScroll = default;
                        return;
                    }
                }
                catch (Exception error) { connectionMessage = OperationError(error); }
            }
            ShowAdd(AddPage.Closed);
        }

        private bool CanUninstallPackage(ModRow row, bool recheckOwnership = false) => !IsManager(row) &&
            !row.ComponentActivationMismatch && !row.HasUnverifiedGeneratedComponents &&
            (row.ManagedFlatPackage || row.HasGeneratedComponents || CanManage(row, recheckOwnership));

        private static RemovalPlan CreateRemovalPlan(ModRow root, List<ModRow> ordered, bool removeDependents) =>
            new(root, removeDependents ? ordered : ordered.FindAll(IsEnabled), removeDependents);

        private static string AlreadyQueuedRemoval(ModRow row, bool remove) =>
            row.Name + (remove ? " (already queued for uninstall)" : " (already queued to disable)");

        private void OpenUninstallConfirmation(bool removeDependents)
        {
            removalConfirmation = CreateRemovalPlan(confirmRemoval, removalReview, removeDependents);
            linkedRemovalConfirmation = LinkedRemovalGroups(removalConfirmation);
            removalReviewError = removalReviewNotice = null;
            addScroll = default;
            if (PendingUninstallConflict(confirmRemoval, removalReview, removeDependents) != null) return;
            try { ValidateUninstallConfirmation(removalConfirmation, DependencyEntries); }
            catch (Exception error) { removalReviewError = FriendlyError(error); }
        }

        private List<QueuedRemovalGroup> LinkedRemovalGroups(RemovalPlan plan)
        {
            var groups = new List<QueuedRemovalGroup>();
            if (plan.RemoveDependents)
                foreach (var dependent in plan.Dependents)
                    if (removalPlans.TryGetValue(dependent, out var group) && group.Actions[dependent] && !groups.Contains(group))
                        groups.Add(group);
            return groups;
        }

        private string PendingUninstallConflict(ModRow root, List<ModRow> dependents, bool removeDependents)
        {
            if (!rows.Contains(root)) return "The installed mod changed. Reopen the uninstall review.";
            if (unresolvedRecoveryPlan != null) return "Resolve the pending recovery before confirming an uninstall.";
            if (inventoryRefresh != null) return "Wait for package verification to finish.";
            if (Busy(root) || IsRowPendingRestart(root))
                return $"Resolve the pending change for {root.Name} before queuing this uninstall.";
            foreach (var dependent in dependents)
            {
                if (!rows.Contains(dependent)) return "A dependent mod changed. Go back and review the uninstall.";
                if (Busy(dependent) || HasNonRemovalPendingRestart(dependent) ||
                    removalPlans.ContainsKey(dependent) && !(removeDependents && IsRemovalQueued(dependent)))
                    return $"Resolve the pending change for {dependent.Name} before queuing this uninstall.";
            }
            return null;
        }

        private void ValidateUninstallConfirmation(RemovalPlan plan, List<ReleaseChecks.Entry> catalogEntries)
        {
            EnsureNoPendingTransaction();
            ValidateRemovalPlan(plan);
            if (newInstalls.Count == 0 && staged.Count == 0 && transferDependencyPlans.Count == 0) return;
            var pending = PendingInstallInventory();
            var graph = DllPackage.ReadDependencies(pending, catalogEntries);
            foreach (var dependent in graph.DependentsInRemovalOrder(plan.Root))
                if (IsEnabled(dependent) && !rows.Contains(dependent))
                    throw new IOException($"The pending package {dependent.Name} requires {plan.Root.Name} or one of its dependent mods. Resolve that change before confirming.");
        }

        private void ValidateRemovalPlan(RemovalPlan plan, bool recheckOwnership = false)
        {
            Check(plan.Root);
            foreach (var dependent in plan.Dependents) Check(dependent);

            void Check(ModRow row)
            {
                if (plan.Removes(row) ? !CanUninstallPackage(row, recheckOwnership) : !CanMoveActivation(row))
                {
                    var action = plan.Removes(row) ? "uninstall" : "disable";
                    throw new IOException($"Mod Manager cannot safely {action} {row.Name}. Review that package before continuing.");
                }
            }
        }

        private void QueueReviewedRemoval(ModRow row)
        {
            var approved = removalConfirmation;
            if (addPage != AddPage.Uninstall || approved == null || approved.Root != row) return;
            try
            {
                string conflict = PendingUninstallConflict(row, removalReview, approved.RemoveDependents);
                if (conflict != null) throw new IOException(conflict);
                var catalogEntries = DependencyEntries;
                var graph = DllPackage.ReadDependencies(rows, catalogEntries);
                var current = graph.DependentsInRemovalOrder(row);
                var plan = CreateRemovalPlan(row, current, approved.RemoveDependents);
                var linkedGroups = LinkedRemovalGroups(plan);
                if (!new HashSet<ModRow>(removalReview).SetEquals(current) ||
                    !new HashSet<ModRow>(approved.Dependents).SetEquals(plan.Dependents) ||
                    !new HashSet<QueuedRemovalGroup>(linkedRemovalConfirmation).SetEquals(linkedGroups))
                {
                    removalReview = current;
                    OpenUninstallConfirmation(approved.RemoveDependents);
                    removalReviewNotice = "The affected mods or linked queue changed. Review the updated list before confirming.";
                    return;
                }
                ValidateUninstallConfirmation(plan, catalogEntries);
                var requests = new List<RemovalPlan>();
                foreach (var group in linkedGroups)
                    foreach (var request in group.Requests) requests.Add(RecheckRemovalPlan(graph, request));
                requests.Add(plan);
                var merged = new QueuedRemovalGroup(requests);
                foreach (var member in merged.Actions.Keys) removalPlans[member] = merged;
                LoggerInstance.Msg($"Queued uninstall of {row.Name} with {plan.Dependents.Count} dependent mods to " +
                    (plan.RemoveDependents ? "uninstall." : "disable."));
                history = null;
                RefreshInventory();
                ShowAdd(AddPage.Closed);
            }
            catch (Exception error) { removalReviewError = FriendlyError(error); }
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
