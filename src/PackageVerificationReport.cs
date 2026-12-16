using System;
using System.Collections.Generic;

namespace TldModManager
{
    internal sealed class PackageVerificationReport
    {
        internal sealed class Item
        {
            internal readonly string Path, Name;
            internal readonly List<(string Label, string Value)> Details = new();
            internal bool Warning;

            internal Item(string path, string name)
            {
                Path = path;
                Name = name;
            }
        }

        internal readonly DllPackage.PackageVerificationSummary Summary;
        internal readonly List<Item> Items = new();
        internal readonly HashSet<string> WarningTargets = new(StringComparer.Ordinal);
        internal int Incomplete, Modified, Unverified, WarningCount;
        internal int? MissingDependencies;

        private PackageVerificationReport(DllPackage.PackageVerificationSummary summary) => Summary = summary;

        internal static PackageVerificationReport Create(DllPackage.PackageVerificationSummary summary,
            List<ModRow> rows, IReadOnlySet<string> pending, List<DllPackage.DependencyNotice> dependencies)
        {
            var report = new PackageVerificationReport(summary);
            var byPath = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!summary.Deferred)
            {
                foreach (var row in rows)
                {
                    if (row.Path == null || row.State is ModState.Disabled or ModState.PendingRestart ||
                        pending?.Contains(row.Path) == true || summary.SkippedPaths?.Contains(row.Path) == true ||
                        string.Equals(row.File, "TldModManager.dll", StringComparison.OrdinalIgnoreCase) || !seen.Add(row.Path))
                        continue;
                    var integrity = row.PackageIntegrity;
                    if (integrity?.State is DllPackage.PackageIntegrityState.Verified or DllPackage.PackageIntegrityState.Removed)
                        continue;
                    var item = GetItem(row.Path, row.Name ?? row.File);
                    if (integrity?.CanRepair == true)
                    {
                        if (integrity.State == DllPackage.PackageIntegrityState.Incomplete) report.Incomplete++;
                        else report.Modified++;
                        item.Warning = true;
                        item.Details.Add((integrity.Label, null));
                        string identity = row.Path.ToUpperInvariant();
                        foreach (var damage in integrity.Damage)
                        {
                            item.Details.Add((string.IsNullOrEmpty(damage.Original) ? "Missing file" : "Modified file", damage.Member.Target));
                            report.WarningTargets.Add("file|" + identity + "|" + damage.Member.Target.ToUpperInvariant() +
                                "|" + damage.Member.Hash + "|" + damage.Original);
                        }
                    }
                    else
                    {
                        report.Unverified++;
                        item.Details.Add((integrity == null ? "No verified ownership record" : "Ownership or files could not be verified", null));
                        if (integrity != null)
                        {
                            item.Warning = true;
                            report.WarningTargets.Add("ownership|" + row.Path.ToUpperInvariant());
                        }
                    }
                }
                if (summary.UnmatchedOwnershipRecords != null)
                    foreach (string receipt in summary.UnmatchedOwnershipRecords)
                    {
                        var item = GetItem(null, receipt);
                        item.Details.Add(("Ownership record could not be verified", null));
                        item.Warning = true;
                        report.WarningTargets.Add("receipt|" + receipt.ToUpperInvariant());
                    }
            }
            if (dependencies != null)
            {
                var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var issue in dependencies)
                {
                    if (issue.State != DllPackage.MissingDependency || pending?.Contains(issue.ConsumerPath ?? "") == true) continue;
                    var item = GetItem(issue.ConsumerPath, issue.Consumer);
                    item.Warning = true;
                    item.Details.Add(("Missing dependency", issue.Version == null ? issue.Name : issue.Name + " " + issue.Version));
                    missing.Add(issue.Name);
                    report.WarningTargets.Add("dependency|" + (issue.ConsumerPath ?? issue.Consumer).ToUpperInvariant() +
                        "|" + issue.Key + "|" + issue.Version);
                }
                report.MissingDependencies = missing.Count;
            }
            report.Items.Sort((left, right) =>
            {
                int warningOrder = right.Warning.CompareTo(left.Warning);
                return warningOrder != 0 ? warningOrder : StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
            });
            foreach (var item in report.Items)
                if (item.Warning) report.WarningCount++;
            return report;

            Item GetItem(string path, string name)
            {
                if (path != null && byPath.TryGetValue(path, out var existing)) return existing;
                var item = new Item(path, name ?? "Unknown package");
                report.Items.Add(item);
                if (path != null) byPath.Add(path, item);
                return item;
            }
        }
    }
}
