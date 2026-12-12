using System.Collections.Generic;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private readonly record struct DialogRow(string Label, string Value = null, Color? Tint = null, bool Heading = false, bool Divider = false);
        private readonly record struct DialogNotice(string Text, Color Color, bool Shield = false);


        private string installErrorName, installErrorMessage;
        private bool countInstallFailure;
        private Vector2 errorDialogScroll;
        private Texture2D warningIcon, shieldIcon, errorIcon, navigationBackIcon;
        private readonly Dictionary<string, (int Frame, float Started)> dialogAnimations = new();
        private Rect dialogParent;

        private bool IsReviewPage => addPage is AddPage.Review or AddPage.Uninstall;
        private bool ModalOpen => history != null || addPage != AddPage.Closed || activationProposal != null || updateReview.Count > 0 ||
            transferReview != null || disconnectReview != null || failedDetails != null || installErrorMessage != null ||
            globalPage != GlobalPage.Closed;

        private void ClearInstallError()
        {
            installErrorMessage = null;
            countInstallFailure = false;
            installErrorName = null;
            errorDialogScroll = Vector2.zero;
        }

        private void DrawErrorDialog(string title, string mod, string message, ref Vector2 scroll, System.Action close)
        {
            var rows = new List<DialogRow> { new(mod, Heading: true) };
            var warnings = new List<DialogNotice>();
            const string requirement = "Assembly requirement: ";
            const string available = ". Available: ";
            int start = message.IndexOf(requirement, System.StringComparison.Ordinal);
            int separator = message.IndexOf(available, System.StringComparison.Ordinal);
            if (start >= 0 && separator > start)
            {
                var required = message.Substring(start + requirement.Length, separator - start - requirement.Length).Split(',');
                var installed = message.Substring(separator + available.Length).TrimEnd('.').Split(',');
                bool loader = required[0] == "MelonLoader";
                rows.Add(new DialogRow(loader ? "Incompatible MelonLoader version" : "Assembly requirement not met", Tint: ErrorColor));
                rows.Add(new DialogRow("Assembly", required[0]));
                if (required.Length > 1) rows.Add(new DialogRow("Required version", required[1].Trim().Replace("Version=", "")));
                rows.Add(new DialogRow("Installed version", installed.Length > 1 ? installed[1].Trim().Replace("Version=", "") : installed[0]));
                if (loader && title == "Installation blocked")
                    warnings.Add(new DialogNotice("Update MelonLoader before installing this mod.", Pending));
            }
            else if (message.Contains("has no published SHA-256 digest", System.StringComparison.Ordinal))
            {
                int colon = message.LastIndexOf(':');
                string asset = message.Substring(colon + 1).Trim();
                int versionStart = asset.IndexOf(" (", System.StringComparison.Ordinal);
                int versionEnd = asset.IndexOf(')');
                rows.Add(new DialogRow("Dependency verification failed", Tint: ErrorColor));
                if (versionStart > 0 && versionEnd > versionStart)
                {
                    rows.Add(new DialogRow("Required asset", asset.Substring(0, versionStart)));
                    rows.Add(new DialogRow("Version", asset.Substring(versionStart + 2, versionEnd - versionStart - 2)));
                }
                rows.Add(new DialogRow("SHA-256 digest", "Not published"));
                warnings.Add(new DialogNotice("Installation blocked because the dependency cannot be verified.", Pending));
            }
            else rows.Add(new DialogRow("Operation could not be completed", Tint: ErrorColor));
            rows.Add(new DialogRow("Technical details", Heading: true));
            rows.Add(new DialogRow(message));
            DrawDialog(title, rows, warnings.ToArray(), ref scroll, "Close", true, null, close);
        }

        private Rect DialogBounds(float height, float? bottom = null)
        {
            var panel = dialogParent.width > 0 ? dialogParent : Logical(PanelRect);
            height = Mathf.Min(height, Screen.height / Scale - 30);
            float top = bottom.HasValue ? bottom.Value - height : panel.center.y - height / 2;
            return new Rect(panel.x + 19, Mathf.Clamp(top, 15, Screen.height / Scale - height - 15), panel.width - 38, height);
        }

        private float DialogRowsHeight(List<DialogRow> rows, float width)
        {
            float height = 0;
            foreach (var row in rows) height += DialogRowHeight(row, width);
            return height;
        }

        private float DialogRowHeight(DialogRow row, float width)
        {
            var style = new GUIStyle(LabelStyle(row.Heading ? 21 : 17, row.Heading, TextAnchor.UpperLeft)) { wordWrap = true };
            float left = row.Value == null ? width : width * .48f;
            float result = style.CalcHeight(new GUIContent(row.Label), left);
            if (row.Value != null) result = Mathf.Max(result, style.CalcHeight(new GUIContent(row.Value), width * .49f));
            return Mathf.Max(row.Heading ? 34 : 28, result + 10);
        }

        private void DrawModalSurface(Rect popup, string title, float radius)
        {
            int frameNumber = Time.frameCount;
            if (!dialogAnimations.TryGetValue(title, out var animation) || frameNumber - animation.Frame > 1)
                animation = (frameNumber, Time.unscaledTime);
            dialogAnimations[title] = (frameNumber, animation.Started);
            float glow = 1 - Mathf.Clamp01((Time.unscaledTime - animation.Started) / .38f);
            for (int layer = 4; layer >= 1; layer--)
            {
                float spread = layer * 3;
                Rounded(new Rect(popup.x - spread, popup.y - spread + 5,
                    popup.width + 2 * spread, popup.height + 2 * spread), ShadeColor(.08f), radius: radius + spread);
            }
            Color frame = Color.Lerp(Border, Muted, glow * .4f);
            Rounded(popup, Surface, frame, radius);
        }

        private void DrawDialog(string title, List<DialogRow> rows, DialogNotice[] notices,
            ref Vector2 scrollPosition, string confirm, bool destructive, System.Action cancel, System.Action apply)
        {
            float contentWidth = DialogBounds(0).width - 70;
            float contentHeight = DialogRowsHeight(rows, contentWidth);
            float footer = 75 + notices.Length * 42;
            var popup = DialogBounds(75 + contentHeight + footer);
            DrawModalSurface(popup, title, 17);
            float x = popup.x + 24, width = popup.width - 48;
            Text(new Rect(x, popup.y + 10, width - 55, 50), title, 26, Ink, true);
            var close = cancel ?? (confirm == "Close" ? apply : null);
            if (close != null && CloseButton(popup)) { close(); return; }
            Rule(x, popup.y + 62, width);
            var view = new Rect(x, popup.y + 70, width, Mathf.Max(1, popup.height - 70 - footer));
            scrollPosition = GUI.BeginScrollView(view, scrollPosition, new Rect(0, 0, width - 18, contentHeight));
            try
            {
                float y = 0;
                foreach (var row in rows)
                {
                    float height = DialogRowHeight(row, contentWidth);
                    float left = row.Value == null ? contentWidth : contentWidth * .48f;
                    bool error = row.Value == null && row.Tint == ErrorColor;
                    float labelInset = error ? 24 : 0;
                    if (error) Icon(errorIcon, new Rect(0, y + (height - 18) / 2, 18, 18), ErrorColor);
                    DialogText(new Rect(labelInset, y, left - labelInset, height), row.Label, row.Heading ? 21 : 17,
                        row.Value == null ? row.Tint ?? Ink : Muted, row.Heading, TextAnchor.MiddleLeft);
                    if (row.Value != null)
                        DialogText(new Rect(contentWidth * .50f, y, contentWidth * .50f, height),
                            row.Value, 17, row.Tint ?? Ink, false, TextAnchor.MiddleRight);
                    y += height;
                    if (row.Divider) Rule(0, y - 1, contentWidth);
                }
            }
            finally { GUI.EndScrollView(); }
            float noticeY = view.yMax + 6;
            foreach (var notice in notices)
            {
                Rule(x, noticeY, width);
                var icon = notice.Shield ? shieldIcon : warningIcon;
                Icon(icon, new Rect(x + 2, noticeY + 11, 18, 18), notice.Color);
                DialogText(new Rect(x + 26, noticeY + 1, width - 28, 39), notice.Text, 16,
                    notice.Color, false, TextAnchor.MiddleLeft);
                noticeY += 42;
            }
            Rule(x, popup.yMax - 65, width);


            if (cancel != null && CancelButton(new Rect(x, popup.yMax - 54, 112, 36))) cancel();
            if (!string.IsNullOrEmpty(confirm))
            {
                Color tone = destructive ? RemoveColor : Green;
                if (Control(new Rect(popup.xMax - 246, popup.yMax - 54, 222, 36), confirm, tone,
                    primary: !destructive, destructive: destructive))
                    apply?.Invoke();
            }
        }

        private void DialogText(Rect area, string value, int size, Color color, bool bold, TextAnchor alignment)
        {
            var style = new GUIStyle(LabelStyle(size, bold, alignment)) { wordWrap = true };
            style.normal.textColor = color;
            GUI.Label(area, value, style);
        }

    }
}
