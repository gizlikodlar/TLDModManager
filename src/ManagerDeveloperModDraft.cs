using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {

        private ReleaseChecks.Entry developerCommunity;
        private static readonly string[] DeveloperTestStates = { "Working", "Not Working", "Not Tested" };
        private DeveloperRepository.Metadata developerRecorded;
        private string developerDraftStatus;
        private bool developerTestSelected;
        private readonly GUIContent developerDependencyContent = new();
        private GUIStyle developerDependencyStyle;
        private Vector2 developerDraftScroll;
        private DllPackage.DeveloperRelease stableDeveloperRelease, previewDeveloperRelease, selectedDeveloperRelease;
        private DeveloperRepository.Snapshot developerSaved;
        private ReleaseChecks.Entry developerPublished;
        private bool developerCatalogAvailable;
        private SourceResult developerCatalog;
        private string developerLastCatalogUpdate;
        private (string Id, string Tag, string Sha, string Url) developerLastCommit;
        private int developerRequest;
        private bool developerBusy;
        private bool developerSaving;
        private LoadingState developerDetailLoading;
        private string developerNotice;

        private DeveloperRepository.Metadata DeveloperDraft =>
            developerRecorded with
            {
                Status = developerDraftStatus,
                Game = developerTestSelected ? ReleaseChecks.GameVersion?.Trim() : developerRecorded.Game
            };

        private void OpenDeveloperRepository(ReleaseChecks.UnifiedMod mod)
        {
            stableDeveloperRelease = previewDeveloperRelease = selectedDeveloperRelease = default;
            developerCommunity = default;
            developerPublished = default;
            developerCatalogAvailable = false;
            developerCatalog = default;
            developerDraftScroll = Vector2.zero;
            developerSaved = default;
            ResetDeveloperModDraft();
            RunDeveloperRequest(async () =>
            {
                var releases = await DllPackage.ReadDeveloperReleases(mod, shutdown.Token).ConfigureAwait(false);
                var stable = releases.Find(release => !release.Prerelease && release.Tag == mod.StableTag);
                var preview = releases.Find(release => release.Prerelease && release.Tag == mod.PrereleaseTag);
                ReleaseChecks.Entry community = default;
                if (mod.Community)
                {
                    var catalog = await SharedBrowseSource(ExtendedCommunity).WaitAsync(shutdown.Token).ConfigureAwait(false);
                    community = catalog.Entries?.Find(entry =>
                        string.Equals(entry.Repository, mod.Repository, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(entry.File, mod.Asset, StringComparison.OrdinalIgnoreCase) &&
                        (entry.MatchesCatalogName(mod.SourceName) || entry.MatchesCatalogName(mod.Name))) ?? default;
                }
                return () =>
                {
                    developerCommunity = community;
                    stableDeveloperRelease = stable;
                    previewDeveloperRelease = preview;
                    if (stable.Id == 0 && preview.Id == 0)
                        developerNotice = "No recent public release contains this catalog asset.";
                    else SelectDeveloperRelease(stable.Id != 0 ? stable : preview);
                };
            });
        }

        private void SelectDeveloperRelease(DllPackage.DeveloperRelease release)
        {
            var mod = selectedDeveloperMod;
            selectedDeveloperRelease = release;
            developerPublished = default;
            developerCatalogAvailable = false;
            developerCatalog = default;
            developerSaved = default;
            ResetDeveloperModDraft();
            RunDeveloperRequest(async () =>
            {
                var saved = await DeveloperRepository.Read(mod, release, shutdown.Token).ConfigureAwait(false);
                var catalog = await SharedBrowseSource(UnifiedCatalog).WaitAsync(shutdown.Token).ConfigureAwait(false);
                return () =>
                {
                    developerSaved = saved;
                    ApplyDeveloperCatalog(mod, release, catalog);
                    ResetDeveloperModDraft();
                };
            });
        }

        private void ApplyDeveloperCatalog(ReleaseChecks.UnifiedMod mod, DllPackage.DeveloperRelease release, SourceResult catalog)
        {
            developerCatalog = catalog;
            developerCatalogAvailable = !catalog.Failed;
            developerPublished = catalog.Entries.Find(entry => entry.UnifiedId == mod.Id &&
                entry.Tag == release.Tag && entry.Beta == release.Prerelease && SameName(entry.File, release.Asset));
            developerLastCatalogUpdate = LocalCatalogTime(catalog.Sync.LastUpdate);
        }

        private void SaveDeveloperDraft(DeveloperRepository.Metadata values)
        {
            var mod = selectedDeveloperMod;
            var release = selectedDeveloperRelease;
            var expected = developerSaved;
            RunDeveloperRequest(async () =>
            {
                var saved = await DeveloperRepository.Save(mod, release, expected, values, shutdown.Token).ConfigureAwait(false);
                return () =>
                {
                    developerSaved = saved;
                    ResetDeveloperModDraft();
                    developerLastCommit = (mod.Id, release.Tag, saved.Sha, saved.CommitUrl);
                };
            }, saving: true);
        }

        private void RunDeveloperRequest(Func<Task<Action>> work, bool saving = false)
        {
            int request = ++developerRequest;
            long account = GitHubSession.Generation;
            developerBusy = true;
            developerSaving = saving;
            developerDetailLoading = LoadingState.Begin();
            developerNotice = null;
            _ = Task.Run(async () =>
            {
                Action apply;
                bool failed = false;
                try { apply = await work().ConfigureAwait(false); }
                catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return; }
                catch (IOException error) { failed = true; apply = () => developerNotice = error.Message; }
                catch (Exception) { failed = true; apply = () => developerNotice = "Could not complete the GitHub repository request."; }
                operationEvents.Enqueue(() =>
                {
                    if (request != developerRequest || account != GitHubSession.Generation) return;
                    developerBusy = false;
                    developerSaving = false;
                    developerDetailLoading = failed && !saving ? LoadingState.Failed : LoadingState.Complete();
                    apply();
                });
            });
        }


        private void ResetDeveloperModDraft()
        {
            var mod = selectedDeveloperMod;
            var saved = developerSaved.Values;
            bool catalogMatchesRelease = selectedDeveloperRelease.Id != 0 &&
                (selectedDeveloperRelease.Prerelease ? mod.PrereleaseTag : mod.StableTag) == selectedDeveloperRelease.Tag &&
                mod.TestedVersion == (selectedDeveloperRelease.Prerelease ? mod.Prerelease : mod.Stable);
            developerRecorded = saved ?? new DeveloperRepository.Metadata(mod.Name,
                catalogMatchesRelease ? mod.TestedStatus : null, catalogMatchesRelease ? mod.TestedGame : null,
                catalogMatchesRelease ? mod.TestedLoader : null);
            developerDraftStatus = developerRecorded.Status;
            developerTestSelected = false;
            developerDependencyContent.text = selectedDeveloperMod.Dependencies.Count == 0
                ? "None declared" : string.Join(", ", selectedDeveloperMod.Dependencies);
            repositoryField = 0;
        }

        private void DrawDeveloperModDraft()
        {
            var mod = selectedDeveloperMod;
            var popup = DialogBounds(1240);
            DrawModalSurface(popup, "Manage Mod", 16);
            if (!developerSaving && CloseButton(popup))
            {
                developerRequest++;
                selectedDeveloperMod = default;
                repositoryField = 0;
                return;
            }

            float x = popup.x + 26, width = popup.width - 52;
            Icon(settingsIcon, new Rect(x, popup.y + 16, 24, 24), Ink);
            Text(new Rect(x + 36, popup.y + 5, width - 76, 49), "Manage Mod", 27, Ink, true);
            Rule(x, popup.y + 62, width);

            float footer = popup.yMax - 79;
            var viewport = new Rect(x, popup.y + 71, width, Mathf.Max(1, footer - popup.y - 80));
            float contentWidth = width - 19;
            if (developerCatalog.Entries != null && CatalogMemory.TryGetValue(UnifiedCatalog.Url, out var snapshot) &&
                snapshot != developerCatalog)
                ApplyDeveloperCatalog(mod, selectedDeveloperRelease, snapshot);
            developerDependencyStyle ??= new GUIStyle(LabelStyle(16, false, TextAnchor.MiddleRight)) { wordWrap = true };
            float dependenciesHeight = Mathf.Max(33, developerDependencyStyle.CalcHeight(developerDependencyContent,
                Mathf.Max(1, Mathf.Min(contentWidth * .62f, contentWidth - 140))) + 8);
            bool bothReleases = stableDeveloperRelease.Id != 0 && previewDeveloperRelease.Id != 0;
            var draft = DeveloperDraft;
            float contentHeight = 849 + 2 * dependenciesHeight + (bothReleases ? 49 : 0) +
                (HasSavedDeveloperTest && !developerBusy ? 185 : 0);
            developerDraftScroll = BeginSmoothScrollView(ScrollSurface.DeveloperManage, viewport, developerDraftScroll,
                new Rect(0, 0, contentWidth, Mathf.Max(viewport.height, contentHeight)));
            try { DrawDeveloperDraftFields(mod, contentWidth, dependenciesHeight, developerDependencyStyle); }
            finally { EndSmoothScrollView(); }

            Rule(x, footer, width);
            draft = DeveloperDraft;
            bool hasUnsavedChanges = developerTestSelected && draft != developerRecorded;
            bool canSave = !developerBusy && developerSaved.CanSave && developerTestSelected &&
                DeveloperRepository.Valid(draft) && developerSaved.Values is DeveloperRepository.Metadata saved &&
                saved != draft;
            string exitLabel = hasUnsavedChanges ? "Exit Without Saving" : "Exit";
            if (Control(new Rect(x + width - 459, footer + 12, 184, 38), exitLabel, Ink,
                !developerBusy, dialogButton: true))
            {
                CloseDeveloperModDraft();
                return;
            }
            if (Control(new Rect(x + width - 263, footer + 12, 98, 38), "Reset", Ink,
                !developerBusy && hasUnsavedChanges, dialogButton: true))
                ResetDeveloperModDraft();
            if (Control(new Rect(x + width - 153, footer + 12, 153, 38), "Save to GitHub",
                Ink, canSave, dialogButton: true, primary: true))
                SaveDeveloperDraft(draft);
            var (notice, link, label) = DeveloperSaveStatus(mod, canSave);
            float linkWidth = link == null ? 0 : CatalogLinkLabelWidth(label) + 18;
            Text(new Rect(x, footer + 52, width - linkWidth, 24), notice, 15, Muted);
            if (link != null)
                DrawCatalogLink(new Rect(x + width - linkWidth, footer + 52, linkWidth, 24),
                    label, link, BrowseReadmeColor, external: true);
        }

        internal static bool DeveloperTestIsPublished(DeveloperRepository.Metadata saved, ReleaseChecks.Entry published) =>
            CatalogCompatibility.ParseVersion(saved.Game) is Version game &&
            game == CatalogCompatibility.ParseVersion(published.Game) && saved.Status == published.RecordedTestStatus;

        private (string Notice, string Link, string Label) DeveloperSaveStatus(
            ReleaseChecks.UnifiedMod mod, bool hasDraft)
        {
            if (developerBusy) return (developerSaving ? "Saving to GitHub..." : "Reading GitHub metadata...", null, null);
            if (developerNotice != null) return (developerNotice, null, null);
            if (HasSavedDeveloperTest)
            {
                string commit = developerLastCommit.Id == mod.Id && developerLastCommit.Tag == selectedDeveloperRelease.Tag &&
                    developerLastCommit.Sha == developerSaved.Sha ? developerLastCommit.Url : null;
                return (hasDraft ? "Unsaved draft. Save to GitHub creates a commit." : "",
                    commit ?? DeveloperRepository.BrowseSourceHistory(mod.Source),
                    commit == null ? "View history" : "View commit");
            }
            return (developerSaved.InitializesRelease ? "Save to GitHub records this new release and your compatibility result." :
                developerSaved.CanSave ? "Save to GitHub updates the catalog source JSON." :
                developerSaved.MissingRelease ? developerSaved.HasWritePermission
                    ? "This release has no matching publisher record."
                    : "Publisher record missing. You do not have write access to this source." :
                "The selected catalog source is read-only.", null, null);
        }

        private bool HasSavedDeveloperTest =>
            developerSaved.Values is DeveloperRepository.Metadata saved && DeveloperRepository.Valid(saved);

        private void DrawDeveloperCatalogSync(float y, float width, DeveloperRepository.Metadata saved)
        {
            bool published = developerCatalogAvailable && DeveloperTestIsPublished(saved, developerPublished);
            var now = DateTimeOffset.UtcNow;
            bool overdue = developerCatalog.Sync.NextScheduled <= now;
            string status = published ? "Published in catalog" :
                !developerCatalogAvailable ? "Catalog status unavailable" :
                overdue ? "Awaiting scheduled sync" : "Awaiting catalog sync";
            Color statusColor = published ? SuccessColor : developerCatalogAvailable ? Pending : Muted;
            Rounded(new Rect(0, y, width, 162), ChipColor, Border);
            Status(y + 11, "Saved on GitHub", SuccessColor, check: true);
            Status(y + 43, status, statusColor, check: published);
            Rule(14, y + 83, width - 28);
            Row(y + 93, "Last catalog update", developerLastCatalogUpdate, Ink);
            Row(y + 123, "Next scheduled sync", DeveloperScheduledSync(now), Ink);

            void Status(float rowY, string label, Color tint, bool check)
            {
                Rounded(new Rect(15, rowY + 8, 16, 16), ChipColor, tint, radius: 8);
                if (check) Text(new Rect(16, rowY + 8, 14, 16), "✓", 12, tint, alignment: TextAnchor.MiddleCenter);
                else
                {
                    Rounded(new Rect(22, rowY + 11, 1.5f, 6), tint, radius: 0);
                    Rounded(new Rect(22, rowY + 16, 4, 1.5f), tint, radius: 0);
                }
                Text(new Rect(40, rowY, width - 54, 32), label, 18, tint);
            }

            void Row(float rowY, string label, string value, Color tint)
            {
                Text(new Rect(14, rowY, width * .48f, 30), label, 16, Muted);
                Text(new Rect(width * .49f, rowY, width * .51f - 14, 30), value, 16, tint,
                    alignment: TextAnchor.MiddleRight);
            }
        }

        private void CloseDeveloperModDraft()
        {
            developerRequest++;
            selectedDeveloperMod = default;
            repositoryField = 0;
        }

        private void DrawDeveloperDraftFields(ReleaseChecks.UnifiedMod mod, float width, float dependenciesHeight,
            GUIStyle dependencyStyle)
        {
            var saved = developerRecorded;
            string current = DeveloperCompatibility(saved);
            bool editable = !developerBusy && developerSaved.CanSave;
            float y = 0;
            Text(new Rect(0, y, width, 45), mod.Name, 30, Ink, true);
            Text(new Rect(0, y + 45, width, 28), "by " + DeveloperAuthor(mod), 18, Muted);
            y += 80;

            Row("Repository", mod.Repository);
            Row("Stable Version", PublishedVersion(mod.Stable, mod.StableTag, stableDeveloperRelease));
            Row("Prerelease Version", PublishedVersion(mod.Prerelease, mod.PrereleaseTag, previewDeveloperRelease));
            Row("Asset", selectedDeveloperRelease.Asset ?? mod.Asset, loading: true);
            Text(new Rect(0, y, width * .37f, 32), "Dependencies", 18, Muted);
            dependencyStyle.normal.textColor = Ink;
            GUI.Label(new Rect(width * .38f, y, width * .62f, dependenciesHeight), developerDependencyContent, dependencyStyle);
            y += dependenciesHeight;
            string builtWith = developerPublished.BuiltWithLoader, reference = developerPublished.LoaderReference;
            Row("MelonLoader",
                (builtWith ?? reference) is string loader ? DisplayMelonLoaderVersion(loader) : "Not specified", loading: true);
            Row("Saved Compatibility", CatalogCompatibility.Display(current, ReleaseChecks.GameVersion),
                CompatibilityColor(current), loading: true);
            Row("Last Tested TLD", saved.Game, loading: true);
            Row("Metadata Access", developerSaved.InitializesRelease ? "Read & Write · New release" :
                developerSaved.MissingRelease && developerSaved.HasWritePermission ? "Missing release record" :
                developerSaved.CanSave ? "Read & Write" : "Read-only",
                editable ? SuccessColor : Muted, loading: true);

            string repositoryUrl = "https://github.com/" + mod.Repository;
            float linkX = 0;
            Link("GitHub", repositoryUrl);
            Link("Releases", repositoryUrl + "/releases");
            Link("Metadata", DeveloperRepository.BrowseSource(mod.Source));
            y += 39;
            Rule(0, y, width);
            y += 19;

            Text(new Rect(0, y, width, 38), "Update Compatibility", 24, Ink, true);
            y += 45;
            if (DrawLoadingState(new Rect(0, y, width, 130), developerDetailLoading,
                developerSaving ? "Saving compatibility to GitHub..." : "Loading compatibility...",
                error: "Could not load compatibility."))
                return;
            bool bothReleases = stableDeveloperRelease.Id != 0 && previewDeveloperRelease.Id != 0;
            float releaseWidth = (width - 12) / 2;
            if (bothReleases)
            {
                ReleaseOption(0, stableDeveloperRelease, mod.Stable, mod.StableTag, "Stable");
                ReleaseOption(releaseWidth + 12, previewDeveloperRelease, mod.Prerelease, mod.PrereleaseTag, "Prerelease");
                y += 49;
            }
            Text(new Rect(0, y, width, 29), "Compatibility Status", 17, Muted, true);
            y += 31;
            foreach (string status in DeveloperTestStates)
            {
                var control = new Rect(0, y, width, 31);
                bool selected = status == developerDraftStatus;
                bool editableState = editable && status != "Not Tested";
                Rounded(new Rect(2, y + 6, 18, 18), selected ? Ink : ChipColor,
                    editableState && control.Contains(Event.current.mousePosition) ? Muted : Border, radius: 9);
                if (selected) Rounded(new Rect(8, y + 12, 6, 6), ChipColor, radius: 3);
                Text(new Rect(31, y, width - 31, 31), status, 18, CompatibilityColor(status));
                if (editableState && Click(control, status))
                {
                    developerDraftStatus = status;
                    developerTestSelected = true;
                }
                y += 32;
            }
            y += 8;
            Rule(0, y, width);
            y += 14;
            var preview = DeveloperPreviewValues();
            Text(new Rect(0, y, width, 31),
                HasSavedDeveloperTest ? "Editor preview · Saved on GitHub" : "Browse Mods Preview", 18, Muted);
            y += 36 + DrawDeveloperBrowsePreview(mod, y + 36, width, developerPublished with
                { Game = preview.Game, RecordedTestStatus = preview.Status });
            if (developerSaved.Values is DeveloperRepository.Metadata savedTest && DeveloperRepository.Valid(savedTest))
                DrawDeveloperCatalogSync(y + 14, width, savedTest);

            void Row(string label, string value, Color? color = null, bool loading = false)
            {
                Text(new Rect(0, y, width * .37f, 32), label, 18, Muted);
                if (loading && developerDetailLoading.Pending && !developerSaving)
                {
                    if (holidaySnowForeground && developerDetailLoading.ShowAnimation(System.Diagnostics.Stopwatch.GetTimestamp()))
                        DrawSpinner(new Rect(width - 18, y + 7, 18, 18));
                }
                else Text(new Rect(width * .38f, y, width * .62f, 32), DeveloperValue(value, "-"), 18,
                    color ?? Ink, alignment: TextAnchor.MiddleRight);
                y += 33;
            }

            void Link(string label, string url)
            {
                const float linkSpace = 5;
                float linkWidth = CatalogLinkLabelWidth(label) + (url == null ? 0 : 15);
                var area = new Rect(linkX, y, linkWidth, 27);
                if (url == null) Text(area, label, 17, Muted);
                else DrawCatalogLink(area, label, url, BrowseReadmeColor, external: true);
                linkX += linkWidth + linkSpace;
            }

            void ReleaseOption(float x, DllPackage.DeveloperRelease release, string version, string tag, string channel)
            {
                if (Control(new Rect(x, y, releaseWidth, 39), PublishedVersion(version, tag, release) + " | " + channel,
                    Ink, !developerBusy, selected: release.Id == selectedDeveloperRelease.Id,
                    dialogButton: true, alignment: TextAnchor.MiddleLeft, size: 17, textInset: 10) && release.Id != selectedDeveloperRelease.Id)
                    SelectDeveloperRelease(release);
            }
        }

        private static string DeveloperValue(string value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value;

        private static string DeveloperVersion(string version, string fallback) =>
            string.IsNullOrWhiteSpace(version) ? DeveloperValue(fallback, "-") : "v" + version.TrimStart('v', 'V');

        private static string PublishedVersion(string version, string catalogTag, DllPackage.DeveloperRelease release) =>
            release.Id != 0 && release.Tag != catalogTag ? release.Tag : DeveloperVersion(version, release.Tag);

        private string DeveloperAuthor(ReleaseChecks.UnifiedMod mod) =>
            DeveloperValue(developerCommunity.Author, DeveloperValue(mod.Author, GitHubSession.Login));

        private string DeveloperCompatibility(DeveloperRepository.Metadata values)
        {
            string status = CatalogCompatibility.ClassifyTest(values.Status, values.Game, ReleaseChecks.GameVersion,
                developerCommunity.BrokenOverride, developerCommunity.CatalogGame);
            return status == "Unknown" && selectedDeveloperRelease.Id != 0 &&
                CatalogCompatibility.ParseVersion(ReleaseChecks.GameVersion) != null ? "Not Tested" : status;
        }

        private DeveloperRepository.Metadata DeveloperPreviewValues() =>
            developerSaved.Values ?? developerRecorded;

        private float DrawDeveloperBrowsePreview(ReleaseChecks.UnifiedMod mod, float y, float width,
            ReleaseChecks.Entry entry)
        {
            entry = entry with
            {
                Name = mod.Name, Author = DeveloperAuthor(mod),
                Version = selectedDeveloperRelease.Prerelease ? mod.Prerelease : mod.Stable,
                Beta = selectedDeveloperRelease.Prerelease
            };
            if (entry.Version == null) return 0;
            string tested = BrowseTestDetails(entry);
            float height = tested == null ? 126 : 151;
            Rounded(new Rect(0, y, width, height), ChipColor, radius: 9);
            Text(new Rect(13, y + 6, width - 26, 33), entry.Name, 21, Ink, true);
            DrawBrowseDetails(13, y + 39, width - 26, entry, BrowseSummary(entry),
                tested, "Dependencies: " + (mod.Dependencies.Count == 0 ? "None listed" : developerDependencyContent.text),
                "https://github.com/" + mod.Repository + "#readme", null);
            return height;
        }
    }
}
