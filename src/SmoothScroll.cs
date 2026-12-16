using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private enum ScrollSurface
        {
            Installed, InstalledCategories, Browse, BrowseFilters, AddReleases, RemovedBackups,
            Dialog, Global, Theme, ModDetails, VersionHistory, Notifications, Assets, DeveloperMods, DeveloperManage,
            PackageVerification, Count
        }

        private struct WheelMotion
        {
            private float target;
            private float shown;
            private float velocity;
            private float lastMax;
            private int lastRepaint;
            private bool initialized;

            internal float Step(float position, float max, float wheel, bool repaint, int frame, float deltaTime)
            {
                if (!initialized || position != shown || max != lastMax)
                {
                    initialized = true;
                    target = position;
                    velocity = 0;
                    lastMax = max;
                }
                target = System.Math.Clamp(target + wheel, 0, max);
                shown = System.Math.Clamp(position, 0, max);
                if (repaint && lastRepaint != frame + 1 && (shown != target || velocity != 0))
                {
                    lastRepaint = frame + 1;
                    const float response = 16f / 1.5f;
                    float offset = shown - target;
                    float change = velocity + response * offset;
                    float decay = System.MathF.Exp(-response * deltaTime);
                    float next = target + (offset + change * deltaTime) * decay;
                    velocity = (velocity - response * change * deltaTime) * decay;
                    shown = System.Math.Clamp(next, 0, max);
                    if (shown != next || (System.MathF.Abs(shown - target) < .05f && System.MathF.Abs(velocity) < 1))
                    {
                        shown = shown != next ? shown : target;
                        velocity = 0;
                    }
                }
                return shown;
            }
        }

        private readonly WheelMotion[] wheelMotion = new WheelMotion[(int)ScrollSurface.Count];
        private readonly System.Collections.Generic.List<WheelView> wheelViews = new(4);
        private readonly record struct WheelView(ScrollSurface Surface, float Position, float Max, bool Hovered);

        private Vector2 BeginSmoothScrollView(ScrollSurface surface, Rect viewport, Vector2 position, Rect content,
            bool alwaysShowHorizontal = false, bool alwaysShowVertical = false)
        {
            var evt = Event.current;
            float max = System.Math.Max(0, content.height - viewport.height);
            bool foreground = holidaySnowForeground;
            bool hovered = foreground && viewport.Contains(evt.mousePosition) &&
                (wheelViews.Count == 0 || wheelViews[^1].Hovered);
            if (foreground)
                position.y = StepScroll(surface, position.y, max, 0);
            float animated = position.y;
            position = GUI.BeginScrollView(viewport, position, content, alwaysShowHorizontal, alwaysShowVertical);
            if (foreground && position.y != animated)
                wheelMotion[(int)surface] = default;
            wheelViews.Add(new WheelView(surface, position.y, max, hovered));
            return position;
        }

        private void EndSmoothScrollView()
        {
            var view = wheelViews[^1];
            wheelViews.RemoveAt(wheelViews.Count - 1);
            var evt = Event.current;
            GUI.EndScrollView(evt.type == EventType.ScrollWheel && evt.delta.y == 0);
            if (view.Hovered && view.Max > 0 && evt.type == EventType.ScrollWheel && evt.delta.y != 0)
            {
                StepScroll(view.Surface, view.Position, view.Max, evt.delta.y * 30);
                evt.Use();
            }
        }

        private float StepScroll(ScrollSurface surface, float position, float max, float wheel) =>
            wheelMotion[(int)surface].Step(position, max, wheel, Event.current.type == EventType.Repaint,
                Time.frameCount, Time.unscaledDeltaTime);
    }
}
