using System;
using System.Collections.Generic;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private static readonly string[] BrowseCompatibility = { "All Statuses", "Working", "Not Tested", "Not Working", "Unknown" };
        private static readonly string[] BrowseInstallation = { "All Mods", "Installed", "Not Installed" };
        private static readonly string[] BrowseAvailability = { "All Availability", "Installable", "Manual Installation Required" };
        private static readonly string[] BrowseSort = { "Name (A-Z)", "Name (Z-A)", "Recently Updated" };
        private readonly int[] browseSelections = { 0, 0, 0, (int)CatalogFilters.Sort.RecentlyUpdated, 0 };
        private int browseMenu = -1;
        private string browseCategory;
        private string[] browseCategories = { "All Categories" };
        private string[][] browseChoices;
        private readonly record struct BrowseItem(ReleaseChecks.Entry Entry, ModRow Local, bool Installed,
            bool Pending, bool FilterInstalled, string Unavailable, string Action, string Publisher, string Releases,
            string Summary, string Tested, string Dependencies);
        private readonly record struct BrowseRow(BrowseItem Item, float Top, float Height, float NameWidth,
            float NameHeight, float ActionWidth);
        private readonly List<BrowseItem> browseItems = new();
        private readonly List<BrowseRow> browseRows = new();

        private int FirstVisibleBrowseRow(float offset)
        {
            int first = 0, end = browseRows.Count;
            while (first < end)
            {
                int middle = first + (end - first) / 2;
                var row = browseRows[middle];
                if (row.Top + row.Height <= offset) first = middle + 1;
                else end = middle;
            }
            return first;
        }
        private List<ReleaseChecks.Entry> browseIndexedCatalog;
        private List<ModRow> browseIndexedInventory;
        private string browseIndexedGameVersion;
        private string browseLayoutSearch, browseLayoutCategory, browseCountText;
        private readonly int[] browseLayoutSelections = new int[5];
        private float browseLayoutWidth, browseListHeight;
        private GUIStyle browseNameStyle;
        private GUIContent browseMeasure;

        private void SetFilteredBrowseCatalog(List<ReleaseChecks.Entry> entries)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var categories = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            catalog = new();
            foreach (var entry in entries)
            {
                string key = CatalogKey(entry) + "|" + (string.IsNullOrEmpty(entry.File) ? entry.Name : "");
                if (string.IsNullOrWhiteSpace(entry.Name) || !keys.Add(key)) continue;
                catalog.Add(entry);
                if (entry.Categories != null) categories.UnionWith(entry.Categories);
            }
            var choices = new List<string> { "All Categories" };
            choices.AddRange(categories);
            if (browseCategory != null && !categories.Contains(browseCategory)) choices.Add(browseCategory);
            browseCategories = choices.ToArray();
            browseChoices = null;
            browseSelections[4] = browseCategory == null ? 0 :
                Array.FindIndex(browseCategories, name => string.Equals(name, browseCategory, StringComparison.OrdinalIgnoreCase));
            browseMenu = -1;
        }

        private string[][] BrowseChoices() =>
            browseChoices ??= new[] { BrowseCompatibility, BrowseInstallation, BrowseAvailability, BrowseSort, browseCategories };

        private void DrawBrowseFilters(float x, float y, float w, string[][] choices)
        {
            float width = (w - 24) / 3;
            for (int i = 0; i < choices.Length; i++)
            {
                var bounds = BrowseFilterRect(x, y, width, i);
                string label = choices[i][browseSelections[i]];
                float iconWidth = 12;
                if (Control(bounds, label, Ink, selected: browseMenu == i, size: 15))
                {
                    browseMenu = browseMenu == i ? -1 : i;
                    browseMenuScroll = Vector2.zero;
                }
                var mark = new Rect(bounds.xMax - 21, bounds.center.y - 6, iconWidth, iconWidth);
                Icon(addMenuChevron, mark, Muted);
            }
            if (Control(BrowseFilterRect(x, y, width, 5), "Reset Filters", Muted, size: 15, hoverColor: Green))
            {
                catalogSearch = "";
                Array.Clear(browseSelections, 0, browseSelections.Length);
                browseSelections[3] = (int)CatalogFilters.Sort.RecentlyUpdated;
                browseCategory = null;
                catalogScroll = Vector2.zero;
                browseMenu = -1;
            }
        }

        private static Rect BrowseFilterRect(float x, float y, float width, int index) =>
            new Rect(x + (index % 3) * (width + 12), y + (index / 3) * 31, width, 27);

        private Vector2 browseMenuScroll;

        private void DrawBrowseFilterMenu(float x, float y, float w, float bottom, string[][] choices)
        {
            if (browseMenu < 0) return;
            int menu = browseMenu;
            float width = (w - 24) / 3;
            Rect anchor = BrowseFilterRect(x, y, width, menu);
            var options = choices[menu];
            const float rowHeight = 29;
            float height = Mathf.Min(options.Length * rowHeight, bottom - y - 65);
            if (height < rowHeight) return;
            var area = new Rect(anchor.x, y + 62, anchor.width, height + 4);
            if (Event.current.type == EventType.MouseDown && !area.Contains(Event.current.mousePosition))
            {
                browseMenu = -1;
                Event.current.Use();
                return;
            }

            Rounded(area, ChipColor, Border, 6);
            var viewport = new Rect(area.x + 2, area.y + 2, area.width - 4, height);
            float contentWidth = viewport.width - (height < options.Length * rowHeight ? 16 : 0);
            browseMenuScroll = BeginSmoothScrollView(ScrollSurface.BrowseFilters, viewport, browseMenuScroll,
                new Rect(0, 0, contentWidth, options.Length * rowHeight));
            try
            {
                for (int i = 0; i < options.Length; i++)
                    if (Control(new Rect(0, i * rowHeight, contentWidth, rowHeight - 1), options[i], Ink,
                        selected: browseSelections[menu] == i, size: 15))
                    {
                        browseSelections[menu] = i;
                        if (menu == 4) browseCategory = i == 0 ? null : options[i];
                        catalogScroll = Vector2.zero;
                        browseMenu = -1;
                    }
            }
            finally { EndSmoothScrollView(); }
        }

        private bool CatalogInstallPending(ReleaseChecks.Entry entry) =>
            newInstalls.Exists(item => string.IsNullOrEmpty(entry.File)
                ? entry.MatchesNormalizedCatalogName(NormalizeCatalogName(item.Identity.Name))
                : SameName(item.ReleaseAsset ?? item.File, entry.File));

        private bool RefreshBrowseItems(string gameVersion)
        {
            if (browseIndexedCatalog == catalog && browseIndexedInventory == rows && browseIndexedGameVersion == gameVersion)
                return false;
            browseIndexedCatalog = catalog;
            browseIndexedInventory = rows;
            browseIndexedGameVersion = gameVersion;
            browseItems.Clear();
            foreach (var entry in catalog)
            {
                if (entry.CatalogError != null) continue;
                var local = rows.Find(row => MatchesCatalog(row, entry));
                bool queued = CatalogInstallPending(entry);
                bool uninstalling = local != null && IsRemovalQueued(local);
                bool pending = local?.State == ModState.PendingRestart || queued;
                bool installed = local != null && !pending;
                string unavailable = CatalogUnavailable(entry);
                string action = uninstalling ? PendingLabel("Uninstall") : pending ? PendingLabel("Install") :
                    installed ? "Installed" : entry.Blocked ? "Not Working" : unavailable != null ? "Unavailable" : "Install";
                string publisher = CatalogPublisherLink(entry);
                string releases = ReleaseChecks.PublisherReleases(entry);
                browseItems.Add(new BrowseItem(entry, local, installed, pending || uninstalling,
                    CatalogFilters.IsInstalled(local != null, queued, uninstalling), unavailable, action, publisher, releases,
                    BrowseSummary(entry), BrowseTestDetails(entry), "Dependencies: " +
                    (entry.Dependencies.Length == 0 ? "None listed" : string.Join(", ", entry.Dependencies))));
            }
            return true;
        }

        private static string BrowseSummary(ReleaseChecks.Entry entry) =>
            $"{entry.Author}  |  v{entry.Version}{(entry.Beta ? " (Prerelease)" : "")}  |  " +
            "ML " + ((entry.BuiltWithLoader ?? entry.LoaderReference) is string loader
                ? DisplayMelonLoaderVersion(loader) : "Not specified");

        private static string BrowseTestDetails(ReleaseChecks.Entry entry) =>
            CatalogCompatibility.ParseVersion(entry.Game) != null && entry.RecordedTestStatus is "Working" or "Not Working"
                ? $"Last tested: TLD {PresentCatalogVersion(entry.Game)}  |  {CatalogCompatibility.Display(entry.Status, ReleaseChecks.GameVersion)}"
                : entry.Status is "Not Tested" or "Not Working"
                    ? CatalogCompatibility.Display(entry.Status, ReleaseChecks.GameVersion) : null;

        private void DrawBrowseDetails(float x, float y, float width, ReleaseChecks.Entry entry,
            string summary, string tested, string dependencies, string publisher, string releases)
        {
            Text(new Rect(x, y, width, 25), summary, 16, Muted);
            if (tested != null)
                Text(new Rect(x, y + 25, width, 25), tested, 16, CompatibilityColor(entry.Status));
            else y -= 25;
            Text(new Rect(x, y + 50, width, 25), dependencies, 16, Muted);
            if (publisher == null) return;
            if (releases == null)
            {
                DrawPublisherLink(new Rect(x, y + 80, 210, 24), publisher, browse: true);
                return;
            }
            float readmeWidth = CatalogLinkLabelWidth("GitHub README") + 13;
            float gap = CatalogLinkLabelWidth("M  M") - CatalogLinkLabelWidth("MM");
            DrawPublisherLink(new Rect(x, y + 80, readmeWidth, 24), publisher, browse: true);
            DrawPublisherLink(new Rect(x + readmeWidth + gap, y + 80, 210, 24), releases, browse: true);
        }

        private void RefreshBrowseLayout(float width)
        {
            bool rebuild = RefreshBrowseItems(ReleaseChecks.GameVersion) ||
                browseLayoutWidth != width || browseLayoutSearch != catalogSearch || browseLayoutCategory != browseCategory;
            for (int i = 0; !rebuild && i < browseSelections.Length; i++)
                rebuild = browseSelections[i] != browseLayoutSelections[i];
            if (!rebuild) return;

            browseLayoutSamplePending = true;
            browseLayoutWidth = width;
            browseLayoutSearch = catalogSearch;
            browseLayoutCategory = browseCategory;
            browseSelections.CopyTo(browseLayoutSelections, 0);
            browseNameStyle ??= new GUIStyle(LabelStyle(21, true, TextAnchor.MiddleLeft)) { wordWrap = true };
            browseMeasure ??= new GUIContent();
            var actionStyle = LabelStyle(18, false, TextAnchor.MiddleCenter);
            browseMeasure.text = "Installed";
            float installedTextWidth = actionStyle.CalcSize(browseMeasure).x;
            var availability = (CatalogFilters.Availability)browseSelections[2];
            browseRows.Clear();
            foreach (var item in browseItems)
            {
                var entry = item.Entry;
                if (availability == CatalogFilters.Availability.Manual && entry.Blocked) continue;
                if (!CatalogFilters.Matches(entry.Name, entry.Author, entry.Status, item.FilterInstalled, item.Unavailable == null,
                    entry.Categories, catalogSearch, browseSelections[0] == 0 ? null : BrowseCompatibility[browseSelections[0]],
                    (CatalogFilters.Installation)browseSelections[1], availability, browseCategory, entry.CatalogAliases, entry.File))
                    continue;
                browseMeasure.text = item.Action;
                float actionTextWidth = item.Action is "Install" or "Installed"
                    ? installedTextWidth : actionStyle.CalcSize(browseMeasure).x;
                float nameWidth = Mathf.Max(80, width - 60 - actionTextWidth);
                browseMeasure.text = entry.Name;
                float nameHeight = Mathf.Max(33, browseNameStyle.CalcHeight(browseMeasure, nameWidth));
                browseRows.Add(new BrowseRow(item, 0, nameHeight + (item.Tested == null ? 59 : 84) + (item.Publisher != null ? 24 : 0),
                    nameWidth, nameHeight, actionTextWidth + 26));
            }
            var sort = (CatalogFilters.Sort)browseSelections[3];
            browseRows.Sort((left, right) => CatalogFilters.Compare(left.Item.Entry.Name, left.Item.Entry.Updated,
                right.Item.Entry.Name, right.Item.Entry.Updated, sort));
            browseListHeight = 0;
            for (int i = 0; i < browseRows.Count; i++)
            {
                var row = browseRows[i];
                browseRows[i] = row with { Top = browseListHeight };
                browseListHeight += row.Height;
            }
            browseCountText = $"Showing {browseRows.Count} of {catalog.Count} mods";
        }
    }
}
