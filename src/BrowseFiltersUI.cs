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
            browseSelections[4] = browseCategory == null ? 0 :
                Array.FindIndex(browseCategories, name => string.Equals(name, browseCategory, StringComparison.OrdinalIgnoreCase));
            browseMenu = -1;
        }

        private string[][] BrowseChoices() =>
            new[] { BrowseCompatibility, BrowseInstallation, BrowseAvailability, BrowseSort, browseCategories };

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
            browseMenuScroll = GUI.BeginScrollView(viewport, browseMenuScroll,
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
            finally { GUI.EndScrollView(); }
        }

        private bool CatalogInstallPending(ReleaseChecks.Entry entry) =>
            newInstalls.Exists(item => string.IsNullOrEmpty(entry.File)
                ? NormalizeCatalogName(item.Identity.Name) == NormalizeCatalogName(entry.Name)
                : SameName(item.File, entry.File));

        private List<ReleaseChecks.Entry> BrowseResults()
        {
            var results = new List<ReleaseChecks.Entry>();
            foreach (var entry in catalog)
            {
                if (entry.CatalogError != null) continue;
                var local = rows.Find(row => MatchesCatalog(row, entry));
                bool installed = CatalogFilters.IsInstalled(local != null, CatalogInstallPending(entry),
                    local != null && removals.Contains(local));
                bool installable = CatalogUnavailableReason(entry) == null;
                var availability = (CatalogFilters.Availability)browseSelections[2];
                if (availability == CatalogFilters.Availability.Manual && entry.Blocked) continue;
                if (CatalogFilters.Matches(entry.Name, entry.Author, entry.Status, installed, installable,
                    entry.Categories, catalogSearch, browseSelections[0] == 0 ? null : BrowseCompatibility[browseSelections[0]],
                    (CatalogFilters.Installation)browseSelections[1], availability, browseCategory))
                    results.Add(entry);
            }
            var sort = (CatalogFilters.Sort)browseSelections[3];
            results.Sort((left, right) => CatalogFilters.Compare(left.Name, left.Updated, right.Name, right.Updated, sort));
            return results;
        }
    }
}
