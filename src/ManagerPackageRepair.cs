using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private readonly Dictionary<string, DllPackage.PackageRepairOperation> queuedPackageRepairs = new(StringComparer.OrdinalIgnoreCase);
        private ModRow packageRepairReview;
        private Vector2 packageRepairScroll;
        private Task<DllPackage.PackageRepairOperation> packageRepairTask;
        private ModRow preparingPackageRepair;
        private long repairActivityId;

        private bool HasQueuedRepair(ModRow row) => row.Path != null && queuedPackageRepairs.ContainsKey(row.Path);
        private bool IsPreparingRepair(ModRow row) => row.Path != null && preparingPackageRepair != null &&
            string.Equals(row.Path, preparingPackageRepair.Path, StringComparison.OrdinalIgnoreCase);

        private bool CanPreparePackageRepair(ModRow row) =>
            row.PackageIntegrity?.CanRepair == true && !Busy(row) && !IsRowPendingRestart(row) &&
            !PreparingOperations && inventoryRefresh == null && unresolvedRecoveryPlan == null;

        private void DrawPackageRepairReview()
        {
            var row = packageRepairReview;
            if (row?.PackageIntegrity is not { CanRepair: true } integrity) return;
            var details = new List<DialogRow> { new("Package", row.Name), new("Installed version", integrity.Package.Version) };
            foreach (var change in integrity.Damage)
                details.Add(new(change.Original.Length == 0 ? "Missing" : "SHA-256 mismatch", change.Member.Target, Pending));
            DrawDialog("Repair Package", details,
                new[] { new DialogNotice("Repair uses verified files from the installed version and applies after the game closes.", Muted) },
                ref packageRepairScroll, "Queue Repair", false, () => packageRepairReview = null, () =>
                {
                    packageRepairReview = null;
                    if (!CanPreparePackageRepair(row)) return;
                    preparingPackageRepair = row;
                    var token = shutdown.Token;
                    repairActivityId = StartLauncherActivity(VerificationActivity);
                    packageRepairTask = Task.Run<Task<DllPackage.PackageRepairOperation>>(() =>
                        DllPackage.StageInstalledRepair(DllPackage.PackageDirectories.Current, row, integrity, token), token).Unwrap();
                });
        }

        private void CompletePackageRepair()
        {
            if (packageRepairTask is not { IsCompleted: true } task) return;
            var row = preparingPackageRepair;
            packageRepairTask = null;
            preparingPackageRepair = null;
            FinishLauncherActivity(repairActivityId, task.IsCompletedSuccessfully);
            if (task.IsCompletedSuccessfully)
            {
                queuedPackageRepairs[row.Path] = task.Result;
                InvalidateExitPlan();
            }
            else if (task.IsFaulted)
            {
                var error = task.Exception.GetBaseException();
                interactionError = row.Name + " repair could not be prepared. " + FriendlyError(error);
                ReportLauncherMessage(interactionError, OperationError(error).Kind);
                LoggerInstance.Warning("Package repair could not be prepared: " + error);
            }
        }

        private void CancelPackageRepair(ModRow row)
        {
            if (!queuedPackageRepairs.TryGetValue(row.Path, out var queued)) return;
            // The files are private drafts. Remove the plan before cleaning up so a failed cleanup cannot queue it again.
            queuedPackageRepairs.Remove(row.Path);
            InvalidateExitPlan();
            try { DllPackage.DiscardInstalledRepair(queued); }
            catch (Exception error) { ReportInteractionError("Repair cancelled. Could not remove its staged files.", error); }
        }
    }
}
