using System.Collections.Generic;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        internal static string DisplayMelonLoaderVersion(string value)
        {
            string display = PresentCatalogVersion(value);
            return System.Version.TryParse(display, out var version) && version.Revision == 0 &&
                display.EndsWith(".0", System.StringComparison.Ordinal)
                ? display[..^2]
                : display;
        }

        private static string DisplayTestedMelonLoaderVersion(string value) =>
            string.IsNullOrWhiteSpace(value) ? "Not specified" : DisplayMelonLoaderVersion(value);

        private List<ReleaseChecks.Entry> compatibilityEntries = new();
        private string compatibilityEntriesSource;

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

        private LoadingState detailsLoading;
        private int detailsGeneration;
        private bool DependencyDetailsPending => dependencyGraph == null && detailsLoading.Pending;

        private void InvalidateDependencyDetails()
        {
            dependencyGraph = null;
            detailsLoading = default;
            detailsGeneration++;
        }

        private void RequestDependencyDetails()
        {
            if (dependencyGraph != null || detailsLoading.Phase != LoadingPhase.Idle) return;
            var catalog = new List<ReleaseChecks.Entry>(DependencyEntries);
            detailsLoading = LoadingState.Begin();
            int generation = detailsGeneration;
            var inventory = new List<ModRow>(rows);
            long activityId = StartLauncherActivity(DetailsActivity);
            TrackLauncherWork(System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var graph = DllPackage.ReadDependencies(inventory, catalog);
                    operationEvents.Enqueue(() =>
                    {
                        FinishLauncherActivity(activityId, generation == detailsGeneration);
                        if (generation != detailsGeneration) return;
                        dependencyGraph ??= graph;
                        detailsLoading = LoadingState.Complete();
                    });
                }
                catch (System.Exception error)
                {
                    operationEvents.Enqueue(() =>
                    {
                        FinishLauncherActivity(activityId, false);
                        if (generation != detailsGeneration) return;
                        detailsLoading = LoadingState.Failed;
                        LoggerInstance.Warning("Mod dependencies: " + error.Message);
                    });
                }
            }, shutdown.Token));
        }

        private int DetailDependencyCount(ModRow row)
        {
            if (dependencyGraph == null) return 2;
            return System.Math.Max(1, dependencyGraph.Dependencies(row).Count + dependencyGraph.Missing(row).Count) +
                System.Math.Max(1, dependencyGraph.RequiredBy(row).Count);
        }

        private float DrawModDetails(ModRow row, float width)
        {
            sources.TryGetValue(row, out var source);
            var sourceRepository = source.Repository ?? ReleaseChecks.Options(row).Repository;
            var publisherTest = PublisherCompatibility(row, sourceRepository, row.Version);
            var catalog = publisherTest.Repository != null ? publisherTest :
                ReleaseChecks.FindCatalogEntry(compatibilityEntries, row, sourceRepository);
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
            var update = InstalledVersionStatus(row);
            Text(new Rect(6, y, width * .58f, 28), update.Item1, 20, update.Item2);
            bool enabled = IsEnabled(row);
            Text(new Rect(width * .60f, y, width * .40f - 24, 28), enabled ? "Enabled" : "Disabled",
                20, enabled ? Green : Palette.DisabledText, alignment: TextAnchor.MiddleRight);
            y += 34;
            if (row.State == ModState.FailedToLoad) Value("", "Load Failed", ErrorColor);
            if (IsRemovalQueued(row)) Value("Operation", PendingLabel("Uninstall"), Pending);
            else if (staged.ContainsKey(row)) Value("Operation", PendingLabel(transferKinds[row]), Pending);
            else if (IsPendingPreview(row) || QueuedDependencyEnable(row) || QueuedRemovalDisable(row))
                Value("Operation", PendingLabel(!QueuedRemovalDisable(row) && (PlannedEnabled(row) || QueuedDependencyEnable(row)) ? "Enable" : "Disable"), Pending);
            Value("Developer (installed DLL)", row.RepositoryIdentity?.Author);
            Value("Installed version", row.Version);
            if (source.CatalogVersion != null) Value("Catalog version", source.CatalogVersion);
            if (latest != null && (latest != row.Version || source.CatalogVersion != null))
                Value("GitHub release version", latest);

            Section("Compatibility");
            Value("Current Game Version", ReleaseChecks.GameVersion);
            bool testedBuild = installed != null && ModVersion.Parse(catalog.Version) == installed;
            Value("Last Tested Game Version", testedBuild ? catalog.Game : null);
            Value("Current MelonLoader Version", DisplayMelonLoaderVersion(ReleaseChecks.LoaderVersion));
            Value("Last Tested MelonLoader Version", DisplayTestedMelonLoaderVersion(testedBuild ? catalog.Loader : null));
            string compatibility = CompatibilityFor(catalog, installed);
            Value("Compatibility", CatalogCompatibility.Display(compatibility, ReleaseChecks.GameVersion), CompatibilityColor(compatibility));
            if (testedBuild && catalog.Game is { Length: > 0 })
                Value("Compatibility Source", publisherTest.Repository != null ? "gizlikodlar's collection" : "Community Mods");
            if (compatibility is "Not Tested" or "Unknown")
            {
                DrawMessage(new Rect(6, y + 3, width - 30, 35),
                    "Compatibility with the current game and MelonLoader is unconfirmed.", MessageKind.Warning);
                y += 39;
            }

            var settings = displayedOptions;
            var availableSources = new List<string>();
            if (sourceRepository != null && compatibilityEntries.Exists(entry => SameSourceIdentity(entry)))
                availableSources.Add("Community Mods");
            if (sourceResults.TryGetValue(CollectionUrl, out var collection) &&
                collection.Entries.Exists(entry => SameSourceIdentity(entry)))
                availableSources.Add("gizlikodlar's collection");
            if (settings.Repository != null) availableSources.Add("GitHub repository");
            Section("Sources");
            Value("Available Sources", availableSources.Count == 0 ? "Local" : string.Join(", ", availableSources));
            Value("Version Source", source.VersionSource ?? (latest != null ? "GitHub Releases" : null));
            if (source.CatalogIdentity is ReleaseChecks.Entry identity)
            {
                Value("Catalog repository", identity.Repository);
                Value("Catalog channel", identity.Experimental ? "Experimental" : "Stable");
                Value("Catalog release SHA-256", identity.UnifiedReleaseAsset.Digest == null ? "Unavailable" : "Available",
                    identity.UnifiedReleaseAsset.Digest == null ? Pending : Muted);
            }
            if (source.CatalogDiscovery is ReleaseChecks.Entry discovery)
            {
                Value("Catalog Repository", discovery.Repository);
                Value("Installed DLL provenance", "Publisher hash unverified");
                DrawPublisherLink(new Rect(6, y, 210, 32), "https://github.com/" + discovery.Repository + "/releases");
                y += 36;
            }
            if (source.Assets?.Exists(asset => asset.Url != null) == true)
                Value("Download Source", "GitHub Releases");
            else if (source.CatalogVersion != null && !source.CatalogDiscovery.HasValue)
                Value("Download Source", "GitHub Releases / verification required");
            else if (System.Uri.TryCreate(catalog.Website, System.UriKind.Absolute, out var website))
                Value("Publisher Page", website.Host);

            bool SameSourceIdentity(ReleaseChecks.Entry entry) => sourceRepository != null &&
                string.Equals(entry.Repository, sourceRepository, System.StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(entry.File, row.File, System.StringComparison.OrdinalIgnoreCase) ||
                    (settings.Asset?.EndsWith(".zip", System.StringComparison.OrdinalIgnoreCase) == true &&
                     string.Equals(entry.File, settings.Asset, System.StringComparison.OrdinalIgnoreCase))) &&
                entry.MatchesCatalogName(row.Name);

            var manualPackage = ManualPackage(row);
            if (manualPackage.Repository != null)
            {
                DrawMessage(new Rect(6, y, width - 30, 45), ManualPackageMessage, MessageKind.Warning);
                y += 48;
                string publisher = ReleaseChecks.PublisherReleases(manualPackage);
                if (publisher != null)
                {
                    DrawPublisherLink(new Rect(6, y, 210, 32), publisher);
                    y += 36;
                }
            }
            string repository = settings.Repository == null ? null : "https://github.com/" + settings.Repository;
            bool sourceFailed = sourceErrors.TryGetValue(row, out string sourceError);
            bool verifiedRepository = !sourceFailed && (releases.ContainsKey(row) || source.Method == "Verified ModComponent source");
            Section("Repository", sourceError == ReleaseChecks.SourceDisconnected ? "Disconnected" :
                settings.CatalogOnly && source.CatalogIdentity.HasValue && sourceFailed ? "Connected for version checks" :
                source.CatalogIdentity.HasValue && sourceFailed ? "Identity matched" :
                repository == null ? (source.CatalogDiscovery.HasValue ? "Catalog matched" : "Not connected") :
                sourceFailed ? "Verification required" : verifiedRepository ? "Verified" : "Saved / verification unavailable",
                repository != null && verifiedRepository ? Green : Muted);
            if (sourceFailed)
            {
                DrawMessage(new Rect(6, y, width - 30, 42), sourceError, MessageKind.Warning);
                y += 44;
            }
            if (repository != null)
            {
                string linkLabel = settings.Repository + "  \u2197";
                float linkWidth = LabelStyle(18, false, TextAnchor.MiddleLeft).CalcSize(new GUIContent(linkLabel)).x + 6;
                var link = new Rect(6, y, Mathf.Min(linkWidth, width - 30), 34);
                Text(link, linkLabel, 18, Green);
                if (Click(link, repository)) OpenDocumentation(repository);
                y += 39;
                Value("Release Asset", settings.Asset);
                Value("Tag prefix", string.IsNullOrEmpty(settings.TagPrefix) ? "None" : settings.TagPrefix);
            }
            if (CanReviewDetectedUpdate(row) && CanManage(row))
            {
                if (Control(new Rect(6, y + 4, width - 30, 36), "Review Update", UpdateBlue,
                    !Busy(row) && !IsRowPendingRestart(row), size: 17))
                    BeginTransfer(row, Latest(row), false);
                y += 43;
            }
            if (IsManager(row))
            {
                DrawPublisherLink(new Rect(6, y, 210, 32), "https://github.com/gizlikodlar/TLDModManager#readme");
                y += 36;
            }
            else if (DllPackage.ConnectionAssetExtension(row) != null) y += DrawConnection(row, 6, y + 4, width - 30);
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
                        ? "Verifying the installed files against the publisher archive..." : importMessages[row],
                        importingPackage == row ? MessageKind.Information : MessageKind.Error);
                    y += 48;
                }
            }
            if (row.ContentOnly && !row.ManagedFlatPackage)
            {
                ReleaseChecks.Entry sourceEntry = default;
                int matches = 0;
                foreach (var entry in compatibilityEntries)
                    if (DllPackage.IsComponentPath(entry.File) && SameName(entry.File, row.File) && CatalogUnavailable(entry) == null)
                    {
                        sourceEntry = entry;
                        matches++;
                    }
                if (matches == 1)
                {
                    if (Control(new Rect(6, y + 4, width - 30, 36), "Review ModComponent Import", Green,
                        !addBusy && !IsRowPendingRestart(row), size: 17))
                        PrepareCatalogInstall(sourceEntry);
                    y += 43;
                }
            }
            var ownedArchive = DllPackage.OwnedArchive(row);
            if (row.ContentOnly || row.ManagedFlatPackage || ownedArchive != null || row.HasGeneratedComponents ||
                row.HasUnverifiedGeneratedComponents || row.ComponentActivationMismatch || row.PackageIntegrity != null)
            {
                Section("Package");
                if (row.ContentOnly) Value("Type", "ModComponent content");
                else if (row.ManagedFlatPackage || ownedArchive != null)
                    Value("Ownership", "Managed multi-file package");
                if (row.HasGeneratedComponents) Value("Resources", "Publisher-generated content detected");
                if (row.HasUnverifiedGeneratedComponents)
                    Value("Resource verification", "Generated content could not be verified", Pending);
                if (row.ComponentActivationMismatch)
                    Value("File state", "Split between active and disabled folders", Pending);
                if (row.PackageIntegrity is { } integrity && !IsRowPendingRestart(row))
                {
                    Value("Integrity", integrity.Label, integrity.CanRepair ? Pending : Muted);
                    if (integrity.CanRepair)
                    {
                        if (Control(new Rect(6, y + 4, width - 30, 33), "Repair Package", Green, CanPreparePackageRepair(row),
                            primary: true, busy: packageRepairTask != null))
                        {
                            packageRepairReview = row;
                            packageRepairScroll = Vector2.zero;
                        }
                        y += 42;
                    }
                }
            }
            Section("Dependencies");
            RequestDependencyDetails();
            if (dependencyGraph == null)
            {
                DrawLoadingState(new Rect(6, y, width - 30, 70), detailsLoading, "Loading dependency information...",
                    error: "Could not load dependency information.", showAnimation: !ConnectionLoading(row));
                y += 70;
            }
            else
            {
            DetailsList(null, dependencyGraph.Dependencies(row), dependencyGraph.Missing(row), row);
            var requirements = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            if (transfers.TryGetValue(row, out var transfer) && transfer.Cause is DllPackage.MissingModDependencies missingRelease)
                requirements.UnionWith(missingRelease.Names);
            else foreach (var member in dependencyGraph.Closure(row, true))
            {
                foreach (string missing in dependencyGraph.Missing(member)) requirements.Add(missing);
                if (member != row && !VisualEnabled(member)) requirements.Add(member.Name);
            }
            if (requirements.Count > 0)
            {
                if (Control(new Rect(6, y + 4, width - 30, 33), "Repair Dependencies", Green,
                    !Busy(row) && !IsRowPendingRestart(row), primary: true))
                    RepairDependencies(row, new List<string>(requirements).ToArray());
                y += 42;
            }
            Section("Required By");
            DetailsList(null, dependencyGraph.RequiredBy(row), System.Array.Empty<string>());
            }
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

            void DetailsList(string label, IReadOnlyList<ModRow> items, IReadOnlyList<string> missing, ModRow consumer = null)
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
                        removalPlans.ContainsKey(item);
                    string state = changing ? PendingLabel(IsRemovalQueued(item) ? "Uninstall" :
                        VisualEnabled(item) ? "Enable" : "Disable") : enabled ? "Enabled" : "Disabled";
                    string name = Inventory.IsPluginPath(item.Path) ? $"{item.Name} v{Present(item.Version)} (plugin)" : item.Name;
                    string detail = null;
                    bool mismatch = consumer != null && DllPackage.TryDependencyVersionMismatch(consumer, item, out detail);
                    if (mismatch && !changing) state += " - Version mismatch";
                    if (mismatch) name += "\n" + detail;
                    DependencyValue(name, state, changing || mismatch ? Pending : enabled ? Green : RemoveColor);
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
