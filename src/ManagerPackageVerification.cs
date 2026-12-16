using System;
using System.Collections.Generic;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private const string PackageVerificationNotification = "package-verification";
        private PackageVerificationReport packageVerificationReport;
        private bool startupPackageVerificationComplete, startupPackageReviewPending, startupPackageReviewRequested;
        private bool manualPackageVerificationRequested, manualPackageReviewReady;
        private bool packageVerificationOpen;
        private List<DialogRow> packageVerificationRows;
        private float[] packageVerificationOffsets;
        private float packageVerificationWidth;
        private Vector2 packageVerificationScroll;
        private Action drawPackageVerification, closePackageVerification;

        private void ApplyPackageVerificationReport(PackageVerificationReport report)
        {
            // A deferred automatic scan is not evidence that previously reported files are fixed.
            bool manual = manualPackageVerificationRequested;
            manualPackageVerificationRequested = false;
            if (!manual && report.Summary.Deferred) return;
            packageVerificationReport = report;
            packageVerificationRows = null;
            manualPackageReviewReady |= manual;
            if (report.Summary.Deferred) return;

            bool startup = !startupPackageVerificationComplete;
            if (startup)
            {
                startupPackageVerificationComplete = true;
                startupPackageReviewPending = report.WarningCount > 0;
            }
            else if (report.WarningCount == 0) startupPackageReviewPending = false;

            if (!report.MissingDependencies.HasValue) return;
            ReconcilePackageVerificationNotification(Notifications, report, startup || manual);
        }

        internal static void ReconcilePackageVerificationNotification(NotificationStore notifications,
            PackageVerificationReport report, bool quiet)
        {
            if (report.Summary.Deferred || !report.MissingDependencies.HasValue) return;
            if (report.WarningCount == 0)
            {
                notifications.Remove(PackageVerificationNotification);
                return;
            }
            string detail = report.WarningCount == 1 ? "One issue needs attention." :
                $"{report.WarningCount} entries need attention.";
            notifications.Set(PackageVerificationNotification, "Package verification", detail,
                NotificationLevel.Warning, action: PackageVerificationNotification, targets: report.WarningTargets);
            if (quiet) notifications.SuppressToast(PackageVerificationNotification);
        }

        private void ShowReadyPackageVerification()
        {
            if (!manualPackageReviewReady && !(startupPackageReviewPending && startupPackageReviewRequested)) return;
            if (!visible || !open || ModalOpen || inventoryRefresh != null) return;
            OpenPackageVerification();
        }

        private void OpenPackageVerification()
        {
            startupPackageReviewPending = manualPackageReviewReady = false;
            packageVerificationOpen = true;
            packageVerificationScroll = default;
            packageVerificationRows = null;
            var notice = notificationStore?.Items.Find(item => item.Key == PackageVerificationNotification);
            if (notice == null) return;
            notificationStore.MarkRead(notice);
            notificationStore.SuppressToast(PackageVerificationNotification);
        }

        private void ClosePackageVerification()
        {
            packageVerificationOpen = false;
            packageVerificationRows = null;
            packageVerificationOffsets = null;
        }

        private List<DialogRow> BuildPackageVerificationRows(PackageVerificationReport report)
        {
            var result = new List<DialogRow>();
            var summary = report.Summary;
            string Count(int count) => summary.Deferred ? "Not checked" : count.ToString();
            result.Add(new("Verified Packages", Count(summary.Verified), summary.Verified > 0 ? SuccessColor : Muted));
            result.Add(new("Incomplete Packages", Count(report.Incomplete), report.Incomplete > 0 ? Pending : Muted));
            result.Add(new("Modified Packages", Count(report.Modified), report.Modified > 0 ? Pending : Muted));
            result.Add(new("Missing Dependencies", report.MissingDependencies?.ToString() ?? "Unavailable",
                report.MissingDependencies > 0 ? Pending : Muted));
            result.Add(new("Unverified or unmanaged packages", Count(report.Unverified), Muted, Divider: true));
            if (summary.UnmatchedOwnershipRecords is { Count: > 0 } records)
                result.Add(new("Unmatched ownership records", records.Count.ToString(), Pending, Divider: true));
            if (summary.Deferred)
            {
                result.Add(new(summary.Message, Tint: Pending));
                if (HasPendingRecovery)
                    result.Add(new(null, Button: "View Recovery", Action: () =>
                    {
                        if (TryOpenPendingRecovery()) ClosePackageVerification();
                    }));
            }
            else if (report.WarningCount == 0 && report.MissingDependencies.HasValue)
            {
                string message = summary.Verified == 0 ? "No installed packages were verified." :
                    report.Unverified == 0 ? "Package verification completed successfully." :
                    "No issues found in the verified packages.";
                result.Add(new(message, Tint: summary.Verified > 0 ? SuccessColor : Muted));
            }
            foreach (var item in report.Items)
            {
                result.Add(new(item.Name, Tint: item.Warning ? Pending : Ink, Heading: true));
                foreach (var detail in item.Details)
                    result.Add(new(detail.Label, detail.Value, item.Warning ? Pending : Muted));
                if (item.Path != null)
                    result.Add(new(null, Button: "Manage Mod", Divider: true, Action: () =>
                    {
                        var installed = rows.Find(row => string.Equals(row.Path, item.Path, StringComparison.OrdinalIgnoreCase));
                        if (installed == null) return;
                        ClosePackageVerification();
                        OpenHistory(installed, Logical(RevealedPanel()).position);
                    }));
                else result[^1] = result[^1] with { Divider = true };
            }
            return result;
        }

        private void DrawPackageVerification()
        {
            float width = DialogBounds(0).width - 70;
            if (packageVerificationRows == null || width != packageVerificationWidth)
            {
                packageVerificationRows ??= BuildPackageVerificationRows(packageVerificationReport);
                packageVerificationOffsets = new float[packageVerificationRows.Count + 1];
                packageVerificationWidth = width;
                for (int index = 0; index < packageVerificationRows.Count; index++)
                    packageVerificationOffsets[index + 1] = packageVerificationOffsets[index] +
                        DialogRowHeight(packageVerificationRows[index], width);
            }
            DrawDialog("Package Verification", packageVerificationRows, Array.Empty<DialogNotice>(),
                ref packageVerificationScroll, "Close", false, null, closePackageVerification ??= ClosePackageVerification,
                offsets: packageVerificationOffsets, scrollSurface: ScrollSurface.PackageVerification);
        }
    }
}
