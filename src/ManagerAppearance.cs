using System;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private readonly record struct PaletteColors(Color Surface, Color Row, Color Control, Color Hover,
            Color Border, Color Ink, Color Muted, Color Accent, Color AccentFill, Color AccentHover,
            Color Enabled, Color Disabled)
        {
            internal Color Update { get; init; } = Rgb(139, 199, 247);
            internal Color Pending { get; init; } = Rgb(245, 177, 107);
            internal Color Error { get; init; } = Rgb(248, 154, 149);
            internal Color Success { get; init; } = Rgb(146, 210, 160);
            internal Color Destructive { get; init; } = Rgb(228, 119, 119);
            internal Color ToggleThumb { get; init; } = Rgb(ThemeHex.DefaultToggleThumb);
            internal Color LockedThumb { get; init; } = Rgb(ThemeHex.DefaultLockedThumb);
            internal Color Scrollbar { get; init; } = Rgb(ThemeHex.DefaultScrollbar);
            internal Color NavigationIcon { get; init; } = Rgb(ThemeHex.DefaultNavigationIcon);
            internal Color SectionDivider { get; init; } = Rgb(ThemeHex.DefaultSectionDivider);
            internal Color UnavailableBorder { get; init; } = Rgb(ThemeHex.DefaultUnavailableBorder);
            internal Color DisabledText { get; init; } = Rgb(ThemeHex.DefaultDisabledText);
            internal Color OverlayShade { get; init; } = Rgb(ThemeHex.DefaultOverlayShade);

            internal string[] ToHex()
            {
                var colors = new[] { Surface, Row, Control, Hover, Border, Ink, Muted, Accent, AccentFill, AccentHover,
                    Enabled, Disabled, Update, Pending, Error, Success, Destructive, ToggleThumb, LockedThumb,
                    Scrollbar, NavigationIcon, SectionDivider, UnavailableBorder, DisabledText, OverlayShade };
                return Array.ConvertAll(colors, color => ThemeHex.Format(PackedRgb(color)));
            }
        }

        private static class Palettes
        {
            internal static readonly PaletteColors Hearth = new(
                Rgb(45, 33, 35), Rgb(53, 40, 43), Rgb(67, 51, 54), Rgb(83, 64, 67),
                Rgb(115, 87, 91), Rgb(247, 237, 234), Rgb(217, 193, 192),
                Rgb(170, 209, 156), Rgb(75, 82, 59), Rgb(84, 99, 70),
                Rgb(97, 157, 108), Rgb(161, 77, 80));

            internal static readonly PaletteColors ModernDark = new(
                Rgb(24, 24, 24), Rgb(31, 31, 31), Rgb(40, 40, 40), Rgb(49, 49, 49),
                Rgb(59, 59, 59), Rgb(237, 237, 237), Rgb(185, 185, 185),
                Rgb(132, 195, 245), Rgb(26, 60, 91), Rgb(30, 78, 119),
                Rgb(65, 140, 90), Rgb(169, 70, 72));

            internal static readonly PaletteColors ModernGreen = ModernDark with
            {
                Accent = Rgb(164, 211, 159),
                AccentFill = Rgb(46, 65, 46),
                AccentHover = Rgb(58, 79, 55)
            };

            internal static readonly PaletteColors Glacier = new(
                Rgb(27, 39, 50), Rgb(34, 48, 61), Rgb(42, 58, 72), Rgb(55, 74, 90),
                Rgb(84, 108, 127), Rgb(240, 248, 253), Rgb(190, 210, 224),
                Rgb(156, 216, 196), Rgb(44, 75, 76), Rgb(51, 92, 91),
                Rgb(86, 153, 123), Rgb(155, 75, 83));

            internal static PaletteColors Get(PaletteChoice choice, string customHex = "") => choice switch
            {
                PaletteChoice.Hearth => Hearth,
                PaletteChoice.Glacier => Glacier,
                PaletteChoice.ModernGreen => ModernGreen,
                PaletteChoice.Midnight => Midnight,
                PaletteChoice.Custom when !string.IsNullOrEmpty(customHex) => FromHex(customHex),
                _ => ModernDark
            };

            internal static readonly PaletteColors Midnight = FromHex(
                "#263143,#1F1F1F,#282828,#313131,#3B3B3B,#EDEDED,#B9B9B9,#A4D39F,#2E412E,#3A4F37," +
                "#418C5A,#A94648,#8BC7F7,#F5B16B,#F89A95,#92D2A0,#E47777,#FFFFFF,#979797,#606060," +
                "#A7A7A7,#444444,#515151,#B94444,#000000");

            private static PaletteColors FromHex(string packed)
            {
                var values = packed.Split(',');
                if (values.Length != (int)ThemeColor.Count) return ModernDark;
                var colors = new Color[values.Length];
                for (int i = 0; i < values.Length; i++)
                {
                    if (!ThemeHex.TryParse(values[i], out uint rgb)) return ModernDark;
                    colors[i] = Rgb(rgb);
                }
                Color Get(ThemeColor slot) => colors[(int)slot];
                return new PaletteColors(Get(ThemeColor.Surface), Get(ThemeColor.Row), Get(ThemeColor.Control),
                    Get(ThemeColor.Hover), Get(ThemeColor.Border), Get(ThemeColor.Ink), Get(ThemeColor.Muted),
                    Get(ThemeColor.Accent), Get(ThemeColor.AccentFill), Get(ThemeColor.AccentHover),
                    Get(ThemeColor.Enabled), Get(ThemeColor.Disabled))
                {
                    Update = Get(ThemeColor.Update),
                    Pending = Get(ThemeColor.Pending),
                    Error = Get(ThemeColor.Error),
                    Success = Get(ThemeColor.Success),
                    Destructive = Get(ThemeColor.Destructive),
                    ToggleThumb = Get(ThemeColor.ToggleThumb),
                    LockedThumb = Get(ThemeColor.LockedThumb),
                    Scrollbar = Get(ThemeColor.Scrollbar),
                    NavigationIcon = Get(ThemeColor.NavigationIcon),
                    SectionDivider = Get(ThemeColor.SectionDivider),
                    UnavailableBorder = Get(ThemeColor.UnavailableBorder),
                    DisabledText = Get(ThemeColor.DisabledText),
                    OverlayShade = Get(ThemeColor.OverlayShade)
                };
            }
        }

        private static Color Rgb(byte r, byte g, byte b) => new Color32(r, g, b, 255);
        private static Color Rgb(uint rgb) => Rgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        private static uint PackedRgb(Color color) => (uint)(((int)MathF.Round(color.r * 255) << 16) |
            ((int)MathF.Round(color.g * 255) << 8) | (int)MathF.Round(color.b * 255));
        private PaletteColors activePalette;
        private bool paletteReady;
        private bool drawingSettings;
        private ref readonly PaletteColors Palette
        {
            get
            {
                if (drawingSettings && preferences.Palette == PaletteChoice.Custom) return ref Palettes.ModernDark;
                if (!paletteReady)
                {
                    activePalette = Palettes.Get(preferences.Palette, preferences.CustomPaletteHex);
                    paletteReady = true;
                }
                return ref activePalette;
            }
        }
        private Color Surface => Palette.Surface;
        private Color ChipColor => Palette.Control;
        private Color Border => Palette.Border;
        private Color Ink => Palette.Ink;
        private Color Muted => Palette.Muted;
        private Color Green => Palette.Accent;
        private Color Pending => Palette.Pending;
        private Color UpdateBlue => Palette.Update;
        private Color ErrorColor => Palette.Error;
        private Color SuccessColor => Palette.Success;
        private Color RemoveColor => Palette.Destructive;

        private Color ShadeColor(float opacity)
        {
            var shade = Palette.OverlayShade;
            shade.a = opacity;
            return shade;
        }
    }
}
