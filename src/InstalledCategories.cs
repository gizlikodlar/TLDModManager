using System;
using System.Collections.Generic;

namespace TldModManager
{
    internal sealed class InstalledCategories
    {
        internal const string Uncategorised = "Uncategorised";
        private static readonly (string Category, string Icon)[] Priority =
        {
            ("Overhaul", "mountains"), ("Gear Items", "gear"), ("Clothing", "clothing"), ("Food", "food"),
            ("Base Building", "house"), ("Audio", "audio"), ("Graphics", "graphics"), ("Cheats", "terminal"),
            ("Utility", "utility"), ("Utility Mod", "utility"), ("Quality of Life", "flame"),
            ("Gameplay", "gamepad"), ("Misc", "generic")
        };
        internal static readonly string[] IconNames =
            { "mountains", "gear", "clothing", "food", "house", "audio", "graphics", "terminal", "utility", "flame", "gamepad", "generic" };

        private readonly Dictionary<string, List<ReleaseChecks.Entry>> byFile = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<ReleaseChecks.Entry>> byName = new(StringComparer.OrdinalIgnoreCase);

        internal InstalledCategories(List<ReleaseChecks.Entry> entries)
        {
            foreach (var entry in entries)
            {
                if (entry.CatalogError != null || entry.Categories?.Length is not > 0) continue;
                Add(byFile, entry.File, entry);
                Add(byName, NormalName(entry.Name), entry);
                if (entry.CatalogAliases != null)
                    foreach (var alias in entry.CatalogAliases) Add(byName, NormalName(alias), entry);
            }
        }

        private static void Add(Dictionary<string, List<ReleaseChecks.Entry>> index, string key, ReleaseChecks.Entry entry)
        {
            if (string.IsNullOrEmpty(key)) return;
            if (!index.TryGetValue(key, out var entries)) index[key] = entries = new();
            entries.Add(entry);
        }

        private static string NormalName(string name) => name?.Trim().TrimEnd('!');

        internal string[] Get(ModRow row, string repository)
        {
            if (row.File != null && byFile.TryGetValue(row.File, out var files))
            {
                var match = ReleaseChecks.FindCatalogEntry(files, row, repository);
                if (match.Categories != null) return match.Categories;
            }
            string name = NormalName(row.Name);
            if (name != null && byName.TryGetValue(name, out var names))
                return ReleaseChecks.FindCatalogEntry(names, row, repository).Categories ?? Array.Empty<string>();
            return Array.Empty<string>();
        }

        internal static (string Label, string Icon) Primary(string[] categories)
        {
            foreach (var priority in Priority)
                foreach (string category in categories)
                    if (string.Equals(priority.Category, category, StringComparison.OrdinalIgnoreCase))
                        return (category, priority.Icon);
            return (categories.Length > 0 ? categories[0] : Uncategorised, "generic");
        }

        internal static bool Matches(ModRow row, string[] categories, string search, string category)
        {
            if (category != null)
            {
                bool matches = categories.Length == 0 && category == Uncategorised;
                foreach (string value in categories)
                    if (string.Equals(value, category, StringComparison.OrdinalIgnoreCase)) { matches = true; break; }
                if (!matches) return false;
            }
            return search.Length == 0 || (row.Name?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (row.File?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (row.Version?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
        }
    }
}
