using System;

namespace TldModManager
{
    internal static class CatalogCompatibility
    {
        internal static bool SameTestedLoaderRelease(string tested, string current) =>
            SameLoaderRelease(ParseVersion(tested), ParseVersion(current));

        internal static bool SameLoaderRelease(Version left, Version right) =>
            left != null && right != null && left.Major == right.Major &&
            left.Minor == right.Minor && Math.Max(left.Build, 0) == Math.Max(right.Build, 0);

        internal static Version ParseVersion(string value) =>
            Version.TryParse(value?.Trim().TrimEnd('+'), out var version) ? version : null;

        internal static string Classify(bool? working, string testedGame, bool catalogBroken,
            string catalogGame, string currentGame)
        {
            var current = ParseVersion(currentGame);
            if (current == null) return "Unknown";
            if (catalogBroken && ParseVersion(catalogGame) == current) return "Not Working";
            var tested = ParseVersion(testedGame);
            if (tested == null || working == null) return "Unknown";
            if (tested == current) return working == true ? "Working" : "Not Working";

            return "Not Tested";
        }

        internal static string ClassifyTest(string status, string testedGame, string currentGame,
            bool catalogBroken = false, string catalogGame = null)
        {
            if (status == "Not Tested" && ParseVersion(currentGame) != null &&
                !(catalogBroken && ParseVersion(catalogGame) == ParseVersion(currentGame)))
                return "Not Tested";
            bool? working = status switch { "Working" or "Still Working" => true, "Not Working" => false, _ => null };
            return Classify(working, testedGame, catalogBroken, catalogGame, currentGame);
        }

        internal static string Display(string status, string currentGame)
        {
            string version = CurrentVersion(currentGame);
            if (version == "Unknown") return "Unknown";
            return status switch
            {
                "Working" => "Working on TLD " + version,
                "Still Working" => "Still Working on TLD " + version,
                "Not Tested" => "Not Tested on TLD " + version,
                "Not Working" => "Not Working on TLD " + version,
                _ => "Unknown"
            };
        }

        private static string CurrentVersion(string value) => ParseVersion(value)?.ToString() ?? "Unknown";
    }
}
