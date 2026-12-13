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

        private bool MainControlsEnabled => !ModalOpen && installedMenu == InstalledMenu.Closed;
        private bool CanMoveActivation(ModRow row) => !IsManager(row) &&
            (DllPackage.Supports(row) || DllPackage.OwnedArchive(row) != null);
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
            var review = transferReview;
            var details = new List<DialogRow>();
            var notices = new List<DialogNotice>();
            string action;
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
            }
            else if (proposal == null)
            {
                action = "Confirm Updates";
                details.Add(new DialogRow(updateReview.Count == 1 ? "1 mod will be updated" : $"{updateReview.Count} mods will be updated"));
                foreach (var item in updateReview)
                {
                    details.Add(new DialogRow(item.Row.Name, Heading: true));
                    details.Add(new DialogRow(item.Row.Version + "  \u2192", item.Asset.Version, Green));
                    if (!item.Asset.CatalogCompatible)
                        details.Add(new DialogRow("Compatibility unconfirmed", Tint: Pending, Divider: true));
                    else details.Add(new DialogRow("Compatibility", "Working", Green, Divider: true));
                }
            }
            else
            {
                action = activationConfirm == "Disable All" ? "Confirm Disable" : "Confirm Enable";
                details.Add(new DialogRow("Affected mods", proposal.Changes.Count.ToString()));
                if (action == "Confirm Disable")
                    notices.Add(new DialogNotice("Disabled files move to a separate folder and can be re-enabled.", Pending));
                foreach (string change in proposal.Changes) details.Add(new DialogRow(change, Divider: true));
            }
            notices.Add(new DialogNotice("Restart required to apply changes.", Pending));
            DrawDialog(action, details, notices.ToArray(), ref activationScroll, action, action == "Confirm Disable",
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
                });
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
                throw new IOException("Dependency changes could not be prepared: " + error.Message, error);
            }
        }
    }
}
