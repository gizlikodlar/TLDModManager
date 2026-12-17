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
        private readonly record struct ActivationChange(ModRow Row, bool Enable, bool Cancellation);

        private sealed class ActivationProposal
        {
            internal readonly Dictionary<ModRow, bool> Intent;
            internal readonly Dictionary<ModRow, bool> Targets;
            internal readonly List<ActivationChange> Changes;
            internal ActivationProposal(Dictionary<ModRow, bool> intent, Dictionary<ModRow, bool> targets, List<ActivationChange> changes)
            {
                Intent = intent;
                Targets = targets;
                Changes = changes;
            }
        }

        private bool MainControlsEnabled => !ModalOpen && installedMenu == InstalledMenu.Closed;
        private bool CanMoveActivation(ModRow row) => !IsManager(row) && !HasQueuedRepair(row) && !IsPreparingRepair(row) &&
            ((row.HasGeneratedComponents && !row.HasUnverifiedGeneratedComponents) || (!row.ComponentActivationMismatch &&
                (row.ManagedFlatPackage || DllPackage.Supports(row) || DllPackage.OwnedArchive(row) != null)));
        private bool PlannedEnabled(ModRow row) =>
            toggles.TryGetValue(row, out var motion) ? motion.Target : IsEnabled(row);

        private bool VisualEnabled(ModRow row) =>
            !QueuedRemovalDisable(row) && (QueuedDependencyEnable(row) || PlannedEnabled(row));

        private List<ActivationChange> DescribeActivation(Dictionary<ModRow, bool> targets)
        {
            var changes = new List<ActivationChange>();
            foreach (var row in rows)
            {
                bool actual = IsEnabled(row);
                bool previous = PlannedEnabled(row);
                bool next = targets.TryGetValue(row, out bool target) ? target : actual;
                if (previous != next)
                    changes.Add(new ActivationChange(row, next == actual ? previous : next, next == actual));
            }
            return changes;
        }

        private void CancelActivation(ModRow row)
        {
            foreach (var entry in transferDependencyPlans)
                if (entry.Value.Enable.Contains(row)) { CancelTransfer(entry.Key); return; }
            if (QueuedRemovalDisable(row)) { CancelRemoval(row); return; }
            foreach (var entry in queuedPlans)
                if (entry.Value.Enable.Contains(row)) { CancelInstall(entry.Key); return; }
            PlanActivation(row);
        }

        private void PlanActivation(ModRow row)
        {
            if (!CanMoveActivation(row) || removalPlans.ContainsKey(row) || QueuedDependencyEnable(row) || activationProposal != null) return;
            try
            {
                dependencyGraph ??= DllPackage.ReadDependencies(rows, DependencyEntries);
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
                    const bool extended = true;
                    var inventory = new List<ModRow>(rows);
                    var unavailable = rows.FindAll(item => !PlannedEnabled(item) || IsRemovalQueued(item));
                    ShowAdd(AddPage.Menu);
                    AddWork(async token => await PlanCatalogInstall(default, inventory,
                        await DependencyCatalogEntries(entries, token, extended), unavailable, token, row),
                        AcceptInstallPlan, DiscardInstallPlan);
                    return;
                }
                var targets = dependencyGraph.Plan(intent, IsEnabled, CanMoveActivation, IsRemovalQueued);
                var changes = DescribeActivation(targets);
                foreach (var change in changes)
                    if (QueuedDependencyEnable(change.Row) || QueuedRemovalDisable(change.Row))
                        throw new IOException("Cancel the linked operation first: " + change.Row.Name);
                rowMessages.Remove(row);
                var proposal = new ActivationProposal(intent, targets, changes);
                if (changes.Exists(change => change.Cancellation || change.Row != row))
                {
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
            InvalidateExitPlan();
        }

        private void DrawActivationConfirmation()
        {
            var proposal = activationProposal;
            var review = transferReview;
            var details = new List<DialogRow>();
            var notices = new List<DialogNotice>();
            string action;
            string backLabel = null;
            bool restart = true;
            bool destructive = false;
            if (review.HasValue)
            {
                var item = review.Value;
                action = "Confirm " + item.Kind;
                details.Add(new DialogRow(item.Row.Name, Heading: true));
                details.Add(new DialogRow("Installed version", item.Row.Version));
                details.Add(new DialogRow("Target version", item.Asset.Version, Green));
                details.Add(new DialogRow("Source", IsCatalogCandidate(item.Asset) ? "Community catalog (GitHub release)" : item.Asset.Url == null ? "Local backup" : "GitHub"));
                details.Add(new DialogRow("Compatibility", item.Asset.CatalogCompatible ? "Working" : "Unconfirmed",
                    item.Asset.CatalogCompatible ? Green : Pending));
                if (!item.Asset.CatalogCompatible) notices.Add(new DialogNotice("Compatibility unconfirmed.", Pending));
                if (IsCatalogCandidate(item.Asset) && sources.TryGetValue(item.Row, out var source) &&
                    source.CatalogIdentity.HasValue && source.Error != null)
                {
                    notices.Add(new DialogNotice(source.Error, Pending));
                    notices.Add(new DialogNotice("The update requires publisher and package verification. Update from File is available in Manage Mod.", Pending));
                }
            }
            else if (proposal == null)
            {
                action = "Confirm Updates";
                details.Add(new DialogRow(updateReview.Count == 1 ? "1 mod will be updated" : $"{updateReview.Count} mods will be updated"));
                foreach (var item in updateReview)
                {
                    details.Add(new DialogRow(item.Row.Name, Heading: true));
                    details.Add(new DialogRow(item.Row.Version + "  ->", item.Asset.Version, Green));
                    if (!item.Asset.CatalogCompatible)
                        details.Add(new DialogRow("Compatibility unconfirmed", Tint: Pending, Divider: true));
                    else details.Add(new DialogRow("Compatibility", "Working", Green, Divider: true));
                }
            }
            else
            {
                bool cancels = proposal.Changes.Exists(change => change.Cancellation);
                bool enables = proposal.Changes.Exists(change => !change.Cancellation && change.Enable);
                bool disables = proposal.Changes.Exists(change => !change.Cancellation && !change.Enable);
                restart = enables || disables;
                destructive = disables;
                action = !restart && cancels ? "Confirm Cancellation" :
                    cancels || enables && disables ? "Confirm Changes" : disables ? "Confirm Disable" : "Confirm Enable";
                if (cancels) backLabel = "Go Back";
                details.Add(new DialogRow("Affected mods", proposal.Changes.Count.ToString()));
                if (cancels)
                {
                    details.Add(new DialogRow("Pending changes to cancel", Heading: true));
                    foreach (var change in proposal.Changes)
                        if (change.Cancellation)
                            details.Add(new DialogRow(change.Row.Name, change.Enable ? "Pending Enable" : "Pending Disable", Divider: true));
                    notices.Add(new DialogNotice("Cancelling pending changes does not require a restart.", Green));
                }
                if (restart)
                {
                    if (cancels) details.Add(new DialogRow("New pending changes", Heading: true));
                    foreach (var change in proposal.Changes)
                        if (!change.Cancellation)
                            details.Add(new DialogRow(change.Row.Name, change.Enable ? "Enable" : "Disable", Divider: true));
                }
                if (disables)
                    notices.Add(new DialogNotice("Disabled files move to a separate folder and can be re-enabled.", Pending));
            }
            if (restart) notices.Add(new DialogNotice("Restart required to apply changes.", Pending));
            DrawDialog(action, details, notices.ToArray(), ref activationScroll, action, destructive,
                () => { activationProposal = null; ClearUpdateReview(); },
                () =>
                {
                    if (review.HasValue)
                    {
                        var item = review.Value;
                        ClearUpdateReview();
                        QueueTransfer(item.Row, item.Asset, item.Kind);
                    }
                    else if (proposal == null) ConfirmUpdateAll();
                    else ApplyActivation(proposal);
                }, cancelLabel: backLabel);
        }

        private Dictionary<ModRow, bool> CollectActivationOperations(List<object> operations)
        {
            if (activationIntent.Count == 0) return new Dictionary<ModRow, bool>();
            try
            {
                var graph = DllPackage.ReadDependencies(rows, DependencyEntries);
                var plan = graph.Plan(activationIntent, IsEnabled, CanMoveActivation, IsRemovalQueued);
                var moves = new List<object>();
                foreach (var entry in plan)
                {
                    if (IsEnabled(entry.Key) == entry.Value) continue;
                    CollectActivationMove(operations, moves, entry.Key, entry.Value);
                }
                FlushActivationMoves(operations, moves);
                return plan;
            }
            catch (Exception error)
            {
                throw new IOException("Dependency changes could not be prepared: " + error.Message, error);
            }
        }

        private void CollectActivationMove(List<object> operations, List<object> moves, ModRow row, bool target)
        {
            if (!row.ManagedFlatPackage && !row.HasGeneratedComponents)
            {
                moves.Add(DllPackage.CreateOperation(row, IsEnabled(row), target, null, null));
                return;
            }
            FlushActivationMoves(operations, moves);
            operations.Add(row.HasGeneratedComponents
                ? DllPackage.GeneratedActivationOperation(row, target)
                : DllPackage.FlatActivationOperation(row, target));
        }

        private static void FlushActivationMoves(List<object> operations, List<object> moves)
        {
            if (moves.Count == 0) return;
            operations.Add(new { Kind = "ActivationGroup", Moves = moves.ToArray() });
            moves.Clear();
        }
    }
}
