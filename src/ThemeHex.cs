using System;
using System.Globalization;

namespace TldModManager
{
    internal enum ThemeColor
    {
        Surface, Row, Control, Hover, Border, Ink, Muted, Accent, AccentFill, AccentHover, Enabled, Disabled,
        Update, Pending, Error, Success, Destructive, ToggleThumb, LockedThumb, Scrollbar, NavigationIcon,
        SectionDivider, UnavailableBorder, DisabledText, OverlayShade, Count
    }

    internal static class ThemeHex
    {
        private const int PreviousColorCount = 17;
        internal const uint DefaultToggleThumb = 0xFFFFFF;
        internal const uint DefaultLockedThumb = 0x979797;
        internal const uint DefaultScrollbar = 0x606060;
        internal const uint DefaultNavigationIcon = 0xA7A7A7;
        internal const uint DefaultSectionDivider = 0x444444;
        internal const uint DefaultUnavailableBorder = 0x515151;
        internal const uint DefaultDisabledText = 0xB94444;
        internal const uint DefaultOverlayShade = 0;
        private static readonly uint[] AdditionalDefaults =
        {
            DefaultToggleThumb, DefaultLockedThumb, DefaultScrollbar, DefaultNavigationIcon,
            DefaultSectionDivider, DefaultUnavailableBorder, DefaultDisabledText, DefaultOverlayShade
        };

        internal static bool TryParse(string text, out uint rgb)
        {
            rgb = 0;
            var value = text.AsSpan().Trim();
            if (value.Length == 7 && value[0] == '#') value = value.Slice(1);
            return value.Length == 6 && uint.TryParse(value, NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out rgb);
        }

        internal static string Format(uint rgb) => "#" + rgb.ToString("X6", CultureInfo.InvariantCulture);

        internal static string Normalize(string packed) =>
            string.IsNullOrEmpty(packed) ? "" : Pack(packed.Split(',')) ?? "";

        internal static string Pack(string[] values)
        {
            if (values.Length != PreviousColorCount && values.Length != (int)ThemeColor.Count) return null;
            var normalized = new string[(int)ThemeColor.Count];
            for (int i = 0; i < values.Length; i++)
            {
                if (!TryParse(values[i], out uint rgb)) return null;
                normalized[i] = Format(rgb);
            }
            for (int i = values.Length; i < normalized.Length; i++)
                normalized[i] = Format(AdditionalDefaults[i - PreviousColorCount]);
            return string.Join(",", normalized);
        }
    }
}
