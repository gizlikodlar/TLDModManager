using System;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private int repositoryField;
        private int repositoryCaret;
        private int repositoryAnchor;

        private string RepositoryField(int id, Rect rect, string value, int limit, string placeholder = null,
            float leftPadding = 7, Color? outline = null, bool canFocus = true, bool focusOnTyping = false)
        {
            value ??= "";
            var e = Event.current;
            var style = LabelStyle(18, false, TextAnchor.MiddleLeft);
            var inner = new Rect(rect.x + leftPadding, rect.y, rect.width - leftPadding - 7, rect.height);
            if (canFocus && e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
            {
                repositoryField = id;
                repositoryCaret = value.Length;
                float click = e.mousePosition.x - inner.x;
                if (Measure(value) <= inner.width)
                    while (repositoryCaret > 0 && Measure(value.Substring(0, repositoryCaret)) > click)
                        repositoryCaret--;
                repositoryAnchor = repositoryCaret;
                e.Use();
            }
            else if (canFocus && focusOnTyping && e.type == EventType.KeyDown &&
                repositoryField == 0 && GUIUtility.keyboardControl == 0 &&
                !e.control && !e.command && !e.alt &&
                (e.keyCode == KeyCode.Backspace || !char.IsControl(e.character)))
            {
                repositoryField = id;
                repositoryCaret = repositoryAnchor = value.Length;
            }

            bool focused = repositoryField == id;
            if (focused)
            {
                repositoryCaret = Math.Min(repositoryCaret, value.Length);
                repositoryAnchor = Math.Min(repositoryAnchor, value.Length);
                if (e.type == EventType.KeyDown)
                {
                    int left = Math.Min(repositoryCaret, repositoryAnchor);
                    int right = Math.Max(repositoryCaret, repositoryAnchor);
                    string insert = null;
                    bool shortcut = e.control || e.command;
                    switch (e.keyCode)
                    {
                        case KeyCode.A when shortcut:
                            repositoryAnchor = 0;
                            repositoryCaret = value.Length;
                            break;
                        case KeyCode.C when shortcut:
                        case KeyCode.X when shortcut:
                            if (right > left)
                            {
                                GUIUtility.systemCopyBuffer = value.Substring(left, right - left);
                                if (e.keyCode == KeyCode.X) insert = "";
                            }
                            break;
                        case KeyCode.V when shortcut:
                            insert = GUIUtility.systemCopyBuffer ?? "";
                            int newline = insert.IndexOfAny(new[] { '\r', '\n', '\t' });
                            if (newline >= 0) insert = insert.Substring(0, newline);
                            break;
                        case KeyCode.Backspace:
                            if (left == right) left = Math.Max(0, left - 1);
                            insert = "";
                            break;
                        case KeyCode.Delete:
                            if (left == right) right = Math.Min(value.Length, right + 1);
                            insert = "";
                            break;
                        case KeyCode.LeftArrow:
                            Move(e.shift || left == right ? Math.Max(0, repositoryCaret - 1) : left);
                            break;
                        case KeyCode.RightArrow:
                            Move(e.shift || left == right ? Math.Min(value.Length, repositoryCaret + 1) : right);
                            break;
                        case KeyCode.Home: Move(0); break;
                        case KeyCode.End: Move(value.Length); break;
                        case KeyCode.Tab:
                            repositoryField = id > 3 ? 0 : (id + (e.shift ? 1 : 0)) % 3 + 1;
                            repositoryCaret = repositoryAnchor = int.MaxValue;
                            break;
                        default:
                            if (shortcut || char.IsControl(e.character) || e.character == '\0') break;
                            insert = e.character.ToString();
                            break;
                    }
                    if (insert != null)
                    {
                        int length = Math.Min(insert.Length, limit - (value.Length - (right - left)));
                        value = value.Substring(0, left) + insert.Substring(0, length) + value.Substring(right);
                        repositoryCaret = repositoryAnchor = left + length;
                    }
                    e.Use();
                }
            }

            Rounded(rect, ChipColor, outline ?? (focused ? Muted : Border), 4);
            if (e.type == EventType.Repaint)
            {
                int start = 0;
                int caret = focused ? repositoryCaret : 0;
                while (start < caret && Measure(value.Substring(start, caret - start)) > inner.width - 2) start++;
                int end = value.Length;
                while (end > start && Measure(value.Substring(start, end - start)) > inner.width - 2) end--;
                if (focused)
                {
                    int left = Math.Max(start, Math.Min(repositoryCaret, repositoryAnchor));
                    int right = Math.Min(end, Math.Max(repositoryCaret, repositoryAnchor));
                    if (right > left)
                        Rounded(new Rect(inner.x + Measure(value.Substring(start, left - start)), inner.y + 5,
                            Measure(value.Substring(left, right - left)), inner.height - 10), Border, radius: 1);
                    if (caret <= end && Mathf.Repeat(Time.unscaledTime, 1f) < .6f)
                        Rounded(new Rect(inner.x + Measure(value.Substring(start, caret - start)), inner.y + 5, 1,
                            inner.height - 10), Ink, radius: 0);
                }
                if (!focused && value.Length == 0 && placeholder != null) Text(inner, placeholder, 18, Muted);
                else Text(inner, value.Substring(start, end - start), 18, Ink);
            }
            return value;

            float Measure(string text) => style.CalcSize(new GUIContent(text)).x;
            void Move(int position)
            {
                repositoryCaret = position;
                if (!e.shift) repositoryAnchor = position;
            }
        }
    }
}
