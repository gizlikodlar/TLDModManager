using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private bool recoveryChecked;
        private string recoveryPlan;
        private string unresolvedRecoveryPlan;
        private bool canRecoverActivation;
        private string recoveryStartError;
        private Vector2 recoveryScroll;

        private void CheckInterruptedTransactions()
        {
            if (recoveryChecked) return;
            recoveryChecked = true;
            try
            {
                if (!Directory.Exists(DllPackage.Root)) return;
                foreach (string path in Directory.EnumerateFiles(DllPackage.Root, "*.json"))
                {
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)) continue;
                    recoveryPlan = unresolvedRecoveryPlan = path;
                    using var document = JsonDocument.Parse(File.ReadAllText(path));
                    canRecoverActivation = File.Exists(Path.Combine(DllPackage.Root,
                        Path.GetFileNameWithoutExtension(path) + ".recovery", "files.json")) ||
                        document.RootElement.TryGetProperty("Operations", out var jobs) &&
                        jobs.ValueKind == JsonValueKind.Array && jobs.GetArrayLength() == 1 &&
                        jobs[0].TryGetProperty("Kind", out var kind) && kind.GetString() == "ActivationGroup";
                    break;
                }
                if (recoveryPlan != null) SetOpen(true);
            }
            catch (Exception error)
            {
                if (recoveryPlan != null) SetOpen(true);
                LoggerInstance.Warning("Interrupted-transaction scan: " + error.Message);
            }
        }

        private void DrawRecoveryNotice()
        {
            var rows = new List<DialogRow>
            {
                new("Transaction", Path.GetFileNameWithoutExtension(recoveryPlan)),
                new(canRecoverActivation
                    ? "The recovery helper checks the source, destination and backups before it changes any files. The game closes when recovery starts. Open it again after the helper finishes."
                    : "Keep the transaction plan, mod files and backups. This transaction requires manual review before continuing.")
            };
            if (recoveryStartError != null) rows.Add(new DialogRow(recoveryStartError, Tint: ErrorColor));
            DrawDialog("Interrupted mod operation", rows, Array.Empty<DialogNotice>(), ref recoveryScroll,
                canRecoverActivation ? "Complete" : "Close", false,
                canRecoverActivation ? () => StartRecovery("Rollback") : null,
                canRecoverActivation ? () => StartRecovery("Complete") : () => recoveryPlan = null,
                cancelLabel: "Rollback");
        }

        private void StartRecovery(string mode)
        {
            recoveryStartError = null;
            try
            {
                string helperPath = Path.Combine(DllPackage.Root, Guid.NewGuid().ToString("N") + ".recovery.ps1");
                using (var resource = typeof(DllPackage).Assembly.GetManifestResourceStream("ApplyPackage.ps1")
                    ?? throw new IOException("The recovery helper resource is missing."))
                using (var file = new FileStream(helperPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    resource.CopyTo(file);
                    file.Flush(flushToDisk: true);
                }
                using var game = Process.GetCurrentProcess();
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
                    { UseShellExecute = false, CreateNoWindow = true };
                foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                    helperPath, "-Plan", recoveryPlan, "-Mode", mode, "-WaitForGamePid", game.Id.ToString() })
                    start.ArgumentList.Add(arg);
                using var helper = Process.Start(start) ?? throw new IOException("Could not start the recovery helper.");
                exitPlanPrepared = true;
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
