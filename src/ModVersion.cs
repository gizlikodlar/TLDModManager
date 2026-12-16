using System;
using System.Text.RegularExpressions;

namespace TldModManager
{
    internal sealed class ModVersion : IComparable<ModVersion>, IEquatable<ModVersion>
    {
        private static readonly Regex Syntax = new(
            @"\A[vV]?(?<core>(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){0,3})(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");
        private readonly Version core;
        private readonly string prerelease;
        internal bool IsPrerelease => prerelease.Length != 0;

        private ModVersion(Version core, string prerelease)
        {
            this.core = core;
            this.prerelease = prerelease;
        }

        internal static ModVersion Parse(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var match = Syntax.Match(value.Trim());
            if (!match.Success) return null;
            string numeric = match.Groups["core"].Value;
            if (!Version.TryParse(numeric.Contains('.') ? numeric : numeric + ".0", out var core)) return null;
            string pre = match.Groups["pre"].Value;
            if (match.Groups["pre"].Success)
            {
                if (core.Build < 0 || core.Revision >= 0) return null;
                foreach (var part in pre.Split('.'))
                    if (Numeric(part) && part.Length > 1 && part[0] == '0') return null;
            }
            return new ModVersion(new Version(core.Major, core.Minor, Math.Max(0, core.Build),
                Math.Max(0, core.Revision)), pre);
        }

        private static bool Numeric(string identifier)
        {
            foreach (char c in identifier)
                if (c < '0' || c > '9') return false;
            return true;
        }

        public int CompareTo(ModVersion other)
        {
            if (other is null) return 1;
            int result = core.CompareTo(other.core);
            if (result != 0 || prerelease == other.prerelease) return result;
            if (prerelease.Length == 0) return 1;
            if (other.prerelease.Length == 0) return -1;

            string[] left = prerelease.Split('.'), right = other.prerelease.Split('.');
            for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                if (left[i] == right[i]) continue;
                bool leftNumeric = Numeric(left[i]), rightNumeric = Numeric(right[i]);
                if (leftNumeric != rightNumeric) return leftNumeric ? -1 : 1;
                if (leftNumeric && left[i].Length != right[i].Length)
                    return left[i].Length.CompareTo(right[i].Length);
                return string.CompareOrdinal(left[i], right[i]);
            }
            return left.Length.CompareTo(right.Length);
        }

        public bool Equals(ModVersion other) => other is not null && CompareTo(other) == 0;
        public override bool Equals(object other) => other is ModVersion version && Equals(version);
        public override int GetHashCode() => HashCode.Combine(core, prerelease);
        public static bool operator ==(ModVersion left, ModVersion right) =>
            ReferenceEquals(left, right) || (left is not null && left.Equals(right));
        public static bool operator !=(ModVersion left, ModVersion right) => !(left == right);
        public static bool operator >(ModVersion left, ModVersion right) => left is not null && left.CompareTo(right) > 0;
        public static bool operator <(ModVersion left, ModVersion right) => right > left;
    }
}
