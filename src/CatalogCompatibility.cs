using System;

namespace TldModManager
{
    internal static class CatalogCompatibility
    {
        internal static bool SameTestedLoaderRelease(string tested, string current)
        {
            var left = ParseVersion(tested);
            var right = ParseVersion(current);
            return left != null && right != null && left.Major == right.Major &&
                left.Minor == right.Minor && Math.Max(left.Build, 0) == Math.Max(right.Build, 0);
        }

        internal static Version ParseVersion(string value) =>
            Version.TryParse(value?.Trim().TrimEnd('+'), out var version) ? version : null;

        internal static bool SameLoaderVersion(string tested, string current)
        {
            var left = ParseVersion(tested);
            var right = ParseVersion(current);
            return left != null && right != null &&
                left.Major == right.Major && left.Minor == right.Minor &&
                Math.Max(left.Build, 0) == Math.Max(right.Build, 0) &&
                Math.Max(left.Revision, 0) == Math.Max(right.Revision, 0);
        }

        internal static string Classify(bool? working, string testedGame, bool catalogBroken,
            string catalogGame, string currentGame)
        {
            var current = ParseVersion(currentGame);
            if (current == null) return "Unknown";
            if (catalogBroken && ParseVersion(catalogGame) == current) return "Not Working";
            var tested = ParseVersion(testedGame);
            if (tested == null || working == null) return "Unknown";
            if (tested == current) return working == true ? "Working" : "Not Working";

            // The '+' marker means the author/catalog says the build continues to work after
            // the listed test version. Do not carry that claim past the catalog's own current
            // game version: the catalog may not yet have reviewed a newer game update.
            if (working == true && tested < current && testedGame.Trim().EndsWith("+", StringComparison.Ordinal) &&
                ParseVersion(catalogGame) is Version catalogVersion && catalogVersion >= current)
                return "Still Working";
            return "Not Tested";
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
