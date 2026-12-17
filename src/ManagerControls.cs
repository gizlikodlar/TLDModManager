using System.Threading;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private bool Control(Rect area, string label, Color color, bool enabled = true,
            bool selected = false, bool primary = false, TextAnchor alignment = TextAnchor.MiddleCenter, int size = 18,
            Color? hoverColor = null, Texture2D icon = null, bool trash = false, bool destructive = false,
            bool dialogButton = false, bool busy = false, bool readOnly = false, float textInset = 0)
        {
            enabled &= !busy;
            bool hovered = enabled && !readOnly && area.Contains(Event.current.mousePosition);
            Color fill = !enabled ? Palette.Row : destructive ?
                Color.Lerp(ChipColor, Palette.Disabled, hovered ? .50f : .32f) :
                primary ? (hovered ? Palette.AccentHover : Palette.AccentFill) :
                hovered ? Palette.Hover : ChipColor;
            if (dialogButton)
            {
                float scale = Scale;
                var frame = Rect.MinMaxRect(Mathf.Round(area.xMin * scale) / scale, Mathf.Round(area.yMin * scale) / scale,
                    Mathf.Round(area.xMax * scale) / scale, Mathf.Round(area.yMax * scale) / scale);
                DrawButtonFrame(frame, fill, selected ? Green : Border);
            }
            else DrawButtonFrame(area, fill, selected ? Green : Border);
            Color ink = !enabled ? Muted : hovered ? hoverColor ?? color : color;
            if (busy) DrawSpinner(new Rect(area.center.x - 9, area.center.y - 9, 18, 18));
            else if (icon || trash)
            {
                const float iconWidth = 18, gap = 8;
                noteMeasure.text = label;
                float textWidth = LabelStyle(size, false, TextAnchor.MiddleLeft).CalcSize(noteMeasure).x;
                float left = area.center.x - (iconWidth + gap + textWidth) / 2;
                if (trash) DrawTrash(left, area.center.y - 9);
                else Icon(icon, new Rect(left, area.center.y - 9, iconWidth, iconWidth), ink);
                Text(new Rect(left + iconWidth + gap, area.y, textWidth + 2, area.height), label, size, ink);
            }
            else Text(new Rect(area.x + textInset, area.y, area.width - 2 * textInset, area.height), label, size, ink, alignment: alignment);
            return enabled && !readOnly && Click(area, label);
        }

        private const int DownloadInactive = -2;
        private const int DownloadUnknown = -1;
        private readonly string[] downloadLabels = CreateDownloadLabels();
        private CatalogDownloadProgress catalogDownload;
        private CancellationTokenSource catalogPreparation;

        private enum CatalogPreparationPhase { Preparing, Downloading, Verifying, Staging, Dependencies }

        private sealed class CatalogDownloadProgress
        {
            private int percent = DownloadInactive;
            private int phase;
            internal readonly ReleaseChecks.Entry Entry;

            internal readonly string Variant, VariantDigest;
            internal readonly DllPackage.VerifiedVariantArchive VariantArchive;
            internal readonly bool VersionSelected;
            internal CatalogDownloadProgress(ReleaseChecks.Entry entry, string variant, string variantDigest, bool versionSelected,
                DllPackage.VerifiedVariantArchive variantArchive)
            {
                Entry = entry;
                Variant = variant;
                VariantDigest = variantDigest;
                VariantArchive = variantArchive;
                VersionSelected = versionSelected || variant != null;
            }
            internal bool Matches(ReleaseChecks.Entry entry) =>
                Entry.Custom == entry.Custom && SameName(Entry.Repository, entry.Repository) &&
                SameName(Entry.File, entry.File) && SameName(Entry.Name, entry.Name) &&
                Entry.Version == entry.Version && Entry.Tag == entry.Tag;

            internal int Percent => System.Threading.Volatile.Read(ref percent);
            internal string Status => (CatalogPreparationPhase)Volatile.Read(ref phase) switch
            {
                CatalogPreparationPhase.Downloading => "Downloading package...",
                CatalogPreparationPhase.Verifying => "Verifying package...",
                CatalogPreparationPhase.Staging => "Staging package files...",
                CatalogPreparationPhase.Dependencies => "Preparing required dependencies...",
                _ => "Preparing package review..."
            };

            internal void Report(long received, long total)
            {
                System.Threading.Volatile.Write(ref percent, DownloadPercent(received, total));
                Volatile.Write(ref phase, (int)CatalogPreparationPhase.Downloading);
            }

            internal void BeginVerification() => SetPhase(CatalogPreparationPhase.Verifying);
            internal void BeginStaging() => SetPhase(CatalogPreparationPhase.Staging);
            internal void BeginDependencies() => SetPhase(CatalogPreparationPhase.Dependencies);

            private void SetPhase(CatalogPreparationPhase next)
            {
                Volatile.Write(ref percent, DownloadInactive);
                Volatile.Write(ref phase, (int)next);
            }
        }

        private static int DownloadPercent(long received, long? total) => total > 0
            ? (int)System.Math.Clamp(received * 100.0 / total.Value, 0, 100)
            : DownloadUnknown;

        private static string[] CreateDownloadLabels()
        {
            var labels = new string[101];
            for (int percent = 0; percent < labels.Length; percent++) labels[percent] = percent + "%";
            return labels;
        }

        private static Rect DownloadArea(Rect action) => new Rect(action.x - 104, action.y, 94, action.height);

        private static Rect PreparationCancelArea(Rect action) =>
            new Rect(action.x - action.width - 8, action.y, action.width, action.height);

        private Rect DrawPreparationActions(Rect action, int percent, CancellationTokenSource preparation, float minX = 0)
        {
            var left = action;
            if (preparation != null)
            {
                left = PreparationCancelArea(action);
                if (CancelButton(left, !preparation.IsCancellationRequested)) preparation.Cancel();
            }
            if (percent != DownloadInactive && preparation?.IsCancellationRequested != true)
            {
                left = DownloadArea(left);
                float right = left.xMax;
                left.xMin = Mathf.Min(right, Mathf.Max(minX, left.xMin));
                if (left.width >= 16) DrawButtonDownload(left, percent);
            }
            return left;
        }

        private void DrawButtonDownload(Rect area, int percent)
        {
            if (percent == DownloadInactive || Event.current.type != EventType.Repaint) return;
            DrawDownloadBar(new Rect(area.x, area.center.y - 9, area.width, 18), percent >= 0, percent / 100f);
            if (percent >= 0)
                Text(area, downloadLabels[percent], 14, Color.white, alignment: TextAnchor.MiddleCenter);
        }

        private void DrawDownloadBar(Rect area, bool known, float ratio)
        {
            if (area.width < 16 || Event.current.type != EventType.Repaint) return;
            Rounded(area, ChipColor, radius: 1);
            float cursor = known ? 0 : Mathf.PingPong(Time.unscaledTime * 55, area.width * .72f);
            float fill = area.width * (known ? ratio : .28f);
            if (fill > 0) Rounded(new Rect(area.x + cursor, area.y, fill, area.height), Green, radius: 1);
        }

        private static void DrawButtonFrame(Rect area, Color fill, Color border) =>
            Rounded(area, fill, border, 7);

        private void DrawSwitch(Rect track, float position, bool locked = false)
        {
            Rounded(track, Color.Lerp(Palette.Disabled, Palette.Enabled, position) *
                (locked ? new Color(.60f, .60f, .60f, 1) : Color.white), radius: 16.5f);
            Rounded(new Rect(track.x + 4 + 26 * position, track.y + 3.5f, 26, 26),
                locked ? Palette.LockedThumb : Palette.ToggleThumb, radius: 13);
        }

        private bool DrawNavigationBack(Rect area)
        {
            bool hover = area.Contains(Event.current.mousePosition);
            DrawButtonFrame(area, hover ? Border : ChipColor, Border);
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
