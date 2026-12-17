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
        private const float LauncherCheckWidth = 23f;
        internal sealed class LauncherMessageHistory
        {
            internal const double FadeSeconds = 4;
            internal readonly record struct Row(string Message, MessageKind Kind, double At, string[] Activity = null,
                long Id = 0, bool Active = false, bool Succeeded = false, float Height = 0);
            internal readonly Row[] Rows = new Row[5];
            internal LauncherMessageMotion Motion;
            private long nextId;

            internal long Start(string[] labels, double now)
            {
                long id = ++nextId;
                Publish(new(labels[^1], MessageKind.Information, now, labels, id, Active: true));
                return id;
            }

            internal void SetPhase(long id, string[] labels)
            {
                int index = ActiveRow(id);
                if (index < 0 || ReferenceEquals(Rows[index].Activity, labels)) return;
                var row = Rows[index];
                Rows[index] = row with { Message = labels[^1], Activity = labels, Height = row.Height == 0 ? 0 : -1 };
            }

            internal void Finish(long id, bool succeeded, double now)
            {
                int index = ActiveRow(id);
                if (index < 0) return;
                var row = Rows[index];
                Rows[index] = row with { Message = succeeded ? row.Activity[^1] : Text(row, now), At = now,
                    Active = false, Succeeded = succeeded };
            }

            private int ActiveRow(long id)
            {
                if (id != 0)
                    for (int index = 0; index < Rows.Length; index++)
                        if (Rows[index].Id == id && Rows[index].Active) return index;
                return -1;
            }

            internal void Publish(Row row)
            {
                if (string.IsNullOrWhiteSpace(row.Message)) return;
                Array.Copy(Rows, 0, Rows, 1, Rows.Length - 1);
                Rows[0] = row;
            }

            internal bool IsVisible(int index, double now) => Rows[index].Message != null &&
                (Rows[index].Active || now - Rows[index].At < FadeSeconds);

            internal static string Text(Row row, double now) => row.Active
                ? row.Activity[(int)((now - row.At) * 3) % row.Activity.Length] : row.Message;

            internal void Clear()
            {
                Array.Clear(Rows, 0, Rows.Length);
                Motion = default;
            }
        }

        private readonly LauncherMessageHistory launcherMessages = new();
        private GUIStyle launcherMessageStyle, launcherActivityStyle;
        private float launcherMessageWidth;

        private long StartLauncherActivity(string[] labels) => visible ? launcherMessages.Start(labels, Time.unscaledTimeAsDouble) : 0;

        private void FinishLauncherActivity(long id, bool succeeded)
        {
            if (id != 0) launcherMessages.Finish(id, succeeded, Time.unscaledTimeAsDouble);
        }

        private void ReportLauncherMessage(string message, MessageKind kind)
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
                        float opacity = row.Active ? 1 : 1 - Mathf.SmoothStep(0, 1, (float)((now - row.At) / LauncherMessageHistory.FadeSeconds));
                        color.a *= opacity;
                        float width = row.Activity == null ? area.width : Mathf.Max(0, area.width - LauncherCheckWidth);
                        Note(new Rect(0, top, width, row.Height - 3), LauncherMessageHistory.Text(row, now), color,
                            row.Activity == null ? launcherMessageStyle : launcherActivityStyle);
                        if (row.Succeeded)
                        {
                            var checkColor = SuccessColor;
                            checkColor.a *= opacity;
                            Text(new Rect(width, top, LauncherCheckWidth, row.Height - 3), "✓", 19, checkColor,
                                alignment: TextAnchor.LowerRight);
                        }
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
                if (row.Height <= 0 || widthChanged)
                {
                    float textWidth = row.Activity == null ? width : Mathf.Max(0, width - LauncherCheckWidth);
                    float height = Mathf.Max(LauncherMessageRowHeight, NoteHeight(row.Message, textWidth,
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
