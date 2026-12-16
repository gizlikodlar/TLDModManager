using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private const int DeveloperSearchField = 5;
        private readonly List<ReleaseChecks.UnifiedMod> visibleDeveloperMods = new();
        private List<ReleaseChecks.UnifiedMod> developerMods;
        private ReleaseChecks.UnifiedMod selectedDeveloperMod;
        private LoadingState developerLoading;
        private DateTimeOffset developerRetryAt;
        private long developerGeneration = -1;
        private string developerSearch = "";
        private Vector2 developerScroll;

        private void SelectDeveloperTab()
        {
            gitHubDeveloperTab = true;
            if (developerGeneration == GitHubSession.Generation &&
                !developerLoading.Pending && DateTimeOffset.UtcNow >= developerRetryAt)
                LoadDeveloperMods(developerGeneration);
        }

        private void LoadDeveloperMods(long generation)
        {
            developerGeneration = generation;
            developerLoading = LoadingState.Begin();
            var cancellation = shutdown.Token;
            _ = Task.Run(async () =>
            {
                var result = await SharedBrowseSource(UnifiedCatalog).WaitAsync(cancellation).ConfigureAwait(false);
                var owned = result.Identities?.FindAll(row => GitHubSession.CanManageRepository(row.Repository));
                owned?.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
                operationEvents.Enqueue(() =>
                {
                    if (generation != developerGeneration || generation != GitHubSession.Generation) return;
                    developerMods = owned;
                    developerRetryAt = result.RetryAt;
                    developerLoading = owned == null ? LoadingState.Failed : LoadingState.Complete(owned.Count == 0);
                    FilterDeveloperMods();
                });
            }, cancellation);
        }

        private void FilterDeveloperMods()
        {
            visibleDeveloperMods.Clear();
            developerScroll = Vector2.zero;
            if (developerMods == null) return;
            foreach (var row in developerMods)
                if (row.Name.Contains(developerSearch, StringComparison.OrdinalIgnoreCase) ||
                    row.Repository.Contains(developerSearch, StringComparison.OrdinalIgnoreCase) ||
                    row.Asset?.Contains(developerSearch, StringComparison.OrdinalIgnoreCase) == true)
                    visibleDeveloperMods.Add(row);
        }

        private void DrawDeveloperTools(float x, float y, float width, float bottom)
        {
            long generation = GitHubSession.Generation;
            if (developerGeneration != generation)
            {
                developerMods = null;
                selectedDeveloperMod = default;
                developerSearch = "";
                LoadDeveloperMods(generation);
            }
            Text(new Rect(x, y + 130, width / 2, 36), "My Mods", 22, Ink, true);
            Text(new Rect(x + width / 2, y + 130, width / 2, 36), GitHubSession.Login, 17, Muted,
                alignment: TextAnchor.MiddleRight);
            if (developerMods == null)
            {
                DrawLoadingState(new Rect(x, y + 179, width, 240), developerLoading, "Loading your mods...",
                    error: "Could not load the central mod catalog.");
                if (developerLoading.Phase == LoadingPhase.Failed && DateTimeOffset.UtcNow >= developerRetryAt &&
                    Control(new Rect(x + width / 2 - 56, y + 334, 112, 34), "Retry", Ink, dialogButton: true))
                    LoadDeveloperMods(generation);
                return;
            }

            var search = RepositoryField(DeveloperSearchField, new Rect(x, y + 174, width, 38),
                developerSearch, 90, "Search my mods...");
            if (search != developerSearch)
            {
                developerSearch = search;
                FilterDeveloperMods();
            }
            if (visibleDeveloperMods.Count == 0)
                Text(new Rect(x, y + 231, width, 44), developerMods.Count == 0
                    ? "No mods from your repositories are listed in the central catalog."
                    : "No mods match your search.", 17, Muted);

            const float rowHeight = 62;
            var view = new Rect(x, y + 225, width, Math.Max(1, bottom - y - 225));
            float innerWidth = width - 21;
            developerScroll = BeginSmoothScrollView(ScrollSurface.DeveloperMods, view, developerScroll,
                new Rect(0, 0, innerWidth, Math.Max(view.height, visibleDeveloperMods.Count * rowHeight)));
            int first = Math.Max(0, (int)(developerScroll.y / rowHeight));
            int end = Math.Min(visibleDeveloperMods.Count, first + Mathf.CeilToInt(view.height / rowHeight) + 1);
            for (int index = first; index < end; index++)
            {
                var row = visibleDeveloperMods[index];
                float top = index * rowHeight;
                Text(new Rect(6, top + 4, innerWidth - 125, 28), row.Name, 18, Ink, true);
                Text(new Rect(6, top + 30, innerWidth - 125, 24), row.Repository, 15, Muted);
                if (Control(new Rect(innerWidth - 106, top + 12, 100, 37), "Manage", Ink, dialogButton: true) &&
                    GitHubSession.CanManageRepository(row.Repository))
                {
                    selectedDeveloperMod = row;
                    developerDraftScroll = Vector2.zero;
                    OpenDeveloperRepository(row);
                }
                Rule(0, top + rowHeight - 1, innerWidth);
            }
            EndSmoothScrollView();
        }
    }
}
