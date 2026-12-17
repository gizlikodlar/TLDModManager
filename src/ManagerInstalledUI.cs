using System;
using System.Collections.Generic;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private const int InstalledSearchField = 4;
        private const float InstalledTabsTopSpacing = 42;
        private const float InstalledHeaderHeight = 208 + InstalledTabsTopSpacing;
        private const float StatusMenuPitch = 34;
        private readonly record struct InstalledItem(ModRow Row, string[] Categories, string VersionText,
            float VersionWidth, Texture2D Icon);
        private readonly List<InstalledItem> installedItems = new();
        private readonly HashSet<ModRow> checkedWithoutSource = new();
        private readonly List<InstalledItem> installedView = new();
        private List<ModRow> indexedRows;
        private List<ReleaseChecks.Entry> indexedCatalog;
        private InstalledCategories categoryIndex;
        private Dictionary<string, Texture2D> categoryIcons;
        private bool installedSourcesChanged;
        private bool installedFilterChanged;
        private string installedSearch = "";
        private string installedCategory;
        private enum InstalledMenu { Closed, Status, Category }
        private InstalledMenu installedMenu;
        private string[] installedCategoryChoices = { "All Categories" };
        private Vector2 installedCategoryScroll;
        private GUIStyle installedTitleStyle;
        private GUIStyle installedVersionStyle;
        private enum InstalledStatusFilter { All, Updates, Pending, Enabled, Disabled, Failed }
        private static readonly string[] InstalledStatusLabels =
            { "Installed", "Updates Available", "Pending Restart", "Enabled", "Disabled", "Failed" };
        private InstalledStatusFilter installedStatus;
        private int installedStatusFrame = -1;

        private void RefreshInstalledView()
        {
            if (indexedRows != rows || indexedCatalog != compatibilityEntries || installedSourcesChanged)
            {
                if (indexedCatalog != compatibilityEntries)
                {
                    indexedCatalog = compatibilityEntries;
                    categoryIndex = new InstalledCategories(indexedCatalog);
                }
                indexedRows = rows;
                installedSourcesChanged = false;
                installedItems.Clear();
                var categories = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var row in rows)
                {
                    sources.TryGetValue(row, out var source);
                    var values = categoryIndex.Get(row, source.Repository);
                    var (_, icon) = InstalledCategories.Primary(values);
                    if (values.Length == 0) categories.Add(InstalledCategories.Uncategorised);
                    else categories.UnionWith(values);
                    string version = string.IsNullOrEmpty(row.Version) ? "Unknown" : "v" + row.Version;
                    noteMeasure.text = version;
                    installedVersionStyle ??= new GUIStyle(LabelStyle(17, false, TextAnchor.MiddleLeft)) { wordWrap = false };
                    float versionWidth = installedVersionStyle.CalcSize(noteMeasure).x + 2;
                    installedItems.Add(new InstalledItem(row, values, version, versionWidth, categoryIcons[icon]));
                }
                if (installedCategory != null && !categories.Contains(installedCategory)) installedCategory = null;
                installedCategoryChoices = new string[categories.Count + 1];
                installedCategoryChoices[0] = "All Categories";
                categories.CopyTo(installedCategoryChoices, 1);
                installedFilterChanged = true;
            }
            if (!installedFilterChanged &&
                (installedStatus == InstalledStatusFilter.All || installedStatusFrame == Time.frameCount)) return;
            installedFilterChanged = false;
            installedStatusFrame = Time.frameCount;
            installedView.Clear();
            string search = installedSearch.Trim();
            foreach (var item in installedItems)
                if (InstalledCategories.Matches(item.Row, item.Categories, search, installedCategory) &&
                    MatchesInstalledStatus(item.Row))
                    installedView.Add(item);
        }

        private bool MatchesInstalledStatus(ModRow row) => MatchesInstalledStatus(row, installedStatus);

        private bool MatchesInstalledStatus(ModRow row, InstalledStatusFilter filter) => filter switch
        {
            InstalledStatusFilter.Updates => !IsRowPendingRestart(row) &&
                releases.TryGetValue(row, out var info) && info.Status == ReleaseStatus.Available,
            InstalledStatusFilter.Pending => IsRowPendingRestart(row),
            InstalledStatusFilter.Enabled => row.State is ModState.Enabled or ModState.UpdateAvailable,
            InstalledStatusFilter.Disabled => row.State == ModState.Disabled,
            InstalledStatusFilter.Failed => row.State == ModState.FailedToLoad || rowMessages.ContainsKey(row) ||
                (sourceErrors.TryGetValue(row, out var error) && !ReleaseChecks.IsDiscoveryStatus(error)) ||
                (transfers.TryGetValue(row, out var transfer) && transfer.Phase == TransferPhase.Failed),
            _ => true
        };

        private bool IsRowPendingRestart(ModRow row) =>
            removalPlans.ContainsKey(row) || HasNonRemovalPendingRestart(row);

        private bool HasNonRemovalPendingRestart(ModRow row) =>
            row.State == ModState.PendingRestart || staged.ContainsKey(row) || HasQueuedRepair(row) ||
            IsPendingPreview(row) || QueuedDependencyEnable(row) || newInstalls.Exists(item => item.ReplacedDependency == row);

        private void DrawPanel(Rect panel, float contentHeight)
        {
            Rounded(panel, Surface, Border, 23);
            DrawHolidaySnow(panel, 23);
            var inner = new Rect(Inset, 0, panel.width - Inset * 2, panel.height);
            var statusAnchor = DrawInstalledHeader(inner);
            var filters = new Rect(inner.x, 147 + InstalledTabsTopSpacing, inner.width, 48);
            var category = new Rect(filters.xMax - 199, filters.y, 199, filters.height);
            var search = new Rect(filters.x, filters.y, category.x - filters.x - 13, filters.height);
            DrawInstalledFilters(search, category);

            var list = new Rect(inner.x, InstalledHeaderHeight, inner.width, panel.height - PanelChrome);
            if (installedView.Count == 0)
                DrawLoadingState(list, inventoryError != null ? LoadingState.Failed :
                    inventoryRefresh != null ? inventoryLoading : LoadingState.Complete(empty: true),
                    "Loading installed mods...", rows.Count == 0 ? "No installed mods found." : "No mods match these filters.",
                    inventoryError);
            else if (inventoryError != null)
                Text(new Rect(list.x + 12, list.y + 8, list.width - 22, 40), inventoryError, 20, ErrorColor);
            DrawInstalledRows(list, contentHeight);
            DrawInstalledFooter(panel, list.yMax);
            if (installedMenu == InstalledMenu.Status) DrawInstalledStatusMenu(statusAnchor, category);
            else if (installedMenu == InstalledMenu.Category) DrawInstalledCategories(category, statusAnchor, list.yMax);
        }

        private string InstalledFilterLabel(InstalledStatusFilter filter)
        {
            int count = 0;
            foreach (var row in rows)
                if (MatchesInstalledStatus(row, filter) &&
                    (filter != InstalledStatusFilter.All || row.State != ModState.PendingRestart))
                    count++;
            return $"{InstalledStatusLabels[(int)filter]} ({count})";
        }

        private Color InstalledFilterColor(InstalledStatusFilter filter) => filter switch
        {
            InstalledStatusFilter.Updates => UpdateBlue,
            InstalledStatusFilter.Pending => Pending,
            InstalledStatusFilter.Enabled => SuccessColor,
            InstalledStatusFilter.Disabled or InstalledStatusFilter.Failed => ErrorColor,
            _ => Ink
        };

        private void DrawInstalledStatusMenu(Rect anchor, Rect category)
        {
            var box = new Rect(anchor.x, anchor.yMax + 5, 264, InstalledStatusLabels.Length * StatusMenuPitch + 10);
            if (DismissInstalledMenu(box, anchor, category)) return;
            Rounded(box, Surface, Border, 8);
            for (int i = 0; i < InstalledStatusLabels.Length; i++)
            {
                var filter = (InstalledStatusFilter)i;
                var rect = new Rect(box.x + 5, box.y + 5 + i * StatusMenuPitch, box.width - 10, StatusMenuPitch - 3);
                bool selected = installedStatus == filter;
                if (selected || rect.Contains(Event.current.mousePosition))
                    Rounded(rect, selected ? Palette.AccentFill : Palette.Hover, selected ? Green : Border, 6);
                string label = InstalledFilterLabel(filter);
                Text(new Rect(rect.x + 12, rect.y, rect.width - 24, rect.height), label, 17, InstalledFilterColor(filter), selected);
                if (!Click(rect, InstalledStatusLabels[i])) continue;
                if (installedStatus != filter) installedSearch = "";
                installedStatus = filter;
                installedFilterChanged = true;
                installedMenu = InstalledMenu.Closed;
                scroll.y = 0;
            }
        }

        private Rect DrawInstalledHeader(Rect area)
        {
            float x = area.x, right = area.xMax, w = area.width;
            const float buttonHeight = 42, gap = 8, githubWidth = 177, newsWidth = 132;
            const float toolbarWidth = buttonHeight * 3 + gap * 4 + githubWidth + newsWidth;
            float toolbar = right - toolbarWidth;
            Icon(treeIcon, new Rect(x + 4, 24, 48, 48), Green);
            float titleX = x + 62;
            noteMeasure.text = versionLabel;
            float versionWidth = LabelStyle(15, false, TextAnchor.MiddleLeft).CalcSize(noteMeasure).x + 4;
            noteMeasure.text = "TLD Mod Manager";
            float available = toolbar - titleX - versionWidth - 12;
            int titleSize = 28;
            float titleWidth = LabelStyle(titleSize, true, TextAnchor.MiddleLeft).CalcSize(noteMeasure).x + 5;
            if (titleWidth > available)
            {
                titleSize = Math.Max(14, (int)(titleSize * available / titleWidth) - 1);
                titleWidth = LabelStyle(titleSize, true, TextAnchor.MiddleLeft).CalcSize(noteMeasure).x + 5;
            }
            Text(new Rect(titleX, 23, titleWidth, 34), "TLD Mod Manager", titleSize, Ink, true,
                alignment: TextAnchor.LowerLeft);
            Text(new Rect(titleX + titleWidth + 6, 23, versionWidth, 34), versionLabel, 15, Muted,
                alignment: TextAnchor.LowerLeft);
            Text(new Rect(titleX, 56, toolbar - titleX, 24), "The Long Dark - Mod Management", 17, Muted);
            var news = new Rect(toolbar + buttonHeight + gap, 29, newsWidth, buttonHeight);
            var github = new Rect(news.xMax + gap, 29, githubWidth, buttonHeight);
            var settings = new Rect(github.xMax + gap, 29, buttonHeight, buttonHeight);
            var close = new Rect(settings.xMax + gap, 29, buttonHeight, buttonHeight);
            bool enabled = MainControlsEnabled;
            DrawNotificationBell(new Rect(toolbar, 29, buttonHeight, buttonHeight), enabled);
            if (Control(news, "What's New", Ink, enabled, size: 17, icon: newsIcon)) OpenGlobalPage(GlobalPage.News);
            if (unreadNews) Rounded(new Rect(news.xMax - 7, news.y - 3, 10, 10), Green, Surface, 5);
            DrawGitHubHeader(github, enabled);
            if (enabled && HeaderIcon(settings, settingsIcon, "Global Settings"))
                OpenGlobalPage(GlobalPage.Settings);
            else if (!enabled) DrawHeaderMark(settings, settingsIcon);
            if (enabled && HeaderIcon(close, addMenuClose, "Close Mod Manager"))
                SetOpen(false);
            else if (!enabled) DrawHeaderMark(close, addMenuClose);

            var tabs = new Rect(x, 90 + InstalledTabsTopSpacing, w, 45);
            Rounded(tabs, Palette.Row, Border, 10);
            var active = new Rect(x + 4, tabs.y + 4, w * .49f, 37);
            bool statusHover = !ModalOpen && active.Contains(Event.current.mousePosition);
            Rounded(active, statusHover || installedMenu == InstalledMenu.Status ? Palette.AccentHover : Palette.AccentFill, Green, 8);
            Icon(stackIcon, new Rect(active.x + 15, active.center.y - 10, 20, 20), Green);
            string title = InstalledFilterLabel(installedStatus);
            Text(new Rect(active.x + 46, active.y, active.width - 82, active.height), title,
                installedStatus == InstalledStatusFilter.All ? 21 : 18, InstalledFilterColor(installedStatus), true);
            Icon(categoryChevron, new Rect(active.xMax - 27, active.center.y - 8, 16, 16), Ink);
            if (!ModalOpen && Click(active, "Filter installed mods by status")) ToggleInstalledMenu(InstalledMenu.Status);
            var browse = new Rect(active.xMax + 9, active.y, tabs.xMax - active.xMax - 13, active.height);
            if (Control(browse, "Browse Mods", Ink, MainControlsEnabled, size: 20, icon: downloadIcon))
            {
                ShowAdd(AddPage.Catalog);
                SelectBrowseSource(selectedSource);
            }
            return active;
        }

        private void DrawHeaderMark(Rect area, Texture2D icon)
        {
            Rounded(area, ChipColor, Border, 8);
            Icon(icon, new Rect(area.center.x - 11, area.center.y - 11, 22, 22), Muted);
        }

        private void DrawInstalledFilters(Rect search, Rect category)
        {
            if (repositoryField == InstalledSearchField && Event.current.type == EventType.MouseDown &&
                !search.Contains(Event.current.mousePosition)) repositoryField = 0;
            if (installedMenu == InstalledMenu.Closed)
            {
                string value = RepositoryField(InstalledSearchField, search, installedSearch, 96, "Search installed mods...", 41,
                    focusOnTyping: open && MainControlsEnabled);
                if (value != installedSearch)
                {
                    installedSearch = value;
                    installedFilterChanged = true;
                    scroll.y = 0;
                }
            }
            else
            {
                Rounded(search, ChipColor, Border, 9);
                Text(new Rect(search.x + 41, search.y, search.width - 48, search.height),
                    installedSearch.Length == 0 ? "Search installed mods..." : installedSearch, 18, Muted);
            }
            Icon(addMenuIcons[2], new Rect(search.x + 13, search.center.y - 10, 20, 20), Muted);
            bool hover = !ModalOpen && category.Contains(Event.current.mousePosition);
            Rounded(category, hover || installedMenu == InstalledMenu.Category ? Palette.Hover : ChipColor, Border, 9);
            Text(new Rect(category.x + 12, category.y, category.width - 39, category.height),
                installedCategory ?? "All Categories", 18, Ink);
            Icon(categoryChevron, new Rect(category.xMax - 27, category.center.y - 8, 16, 16), Muted);
            if (!ModalOpen && Click(category, "Filter installed mods by category")) ToggleInstalledMenu(InstalledMenu.Category);
        }

        private void ToggleInstalledMenu(InstalledMenu menu)
        {
            installedMenu = installedMenu == menu ? InstalledMenu.Closed : menu;
            repositoryField = 0;
            installedCategoryScroll = default;
        }

        private bool DismissInstalledMenu(Rect box, Rect anchor, Rect otherAnchor)
        {
            var evt = Event.current;
            var pointer = evt.mousePosition;
            if (evt.type != EventType.MouseDown || box.Contains(pointer) ||
                anchor.Contains(pointer) || otherAnchor.Contains(pointer)) return false;
            installedMenu = InstalledMenu.Closed;
            evt.Use();
            return true;
        }

        private void DrawInstalledRows(Rect list, float contentHeight)
        {
            float max = Mathf.Max(0, contentHeight - list.height);
            if (MainControlsEnabled)
            {
                var evt = Event.current;
                bool wheel = max > 0 && evt.type == EventType.ScrollWheel && list.Contains(evt.mousePosition) && evt.delta.y != 0;
                scroll.y = StepScroll(ScrollSurface.Installed, scroll.y, max, wheel ? evt.delta.y * 45 : 0);
                if (wheel) evt.Use();
                if (max > 0)
                {
                    float animated = scroll.y;
                    scroll.y = GUI.VerticalSlider(new Rect(list.xMax - 6, list.y + 3, 6, list.height - 6),
                        animated, 0, max, scrollTrack, scrollThumb);
                    if (scroll.y != animated) wheelMotion[(int)ScrollSurface.Installed] = default;
                }
            }
            else scroll.y = Mathf.Clamp(scroll.y, 0, max);

            GUI.BeginGroup(list);
            try
            {
                int first = (int)(scroll.y / RowPitch);
                for (int i = first; i < installedView.Count; i++)
                {
                    float y = i * RowPitch - scroll.y;
                    if (y >= list.height) break;
                    DrawInstalledRow(installedView[i], new Rect(0, y, list.width - 11, RowPitch - 5), list);
                }
            }
            finally { GUI.EndGroup(); }
        }

        private void DrawInstalledRow(InstalledItem item, Rect area, Rect list)
        {
            var row = item.Row;
            releases.TryGetValue(row, out var release);
            var (status, color) = InstalledVersionStatus(row);
            if (row.State == ModState.PendingRestart) status = "Awaiting installation";
            if (row.State == ModState.FailedToLoad) { status = "Failed to load"; color = ErrorColor; }
            if (row.PackageIntegrity?.CanRepair == true) { status = row.PackageIntegrity.Label; color = Pending; }

            bool hover = MainControlsEnabled && area.Contains(Event.current.mousePosition);
            Rounded(area, hover ? Palette.Hover : Palette.Row, Border, 10);
            var tile = new Rect(11, area.center.y - 31, 62, 62);
            Rounded(tile, ChipColor, Border, 10);
            Icon(item.Icon, new Rect(tile.x + 13, tile.y + 13, 36, 36), Muted);
            var track = new Rect(area.xMax - 115, area.center.y - 16.5f, 60, 33);
            float textRight = (row.State == ModState.PendingRestart ? area.xMax : track.x) - 12;
            var title = new Rect(88, area.y + 9, textRight - 88, 51);
            installedTitleStyle ??= new GUIStyle(LabelStyle(23, true, TextAnchor.UpperLeft)) { wordWrap = true };
            installedTitleStyle.normal.textColor = Ink;
            GUI.Label(title, row.Name ?? row.File ?? "Unknown mod", installedTitleStyle);
            float versionSpace = Mathf.Max(0, textRight - title.x - 220);
            var version = new Rect(title.x, area.y + 60, Mathf.Min(item.VersionWidth, versionSpace), 26);
            installedVersionStyle.normal.textColor = Muted;
            GUI.Label(version, item.VersionText, installedVersionStyle);
            var inline = new Rect(version.xMax + 12, version.y, textRight - version.xMax - 12, version.height);
            if (!DrawOperation(row, release, inline))
                DrawInlineStatus(ref inline, status, color);
            if (row.State == ModState.PendingRestart) return;
            DrawToggle(row, track);
            var manage = new Rect(area.xMax - 45, area.center.y - 20, 39, 40);
            if (MainControlsEnabled && manage.Contains(Event.current.mousePosition))
                Rounded(manage, ChipColor, Border, 6);
            Icon(addMenuChevron, new Rect(manage.center.x - 9, manage.center.y - 9, 18, 18), Ink);
            if (MainControlsEnabled && Click(manage, "Manage Mod"))
                OpenHistory(row, Logical(RevealedPanel()).position + new Vector2(list.x + manage.x, list.y + manage.y));
        }

        private void DrawInstalledCategories(Rect anchor, Rect statusAnchor, float bottom)
        {
            const float pitch = 31;
            float height = Mathf.Min(bottom - anchor.yMax - 8, installedCategoryChoices.Length * pitch + 6);
            var box = new Rect(anchor.x, anchor.yMax + 4, anchor.width, height);
            if (DismissInstalledMenu(box, anchor, statusAnchor)) return;
            if (height < pitch) return;
            Rounded(box, Surface, Border, 8);
            var view = new Rect(box.x + 3, box.y + 3, box.width - 6, box.height - 6);
            float width = view.width - (installedCategoryChoices.Length * pitch > view.height ? 16 : 0);
            installedCategoryScroll = BeginSmoothScrollView(ScrollSurface.InstalledCategories, view, installedCategoryScroll,
                new Rect(0, 0, width, installedCategoryChoices.Length * pitch));
            try
            {
                for (int i = 0; i < installedCategoryChoices.Length; i++)
                {
                    string value = i == 0 ? null : installedCategoryChoices[i];
                    if (!Control(new Rect(0, i * pitch, width, pitch - 2), installedCategoryChoices[i], Ink,
                        selected: value == installedCategory, size: 17)) continue;
                    if (installedCategory != value) installedSearch = "";
                    installedCategory = value;
                    installedFilterChanged = true;
                    installedMenu = InstalledMenu.Closed;
                    scroll.y = 0;
                }
            }
            finally { EndSmoothScrollView(); }
        }

        private void DrawInstalledFooter(Rect panel, float top)
        {
            float right = panel.xMax - Inset;
            Rule(Inset, top + 8, panel.width - 2 * Inset);
            int installedCount = rows.Count - PendingNewInstallCount;
            int updates = AvailableUpdateCount();
            string summary = CheckingForUpdates ? $"{installedCount} installed | Checking for updates..." :
                CheckedReleaseCount == 0 ? $"{installedCount} installed | 0 checked" :
                updates == 0 ? $"{installedCount} installed | {CheckedReleaseCount} checked" :
                $"{installedCount} installed | {updates} {(updates == 1 ? "update" : "updates")} available";
            Icon(stackIcon, new Rect(Inset, top + 26, 22, 22), Green);
            Text(new Rect(Inset + 33, top + 16, panel.width - 456, 40), summary, 19, Muted);
            var refresh = new Rect(right - 222, top + 19, 40, 37);
            if (MainControlsEnabled && HeaderIcon(refresh, refreshIcon, "Check for updates")) StartReleaseCheck();
            else if (!MainControlsEnabled) DrawHeaderMark(refresh, refreshIcon);
            var add = AddButtonRect(panel);
            if (Control(add, "+ Add Mod", Green, MainControlsEnabled, primary: true, size: 19)) ShowAdd(AddPage.Menu);

            int previews = LauncherNotifications().Pending;
            if (Control(new Rect(right - 382, top + 19, 150, 37), "Verify Packages", Ink,
                MainControlsEnabled && inventoryRefresh == null && !PreparingOperations, size: 17))
                RequestInventoryRefresh(fullVerification: true);
            Icon(refreshIcon, new Rect(Inset, top + 75, 22, 22), previews == 0 ? Muted : Pending);
            Text(new Rect(Inset + 33, top + 64, panel.width - 405, 42),
                $"{previews} {(previews == 1 ? "change" : "changes")} pending restart", 18, previews == 0 ? Muted : Pending);
            if (ActionPill(new Rect(right - 316, top + 65, 143, 39), "Update All", HasUpdate())) UpdateAll();
            if (ActionPill(new Rect(right - 163, top + 65, 163, 39), "Restart Game",
                CanRequestRestart)) RestartGame();
        }
    }
}
