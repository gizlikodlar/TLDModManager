using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private bool DrawNavigationBack(Rect area)
        {
            bool hover = area.Contains(Event.current.mousePosition);
            Rounded(area, hover ? Border : ChipColor, Border, 7);
            float x = area.center.x - 29, y = area.center.y;
            Icon(navigationBackIcon, new Rect(x, y - 9, 18, 18), Muted);
            Text(new Rect(x + 20, area.y, 43, area.height), "Back", 17, Ink);
            return Click(area, "Back");
        }

        private Texture2D[] addMenuIcons;
        private Texture2D addMenuChevron, addMenuClose;

        private bool DrawNavigationCard(Rect area, string label, int icon, float unit)
        {
            bool hover = !addBusy && area.Contains(Event.current.mousePosition);
            Rounded(area, hover ? Palette.AccentFill : Palette.Row, Border, 12 * unit);
            float iconSize = 32 * unit;
            Icon(addMenuIcons[icon], new Rect(area.x + 24 * unit, area.center.y - iconSize / 2, iconSize, iconSize),
                addBusy ? Muted : Green);
            Text(new Rect(area.x + 72 * unit, area.y, area.width - 132 * unit, area.height),
                label, Mathf.RoundToInt(24 * unit), addBusy ? Muted : Ink, true);
            float chevronSize = 25 * unit;
            Icon(addMenuChevron, new Rect(area.xMax - 38 * unit - chevronSize / 2,
                area.center.y - chevronSize / 2, chevronSize, chevronSize), Palette.NavigationIcon);
            return !addBusy && Click(area, label);
        }

    }
}
