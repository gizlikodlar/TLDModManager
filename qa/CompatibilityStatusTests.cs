using System;
using TldModManager;

internal static class CompatibilityStatusTests
{
    private static int passed;

    private static void Check(string name, string expected, string actual)
    {
        if (expected != actual) throw new Exception($"{name}: expected '{expected}', got '{actual}'.");
        passed++;
    }

    private static void Main()
    {
        Check("tested loader equivalent trailing zero", "True", CatalogCompatibility.SameTestedLoaderRelease("0.7.2", "0.7.2.0").ToString());
        Check("tested loader groups revisions within a release", "True", CatalogCompatibility.SameTestedLoaderRelease("0.7.2", "0.7.2.1").ToString());
        Check("tested loader patch differs", "False", CatalogCompatibility.SameTestedLoaderRelease("0.7.2", "0.7.3").ToString());
        Check("tested loader unknown remains unverified", "False", CatalogCompatibility.SameTestedLoaderRelease("Unknown", "0.7.2").ToString());
        Check("assembly reference revision still checked", "False",
            AssemblyEnvironment.MeetsAssemblyReferenceVersion(new Version("1.0.9.0"), new Version("1.0.9.1")).ToString());
        Check("tested current release", "Working", CatalogCompatibility.Classify(true, "2.61", false, "2.61", "2.61"));
        Check("older continuing marker is not a test of a new game release", "Not Tested",
            CatalogCompatibility.Classify(true, "2.60+", false, "2.61", "2.61"));
        Check("catalog behind current game", "Not Tested", CatalogCompatibility.Classify(true, "2.60+", false, "2.60", "2.61"));
        Check("old unmarked working release", "Not Tested", CatalogCompatibility.Classify(true, "2.60", false, "2.61", "2.61"));
        Check("old failed test", "Not Tested", CatalogCompatibility.Classify(false, "2.60", false, "2.61", "2.61"));
        Check("current failed test", "Not Working", CatalogCompatibility.Classify(false, "2.61", false, "2.61", "2.61"));
        Check("current explicit catalog override", "Not Working", CatalogCompatibility.Classify(null, "2.60", true, "2.61", "2.61"));
        Check("old override is not current evidence", "Not Tested", CatalogCompatibility.Classify(false, "2.60", true, "2.60", "2.61"));
        Check("missing version", "Unknown", CatalogCompatibility.Classify(true, null, false, "2.61", "2.61"));
        Check("missing working flag", "Unknown", CatalogCompatibility.Classify(null, "2.61", false, "2.61", "2.61"));
        Check("dynamic status label", "Not Tested on TLD 2.62", CatalogCompatibility.Display("Not Tested", "2.62"));
        Check("dynamic current test label", "Working on TLD 2.62", CatalogCompatibility.Display(
            CatalogCompatibility.Classify(true, "2.62", false, "2.62", "2.62"), "2.62"));
        Check("old test after game update", "Not Tested on TLD 2.62", CatalogCompatibility.Display(
            CatalogCompatibility.Classify(true, "2.61", false, "2.61", "2.62"), "2.62"));
        Check("later catalog revision does not establish a new test", "Not Tested on TLD 2.62", CatalogCompatibility.Display(
            CatalogCompatibility.Classify(true, "2.61+", false, "2.62", "2.62"), "2.62"));
        Check("continuing marker not beyond catalog current", "Not Tested on TLD 2.62", CatalogCompatibility.Display(
            CatalogCompatibility.Classify(true, "2.61+", false, "2.61", "2.62"), "2.62"));
        Check("current incompatible label", "Not Working on TLD 2.62", CatalogCompatibility.Display(
            CatalogCompatibility.Classify(false, "2.62", false, "2.62", "2.62"), "2.62"));
        Check("invalid current version", "Unknown", CatalogCompatibility.Display("Working", "future"));
        Check("unknown label unchanged", "Unknown", CatalogCompatibility.Display("Unknown", "2.62"));
        Console.WriteLine($"{passed} compatibility cases passed.");
    }
}
