using System.Collections.Generic;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private List<ReleaseChecks.Entry> compatibilityEntries = new();

        private string Present(string value) => string.IsNullOrWhiteSpace(value) ? "Unknown" : value;

        private static string CompatibilityFor(ReleaseChecks.Entry catalog, ModVersion installed)
        {
            if (catalog.Status == null) return "Unknown";
            if (installed == null || ModVersion.Parse(catalog.Version) != installed)
                return "Not Tested";
            return catalog.Status;
        }

        private Color CompatibilityColor(string status) => status switch
        {
            "Working" or "Still Working" => SuccessColor,
            "Not Working" => ErrorColor,
            "Not Tested" => Pending,
            _ => Muted
        };

        private int DetailDependencyCount(ModRow row)
        {
            dependencyGraph ??= DllPackage.ReadDependencies(rows);
            return System.Math.Max(1, dependencyGraph.Dependencies(row).Count + dependencyGraph.Missing(row).Count) +
                System.Math.Max(1, dependencyGraph.RequiredBy(row).Count);
        }

        private float DrawModDetails(ModRow row, float width)
        {
            sources.TryGetValue(row, out var source);
            var catalog = ReleaseChecks.FindCatalogEntry(compatibilityEntries, row, source.Repository);
            string latest = null;
            ModVersion latestVersion = null;
            if (source.Assets != null && releases.ContainsKey(row))
                foreach (var asset in source.Assets)
                    if (ModVersion.Parse(asset.Version) is ModVersion version && version > latestVersion)
                    {
                        latestVersion = version;
                        latest = asset.Version;
                    }

            float y = 5;
            Text(new Rect(6, y, width - 32, 42), row.Name, 24, Ink, true);
            y += 47;
            var installed = ModVersion.Parse(row.Version);
            var update = latestVersion == null || installed == null ? ("Unknown", Muted) :
                latestVersion > installed ? ReleaseTone(ReleaseStatus.Available) :
                latestVersion == installed ? ReleaseTone(ReleaseStatus.Current) : ("Installed version is newer", Muted);
            if (source.CatalogVersion != null && ModVersion.Parse(source.CatalogVersion) > installed)
                update = ReleaseTone(ReleaseStatus.Available);
            else if (source.CatalogVersion != null && latestVersion == null)
                update = ("Catalog checked", Muted);
            Text(new Rect(6, y, width * .58f, 28), update.Item1, 20, update.Item2);
            bool enabled = IsEnabled(row);
            Text(new Rect(width * .60f, y, width * .40f - 24, 28), enabled ? "Enabled" : "Disabled",
                20, enabled ? Green : Palette.DisabledText, alignment: TextAnchor.MiddleRight);
            y += 34;
            if (row.State == ModState.FailedToLoad) Value("", "Load Failed", ErrorColor);
            if (removals.Contains(row)) Value("Operation", PendingLabel("Uninstall"), Pending);
            else if (staged.ContainsKey(row)) Value("Operation", PendingLabel(transferKinds[row]), Pending);
            else if (IsPendingPreview(row) || QueuedDependencyEnable(row) || QueuedRemovalDisable(row))
                Value("Operation", PendingLabel(!QueuedRemovalDisable(row) && (PlannedEnabled(row) || QueuedDependencyEnable(row)) ? "Enable" : "Disable"), Pending);
            Value("Installed version", row.Version);
            if (source.CatalogVersion != null) Value("Catalog version", source.CatalogVersion);
            if (latest != null && (latest != row.Version || source.CatalogVersion != null))
                Value("GitHub verified version", latest);

            Section("Compatibility");
            Value("Current Game Version", ReleaseChecks.GameVersion);
            Value("Last Tested Game Version", catalog.Game);
            Value("Current MelonLoader Version", ReleaseChecks.LoaderVersion);
            Value("Last Tested MelonLoader Version", catalog.Loader);
            string compatibility = CompatibilityFor(catalog, installed);
            Value("Compatibility", compatibility, CompatibilityColor(compatibility));
            if (!string.IsNullOrWhiteSpace(catalog.Status) && catalog.Status != compatibility) Value("Mod Catalog", catalog.Status);
            if (compatibility is "Not Tested" or "Unknown")
            {
                DrawMessage(new Rect(6, y + 3, width - 30, 35),
                    "Compatibility with the current game and MelonLoader is unconfirmed.", Pending);
                y += 39;
            }

            var settings = displayedOptions;
            var manualPackage = ManualPackage(row);
            if (manualPackage.Repository != null)
            {
                DrawMessage(new Rect(6, y, width - 30, 45), ManualPackageMessage, Pending);
                y += 48;
                string publisher = ReleaseChecks.PublisherReleases(manualPackage);
                if (publisher != null)
                {
                    DrawPublisherLink(new Rect(6, y, 210, 32), publisher);
                    y += 36;
                }
            }
            string repository = settings.Repository == null ? null : "https://github.com/" + settings.Repository;
            Section("Repository", repository == null ? "Not connected" :
                sourceErrors.ContainsKey(row) ? (sources.ContainsKey(row) ? "Cached / refresh required" : "Refresh required") : releases.ContainsKey(row) ? "Verified" : "Saved / verification unavailable",
                repository != null && releases.ContainsKey(row) && !sourceErrors.ContainsKey(row) ? Green : Muted);
            if (repository != null)
            {
                if (sourceErrors.TryGetValue(row, out string sourceError))
                {
                    DrawMessage(new Rect(6, y, width - 30, 42), sourceError, Pending);
                    y += 44;
                }
                string linkLabel = settings.Repository + "  \u2197";
                float linkWidth = LabelStyle(18, false, TextAnchor.MiddleLeft).CalcSize(new GUIContent(linkLabel)).x + 6;
                var link = new Rect(6, y, Mathf.Min(linkWidth, width - 30), 34);
                Text(link, linkLabel, 18, Green);
                if (Click(link, repository)) Application.OpenURL(repository);
                y += 39;
                Value("Release Asset", settings.Asset);
                Value("Tag prefix", string.IsNullOrEmpty(settings.TagPrefix) ? "None" : settings.TagPrefix);
                Value("Pre-releases", settings.Prereleases ? "Yes" : "No");
            }
            if (CanManage(row)) y += DrawConnection(row, 6, y + 4, width - 30);
            if (!CanManage(row) && DllPackage.ImportFolder(row) != null &&
                ReleaseChecks.ImportCatalogEntry(row, compatibilityEntries).Repository != null)
            {
                if (Control(new Rect(6, y + 4, width - 30, 36), "Import into Mod Manager", Green,
                    importingPackage == null && !ReleaseChecks.IsDisconnected(row), size: 17))
                    ImportManualPackage(row);
                y += 43;
                if (importingPackage == row || importMessages.TryGetValue(row, out _))
                {
                    DrawMessage(new Rect(6, y, width - 30, 46), importingPackage == row
                        ? "Verifying the installed files against the publisher archive..." : importMessages[row], Pending);
                    y += 48;
                }
            }
            Section("Dependencies");
            dependencyGraph ??= DllPackage.ReadDependencies(rows);
            DetailsList(null, dependencyGraph.Dependencies(row), dependencyGraph.Missing(row));
            Section("Required By");
            DetailsList(null, dependencyGraph.RequiredBy(row), System.Array.Empty<string>());
            Rule(6, y + 7, width - 31);
            Text(new Rect(6, y + 12, width - 30, 37), "Version History", 20, Ink, true);
            return y + 43;

            void Section(string title, string status = null, Color? color = null)
            {
                y += 10;
                Rule(6, y, width - 30);
                y += 14;
                Text(new Rect(6, y, width - 30, 37), title, 22, Ink, true);
                if (status != null)
                    Text(new Rect(width * .50f, y, width * .50f - 24, 37), status, 17, color ?? Muted,
                        alignment: TextAnchor.MiddleRight);
                y += 43;
            }

            void Value(string label, string value, Color? tint = null)
            {
                Text(new Rect(6, y, width * .52f, 27), label, 17, Muted);
                Text(new Rect(width * .43f, y, width * .57f - 24, 31), Present(value), 17, tint ?? (string.IsNullOrWhiteSpace(value) ? Muted : Ink), alignment: TextAnchor.MiddleRight);
                y += 33;
            }

            void DetailsList(string label, IReadOnlyList<ModRow> items, IReadOnlyList<string> missing)
            {
                if (label != null)
                {
                    Text(new Rect(6, y, width - 26, 28), label, 18, Muted, true);
                    y += 28;
                }
                if (items.Count == 0 && missing.Count == 0) DependencyValue("None", "", Muted);
                int index = 0;
                int count = items.Count + missing.Count;
                foreach (var item in items)
                {
                    bool enabled = IsEnabled(item);
                    bool changing = IsPendingPreview(item) || QueuedDependencyEnable(item) ||
                        QueuedRemovalDisable(item) || removals.Contains(item);
                    string state = changing ? PendingLabel(removals.Contains(item) ? "Uninstall" :
                        VisualEnabled(item) ? "Enable" : "Disable") : enabled ? "Enabled" : "Disabled";
                    DependencyValue(item.Name, state, changing ? Pending : enabled ? Green : RemoveColor);
                    if (++index < count) Rule(14, y, width - 42);
                }
                foreach (string item in missing)
                {
                    DependencyValue(item, "Missing", RemoveColor);
                    if (++index < count) Rule(14, y, width - 42);
                }
            }

            void DependencyValue(string name, string value, Color color)
            {
                float valueWidth = LabelStyle(16, false, TextAnchor.MiddleRight).CalcSize(new GUIContent(value)).x + 18;
                float nameWidth = Mathf.Max(75, width - valueWidth - 45);
                var style = new GUIStyle(LabelStyle(16, false, TextAnchor.MiddleLeft)) { wordWrap = true };
                style.normal.textColor = Ink;
                float height = Mathf.Max(24, style.CalcHeight(new GUIContent(name), nameWidth));
                GUI.Label(new Rect(14, y, nameWidth, height), name, style);
                Text(new Rect(width - valueWidth - 24, y, valueWidth, height), value, 16, color, alignment: TextAnchor.MiddleRight);
                y += height;
            }
        }
    }
}
