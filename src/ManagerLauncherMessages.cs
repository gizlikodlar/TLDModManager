using System;
using UnityEngine;

namespace TldModManager
{
    internal struct LauncherMessageMotion
    {
        internal const double Duration = .45;
        private double started;
        private float from;

        internal float Position(double now)
        {
            float progress = (float)Math.Clamp((now - started) / Duration, 0, 1);
            float eased = progress * progress * (3 - 2 * progress);
            return from * (1 - eased);
        }

        internal void InsertRows(float height, float stackHeight, double now)
        {
            from = Math.Min(Position(now) + height, stackHeight);
            started = now;
        }
    }

    public sealed partial class ManagerMod
    {
        private const float LauncherMessageRowHeight = 26f;
        internal sealed class LauncherMessageHistory
        {
            internal const double FadeSeconds = 4;
            internal readonly record struct Row(string Message, MessageKind Kind, double At, string[] Activity = null, float Height = 0);
            internal readonly Row[] Rows = new Row[5];
            internal int ActiveIndex { get; private set; } = -1;
            internal LauncherMessageMotion Motion;
            private string[] activity;

            internal void ObserveActivity(string[] labels, double now)
            {
                if (ReferenceEquals(activity, labels)) return;
                if (ActiveIndex >= 0) Rows[ActiveIndex] = Rows[ActiveIndex] with { Message = Text(ActiveIndex, now), At = now };
                activity = labels;
                ActiveIndex = -1;
                if (labels == null) return;
                Publish(new(labels[^1], MessageKind.Information, now, labels));
                ActiveIndex = 0;
            }

            internal void Publish(Row row)
            {
                if (string.IsNullOrWhiteSpace(row.Message)) return;
                Array.Copy(Rows, 0, Rows, 1, Rows.Length - 1);
                Rows[0] = row;
                if (ActiveIndex >= 0 && ++ActiveIndex == Rows.Length) ActiveIndex = -1;
            }

            internal bool IsVisible(int index, double now) => Rows[index].Message != null &&
                (index == ActiveIndex || now - Rows[index].At < FadeSeconds);

            internal string Text(int index, double now) => index == ActiveIndex
                ? activity[(int)(now * 3) % activity.Length] : Rows[index].Message;

            internal void Clear()
            {
                Array.Clear(Rows, 0, Rows.Length);
                activity = null;
                ActiveIndex = -1;
                Motion = default;
            }
        }

        private readonly LauncherMessageHistory launcherMessages = new();
        private GUIStyle launcherMessageStyle, launcherActivityStyle;
        private float launcherMessageWidth;

        private void ReportLauncherCompletion(string message, MessageKind kind = MessageKind.Success)
        {
            if (visible) launcherMessages.Publish(new(message, kind, Time.unscaledTimeAsDouble));
        }

        private void DrawLauncherMessages(Rect area, double now)
        {
            if (area.width <= 0) return;
            if (!MeasureLauncherMessages(area.width, now)) return;
            float bottom = area.yMax + launcherMessages.Motion.Position(now);
            GUI.BeginGroup(new Rect(area.x, 0, area.width, area.yMax));
            try
            {
                for (int index = 0; index < launcherMessages.Rows.Length; index++)
                {
                    if (!launcherMessages.IsVisible(index, now)) continue;
                    var row = launcherMessages.Rows[index];
                    float top = bottom - row.Height;
                    if (top < area.yMax)
                    {
                        var color = row.Activity != null ? Ink : MessageColor(row.Kind);
                        if (index != launcherMessages.ActiveIndex)
                            color.a *= 1 - Mathf.SmoothStep(0, 1, (float)((now - row.At) / LauncherMessageHistory.FadeSeconds));
                        Note(new Rect(0, top, area.width, row.Height - 3), launcherMessages.Text(index, now), color,
                            row.Activity == null ? launcherMessageStyle : launcherActivityStyle);
                    }
                    bottom = top;
                }
            }
            finally { GUI.EndGroup(); }
        }

        private bool MeasureLauncherMessages(float width, double now)
        {
            launcherMessageStyle ??= LabelStyle(18, false, TextAnchor.LowerRight, wordWrap: true);
            // Transparent dots reserve the same width throughout the activity animation.
            launcherActivityStyle ??= new GUIStyle(LabelStyle(19, false, TextAnchor.LowerRight, wordWrap: true)) { richText = true };
            bool widthChanged = launcherMessageWidth != width;
            launcherMessageWidth = width;
            float insertedHeight = 0, stackHeight = 0;
            for (int index = 0; index < launcherMessages.Rows.Length; index++)
            {
                if (!launcherMessages.IsVisible(index, now)) continue;
                var row = launcherMessages.Rows[index];
                if (row.Height == 0 || widthChanged)
                {
                    float height = Mathf.Max(LauncherMessageRowHeight, NoteHeight(row.Message, width,
                        row.Activity == null ? launcherMessageStyle : launcherActivityStyle));
                    if (row.Height == 0) insertedHeight += height;
                    launcherMessages.Rows[index] = row = row with { Height = height };
                }
                stackHeight += row.Height;
            }
            // Rebasing by the inserted height keeps existing rows where they were when the history shifts.
            if (insertedHeight > 0) launcherMessages.Motion.InsertRows(insertedHeight, stackHeight, now);
            return stackHeight > 0;
        }
    }
}
