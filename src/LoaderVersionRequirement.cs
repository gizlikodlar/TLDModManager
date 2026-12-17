using System;
using System.Collections.Generic;
using Mono.Cecil;
using Semver;

namespace TldModManager
{
    internal sealed class LoaderVersionRequirement
    {
        internal SemVersion Version { get; }
        internal bool Exact { get; }
        internal static SemVersion Installed => MelonLoader.Properties.BuildInfo.VersionNumber;

        private LoaderVersionRequirement(SemVersion version, bool exact)
        {
            Version = version;
            Exact = exact;
        }

        internal static LoaderVersionRequirement Parse(string value, bool exact) =>
            value != null && SemVersion.TryParse(value, out var version) ? new(version, exact) : null;

        internal bool IsSatisfiedBy(SemVersion installed) =>
            installed != null && (Exact ? Version == installed : Version <= installed);

        internal static LoaderVersionRequirement ReadAttribute(IList<CustomAttributeArgument> arguments)
        {
            switch (arguments.Count)
            {
                case 1 when arguments[0].Value is string value:
                    return Parse(value, exact: true);
                case 2 when arguments[0].Value is string value && arguments[1].Value is bool minimum:
                    return Parse(value, exact: !minimum);
            }
            if (arguments.Count is < 3 or > 5 || arguments[0].Value is not int major || major < 0 ||
                arguments[1].Value is not int minor || minor < 0 || arguments[2].Value is not int patch || patch < 0)
                return null;

            string version = FormattableString.Invariant($"{major}.{minor}.{patch}");
            switch (arguments.Count)
            {
                case 3:
                    return Parse(version, exact: true);
                case 4 when arguments[3].Value is bool minimum:
                    return Parse(version, exact: !minimum);
                case 5 when arguments[3].Type.MetadataType == MetadataType.String && arguments[4].Value is bool minimum:
                    if (arguments[3].Value is string prerelease && prerelease.Length != 0)
                    {
                        if (prerelease.Contains('+')) return null;
                        version += "-" + prerelease;
                    }
                    return Parse(version, exact: !minimum);
                default:
                    return null;
            }
        }
    }
}
