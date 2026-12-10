using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(TldModManager.ManagerMod), "TLD Mod Manager", "0.9.0", "gizlikodlar")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace TldModManager
{
    public sealed partial class ManagerMod : MelonMod
    {
        private static readonly Color Surface = new Color32(28, 28, 28, 255);
        private static readonly Color Border = new Color32(56, 56, 56, 255);
        private static readonly Color Ink = new Color32(236, 236, 236, 255);
        private static readonly Color Muted = new Color32(196, 196, 196, 255);
        private static readonly Color Pending = new Color32(217, 154, 53, 255);
        private static readonly Color ChipColor = new Color32(42, 42, 42, 255);

        private readonly CancellationTokenSource shutdown = new();
        private Task<ReleaseChecks.Result[]> releaseCheck;
        private bool checkStarted;
        private bool lastCheckSucceeded;
        private bool visible;
        private bool open;
        private float progress;

        private Vector2 scroll;
        private List<ModRow> rows = new();
        private readonly Dictionary<ModRow, ToggleMotion> toggles = new();
        private string inventoryError;
        private Texture2D stackIcon;
        private Texture2D downloadIcon;
        private Texture2D refreshIcon;
        private Texture2D lockIcon;
        private Texture2D settingsIcon;
        private float panelHeight;
        private GUIStyle scrollTrack;
        private GUIStyle scrollThumb;
        private GUIStyle titleStyle;
        private Font regularFont;
        private Font mediumFont;
        private GUIStyle updateStyle;
        private Font semiboldFont;
        private readonly Dictionary<(int, bool, TextAnchor), GUIStyle> labels = new();
        private readonly List<UICamera> suspendedCameras = new();

        private const float ReferenceWidth = 1165;
        private const float RowPitch = 171;
        private const float Inset = 24;
        private static float Scale => Screen.width * PanelWidthRatio / ReferenceWidth;
        private const float LauncherScale = 1.20f;
        private static Rect LauncherRect => new(Screen.width - (96 + 172 * LauncherScale) * Scale,
            Screen.height - (72 + 76 * LauncherScale) * Scale, 172 * LauncherScale * Scale, 76 * LauncherScale * Scale);
        private const float PanelWidthRatio = .335f;
        private const float WidthFactor = .80f;
        private const float MaxPanelHeightRatio = .71f;
        private const float PanelChrome = 160;
        private Rect PanelRect
        {
            get
            {
                float height = Mathf.Min(panelHeight * Scale, Screen.height * MaxPanelHeightRatio);
                return new Rect(Screen.width * (1 - PanelWidthRatio * WidthFactor) - 96 * Scale,
                    LauncherRect.y - height - 24 * Scale, Screen.width * PanelWidthRatio * WidthFactor, height);
            }
        }

        public override void OnUpdate()
        {
            var menu = InterfaceManager.GetPanel<Panel_MainMenu>();
            var loading = InterfaceManager.GetPanel<Panel_Loading>();
            visible = menu && GameManager.IsMainMenuActive() && InterfaceManager.IsMainMenuEnabled() &&
                !loading.IsEnabled() && !MoviePlayer.IsPlaying() &&
                !menu.IsSubMenuEnabled() && !InterfaceManager.GetPanel<Panel_OptionsMenu>().IsEnabled() &&
                Panel_MainMenu.m_HasMainMenuFadedIn && menu.HasFadedIn();
            if (!visible) { open = false; progress = 0; history = null; if (addPage != AddPage.Closed) ShowAdd(AddPage.Closed); }
            if (visible && !checkStarted) StartReleaseCheck();
            CompleteReleaseCheck();
            CompleteOperations();

            if (open && Input.GetKeyDown(KeyCode.Escape))
            {
                if (addPage != AddPage.Closed) ShowAdd(AddPage.Closed);
                else if (history != null) history = null;
                else SetOpen(false);
            }
            progress = Mathf.MoveTowards(progress, open ? 1 : 0, Time.unscaledDeltaTime / .23f);
            var mouse = Input.mousePosition;
            var pointer = new Vector2(mouse.x, Screen.height - mouse.y);
            bool overlayOwnsPointer = visible && (open || LauncherRect.Contains(pointer) ||
                (progress > 0 && RevealedPanel().Contains(pointer)) ||
                (history != null && HistoryRect().Contains(pointer / Scale)));
            UpdatePointerCapture(overlayOwnsPointer);
        }

        private void StartReleaseCheck()
        {
            if (releaseCheck != null) return;
            if (!checkStarted)
            {
                try { rows = Inventory.Read(); }
                catch (Exception error)
                {
                    inventoryError = "Could not read the installed mod list.";
                    LoggerInstance.Warning(error.Message);
                }
            }
            checkStarted = true;
            ReleaseChecks.GameVersion = Application.version;
            ReleaseChecks.LoaderVersion = typeof(MelonMod).Assembly.GetName().Version.ToString();
            var snapshot = new List<ModRow>(rows);
            var token = shutdown.Token;
            releaseCheck = Task.Run(() => ReleaseChecks.ReadAsync(snapshot, token).GetAwaiter().GetResult());
            LoggerInstance.Msg("Started GitHub release metadata check.");
        }

        private void CompleteReleaseCheck()
        {
            if (releaseCheck == null || !releaseCheck.IsCompleted) return;
            lastCheckSucceeded = releaseCheck.IsCompletedSuccessfully;
            releases.Clear();
            if (releaseCheck.IsCompletedSuccessfully)
            {
                foreach (var result in releaseCheck.Result)
                {
                    RecordSource(result);
                }
            }
            else if (releaseCheck.IsFaulted)
                LoggerInstance.Warning(releaseCheck.Exception.GetBaseException().Message);
            LoggerInstance.Msg($"Release metadata check complete: {releases.Count}/{rows.Count} checked, {AvailableUpdateCount()} updates.");
            releaseCheck = null;
        }

        private void DrawSpinner(Rect rect)
        {
            var matrix = GUI.matrix;
            try
            {
                var pivot = new Vector3(rect.center.x, rect.center.y, 0);
                GUI.matrix = matrix * Matrix4x4.Translate(pivot) *
                    Matrix4x4.Rotate(Quaternion.Euler(0, 0, Time.unscaledTime * 320 % 360)) * Matrix4x4.Translate(-pivot);
                Icon(refreshIcon, rect, Muted);
            }
            finally { GUI.matrix = matrix; }
        }

        private void UpdatePointerCapture(bool capture)
        {
            if (!capture)
            {
                foreach (var camera in suspendedCameras)
                    if (camera) camera.useMouse = true;
                suspendedCameras.Clear();
                return;
            }
            if (suspendedCameras.Count > 0) return;
            foreach (var camera in UnityEngine.Object.FindObjectsByType<UICamera>(FindObjectsSortMode.None))
            {
                if (!camera || !camera.useMouse) continue;
                suspendedCameras.Add(camera);
                camera.useMouse = false;
            }
        }

        private Rect RevealedPanel()
        {
            var panel = PanelRect;
            float eased = 1 - Mathf.Pow(1 - progress, 3);
            float height = panel.height * eased;
            return new Rect(panel.x, panel.yMax - height, panel.width, height);
        }

        private void SetOpen(bool value)
        {
            if (open == value) return;
            open = value;
            if (!value) { history = null; if (addPage != AddPage.Closed) ShowAdd(AddPage.Closed); return; }
            history = null;
            scroll = Vector2.zero;
            LoggerInstance.Msg($"Opened overlay with {rows.Count} installed entries.");
        }

        public override void OnDeinitializeMelon()
        {
            ApplyOnExit();
            shutdown.Cancel();
            shutdown.Dispose();
            UpdatePointerCapture(false);
            if (stackIcon) UnityEngine.Object.Destroy(stackIcon);
            if (downloadIcon) UnityEngine.Object.Destroy(downloadIcon);
            if (refreshIcon) UnityEngine.Object.Destroy(refreshIcon);
            if (lockIcon) UnityEngine.Object.Destroy(lockIcon);
            if (regularFont) UnityEngine.Object.Destroy(regularFont);
            if (mediumFont) UnityEngine.Object.Destroy(mediumFont);
            if (semiboldFont) UnityEngine.Object.Destroy(semiboldFont);
            if (settingsIcon) UnityEngine.Object.Destroy(settingsIcon);
            if (scrollTrack != null) UnityEngine.Object.Destroy(scrollTrack.normal.background);
            if (scrollThumb != null) UnityEngine.Object.Destroy(scrollThumb.normal.background);
        }

        public override void OnGUI()
        {
            if (!visible || Scale <= 0) return;
            EnsureTextures();
            var matrix = GUI.matrix;
            int depth = GUI.depth;
            var color = GUI.color;
            try
            {
                GUI.depth = -500;
                GUI.matrix = Matrix4x4.Scale(new Vector3(Scale, Scale, 1));
                var launcher = Logical(LauncherRect);
                if (Event.current.type == EventType.MouseDown && DismissOutsideClick(Event.current.mousePosition))
                    Event.current.Use();
                bool hover = launcher.Contains(Event.current.mousePosition);
                float z = LauncherScale;
                Rounded(launcher, open || hover ? ChipColor : Surface, radius: 19 * z);
                Icon(stackIcon, new Rect(launcher.x + 21 * z, launcher.y + 27 * z, 22 * z, 22 * z), Muted);
                Text(new Rect(launcher.x + 62 * z, launcher.y, 72 * z, 76 * z), "Mods", 29, Ink, true);
                int updates = AvailableUpdateCount();
                var badge = new Rect(launcher.x + 131 * z, launcher.y + 23 * z, 26 * z, 30 * z);
                if (releaseCheck != null) DrawSpinner(new Rect(badge.x + 3 * z, badge.y + 5 * z, 20 * z, 20 * z));
                else
                {
                    bool allChecked = releases.Count > 0 && lastCheckSucceeded;
                    Text(badge, updates > 0 || allChecked ? updates.ToString() : "\u2013", 26,
                        updates > 0 ? Pending : allChecked ? Green : Muted, alignment: TextAnchor.MiddleRight);
                }
                if (Click(launcher, "Open installed mods")) SetOpen(!open);

                if (progress <= 0) return;
                float rowWidth = ReferenceWidth * WidthFactor - 2 * Inset;
                float contentHeight = ContentHeight(rowWidth - RowReserve);
                panelHeight = PanelChrome + Mathf.Max(40, contentHeight);
                var panel = Logical(PanelRect);
                var reveal = Logical(RevealedPanel());
                if (history != null && !launcher.Contains(Event.current.mousePosition)) HandleHistoryDismissal();
                GUI.BeginGroup(reveal);
                try { DrawPanel(new Rect(0, 0, panel.width, panel.height), contentHeight); }
                finally { GUI.EndGroup(); }
                if (history != null) DrawHistory(history);
                if (addPage != AddPage.Closed) DrawAdd();
            }
            finally { GUI.matrix = matrix; GUI.depth = depth; GUI.color = color; }
        }

        private static Rect Logical(Rect rect) => new(rect.x / Scale, rect.y / Scale, rect.width / Scale, rect.height / Scale);

        private void DrawPanel(Rect panel, float contentHeight)
        {
            float w = panel.width, h = panel.height;
            Rounded(panel, Surface, radius: 24);
            var list = new Rect(Inset, 0, w - 2 * Inset, h - PanelChrome);
            if (inventoryError != null || rows.Count == 0)
                Text(new Rect(Inset, 17, w - 2 * Inset, 32), inventoryError ?? "No installed mods found.", 20, Muted);

            float rowRight = list.width;
            float nameWidth = rowRight - RowReserve;
            if (contentHeight > list.height)
            {
                float max = contentHeight - list.height;
                if (addPage == AddPage.Closed && history == null && Event.current.type == EventType.ScrollWheel && list.Contains(Event.current.mousePosition))
                {
                    scroll.y = Mathf.Clamp(scroll.y + Event.current.delta.y * 48, 0, max);
                    Event.current.Use();
                }
                if (addPage == AddPage.Closed && history == null) scroll.y = GUI.VerticalSlider(new Rect(w - 13, list.y, 5, list.height),
                    Mathf.Clamp(scroll.y, 0, max), 0, max, scrollTrack, scrollThumb);
            }
            else scroll.y = 0;

            GUI.BeginGroup(list);
            try
            {
                float y = -scroll.y;
                foreach (var row in rows)
                {
                    float height = RowHeight(row, nameWidth);
                    if (y + height >= 0 && y < list.height)
                    {
                        if (row != rows[rows.Count - 1]) Rule(0, y + height - 1, list.width);
                        float rowCenter = y + height / 2;
                        float titleHeight = TitleStyle().CalcHeight(new GUIContent(row.Name), nameWidth);
                        Title(new Rect(0, rowCenter - 36 - (titleHeight - TitleStyle().lineHeight), nameWidth, titleHeight), row.Name);
                        releases.TryGetValue(row, out var release);
                        float baseline = rowCenter + 9;
                        string versionText = $"v{row.Version}";
                        float versionWidth = LabelStyle(20, false, TextAnchor.MiddleLeft).CalcSize(new GUIContent(versionText)).x + 23;
                        var version = new Rect(0, baseline, versionWidth, 28);
                        Text(version, versionText, 20, Muted);
                        var gear = new Rect(version.xMax - 14, baseline + 7, 14, 14);
                        bool gearHover = addPage == AddPage.Closed && history == null && version.Contains(Event.current.mousePosition);
                        if (gearHover) Rounded(new Rect(gear.x - 3, gear.y - 3, 20, 20), ChipColor, radius: 4);
                        Icon(settingsIcon, gear, gearHover ? Ink : Muted);
                        if (addPage == AddPage.Closed && history == null && Click(version, "Manage Mod"))
                            OpenHistory(row, Logical(RevealedPanel()).position + new Vector2(list.x, list.y + baseline + 28));
                        var (status, color) = ReleaseTone(release?.Status ?? ReleaseStatus.Unknown);
                        if (release == null && sources.ContainsKey(row)) status = "Unknown";
                        if (row.State == ModState.FailedToLoad) { status = "Failed to Load"; color = ErrorColor; }
                        Text(new Rect(version.xMax + 5, baseline, Mathf.Max(100, nameWidth - versionWidth), 28), $"· {status}", 18, color);
                        var track = new Rect(rowRight - 60, rowCenter - 16.5f, 60, 33);
                        DrawOperation(row, release, new Rect(track.x - ActionWidth - 12, rowCenter - 31, ActionWidth, 62));
                        DrawToggle(row, track);
                    }
                    y += height;
                }
            }
            finally { GUI.EndGroup(); }

            Rule(Inset, list.yMax, w - 2 * Inset);
            int updates = AvailableUpdateCount();
            string summary = releaseCheck != null ? $"{rows.Count} installed · checking for updates…" :
                releases.Count == 0 ? $"{rows.Count} installed · updates unknown" :
                updates == 0 && releases.Count < rows.Count ? $"{rows.Count} installed · {releases.Count} checked" :
                $"{rows.Count} installed · {updates} {(updates == 1 ? "update" : "updates")} available";
            Text(new Rect(Inset, h - 119, w - 2 * Inset - 183, 38), summary, 20, Muted);
            var add = new Rect(w - Inset - 174, h - 121, 132, 34);
            Text(add, "+ Add Mod", 19, Green, alignment: TextAnchor.MiddleCenter);
            if (addPage == AddPage.Closed && history == null && Click(add, "Add Mod")) ShowAdd(AddPage.Menu);
            var refresh = new Rect(w - Inset - 22, h - 115, 22, 22);
            Icon(refreshIcon, refresh, Muted);
            if (addPage == AddPage.Closed && history == null && Click(new Rect(w - Inset - 30, h - 121, 30, 34), "Check for updates"))
                StartReleaseCheck();
            int previews = newInstalls.Count + removals.Count;
            foreach (var entry in toggles)
                if (!removals.Contains(entry.Key) && entry.Value.Target != IsEnabled(entry.Key)) previews++;
            foreach (var entry in transfers.Values)
                if (entry.Phase == TransferPhase.Ready) previews++;
            Text(new Rect(Inset, h - 74, w - 2 * Inset - 340, 42), $"{previews} {(previews == 1 ? "change" : "changes")} pending restart", 18, previews == 0 ? Muted : Pending);
            if (ActionPill(new Rect(w - Inset - 320, h - 74, 140, 42), "Update All", HasUpdate())) UpdateAll();
            if (ActionPill(new Rect(w - Inset - 170, h - 74, 170, 42), "Restart Game", previews > 0 && activeTransfer == null && queuedTransfers.Count == 0)) RestartGame();
        }

        private int AvailableUpdateCount()
        {
            int updates = 0;
            foreach (var entry in releases.Values)
                if (entry.Status == ReleaseStatus.Available) updates++;
            return updates;
        }

        private const float ActionWidth = 194;
        private const float RowReserve = ActionWidth + 72;
        private static readonly Color Green = new Color32(104, 184, 139, 255);
        private static readonly Color ErrorColor = new Color32(237, 134, 134, 255);
        private enum ReleaseStatus { Unknown, Current, Available }
        private enum TransferPhase { Downloading, Verifying, Ready, Failed }
        private sealed class VersionItem
        {
            internal readonly string Version;
            internal readonly string Source;
            internal readonly bool Installed;
            internal readonly bool Latest;

            internal VersionItem(string version, string source, bool installed, bool latest)
            {
                Version = version;
                Source = source;
                Installed = installed;
                Latest = latest;
            }
        }

        private sealed class ReleaseInfo
        {
            internal readonly ReleaseStatus Status;
            internal readonly VersionItem[] Versions;

            internal ReleaseInfo(ReleaseStatus status, VersionItem[] versions)
            {
                Status = status;
                Versions = (VersionItem[])versions.Clone();
                Array.Sort(Versions, (left, right) =>
                {
                    bool leftParsed = Version.TryParse(left.Version.TrimStart('v', 'V'), out var leftVersion);
                    bool rightParsed = Version.TryParse(right.Version.TrimStart('v', 'V'), out var rightVersion);
                    if (leftParsed && rightParsed) return rightVersion.CompareTo(leftVersion);
                    if (leftParsed != rightParsed) return leftParsed ? -1 : 1;
                    return StringComparer.OrdinalIgnoreCase.Compare(right.Version, left.Version);
                });
            }
        }

        private sealed class TransferView
        {
            internal readonly TransferPhase Phase;
            internal readonly long Received;
            internal readonly long? Total;
            internal readonly string Error;

            internal TransferView(TransferPhase phase, long received, long? total, string error)
            {
                Phase = phase;
                Received = received;
                Total = total;
                Error = error;
            }
        }

        private readonly Dictionary<ModRow, ReleaseInfo> releases = new();
        private readonly Dictionary<ModRow, TransferView> transfers = new();
        private ModRow history;
        private Vector2 historyAnchor;
        private Vector2 historyScroll;

        private static (string, Color) ReleaseTone(ReleaseStatus status) => status switch
        {
            ReleaseStatus.Current => ("Up to date", Green),
            ReleaseStatus.Available => ("Update available", Pending),
            _ => ("Local Mod", Muted)
        };

        private void DrawOperation(ModRow row, ReleaseInfo release, Rect area)
        {
            if (removals.Contains(row))
            {
                Text(new Rect(area.x, area.y + 2, area.width, 27), "Uninstall pending", 18, Pending, alignment: TextAnchor.MiddleRight);
                var cancel = new Rect(area.xMax - 73, area.y + 34, 73, 25);
                Text(cancel, "Cancel", 16, Muted, alignment: TextAnchor.MiddleRight);
                if (addPage == AddPage.Closed && history == null && Click(cancel, "Cancel uninstall")) removals.Remove(row);
                return;
            }
            if (transfers.TryGetValue(row, out var transfer))
            {
                switch (transfer.Phase)
                {
                    case TransferPhase.Downloading:
                        bool known = transfer.Total > 0;
                        float ratio = known ? Mathf.Clamp01((float)transfer.Received / transfer.Total.Value) : 0;
                        string label = known ? $"Downloading {ratio:P0}" : "Downloading…";
                        Text(new Rect(area.x, area.y, area.width, 23), label, 18, Ink);
                        Rounded(new Rect(area.x, area.y + 27, area.width, 4), ChipColor, radius: 1);
                        float cursor = known ? 0 : Mathf.PingPong(Time.unscaledTime * 55, area.width * .72f);
                        Rounded(new Rect(area.x + cursor, area.y + 27, known ? area.width * ratio : area.width * .28f, 4), Green, radius: 1);
                        Text(new Rect(area.x, area.y + 35, area.width, 24),
                            $"{Size(transfer.Received)} / {(known ? Size(transfer.Total.Value) : "Unknown")}", 16, Muted);
                        break;
                    case TransferPhase.Verifying:
                        Text(area, "Verifying…", 18, Muted, alignment: TextAnchor.MiddleRight);
                        break;
                    case TransferPhase.Ready:
                        Text(new Rect(area.x, area.y + 2, area.width, 27), "Pending Restart", 18, Pending, alignment: TextAnchor.MiddleRight);
                        var cancel = new Rect(area.xMax - 73, area.y + 34, 73, 25);
                        Text(cancel, "Cancel", 16, Muted, alignment: TextAnchor.MiddleRight);
                        if (addPage == AddPage.Closed && history == null && Click(cancel, "Cancel update or restore")) CancelTransfer(row);
                        break;
                    case TransferPhase.Failed:
                        DrawMessage(new Rect(area.x, area.y, area.width, 33), transfer.Error ?? "Transfer failed", ErrorColor);
                        GUI.Label(area, new GUIContent("", transfer.Error ?? "Transfer failed"));
                        var retry = new Rect(area.xMax - 73, area.y + 32, 73, 25);
                        Text(retry, "Retry", 16, Muted, alignment: TextAnchor.MiddleRight);
                        if (addPage == AddPage.Closed && history == null && Click(retry, "Retry transfer")) RetryTransfer(row);
                        break;
                }
                return;
            }

            if (rowMessages.TryGetValue(row, out var message))
                DrawMessage(area, message, ErrorColor);
            else if (IsPendingPreview(row))
                Text(area, "Pending Restart", 18, Pending, alignment: TextAnchor.MiddleRight);
            else if (release?.Status == ReleaseStatus.Available && CanDownload(row, Latest(row)))
            {
                var style = updateStyle ??= new GUIStyle(LabelStyle(18, false, TextAnchor.MiddleLeft));
                if (mediumFont) style.font = mediumFont;
                style.normal.textColor = Green;
                var updateLabel = new GUIContent(unconfirmedRow == row && unconfirmedVersion == Latest(row) ? "Confirm update" : "Update");
                float labelWidth = style.CalcSize(updateLabel).x;
                var button = new Rect(area.xMax - labelWidth - 24, area.y, labelWidth + 24, area.height);
                Icon(downloadIcon, new Rect(button.x, button.center.y - 8, 16, 16), Green);
                GUI.Label(new Rect(button.x + 24, button.y, labelWidth + 1, button.height), updateLabel, style);
                if (CanManage(row) && addPage == AddPage.Closed && history == null && Click(button, unconfirmedRow == row ? "Compatibility is unconfirmed. Click again to download." : "Download verified DLL.")) BeginTransfer(row, Latest(row), false);
            }
        }

        private static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" :
            bytes < 1048576 ? $"{bytes / 1024d:0.#} KB" : $"{bytes / 1048576d:0.#} MB";

        private void OpenHistory(ModRow row, Vector2 anchor)
        {
            history = row;
            connectionRow = null;
            confirmRemoval = null;
            LoadHistory(row);
            historyAnchor = anchor;
            historyScroll = Vector2.zero;
        }

        private Rect HistoryRect()
        {
            float screenWidth = Screen.width / Scale;
            float screenHeight = Screen.height / Scale;
            float width = Mathf.Min(620, screenWidth - 36);
            float height = Mathf.Min(screenHeight - 36, 452);
            return new Rect(Mathf.Clamp(historyAnchor.x, 9, screenWidth - width - 9),
                Mathf.Clamp(historyAnchor.y, 9, screenHeight - height - 9), width, height);
        }

        private bool DismissOutsideClick(Vector2 pointer)
        {
            if (!open || addPage != AddPage.Closed || Logical(LauncherRect).Contains(pointer) || Logical(RevealedPanel()).Contains(pointer) ||
                (history != null && HistoryRect().Contains(pointer))) return false;
            SetOpen(false);
            return true;
        }

        private void HandleHistoryDismissal()
        {
            if (Event.current.type != EventType.MouseDown || HistoryRect().Contains(Event.current.mousePosition)) return;
            history = null;
            Event.current.Use();
        }

        private void DrawHistory(ModRow row)
        {
            var popup = HistoryRect();
            Rounded(popup, Surface, Border, 22);
            Text(new Rect(popup.x + 26, popup.y + 8, popup.width - 90, 58), "Manage Mod", 28, Ink, true);
            var close = new Rect(popup.xMax - 64, popup.y + 8, 48, 50);
            Text(close, "×", 34, Muted, alignment: TextAnchor.MiddleCenter);
            if (Click(close, "Close Manage Mod")) history = null;
            var versions = CanManage(row) && historyVersions != null ? historyVersions : releases.TryGetValue(row, out var info) && info.Versions.Length > 0
                ? info.Versions : new[] { new VersionItem(row.Version, "", true, false) };
            float connectHeight = DllPackage.Supports(row) ? DrawConnection(row, popup) : 0;
            var viewport = new Rect(popup.x + 20, popup.y + 68 + connectHeight, popup.width - 40, Mathf.Max(1, popup.height - 80 - connectHeight - (CanManage(row) && !IsManager(row) ? (confirmRemoval == row ? 93 : 54) : 0)));
            historyScroll = GUI.BeginScrollView(viewport, historyScroll,
                new Rect(0, 0, viewport.width - 16, versions.Length * 104), false, false);
            try
            {
                for (int i = 0; i < versions.Length; i++)
                {
                    var item = versions[i];
                    float y = i * 104;
                    string marker = item.Installed ? "Currently installed" : item.Latest ? "Latest release" : "";
                    string source = string.IsNullOrEmpty(marker) ? item.Source :
                        string.IsNullOrEmpty(item.Source) ? marker : $"{marker} · {item.Source}";
                    Text(new Rect(6, y, viewport.width - 170, 44), $"v{item.Version}", 26, Ink, true);
                    Text(new Rect(6, y + 44, viewport.width - 44, 36), source, 22, Muted);
                    if (!item.Installed)
                    {
                        var restore = new Rect(viewport.width - 166, y + 4, 130, 40);
                        if (CanManage(row) && activeTransfer == null && historyVersions != null && (item.Source == "Local backup" || CanDownload(row, item.Version)))
                        {
                            Text(restore, unconfirmedRow == row && unconfirmedVersion == item.Version ? "Confirm" : "Restore", 26, Green, alignment: TextAnchor.MiddleCenter);
                            if (Click(restore, unconfirmedRow == row ? "Compatibility is unconfirmed. Click again to restore." : "Restore this version after exit"))
                            {
                                BeginTransfer(row, item.Version, true);
                                if (Busy(row)) history = null;
                            }
                        }
                        else DisabledControl(restore, "Restore", 26);
                    }
                    Rule(0, y + 98, viewport.width - 19);
                }
            }
            finally { GUI.EndScrollView(); }
            DrawRemove(row, popup);
        }

        private float ContentHeight(float nameWidth)
        {
            float height = 0;
            foreach (var row in rows) height += RowHeight(row, nameWidth);
            return height;
        }

        private float RowHeight(ModRow row, float width) =>
            Mathf.Max(RowPitch, TitleStyle().CalcHeight(new GUIContent(row.Name), width) + 97);

        private bool IsPendingPreview(ModRow row) =>
            toggles.TryGetValue(row, out var motion) && motion.Target != IsEnabled(row);


        private GUIStyle TitleStyle()
        {
            if (titleStyle != null) return titleStyle;
            var style = new GUIStyle(GUI.skin.label)
            {
                font = semiboldFont, fontSize = 24, fontStyle = semiboldFont ? FontStyle.Normal : FontStyle.Bold, wordWrap = true,
                alignment = TextAnchor.UpperLeft, padding = new RectOffset(0, 0, 0, 0)
            };
            style.normal.textColor = Ink;
            titleStyle = style;
            return style;
        }

        private void Title(Rect rect, string text) => GUI.Label(rect, text, TitleStyle());

        private bool ActionPill(Rect rect, string label, bool outlined)
        {
            Rounded(rect, Surface, outlined ? new Color32(69, 69, 69, 255) : ChipColor, 15.75f);
            Text(rect, label, 20, outlined ? Ink : Muted, true, TextAnchor.MiddleCenter);
            return outlined && addPage == AddPage.Closed && history == null && Click(rect, label);
        }

        private readonly record struct ToggleMotion(float From, bool Target, float Started)
        {
            internal float Position(float now)
            {
                float t = Mathf.Clamp01((now - Started) / .18f);
                return Mathf.Lerp(From, Target ? 1 : 0, t * t * (3 - 2 * t));
            }
        }

        private static bool IsManager(ModRow row) =>
            string.Equals(row.File, "TldModManager.dll", StringComparison.OrdinalIgnoreCase);

        private static bool IsEnabled(ModRow row) =>
            row.State is ModState.Enabled or ModState.UpdateAvailable or ModState.FailedToLoad;

        private void DrawToggle(ModRow row, Rect track)
        {
            bool locked = IsManager(row);
            bool actual = IsEnabled(row);
            float now = Time.unscaledTime;
            bool hasMotion = toggles.TryGetValue(row, out var motion);
            float position = hasMotion ? motion.Position(now) : actual ? 1 : 0;
            bool target = hasMotion ? motion.Target : actual;
            bool preview = target != actual;
            Color off = new Color32(185, 68, 68, 255);
            Color on = new Color32(36, 150, 91, 255);
            Rounded(track, Color.Lerp(off, on, position) * (locked ? new Color(.60f, .60f, .60f, 1) : Color.white), radius: 16.5f);
            Rounded(new Rect(track.x + 4 + 26 * position, track.y + 3.5f, 26, 26), locked ? new Color32(151, 151, 151, 255) : Color.white, radius: 13);
            if (locked)
            {
                Icon(lockIcon, new Rect(track.x + 9, track.center.y - 8, 16, 16), Ink);
                GUI.Label(track, new GUIContent("", "TLD Mod Manager stays enabled"));
                return;
            }

            string help = preview ? "Cancel the queued switch change" : "Apply when the game closes";
            if (!CanManage(row)) { GUI.Label(track, new GUIContent("", "Package management is unavailable for this mod")); return; }
            if (addPage == AddPage.Closed && history == null && Click(track, help)) PreviewToggle(row);
        }

        private void PreviewToggle(ModRow row)
        {
            if (IsManager(row) || !CanManage(row) || removals.Contains(row)) return;
            if (!IsPendingPreview(row) && IsEnabled(row) && !CanQueueDisable(row))
            { rowMessages[row] = "Required by an enabled mod"; return; }
            rowMessages.Remove(row);
            float now = Time.unscaledTime;
            bool actual = IsEnabled(row);
            if (toggles.TryGetValue(row, out var motion))
                toggles[row] = new ToggleMotion(motion.Position(now), !motion.Target, now);
            else
                toggles[row] = new ToggleMotion(actual ? 1 : 0, !actual, now);
        }

        private void DisabledControl(Rect rect, string text, int size = 13)
        {
            Rounded(rect, ChipColor, new Color32(81, 81, 81, 255), 12);
            Text(rect, text, size, Muted, alignment: TextAnchor.MiddleCenter);
            GUI.Label(rect, new GUIContent("", "Unavailable in this preview"));
        }

        private static bool Click(Rect rect, string tooltip) => GUI.Button(rect, new GUIContent("", tooltip), GUIStyle.none);

        private GUIStyle LabelStyle(int size, bool bold, TextAnchor alignment)
        {
            if (labels.TryGetValue((size, bold, alignment), out var style)) return style;
            var font = bold ? semiboldFont : regularFont;
            style = new GUIStyle(GUI.skin.label)
            {
                font = font,
                fontSize = size, fontStyle = bold && !font ? FontStyle.Bold : FontStyle.Normal,
                alignment = alignment, clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0)
            };
            labels.Add((size, bold, alignment), style);
            return style;
        }

        private void Text(Rect rect, string value, int size, Color color, bool bold = false, TextAnchor alignment = TextAnchor.MiddleLeft)
        {
            var style = LabelStyle(size, bold, alignment);
            style.normal.textColor = color;
            GUI.Label(rect, value, style);
        }

        private static Font FindFont(string name)
        {
            foreach (string font in Font.GetOSInstalledFontNames())
                if (string.Equals(font, name, StringComparison.OrdinalIgnoreCase))
                    return Font.CreateDynamicFontFromOSFont(name, 24);
            return null;
        }

        private void Rule(float x, float y, float width) =>
            GUI.DrawTexture(new Rect(x, y, width, 1.5f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, Border, 0, 0);

        private static void Rounded(Rect rect, Color color, Color? border = null, float radius = 8)
        {
            var texture = Texture2D.whiteTexture;
            if (border.HasValue)
            {
                GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, true, 0, border.Value, 0, radius);
                rect = new Rect(rect.x + 1, rect.y + 1, rect.width - 2, rect.height - 2);
            }
            GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, true, 0, color, 0, radius);
        }

        private static void Icon(Texture2D icon, Rect area, Color color) =>
            GUI.DrawTexture(area, icon, ScaleMode.ScaleToFit, true, 0, color, 0, 0);

        private void EnsureTextures()
        {
            if (stackIcon) return;
            regularFont = FindFont("Segoe UI");
            mediumFont = FindFont("Segoe UI Variable Text");
            semiboldFont = FindFont("Segoe UI Semibold");
            stackIcon = LoadIcon("menu");
            downloadIcon = LoadIcon("download");
            refreshIcon = LoadIcon("refresh-cw");
            lockIcon = LoadIcon("lock");
            settingsIcon = LoadIcon("settings");
            scrollTrack = new GUIStyle(GUIStyle.none) { fixedWidth = 6 };
            scrollThumb = new GUIStyle(GUIStyle.none) { fixedWidth = 6, fixedHeight = 15 };
            scrollTrack.normal.background = Solid(Surface);
            scrollThumb.normal.background = Solid(new Color32(96, 96, 96, 255));
        }

        private static Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }

        private static Texture2D LoadIcon(string name)
        {
            using var stream = typeof(ManagerMod).Assembly.GetManifestResourceStream($"Lucide.{name}.png");
            using var image = new System.IO.MemoryStream();
            stream.CopyTo(image);
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
            ImageConversion.LoadImage(texture, image.ToArray());
            texture.filterMode = FilterMode.Trilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            return texture;
        }
    }
}