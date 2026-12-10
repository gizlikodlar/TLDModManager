using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private DependencyGraph dependencyGraph;
        private readonly Dictionary<ModRow, bool> activationIntent = new();
        private ActivationProposal activationProposal;
        private Vector2 activationScroll;
        private string activationConfirm = "Confirm";

        private sealed class ActivationProposal
        {
            internal readonly Dictionary<ModRow, bool> Intent;
            internal readonly Dictionary<ModRow, bool> Targets;
            internal readonly List<string> Changes;
            internal ActivationProposal(Dictionary<ModRow, bool> intent, Dictionary<ModRow, bool> targets, List<string> changes)
            {
                Intent = intent;
                Targets = targets;
                Changes = changes;
            }
        }

        private bool MainControlsEnabled => failedDetails == null && addPage == AddPage.Closed && history == null && activationProposal == null && updateReview.Count == 0 && transferReview == null;
        private bool CanMoveActivation(ModRow row) => !IsManager(row) && DllPackage.Supports(row);
        private bool PlannedEnabled(ModRow row) =>
            toggles.TryGetValue(row, out var motion) ? motion.Target : IsEnabled(row);

        private bool VisualEnabled(ModRow row) =>
            !QueuedRemovalDisable(row) && (QueuedDependencyEnable(row) || PlannedEnabled(row));

        private void CancelActivation(ModRow row)
        {
            foreach (var entry in removalDependents)
                if (entry.Value.Contains(row)) { CancelRemoval(entry.Key); return; }
            foreach (var entry in queuedPlans)
                if (entry.Value.Enable.Contains(row)) { CancelInstall(entry.Key); return; }
            PlanActivation(row);
        }

        private void PlanActivation(ModRow row)
        {
            if (!CanMoveActivation(row) || removals.Contains(row) || QueuedDependencyEnable(row) || QueuedRemovalDisable(row) || activationProposal != null) return;
            try
            {
                dependencyGraph ??= DllPackage.ReadDependencies(rows);
                var intent = new Dictionary<ModRow, bool>(activationIntent);
                if (!intent.Remove(row))
                {
                    if (PlannedEnabled(row) != IsEnabled(row))
                    {
                        foreach (var owner in activationIntent)
                            if (dependencyGraph.Closure(owner.Key, owner.Value).Contains(row)) intent.Remove(owner.Key);
                    }
                    else intent[row] = !IsEnabled(row);
                }

                if (intent.TryGetValue(row, out bool enabling) && enabling &&
                    new List<ModRow>(dependencyGraph.Closure(row, true)).Exists(item => dependencyGraph.Missing(item).Count > 0))
                {
                    var entries = new List<ReleaseChecks.Entry>(compatibilityEntries);
                    var inventory = new List<ModRow>(rows);
                    var unavailable = rows.FindAll(item => !PlannedEnabled(item) || removals.Contains(item));
                    ShowAdd(AddPage.Menu);
                    AddWork(async token => await PlanCatalogInstall(default, inventory,
                        entries.Count == 0 ? await ReleaseChecks.ReadCatalog(token) : entries, unavailable, token, row),
                        AcceptInstallPlan, DiscardInstallPlan);
                    return;
                }
                var targets = dependencyGraph.Plan(intent, IsEnabled, CanMoveActivation, removals.Contains);
                var changes = new List<string>();
                bool affectsOthers = false;
                foreach (var item in rows)
                {
                    bool actual = IsEnabled(item);
                    bool next = targets.TryGetValue(item, out bool target) ? target : actual;
                    if (next == PlannedEnabled(item)) continue;
                    if (QueuedDependencyEnable(item) || QueuedRemovalDisable(item))
                        throw new IOException("Cancel the linked operation first: " + item.Name);
                    changes.Add((next == actual ? "Cancel pending change: " : next ? "Enable: " : "Disable: ") + item.Name);
                    affectsOthers |= item != row;
                }
                rowMessages.Remove(row);
                var proposal = new ActivationProposal(intent, targets, changes);
                if (affectsOthers)
                {
                    activationConfirm = intent.TryGetValue(row, out bool targetState) ? (targetState ? "Enable All" : "Disable All") : "Confirm";
                    activationScroll = Vector2.zero;
                    activationProposal = proposal;
                }
                else ApplyActivation(proposal);
            }
            catch (Exception error)
            {
                rowMessages[row] = FriendlyError(error);
                LoggerInstance.Warning($"{row.Name}: {error.Message}");
            }
        }

        private void ApplyActivation(ActivationProposal proposal)
        {
            activationIntent.Clear();
            foreach (var item in proposal.Intent) activationIntent.Add(item.Key, item.Value);
            float now = Time.unscaledTime;
            foreach (var row in rows)
            {
                bool actual = IsEnabled(row);
                bool target = proposal.Targets.TryGetValue(row, out bool requested) ? requested : actual;
                if (PlannedEnabled(row) == target) continue;
                float from = toggles.TryGetValue(row, out var previous) ? previous.Position(now) : actual ? 1 : 0;
                toggles[row] = new ToggleMotion(from, target, now);
                rowMessages.Remove(row);
            }
            activationProposal = null;
        }

        private void DrawActivationConfirmation()
        {
            var proposal = activationProposal;
            bool updating = proposal == null;
            var changes = updating ? updateReviewLines : proposal.Changes;
            var panel = AddRect();
            float height = Mathf.Min(panel.height, 126 + Mathf.Max(32, changes.Count * 32));
            var popup = new Rect(panel.x, panel.yMax - height, panel.width, height);
            if (Event.current.type == EventType.MouseDown && !popup.Contains(Event.current.mousePosition))
            {
                activationProposal = null;
                Event.current.Use();
                return;
            }
            Rounded(popup, Surface, Border, 22);
            Text(new Rect(popup.x + 24, popup.y + 12, popup.width - 48, 43), updating ? "Confirm " + (transferReview?.Kind ?? "updates") : "Confirm dependency changes", 25, Ink, true);
            var list = new Rect(popup.x + 24, popup.y + 65, popup.width - 48, popup.height - 126);
            activationScroll = GUI.BeginScrollView(list, activationScroll,
                new Rect(0, 0, list.width - 16, Math.Max(1, changes.Count * 32)));
            try
            {
                for (int i = 0; i < changes.Count; i++)
                    DrawMessage(new Rect(0, 32 * i, list.width - 22, 32), changes[i], Ink);
            }
            finally { GUI.EndScrollView(); }
            if (CancelButton(new Rect(popup.x + 24, popup.yMax - 50, 120, 39)))
            {
                activationProposal = null;
                ClearUpdateReview();
            }
            Color confirmColor = activationConfirm == "Disable All" && !updating ? RemoveColor : Green;
            if (Control(new Rect(popup.xMax - 144, popup.yMax - 50, 120, 39), updating ? "Confirm" : activationConfirm,
                confirmColor, hoverColor: confirmColor))
            {
                if (transferReview is var review && review.HasValue)
                {
                    var item = review.Value;
                    ClearUpdateReview();
                    QueueTransfer(item.Row, item.Asset, item.Kind);
                }
                else if (updating) ConfirmUpdateAll();
                else ApplyActivation(proposal);
            }
        }

        private Dictionary<ModRow, bool> CollectActivationOperations(List<object> operations)
        {
            if (activationIntent.Count == 0) return new Dictionary<ModRow, bool>();
            try
            {
                var graph = DllPackage.ReadDependencies(rows);
                var plan = graph.Plan(activationIntent, IsEnabled, CanMoveActivation, removals.Contains);
                var moves = new List<object>();
                foreach (var entry in plan)
                    if (IsEnabled(entry.Key) != entry.Value)
                        moves.Add(DllPackage.CreateOperation(entry.Key, IsEnabled(entry.Key), entry.Value, null, null));
                if (moves.Count > 0) operations.Add(new { Kind = "ActivationGroup", Moves = moves });
                return plan;
            }
            catch (Exception error)
            {
                LoggerInstance.Error("Dependency changes were not scheduled: " + error.Message);
                return new Dictionary<ModRow, bool>();
            }
        }
    }
}
