using System;
using System.Collections.Generic;

namespace TldModManager
{
    internal static class CatalogFilters
    {
        internal enum Installation { All, Installed, NotInstalled }
        internal enum Availability { All, Installable, Manual }
        internal enum Sort { NameAscending, NameDescending, RecentlyUpdated }

        internal static bool IsInstalled(bool present, bool pendingInstall, bool pendingRemoval) =>
            pendingInstall || (present && !pendingRemoval);

        internal static bool Matches(string name, string author, string status, bool installed, bool installable,
            string[] categories, string search, string compatibility, Installation installation,
            Availability availability, string category, string[] aliases = null, string file = null)
        {
            return (name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    (author ?? "").Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    (file ?? "").Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    (aliases != null && Array.Exists(aliases, alias => alias.Contains(search, StringComparison.OrdinalIgnoreCase)))) &&
                (compatibility == null || compatibility == (status ?? "Unknown") ||
                    (compatibility == "Working" && status == "Still Working")) &&
                (installation == Installation.All || installed == (installation == Installation.Installed)) &&
                (availability == Availability.All || installable == (availability == Availability.Installable)) &&
                (category == null || (categories != null && Array.Exists(categories,
                    value => string.Equals(value, category, StringComparison.OrdinalIgnoreCase))));
        }

        internal static DateTime? ParseUpdated(string value) =>
            DateTime.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date) ? date : null;

        internal static int Compare(string left, DateTime? leftUpdated, string right, DateTime? rightUpdated, Sort sort)
        {
            if (sort == Sort.RecentlyUpdated)
            {
                int newestFirst = Nullable.Compare(rightUpdated, leftUpdated);
                if (newestFirst != 0) return newestFirst;
            }

            return sort == Sort.NameDescending
                ? StringComparer.OrdinalIgnoreCase.Compare(right, left)
                : StringComparer.OrdinalIgnoreCase.Compare(left, right);
        }
    }
}
