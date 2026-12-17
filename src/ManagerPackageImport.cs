using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private ModRow importingPackage;
        private readonly Dictionary<ModRow, string> importMessages = new();

        private void ImportManualPackage(ModRow row)
        {
            if (importingPackage != null || ReleaseChecks.IsDisconnected(row)) return;
            const bool extended = true;
            importingPackage = row;
            importMessages.Remove(row);
            long activityId = StartLauncherActivity(VerificationActivity);
            _ = Task.Run(async () =>
            {
                string error = null;
                try
                {
                    var catalog = await ReadSelectedCatalogReport(extended, shutdown.Token);
                    var entry = ReleaseChecks.ImportCatalogEntry(row, catalog.Entries);
                    if (catalog.Statistics.Stale || entry.Repository == null)
                        throw new IOException("A current, unambiguous publisher archive is required.");
                    var options = ReleaseChecks.Options(row);
                    if (options.Repository != null && !string.Equals(options.Repository, entry.Repository, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The saved repository differs from the catalog publisher.");
                    await DllPackage.ImportArchive(row, entry, shutdown.Token);
                }
                catch (Exception failure) { error = FriendlyError(failure); }
                operationEvents.Enqueue(() =>
                {
                    importingPackage = null;
                    FinishLauncherActivity(activityId, error == null);
                    if (error != null)
                    {
                        importMessages[row] = error;
                        ReportLauncherMessage(error, MessageKind.Error);
                    }
                    else
                    {
                        InvalidateDependencyDetails();
                        if (history == row) connectionRow = null;
                        RefreshInventory();
                        changedReleaseRows.Add(row);
                    }
                });
            });
        }
    }
}
