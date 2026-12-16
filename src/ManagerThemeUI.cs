using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private const int CustomHexField = 100;
        private const float ThemeRowPitch = 50;
        private const float PickerHeight = 158;
        private const float PreviewHeight = 200;
        private static readonly (PaletteChoice Choice, string Name)[] ThemePresets =
        {
            (PaletteChoice.Midnight, "Midnight"), (PaletteChoice.ModernDark, "Modern Dark"),
            (PaletteChoice.Hearth, "Hearth"), (PaletteChoice.Glacier, "Glacier"), (PaletteChoice.ModernGreen, "Modern Green")
        };
        private static readonly string[] ThemeColorNames =
        {
            "Panel background", "Mod row background", "Button background", "Hover background", "Border",
            "Primary text", "Secondary text", "Accent text and icons", "Accent button background",
            "Accent button hover", "Enabled switch", "Disabled switch", "Update available", "Pending restart",
            "Error", "Up to date", "Destructive actions", "Switch knob", "Locked switch knob",
            "List scrollbar", "Navigation icons", "Section divider", "Unavailable button border",
            "Disabled status text", "Overlay shade"
        };
        private bool editingCustomTheme;
        private string[] themeHexDraft;
        private string packedThemeDraft;
        private int expandedThemeColor;
        private PaletteColors themePreview;

        private void DrawThemeSettings(Rect view)
        {

            const string help = "Choose a theme or copy the selected preset to edit its colors.";
            float width = view.width - 22;
            float helpHeight = NoteHeight(help, width);
            float paletteTop = 46 + helpHeight + 16;
            float customTop = paletteTop + ThemePresets.Length * ThemeRowPitch;
            float editorTop = customTop + ThemeRowPitch;
            const string editorHelp = "Click a swatch to pick a color, or enter a HEX code.";
            float editorHelpHeight = NoteHeight(editorHelp, width - 142);
            float colorsTop = editorTop + Mathf.Max(editorHelpHeight, 36) + 12;
            float previewTop = colorsTop + ThemeColorNames.Length * ThemeRowPitch +
                (expandedThemeColor >= 0 ? PickerHeight : 0);
            bool showEditor = editingCustomTheme;
            var evt = Event.current;
            bool pointerInside = view.Contains(evt.mousePosition);
            if (evt.type == EventType.MouseDown && !pointerInside) repositoryField = 0;
            globalScroll = BeginSmoothScrollView(ScrollSurface.Theme, view, globalScroll, new Rect(0, 0, width,
                showEditor ? previewTop + PreviewHeight + 8 : editorTop));
            try
            {
                Text(new Rect(0, 0, width - 220, 38), "Color Theme", 29, Ink, true);
                var selected = settingsDraft.Palette;
                if (Control(new Rect(width - 212, 1, 212, 36), "Copy selected preset", Ink,
                    selected != PaletteChoice.Custom, size: 17))
                    OpenCustomTheme(selected);
                if (selected != UpdatePreferences.DefaultPalette &&
                    Control(new Rect(width - 415, 1, 193, 36), "Reset Theme", Ink, size: 17))
                {
                    settingsDraft = settingsDraft with { Palette = UpdatePreferences.DefaultPalette };
                    editingCustomTheme = false;
                    repositoryField = 0;
                }

                Note(new Rect(0, 46, width, helpHeight), help, Muted);
                for (int i = 0; i < ThemePresets.Length; i++)
                {
                    var (choice, name) = ThemePresets[i];
                    var area = new Rect(0, paletteTop + i * ThemeRowPitch, width, 42);
                    bool active = settingsDraft.Palette == choice;
                    var colors = Palettes.Get(choice);
                    bool hover = area.Contains(Event.current.mousePosition);
                    Rounded(area, active ? Palette.AccentFill : hover ? Palette.Hover : Palette.Row, active ? Green : Border, 7);
                    Text(new Rect(14, area.y, width - 100, area.height), name, 19, Ink, active);
                    Rounded(new Rect(width - 64, area.y + 11, 20, 20), colors.Surface, colors.Border, 4);
                    Rounded(new Rect(width - 37, area.y + 11, 20, 20), colors.AccentFill, colors.Accent, 4);
                    if (Click(area, name))
                    {
                        settingsDraft = settingsDraft with { Palette = choice };
                        editingCustomTheme = false;
                        repositoryField = 0;
                    }
                }
                var custom = new Rect(0, customTop, width, 42);
                bool customSelected = settingsDraft.Palette == PaletteChoice.Custom;
                Rounded(custom, customSelected ? Palette.AccentFill :
                    custom.Contains(Event.current.mousePosition) ? Palette.Hover : Palette.Row,
                    customSelected ? Green : Border, 7);
                Text(new Rect(14, customTop, width - 60, 42), "Custom", 19, Ink, customSelected);
                if (Click(custom, showEditor ? "Collapse custom palette" : "Expand custom palette"))
                {
                    if (showEditor)
                    {
                        editingCustomTheme = false;
                        repositoryField = 0;
                    }
                    else OpenCustomTheme();
                }
                var chevron = new Rect(width - 30, customTop + 12, 18, 18);
                var matrix = GUI.matrix;
                try
                {
                    if (showEditor) GUIUtility.RotateAroundPivot(90, chevron.center);
                    Icon(addMenuChevron, chevron, Ink);
                }
                finally { GUI.matrix = matrix; }

                if (showEditor)
                {
                    Note(new Rect(0, editorTop, width - 142, editorHelpHeight), editorHelp, Muted);
                    if (Control(new Rect(width - 127, editorTop, 127, 36), "Reset colors", Ink, size: 17))
                        OpenCustomTheme(UpdatePreferences.DefaultPalette);
                    DrawCustomThemeColors(colorsTop, width, view.height, pointerInside);
                    DrawThemePreview(new Rect(0, previewTop, width, PreviewHeight));
                }
            }
            finally { EndSmoothScrollView(); }
        }

        private void OpenCustomTheme(PaletteChoice? copyFrom = null)
        {
            if (copyFrom.HasValue)
                themeHexDraft = Palettes.Get(copyFrom.Value).ToHex();
            else if (themeHexDraft == null)
                themeHexDraft = string.IsNullOrEmpty(settingsDraft.CustomPaletteHex)
                    ? Palettes.Get(settingsDraft.Palette).ToHex()
                    : settingsDraft.CustomPaletteHex.Split(',');
            RefreshThemePreview();
            settingsDraft = settingsDraft with { Palette = PaletteChoice.Custom };
            editingCustomTheme = true;
            expandedThemeColor = -1;
            repositoryField = 0;
        }

        private void DrawCustomThemeColors(float y, float width, float viewportHeight, bool pointerInside)
        {
            bool changed = false;
            int expanded = expandedThemeColor;
            for (int i = 0; i < ThemeColorNames.Length; i++)
            {
                var area = new Rect(0, y, width, 42);
                bool valid = ThemeHex.TryParse(themeHexDraft[i], out uint rgb);
                Text(new Rect(50, y, width - 170, area.height), ThemeColorNames[i], 18, Ink);
                var input = new Rect(width - 108, y + 3, 106, 36);
                string value = RepositoryField(CustomHexField + i, input, themeHexDraft[i], 12, "#RRGGBB",
                    outline: valid ? (Color?)null : ErrorColor, canFocus: pointerInside);
                var swatch = new Rect(2, y + 3, 37, 36);
                Rounded(swatch, valid ? Rgb(rgb) : ChipColor, valid ? Border : ErrorColor, 6);
                if (!valid) Text(swatch, "-", 18, ErrorColor, alignment: TextAnchor.MiddleCenter);
                if (Click(swatch, "Pick " + ThemeColorNames[i]))
                {
                    repositoryField = 0;
                    expandedThemeColor = expanded == i ? -1 : i;
                    if (expandedThemeColor >= 0)
                    {
                        SetPickerColor(rgb);
                        float pickerBottom = y + ThemeRowPitch + PickerHeight;
                        globalScroll.y = Mathf.Max(globalScroll.y, pickerBottom - viewportHeight);
                    }
                }
                Rule(0, y + 44, width);
                y += ThemeRowPitch;
                if (expanded == i)
                {
                    if (value != themeHexDraft[i] && ThemeHex.TryParse(value, out uint typed))
                        SetPickerColor(typed);
                    if (DrawColorPicker(y, width, pointerInside, out uint picked))
                        value = ThemeHex.Format(picked);
                    y += PickerHeight;
                }
                changed |= value != themeHexDraft[i];
                themeHexDraft[i] = value;
            }
            if (changed) RefreshThemePreview();
        }

        private void RefreshThemePreview()
        {
            packedThemeDraft = ThemeHex.Pack(themeHexDraft);
            if (packedThemeDraft != null) themePreview = Palettes.Get(PaletteChoice.Custom, packedThemeDraft);
        }

        private void DrawThemePreview(Rect area)
        {
            var colors = themePreview;
            Text(new Rect(area.x, area.y, area.width, 25), "Live Preview", 18, Ink, true);
            var panel = new Rect(area.x, area.y + 30, area.width, area.height - 30);
            Rounded(panel, colors.Surface, colors.Border, 12);
            float left = panel.x + 12, width = panel.width - 30;
            Text(new Rect(left, panel.y + 7, width - 136, 29), "TLD Mod Manager", 21, colors.Ink, true);
            var add = new Rect(left + width - 124, panel.y + 8, 124, 28);
            DrawButtonFrame(add, add.Contains(Event.current.mousePosition) ? colors.AccentHover : colors.AccentFill, colors.Border);
            Text(add, "+ Add Mod", 15, colors.Accent, alignment: TextAnchor.MiddleCenter);
            Rounded(new Rect(left, panel.y + 42, width, 1), colors.SectionDivider, radius: 0);

            DrawPreviewRow(new Rect(left, panel.y + 50, width, 46), "Example Mod", "Up to date", colors.Success, true, colors);
            DrawPreviewRow(new Rect(left, panel.y + 101, width, 36), "Another Mod", "Update available", colors.Update, false, colors);
            Rounded(new Rect(panel.xMax - 10, panel.y + 52, 4, 52), colors.Scrollbar, radius: 2);

            Text(new Rect(left, panel.y + 139, 142, 25), "Pending restart", 14, colors.Pending);
            Text(new Rect(left + 148, panel.y + 139, 75, 25), "Failed", 14, colors.Error);
            Text(new Rect(left + 229, panel.y + 139, 91, 25), "Disabled", 14, colors.DisabledText);
            var remove = new Rect(left + width - 90, panel.y + 141, 90, 22);
            Rounded(remove, colors.Control, colors.UnavailableBorder, 5);
            Text(remove, "Remove", 14, colors.Destructive, alignment: TextAnchor.MiddleCenter);
        }

        private void DrawPreviewRow(Rect area, string name, string status, Color statusColor, bool enabled, PaletteColors colors)
        {
            bool hover = area.Contains(Event.current.mousePosition);
            Rounded(area, hover ? colors.Hover : colors.Row, colors.Border, 7);
            Text(new Rect(area.x + 10, area.y, 127, area.height), name, 16, colors.Ink, true);
            Text(new Rect(area.x + 138, area.y, 54, area.height), "v1.0", 14, colors.Muted);
            Text(new Rect(area.x + 196, area.y, area.width - 285, area.height), status, 14, statusColor);
            var track = new Rect(area.xMax - 73, area.center.y - 9, 37, 18);
            Rounded(track, enabled ? colors.Enabled : colors.Disabled, radius: 9);
            Rounded(new Rect(track.x + (enabled ? 21 : 3), track.y + 2.5f, 13, 13),
                enabled ? colors.ToggleThumb : colors.LockedThumb, radius: 7);
            Icon(addMenuChevron, new Rect(area.xMax - 24, area.center.y - 7, 14, 14), colors.NavigationIcon);
        }
    }
}
