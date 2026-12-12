using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private Texture2D hueGradient, saturationGradient, valueGradient;
        private float pickerHue, pickerSaturation, pickerValue;

        private void SetPickerColor(uint rgb)
        {
            Color.RGBToHSV(Rgb(rgb), out pickerHue, out pickerSaturation, out pickerValue);
        }

        private bool DrawColorPicker(float y, float width, bool pointerInside, out uint picked)
        {
            const float inset = 7;
            var field = new Rect(inset, y, width - 59, PickerHeight - 13);
            var hue = new Rect(field.xMax + 12, y, 29, field.height);
            bool changed = false;
            if (PickPosition(field, pointerInside, out var point))
            {
                pickerSaturation = point.x;
                pickerValue = 1 - point.y;
                changed = true;
            }
            if (PickPosition(hue, pointerInside, out point))
            {
                pickerHue = point.y;
                changed = true;
            }
            if (Event.current.type == EventType.Repaint)
            {
                EnsureThemePickerTextures();
                Rounded(field, Color.HSVToRGB(pickerHue, 1, 1), radius: 0);
                GUI.DrawTexture(field, saturationGradient);
                GUI.DrawTexture(field, valueGradient);
                GUI.DrawTexture(hue, hueGradient);
                float x = Mathf.Clamp(field.x + pickerSaturation * field.width, field.x + 6, field.xMax - 6);
                float markerY = Mathf.Clamp(field.y + (1 - pickerValue) * field.height, field.y + 6, field.yMax - 6);
                Rounded(new Rect(x - 6, markerY - 6, 12, 12), Color.black, Color.white, 6);
                float hueY = Mathf.Clamp(hue.y + pickerHue * hue.height, hue.y + 3, hue.yMax - 3);
                Rounded(new Rect(hue.x - 2, hueY - 3, hue.width + 4, 6), Color.black, Color.white, 2);
            }
            picked = changed ? PackedRgb(Color.HSVToRGB(pickerHue, pickerSaturation, pickerValue)) : 0;
            return changed;
        }

        private static bool PickPosition(Rect area, bool pointerInside, out Vector2 point)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive);
            var evt = Event.current;
            var pointer = evt.mousePosition;
            point = default;
            switch (evt.GetTypeForControl(control))
            {
                case EventType.MouseDown when evt.button == 0 && pointerInside && area.Contains(pointer):
                    GUIUtility.hotControl = control;
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == control:
                    break;
                case EventType.MouseUp when evt.button == 0 && GUIUtility.hotControl == control:
                    GUIUtility.hotControl = 0;
                    break;
                default:
                    return false;
            }
            point = new Vector2(Mathf.Clamp01((pointer.x - area.x) / area.width),
                Mathf.Clamp01((pointer.y - area.y) / area.height));
            evt.Use();
            return true;
        }

        private void EnsureThemePickerTextures()
        {
            if (hueGradient) return;
            const int hueSteps = 128;
            hueGradient = new Texture2D(1, hueSteps, TextureFormat.RGBA32, false);
            for (int i = 0; i < hueSteps; i++)
                hueGradient.SetPixel(0, i, Color.HSVToRGB(1 - (float)i / (hueSteps - 1), 1, 1));
            hueGradient.wrapMode = TextureWrapMode.Clamp;
            hueGradient.Apply();

            const int fadeSteps = 64;
            saturationGradient = new Texture2D(fadeSteps, 1, TextureFormat.RGBA32, false);
            for (int i = 0; i < fadeSteps; i++)
                saturationGradient.SetPixel(i, 0, new Color(1, 1, 1, 1 - (float)i / (fadeSteps - 1)));
            saturationGradient.wrapMode = TextureWrapMode.Clamp;
            saturationGradient.filterMode = FilterMode.Bilinear;
            saturationGradient.Apply();

            valueGradient = new Texture2D(1, fadeSteps, TextureFormat.RGBA32, false);
            for (int i = 0; i < fadeSteps; i++)
                valueGradient.SetPixel(0, i, new Color(0, 0, 0, 1 - (float)i / (fadeSteps - 1)));
            valueGradient.wrapMode = TextureWrapMode.Clamp;
            valueGradient.filterMode = FilterMode.Bilinear;
            valueGradient.Apply();
        }

        private void DestroyThemePickerTextures()
        {
            if (hueGradient) Object.Destroy(hueGradient);
            if (saturationGradient) Object.Destroy(saturationGradient);
            if (valueGradient) Object.Destroy(valueGradient);
        }
    }
}
