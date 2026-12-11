using System;
using TldModManager;

internal static class BrowseCatalogTests
{
    private static int count;

    private static bool Match(string search = "", string compatibility = null,
        CatalogFilters.Installation install = CatalogFilters.Installation.All,
        CatalogFilters.Availability availability = CatalogFilters.Availability.All,
        string category = null, bool installed = false, bool installable = true, string status = "Still Working")
        => CatalogFilters.Matches("Winter Tools", "Frost", status, installed, installable,
            new[] { "Gameplay", "Utility Mod" }, search, compatibility, install, availability, category);

    private static void Check(bool passed, string test)
    {
        if (!passed) throw new InvalidOperationException(test);
        count++;
        Console.WriteLine("PASS " + test);
    }

    public static void Main()
    {
        Check(Match("frost", "Working", CatalogFilters.Installation.NotInstalled,
            CatalogFilters.Availability.Installable, "gameplay"), "combined author search, compatibility, installation, availability and category");
        Check(Match("WINTER"), "case-insensitive mod name");
        Check(!Match("summer"), "empty results from unmatched search");
        Check(!Match(category: "Graphics"), "empty results from unmatched category");
        Check(!Match(compatibility: "Not Tested"), "working entries excluded from Not Tested");
        Check(Match(compatibility: "Not Tested", status: "Not Tested"), "Not Tested");
        Check(Match(compatibility: "Not Working", status: "Not Working"), "Not Working");
        Check(Match(compatibility: "Unknown", status: null), "unknown compatibility");
        Check(!Match(availability: CatalogFilters.Availability.Installable, installable: false), "unsupported package excluded from Installable");
        Check(Match(availability: CatalogFilters.Availability.Manual, installable: false), "unavailable entry can match manual filter");
        Check(Match(install: CatalogFilters.Installation.Installed,
            installed: CatalogFilters.IsInstalled(false, true, false)), "pending install moves entry to Installed");
        Check(Match(install: CatalogFilters.Installation.NotInstalled,
            installed: CatalogFilters.IsInstalled(true, false, true)), "pending uninstall moves entry to Not Installed");
        Check(Match(install: CatalogFilters.Installation.Installed,
            installed: CatalogFilters.IsInstalled(true, false, false)), "cancelled uninstall restores Installed");
        Check(!Match("frost", "Working", status: "Not Tested"), "same search and filter reevaluated against refreshed status");
        Check(CatalogFilters.Compare("A", null, "Z", null, CatalogFilters.Sort.NameAscending) < 0, "A–Z");
        Check(CatalogFilters.Compare("A", null, "Z", null, CatalogFilters.Sort.NameDescending) > 0, "Z–A");
        var date = CatalogFilters.ParseUpdated("2026-12-07");
        Check(date.HasValue && CatalogFilters.ParseUpdated("December") == null, "catalog dates parsed without guessing");
        Check(CatalogFilters.Compare("Z", date, "A", null, CatalogFilters.Sort.RecentlyUpdated) < 0, "verified dates sort before missing dates");
        Check(CatalogFilters.Compare("Z", date, "A", date, CatalogFilters.Sort.RecentlyUpdated) > 0, "date ties sorted by name");
        Console.WriteLine($"{count}/{count} passed");
    }
}
