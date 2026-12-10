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
            Stroke(x, y, x + 13, y, Muted);
            Stroke(x, y, x + 5, y - 5, Muted);
            Stroke(x, y, x + 5, y + 5, Muted);
            Text(new Rect(x + 20, area.y, 43, area.height), "Back", 17, Ink);
            return Click(area, "Back");
        }

        private bool DrawNavigationCard(Rect area, string label, int icon)
        {
            bool hover = !addBusy && area.Contains(Event.current.mousePosition);
            Rounded(area, hover ? new Color32(33, 65, 50, 255) : ChipColor, Border, 8);
            float x = area.x + 16, y = area.center.y - 8;
            Color tint = addBusy ? Muted : Green;
            switch (icon)
            {
                case 0:
                    Stroke(x, y + 14, x, y + 2, tint);
                    Stroke(x, y + 2, x + 7, y + 2, tint);
                    Stroke(x + 7, y + 2, x + 10, y + 5, tint);
                    Stroke(x + 10, y + 5, x + 19, y + 5, tint);
                    Stroke(x + 19, y + 5, x + 15, y + 14, tint);
                    Stroke(x + 15, y + 14, x, y + 14, tint);
                    break;
                case 1:
                    Rounded(new Rect(x, y + 1, 16, 16), ChipColor, tint, 8);
                    Stroke(x + 5, y + 11, x + 10, y + 6, tint);
                    Stroke(x + 6, y + 6, x + 10, y + 6, tint);
                    Stroke(x + 10, y + 6, x + 10, y + 10, tint);
                    break;
                case 2:
                    Rounded(new Rect(x, y, 13, 13), ChipColor, tint, 7);
                    Stroke(x + 10, y + 10, x + 17, y + 17, tint);
                    break;
                default:
                    Rounded(new Rect(x, y, 17, 15), ChipColor, tint, 2);
                    Stroke(x + 4, y + 7, x + 12, y + 7, tint);
                    Stroke(x + 4, y + 7, x + 7, y + 4, tint);
                    Stroke(x + 4, y + 7, x + 7, y + 10, tint);
                    break;
            }
            Text(new Rect(area.x + 46, area.y, area.width - 82, area.height), label, 18, addBusy ? Muted : Ink);
            float arrow = area.xMax - 22;
            Stroke(arrow, area.center.y - 5, arrow + 5, area.center.y, Muted);
            Stroke(arrow + 5, area.center.y, arrow, area.center.y + 5, Muted);
            return !addBusy && Click(area, label);
        }
        // Use the same native IMGUI scrollbar previously used by Browse Mods.
        private static Vector2 BeginManagerScroll(Rect viewport, Vector2 offset, Rect content,
            bool alwaysHorizontal = false, bool alwaysVertical = false)
        {
            content.width = Mathf.Min(content.width, Mathf.Max(1, viewport.width - GUI.skin.verticalScrollbar.fixedWidth - 4));
            return GUI.BeginScrollView(viewport, offset, content, alwaysHorizontal, alwaysVertical);
        }
    }
}
