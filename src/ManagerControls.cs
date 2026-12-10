using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private Vector2 BeginManagerScroll(Rect viewport, Vector2 offset, Rect content,
            bool alwaysHorizontal = false, bool alwaysVertical = false)
        {
            float limit = Mathf.Max(0, content.height - viewport.height);
            offset.x = 0;
            offset.y = Mathf.Clamp(offset.y, 0, limit);
            if (limit > 0)
                offset.y = DrawManagerScrollbar(new Rect(viewport.xMax - 11, viewport.y + 2, 7,
                    Mathf.Max(1, viewport.height - 4)), offset.y, limit);
            return GUI.BeginScrollView(viewport, offset, content, false, false, GUIStyle.none, GUIStyle.none);
        }

        private float DrawManagerScrollbar(Rect area, float value, float limit) =>
            GUI.VerticalSlider(area, value, 0, limit, scrollTrack, scrollThumb);
    }
}
