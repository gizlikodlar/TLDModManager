using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private bool recoveryChecked;
        private string recoveryPlan;
        private string unresolvedRecoveryPlan;
        private sealed class TransactionReport
        {
            public TransactionReport() { }

            public string Status { get; set; }
            public bool CanRetry { get; set; }
            public bool CanCancel { get; set; }
            public bool CanRecover { get; set; }
            public bool NeedsReleaseEvidence { get; set; }
            public string Detail { get; set; }
        }
        private Task<TransactionReport> recoveryInspection;
        private TransactionReport recoveryReport;
        private string recoveryStartError;
        private Vector2 recoveryScroll;

        private bool HasPendingRecovery => unresolvedRecoveryPlan != null && File.Exists(unresolvedRecoveryPlan);

        private bool TryOpenPendingRecovery()
        {
            if (!HasPendingRecovery && !FindPendingRecovery()) return false;
            recoveryPlan = unresolvedRecoveryPlan;
            return true;
        }

        internal static string FindRetainedPlan(string root)
        {
            if (!Directory.Exists(root)) return null;
            foreach (string path in Directory.EnumerateFiles(root, "*.json"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _))
                    return path;
            return null;
        }

        private bool FindPendingRecovery()
        {
            unresolvedRecoveryPlan = null;
            recoveryReport = null;
            recoveryStartError = null;
            recoveryInspection = null;
            try
            {
                string path = FindRetainedPlan(DllPackage.Root);
                if (path == null) return false;
                unresolvedRecoveryPlan = path;
                var token = shutdown.Token;
                recoveryInspection = Task.Run<Task<TransactionReport>>(() => InspectTransaction(path, token), token).Unwrap();
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LoggerInstance?.Warning("Interrupted-transaction scan: " + error.Message);
                return false;
            }
        }

        private string RecoveryTitle => recoveryReport?.Status switch
        {
            "PreflightFailed" => "Preflight Failed",
            "InterruptedOperation" => "Interrupted Operation",
            "Completed" => "Completed",
            _ => "Recovery Required"
        };

        private void CheckInterruptedTransactions()
        {
            if (recoveryInspection is { IsCompleted: true } inspection)
            {
                recoveryInspection = null;
                if (inspection.IsCompletedSuccessfully) recoveryReport = inspection.Result;
                else if (inspection.IsFaulted)
                {
                    recoveryStartError = "The transaction could not be safely inspected. The plan and files were retained.";
                    LoggerInstance.Warning("Transaction inspection: " + inspection.Exception.GetBaseException().Message);
                }
            }
            if (!recoveryChecked)
            {
                recoveryChecked = true;
                if (FindPendingRecovery())
                {
                    recoveryPlan = unresolvedRecoveryPlan;
                    SetOpen(true);
                }
            }
            else if (unresolvedRecoveryPlan != null && !HasPendingRecovery)
            {
                bool wasViewing = recoveryPlan != null;
                FindPendingRecovery();
                if (wasViewing) recoveryPlan = unresolvedRecoveryPlan;
            }
        }

        private async Task<TransactionReport> InspectTransaction(string plan, CancellationToken token, bool prepare = false)
        {
            var helper = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".recovery.ps1");
            var evidence = helper + ".json";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                WriteRecoveryHelper(helper);
                if (prepare)
                {
                    byte[] planBytes = File.ReadAllBytes(plan);
                    var releases = ReleaseChecks.CreateRecoveryReleaseEvidence(planBytes, ReadCachedUnifiedCatalog());
                    if (releases == null)
                    {
                        var catalog = await ReadUnifiedCatalog(timeout.Token).ConfigureAwait(false);
                        releases = ReleaseChecks.CreateRecoveryReleaseEvidence(planBytes, catalog.Entries);
                    }
                    if (releases == null)
                        return new TransactionReport { Status = "PreflightFailed", CanCancel = true, NeedsReleaseEvidence = true,
                            Detail = "The catalog could not verify the exact release in the retained transaction." };
                    File.WriteAllBytes(evidence, releases);
                }
                var start = RecoveryHelperStartInfo(helper, plan, prepare ? "PrepareRetry" : "InspectTransaction");
                if (prepare)
                {
                    start.ArgumentList.Add("-ReleaseEvidence");
                    start.ArgumentList.Add(evidence);
                }
                start.RedirectStandardOutput = true;
                start.RedirectStandardError = true;
                using var process = Process.Start(start) ?? throw new IOException("Could not start the transaction inspector.");
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited) process.Kill();
                    throw;
                }
                if (process.ExitCode != 0)
                    throw new IOException("Transaction inspector failed: " + (await error.ConfigureAwait(false)).Trim());
                return JsonSerializer.Deserialize<TransactionReport>(await output.ConfigureAwait(false))
                    ?? throw new IOException("The transaction inspector did not return a result.");
            }
            finally
            {
                try { File.Delete(helper); File.Delete(evidence); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    operationEvents.Enqueue(() => LoggerInstance.Warning("Transaction inspector cleanup: " + error.Message));
                }
            }
        }

        private void DrawRecoveryNotice()
        {
            var report = recoveryReport;
            var rows = new List<DialogRow>
            {
                new("Transaction", Path.GetFileNameWithoutExtension(recoveryPlan)),
                new(report?.Status switch
                {
                    "PreflightFailed" => "Validation stopped the transaction before any mod files were applied.",
                    "InterruptedOperation" => "File changes had started. The helper will verify the recorded file state again before completing or rolling back.",
                    "Completed" => "The transaction reached a verified final state. The retained plan is available for review.",
                    _ => recoveryInspection != null ? "Checking the transaction journal and package files..." :
                        "The file state could not be verified safely. Keep the transaction plan, mod files and backups for manual review."
                })
            };
            if (!string.IsNullOrWhiteSpace(report?.Detail)) rows.Add(new DialogRow(report.Detail));
            if (recoveryStartError != null) rows.Add(new DialogRow(recoveryStartError, Tint: ErrorColor));
            if (recoveryInspection != null)
            {
                DrawDialog("Inspecting transaction", rows, Array.Empty<DialogNotice>(), ref recoveryScroll, "Close", false,
                    null, () => recoveryPlan = null);
                return;
            }
            if (report?.CanRetry == true || report?.CanCancel == true)
            {
                rows.Add(new DialogRow("Cancel Operation archives the plan after the game closes. Staging files and backups are retained."));
                bool canRetry = report.CanRetry;
                bool canPrepare = report.NeedsReleaseEvidence;
                if (canPrepare) rows.Add(new DialogRow("Prepare Retry verifies the pinned releases and preserves the original plan. Retry applies the reviewed transaction."));
                DrawDialog(RecoveryTitle, rows, Array.Empty<DialogNotice>(), ref recoveryScroll,
                    canRetry ? "Retry" : canPrepare ? "Prepare Retry" : "Cancel Operation", false, () => recoveryPlan = null,
                    canPrepare ? PrepareRetry : () => StartRecovery(canRetry ? "Retry" : "Cancel"), cancelLabel: "Close",
                    extraActions: (canRetry || canPrepare) && report.CanCancel
                        ? new (string, Action)[] { ("Cancel Operation", () => StartRecovery("Cancel")) } : null);
                return;
            }
            bool canRecover = report?.CanRecover == true;
            if (canRecover) rows.Add(new DialogRow("The game closes when recovery starts. Open it again after the helper finishes."));
            DrawDialog(recoveryInspection != null ? "Inspecting transaction" : RecoveryTitle, rows,
                Array.Empty<DialogNotice>(), ref recoveryScroll, canRecover ? "Complete" : "Close", false,
                canRecover ? () => StartRecovery("Rollback") : null,
                canRecover ? () => StartRecovery("Complete") : () => recoveryPlan = null, cancelLabel: "Rollback");
        }

        private void PrepareRetry()
        {
            if (recoveryInspection != null || recoveryPlan == null) return;
            string plan = recoveryPlan;
            var token = shutdown.Token;
            recoveryStartError = null;
            recoveryInspection = Task.Run<Task<TransactionReport>>(() => InspectTransaction(plan, token, prepare: true), token).Unwrap();
        }

        private static void WriteRecoveryHelper(string path)
        {
            using var resource = typeof(DllPackage).Assembly.GetManifestResourceStream("ApplyPackage.ps1")
                ?? throw new IOException("The recovery helper resource is missing.");
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            resource.CopyTo(file);
            file.Flush(flushToDisk: true);
        }

        private static ProcessStartInfo RecoveryHelperStartInfo(string helper, string plan, string mode)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
                { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                helper, "-Plan", plan, "-Mode", mode })
                start.ArgumentList.Add(arg);
            return start;
        }

        private void StartRecovery(string mode)
        {
            recoveryStartError = null;
            try
            {
                string helperPath = Path.Combine(DllPackage.Root, Guid.NewGuid().ToString("N") + ".recovery.ps1");
                WriteRecoveryHelper(helperPath);
                using var game = Process.GetCurrentProcess();
                var start = RecoveryHelperStartInfo(helperPath, recoveryPlan, mode);
                start.ArgumentList.Add("-WaitForGamePid");
                start.ArgumentList.Add(game.Id.ToString());
                using var helper = Process.Start(start) ?? throw new IOException("Could not start the recovery helper.");
                exitPlanHandled = true;
                recoveryPlan = null;
                Application.Quit();
            }
            catch (Exception error)
            {
                recoveryStartError = "Recovery could not be started. The transaction plan was retained.";
                LoggerInstance.Error(recoveryStartError + " " + error);
            }
        }
    }
}
