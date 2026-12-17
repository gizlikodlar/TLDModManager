using System;
using UnityEngine;

namespace TldModManager
{
    internal struct LauncherMessageMotion
    {
        internal const double Duration = .45;
        private double started;
        private float from, target;

        internal float Position(double now)
        {
            float progress = (float)Math.Clamp((now - started) / Duration, 0, 1);
            float eased = progress * progress * (3 - 2 * progress);
            return from + (target - from) * eased;
        }

        internal void MoveTo(float destination, double now)
        {
            if (target != destination) Start(Position(now), destination, now);
        }

        internal void InsertRows(float height, float stackHeight, double now) =>
            Start(Math.Min(Position(now) + height, stackHeight), 0, now);

        private void Start(float position, float destination, double now)
        {
            from = position;
            target = destination;
            started = now;
        }
    }

    public sealed partial class ManagerMod
    {
        private const float LauncherCompletionSeconds = 4f;
        private const float LauncherMessageRowHeight = 26f;
        private readonly record struct LauncherCompletion(string Message, double At, float Height = 0);
        private readonly LauncherCompletion[] launcherCompletions = new LauncherCompletion[5];
        private LauncherMessageMotion launcherCompletionMotion, launcherActivityMotion;
        private GUIStyle launcherCompletionStyle;
        private float launcherCompletionWidth;

        private void ReportLauncherCompletion(string message)
        {
            if (!visible) return;
            Array.Copy(launcherCompletions, 0, launcherCompletions, 1, launcherCompletions.Length - 1);
            launcherCompletions[0] = new(message, Time.unscaledTimeAsDouble);
        }

        private void ResetLauncherMessages()
        {
            Array.Clear(launcherCompletions, 0, launcherCompletions.Length);
            launcherCompletionMotion = default;
            launcherActivityMotion = default;
        }

        private void DrawLauncherMessages(Rect area, string[] activity, double now)
        {
            if (area.width <= 0) return;
            launcherActivityMotion.MoveTo(activity == null ? 0 : LauncherMessageRowHeight, now);
            float reserved = launcherActivityMotion.Position(now);
            float completionBottom = area.yMax - reserved;

            if (activity != null && reserved > 0)
            {
                int dots = (int)(now * 3) % activity.Length;
                GUI.BeginGroup(new Rect(area.x, completionBottom, area.width, reserved));
                try { Text(new Rect(0, 0, area.width, LauncherMessageRowHeight), activity[dots], 19, Ink, alignment: TextAnchor.LowerRight); }
                finally { GUI.EndGroup(); }
            }

            int count = MeasureLauncherMessages(area.width, now);
            if (count == 0) return;
            float bottom = completionBottom + launcherCompletionMotion.Position(now);
            GUI.BeginGroup(new Rect(area.x, 0, area.width, Mathf.Max(0, completionBottom)));
            try
            {
                for (int index = 0; index < count; index++)
                {
                    var row = launcherCompletions[index];
                    float top = bottom - row.Height;
                    if (top < completionBottom)
                    {
                        var color = SuccessColor;
                        color.a *= 1 - Mathf.SmoothStep(0, 1, (float)(now - row.At) / LauncherCompletionSeconds);
                        Note(new Rect(0, top, area.width, row.Height - 3), row.Message, color, launcherCompletionStyle);
                    }
                    bottom = top;
                }
            }
            finally { GUI.EndGroup(); }
        }

        private int MeasureLauncherMessages(float width, double now)
        {
            launcherCompletionStyle ??= LabelStyle(18, false, TextAnchor.LowerRight, wordWrap: true);
            bool widthChanged = launcherCompletionWidth != width;
            launcherCompletionWidth = width;
            float insertedHeight = 0, stackHeight = 0;
            int count = 0;
            for (; count < launcherCompletions.Length; count++)
            {
                var row = launcherCompletions[count];
                if (row.Message == null || now - row.At >= LauncherCompletionSeconds) break;
                if (row.Height == 0 || widthChanged)
                {
                    float height = Mathf.Max(LauncherMessageRowHeight, NoteHeight(row.Message, width, launcherCompletionStyle));
                    if (row.Height == 0) insertedHeight += height;
                    launcherCompletions[count] = row = row with { Height = height };
                }
                stackHeight += row.Height;
            }
            // Rebasing by the inserted height keeps existing rows where they were when the history shifts.
            if (insertedHeight > 0) launcherCompletionMotion.InsertRows(insertedHeight, stackHeight, now);
            return count;
        }
    }
}
