using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

[assembly: MelonPriority(-100)]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("1.1.0")]
[assembly: MelonInfo(typeof(TldModManager.ManagerMod), "TLD Mod Manager", "1.1.0", "gizlikodlar")]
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
        private Task<ReleaseChecks.Report> releaseCheck;
        private bool checkStarted;
        private bool hasVerifiedUpdateSnapshot;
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
        private Font semiboldFont;
        private readonly Dictionary<(int, bool, TextAnchor), GUIStyle> labels = new();
        private readonly List<UICamera> suspendedCameras = new();

        private const float ReferenceWidth = 1165;
        private const float RowPitch = 171;
        private const float Inset = 24;
        private static float Scale => Screen.width * PanelWidthRatio / ReferenceWidth;
        private const float LauncherScale = 1.20f;
        private Rect LauncherRect
        {
            get
            {
                var (updates, pending, failures) = LauncherNotifications();
                int badges = (updates > 0 ? 1 : 0) + (pending > 0 ? 1 : 0) + (failures > 0 ? 1 : 0);
                float width = (badges == 0 ? 172 : 139 + 44 * badges + 15) * LauncherScale * Scale;
                return new Rect(Screen.width - 96 * Scale - width,
                    Screen.height - (72 + 76 * LauncherScale) * Scale, width, 76 * LauncherScale * Scale);
            }
        }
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

        private bool reportedMenuFailure;
        private bool overlayFailed;
        private bool MainMenuAvailable()
        {
            try
            {
                var menu = InterfaceManager.GetPanel<Panel_MainMenu>();
                var loading = InterfaceManager.GetPanel<Panel_Loading>();
                var options = InterfaceManager.GetPanel<Panel_OptionsMenu>();
                return menu && loading && options && GameManager.IsMainMenuActive() && InterfaceManager.IsMainMenuEnabled() &&
                    !loading.IsEnabled() && !MoviePlayer.IsPlaying() && !menu.IsSubMenuEnabled() && !options.IsEnabled() &&
                    Panel_MainMenu.m_HasMainMenuFadedIn && menu.HasFadedIn();
            }
            catch (Exception error)
            {
                if (!reportedMenuFailure)
                {
                    reportedMenuFailure = true;
                    LoggerInstance.Warning("The main-menu overlay is unavailable: " + error.Message);
                }
                return false;
            }
        }

        public override void OnUpdate()
        {
            visible = !overlayFailed && MainMenuAvailable();
            if (!visible) { disconnectReview = null; ClearUpdateReview(); activationProposal = null; open = false; progress = 0; history = null; if (addPage != AddPage.Closed) ShowAdd(AddPage.Closed); }
            UpdateAutomaticRefresh();
            CompleteReleaseCheck();
            CompleteOperations();

            if (open && Input.GetKeyDown(KeyCode.Escape))
            {
                if (installErrorMessage != null) ClearInstallError();
                else if (failedDetails != null) failedDetails = null;
                else if (disconnectReview != null) disconnectReview = null;
                else if ((updateReview.Count > 0 || transferReview != null)) ClearUpdateReview();
                else if (activationProposal != null) activationProposal = null;
                else if (addPage != AddPage.Closed) ShowAdd(AddPage.Closed);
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

        private void StartReleaseCheck(string reason = "manual")
        {
            if (releaseCheck != null) return;
            RefreshInventory();
            nextRemoteRefresh = Time.realtimeSinceStartup + 60f;
            sourceRefreshRequested = false;
            checkStarted = true;
            ReleaseChecks.GameVersion = Application.version;
            ReleaseChecks.LoaderVersion = typeof(MelonMod).Assembly.GetName().Version.ToString();
            var snapshot = rows.FindAll(row => row.State != ModState.PendingRestart);
            var token = shutdown.Token;
            releaseCheck = Task.Run(() => ReleaseChecks.ReadAsync(snapshot, token).GetAwaiter().GetResult());
            LoggerInstance.Msg($"Started GitHub release metadata check ({reason}).");
        }

        private void CompleteReleaseCheck()
        {
            if (releaseCheck == null || !releaseCheck.IsCompleted) return;
            if (releaseCheck.IsCompletedSuccessfully)
            {
                var stats = releaseCheck.Result.Metadata;
                LoggerInstance.Msg($"GitHub release metadata: {stats.Requests} HTTP requests, {stats.CacheHits} cache hits, {stats.CooldownSkips} cooldown skips.");
                if (releaseCheck.Result.Catalog.Exists(entry => entry.CatalogError == null))
                {
                    compatibilityEntries = releaseCheck.Result.Catalog;
                    if (catalog != null) SetBrowseCatalog(compatibilityEntries);
                }
                foreach (var result in releaseCheck.Result.Releases)
                {
                    if (!rows.Contains(result.Row)) continue;
                    if (result.Error == null && result.Assets.Count > 0) hasVerifiedUpdateSnapshot = true;
                    RecordSource(result);
                }
            }
            else if (releaseCheck.IsFaulted)
                LoggerInstance.Warning(releaseCheck.Exception.GetBaseException().Message);
            LoggerInstance.Msg($"Release metadata check complete: {releases.Count}/{rows.Count} checked, {AvailableUpdateCount()} updates.");
            releaseCheck = null;
            if (history != null) LoadHistory(history);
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
            if (!value) { disconnectReview = null; ClearUpdateReview(); activationProposal = null; history = null; if (addPage != AddPage.Closed) ShowAdd(AddPage.Closed); return; }
            history = null;
            scroll = Vector2.zero;
            LoggerInstance.Msg($"Opened overlay with {rows.Count - newInstalls.Count} installed entries.");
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
            if (addMenuIcons != null)
                foreach (var icon in addMenuIcons) UnityEngine.Object.Destroy(icon);
            if (addMenuChevron) UnityEngine.Object.Destroy(addMenuChevron);
            if (addMenuClose) UnityEngine.Object.Destroy(addMenuClose);
            foreach (var icon in new[] { warningIcon, shieldIcon, errorIcon, navigationBackIcon })
                if (icon) UnityEngine.Object.Destroy(icon);
            if (scrollTrack != null) UnityEngine.Object.Destroy(scrollTrack.normal.background);
            if (scrollThumb != null) UnityEngine.Object.Destroy(scrollThumb.normal.background);
        }

        private string hoverExplanation;
        private ModRow failedDetails;
        private Vector2 failedScroll;

        public override void OnGUI()
        {
            if (!visible || Scale <= 0) return;
            try
            {
                DrawOverlay();
            }
            catch (Exception error) when (error.GetType().FullName != "UnityEngine.ExitGUIException" &&
                !(error.Message?.StartsWith("UnityEngine.ExitGUIException", StringComparison.Ordinal) ?? false))
            {
                overlayFailed = true;
                visible = false;
                LoggerInstance.Error("Mod Manager overlay disabled for this session: " + error);
            }
        }

        private void DrawOverlay()
        {
            EnsureTextures();
            var matrix = GUI.matrix;
            int depth = GUI.depth;
            var color = GUI.color;
            try
            {
                hoverExplanation = null;
                GUI.depth = -500;
                GUI.matrix = Matrix4x4.Scale(new Vector3(Scale, Scale, 1));
                var launcher = Logical(LauncherRect);
                if (!ModalOpen && Event.current.type == EventType.MouseDown && DismissOutsideClick(Event.current.mousePosition))
                    Event.current.Use();
                bool hover = !ModalOpen && launcher.Contains(Event.current.mousePosition);
                float z = LauncherScale;
                Rounded(launcher, open || hover ? ChipColor : Surface, radius: 19 * z);
                Icon(stackIcon, new Rect(launcher.x + 21 * z, launcher.y + 27 * z, 22 * z, 22 * z), Muted);
                Text(new Rect(launcher.x + 62 * z, launcher.y, 72 * z, 76 * z), "Mods", 29, Ink, true);
                var (updates, pending, failures) = LauncherNotifications();
                float badgeX = launcher.x + 137 * z;
                if (releaseCheck != null)
                    DrawSpinner(new Rect(badgeX, launcher.center.y - 10 * z, 20 * z, 20 * z));
                else
                {
                    if (updates > 0)
                    {
                        DrawLauncherBadge(badgeX, launcher.center.y, z, downloadIcon, updates, UpdateBlue, "Updates available");
                        badgeX += 44 * z;
                    }
                    if (pending > 0)
                    {
                        DrawLauncherBadge(badgeX, launcher.center.y, z, refreshIcon, pending, Pending, "Changes pending restart");
                        badgeX += 44 * z;
                    }
                    if (failures > 0)
                    {
                        DrawLauncherBadge(badgeX, launcher.center.y, z, errorIcon, failures, ErrorColor, "Failed operations");
                        badgeX += 44 * z;
                    }
                    if (updates == 0 && pending == 0 && failures == 0)
                    {
                        var emptyBadge = new Rect(launcher.x + 131 * z, launcher.y + 23 * z, 26 * z, 30 * z);
                        Text(emptyBadge, hasVerifiedUpdateSnapshot ? "0" : "\u2013", 26,
                            hasVerifiedUpdateSnapshot ? Green : Muted, alignment: TextAnchor.MiddleRight);
                    }
                }
                if (!ModalOpen && Click(launcher, "Open installed mods")) SetOpen(!open);

                if (progress > 0)
                {
                    float rowWidth = ReferenceWidth * WidthFactor - 2 * Inset;
                    float contentHeight = ContentHeight(rowWidth - RowReserve);
                    panelHeight = PanelChrome + Mathf.Max(40, contentHeight);
                    var panel = Logical(PanelRect);
                    var reveal = Logical(RevealedPanel());
                    DrawLayers(panel, reveal, contentHeight);
                }
                if (!string.IsNullOrEmpty(hoverExplanation) && Event.current.type == EventType.Repaint)
                {
                    var pointer = Event.current.mousePosition;
                    float width = Mathf.Min(390, Screen.width / Scale - 24);
                    var style = new GUIStyle(LabelStyle(16, false, TextAnchor.MiddleLeft)) { wordWrap = true };
                    float height = Mathf.Max(35, style.CalcHeight(new GUIContent(hoverExplanation), width - 24) + 16);
                    var tooltip = new Rect(Mathf.Clamp(pointer.x + 12, 8, Screen.width / Scale - width - 8),
                        Mathf.Clamp(pointer.y - height - 9, 8, Screen.height / Scale - height - 8), width, height);
                    Rounded(tooltip, Surface, Border, 7);
                    style.normal.textColor = Ink;
                    GUI.Label(new Rect(tooltip.x + 12, tooltip.y + 5, tooltip.width - 24, height - 10), hoverExplanation, style);
                }
            }
            finally { GUI.matrix = matrix; GUI.depth = depth; GUI.color = color; }
        }

        private void DrawLayers(Rect panel, Rect reveal, float contentHeight)
        {
            var fullScreen = new Rect(0, 0, Screen.width / Scale, Screen.height / Scale);
            var layers = new System.Collections.Generic.List<(Rect Bounds, System.Action Draw)>();
            dialogParent = default;
            if (history != null)
            {
                var row = history;
                layers.Add((HistoryRect(), () => DrawHistory(row)));
                dialogParent = HistoryRect();
            }

            var page = addPage;
            var origin = page == AddPage.Review ? reviewReturn : page;
            if (origin is AddPage.Catalog or AddPage.GitHub or AddPage.Removed)
            {
                Rect menuBounds = AddMenuRect();
                layers.Add((menuBounds, () =>
                {
                    addPage = AddPage.Menu;
                    try { DrawAdd(); }
                    finally { addPage = page; }
                }));
                dialogParent = menuBounds;
            }
            if (IsReviewPage)
            {
                if (page == AddPage.Review && reviewReturn != AddPage.Closed)
                {
                    var previous = reviewReturn;
                    addPage = previous;
                    Rect previousBounds = AddRect();
                    addPage = page;
                    layers.Add((previousBounds, () =>
                    {
                        addPage = previous;
                        Vector2 savedScroll = addScroll;
                        try { DrawAdd(); }
                        finally { addPage = page; addScroll = savedScroll; }
                    }));
                    dialogParent = previousBounds;
                }
                layers.Add((default, DrawAdd));
            }
            else if (page != AddPage.Closed)
            {
                Rect bounds = AddRect();
                layers.Add((bounds, DrawAdd));
            }
            if (activationProposal != null || updateReview.Count > 0 || transferReview != null)
                layers.Add((default, DrawActivationConfirmation));
            if (disconnectReview != null) layers.Add((default, DrawDisconnectReview));
            if (repositoryReview.HasValue) layers.Add((default, DrawRepositoryReview));
            if (failedDetails != null) layers.Add((default, DrawFailedDetails));
            if (installErrorMessage != null)
                layers.Add((default, () => DrawErrorDialog("Installation blocked", installErrorName, installErrorMessage,
                    ref errorDialogScroll, ClearInstallError)));

            DrawLayer(layers.Count > 0, () =>
            {
                GUI.BeginGroup(reveal);
                try { DrawPanel(new Rect(0, 0, panel.width, panel.height), contentHeight); }
                finally { GUI.EndGroup(); }
            });
            dialogParent = default;
            try
            {
                for (int i = 0; i < layers.Count; i++)
                {
                    hoverExplanation = null;
                    Rect shade = i == 0 ? fullScreen : layers[i - 1].Bounds;
                    if (shade.width > 0) Rounded(shade, new Color(0, 0, 0, .60f), radius: i == 0 ? 0 : 17);
                    var layer = layers[i];
                    DrawLayer(i < layers.Count - 1, layer.Draw);
                    if (layer.Bounds.width > 0) dialogParent = layer.Bounds;
                }
            }
            finally { dialogParent = default; }

            var evt = Event.current;
            if (layers.Count > 0 && (evt.isMouse || evt.isKey || evt.type == EventType.ScrollWheel)) evt.Use();
        }

        private static void DrawLayer(bool blocked, System.Action draw)
        {
            if (!blocked) { draw(); return; }
            var evt = Event.current;
            EventType type = evt.type;
            Vector2 mouse = evt.mousePosition;
            if (evt.isMouse || evt.isKey || type == EventType.ScrollWheel) evt.type = EventType.Ignore;
            evt.mousePosition = new Vector2(-10000, -10000);
            try { draw(); }
            finally { evt.type = type; evt.mousePosition = mouse; }
        }

        private void DrawFailedDetails()
        {
            if (!transfers.TryGetValue(failedDetails, out var failure)) { failedDetails = null; return; }
            DrawErrorDialog("Transfer failed", failedDetails.Name, failure.Error ?? "Transfer failed.",
                ref failedScroll, () => failedDetails = null);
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
                if (MainControlsEnabled && Event.current.type == EventType.ScrollWheel && list.Contains(Event.current.mousePosition))
                {
                    scroll.y = Mathf.Clamp(scroll.y + Event.current.delta.y * 48, 0, max);
                    Event.current.Use();
                }
                if (MainControlsEnabled) scroll.y = GUI.VerticalSlider(new Rect(w - 16, list.y + 3, 6, list.height - 6),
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
                        const float gearSize = 14 * 1.3f;
                        var gear = new Rect(version.xMax - 7 - gearSize / 2, baseline + 14 - gearSize / 2, gearSize, gearSize);
                        var manageTarget = new Rect(version.x, version.y - 2, version.width + 5, version.height + 4);
                        bool gearHover = MainControlsEnabled && manageTarget.Contains(Event.current.mousePosition);
                        if (gearHover) Rounded(new Rect(gear.x - 3, gear.y - 3, gear.width + 6, gear.height + 6), ChipColor, radius: 4);
                        Icon(settingsIcon, gear, gearHover ? Ink : Muted);
                        if (row.State != ModState.PendingRestart && MainControlsEnabled && Click(manageTarget, "Manage Mod"))
                            OpenHistory(row, Logical(RevealedPanel()).position + new Vector2(list.x, list.y + baseline + 28));
                        var (status, color) = ReleaseTone(release?.Status ?? ReleaseStatus.Unknown);
                        if (release == null && (sources.ContainsKey(row) || sourceErrors.ContainsKey(row))) status = "Unknown";
                        if (row.State == ModState.PendingRestart) status = "Awaiting installation";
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
            int installedCount = rows.Count - newInstalls.Count;
            string summary = releaseCheck != null ? $"{installedCount} installed · checking for updates…" :
                releases.Count == 0 ? $"{installedCount} installed · updates unknown" :
                updates == 0 && releases.Count < rows.Count ? $"{installedCount} installed · {releases.Count} checked" :
                $"{installedCount} installed · {updates} {(updates == 1 ? "update" : "updates")} available";
            Text(new Rect(Inset, h - 119, w - 2 * Inset - 214, 38), summary, 20, Muted);
            var add = AddButtonRect(panel);
            if (Control(add, "+ Add Mod", Green, MainControlsEnabled, size: 22, hoverColor: Green)) ShowAdd(AddPage.Menu);
            var refresh = new Rect(w - Inset - 22, h - 115, 22, 22);
            Icon(refreshIcon, refresh, Muted);
            if (MainControlsEnabled && Click(new Rect(w - Inset - 30, h - 121, 30, 34), "Check for updates"))
                StartReleaseCheck();
            var dependencyEnables = new HashSet<ModRow>();
            foreach (var plan in queuedPlans.Values) dependencyEnables.UnionWith(plan.Enable);
            int previews = newInstalls.Count + removals.Count + dependencyEnables.Count;
            foreach (var group in removalDependents.Values) previews += group.Count;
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

        private void DrawLauncherBadge(float x, float center, float scale, Texture2D icon, int count, Color color, string hint)
        {
            var area = new Rect(x, center - 14 * scale, 42 * scale, 28 * scale);
            Icon(icon, new Rect(x, center - 8 * scale, 16 * scale, 16 * scale), color);
            Text(new Rect(x + 19 * scale, area.y, 23 * scale, area.height), count.ToString(), 22, color);
            if (!ModalOpen && area.Contains(Event.current.mousePosition)) hoverExplanation = hint;
        }

        private (int Updates, int Pending, int Failures) LauncherNotifications()
        {
            int updates = 0;
            int changes = 0;
            foreach (var row in rows)
            {
                bool pending = row.State == ModState.PendingRestart || staged.ContainsKey(row) ||
                    removals.Contains(row) || IsPendingPreview(row) ||
                    QueuedDependencyEnable(row) || QueuedRemovalDisable(row);
                if (pending) changes++;
                else if (releases.TryGetValue(row, out var release) && release.Status == ReleaseStatus.Available)
                    updates++;
            }
            int failures = countInstallFailure && installErrorMessage != null ? 1 : 0;
            foreach (var transfer in transfers.Values)
                if (transfer.CountFailure) failures++;
            return (updates, changes, failures);
        }

        private const float ActionWidth = 354;
        private const float RowReserve = ActionWidth + 72;
        private static readonly Color Green = new Color32(104, 184, 139, 255);
        private static readonly Color UpdateBlue = new Color32(108, 176, 235, 255);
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
                    var leftVersion = ModVersion.Parse(left.Version);
                    bool leftParsed = leftVersion != null;
                    var rightVersion = ModVersion.Parse(right.Version);
                    bool rightParsed = rightVersion != null;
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
            internal readonly bool CountFailure;

            internal TransferView(TransferPhase phase, long received, long? total, string error, bool countFailure = false)
            {
                Phase = phase;
                Received = received;
                Total = total;
                Error = error;
                CountFailure = countFailure;
            }
        }

        private readonly Dictionary<ModRow, ReleaseInfo> releases = new();
        private readonly Dictionary<ModRow, TransferView> transfers = new();
        private ModRow history;
        private Vector2 historyAnchor;
        private Vector2 historyScroll;
        private Vector2 versionScroll;
        private ModRow measuredHistory;
        private float measuredDetailsHeight;

        private static (string, Color) ReleaseTone(ReleaseStatus status) => status switch
        {
            ReleaseStatus.Current => ("Up to date", Green),
            ReleaseStatus.Available => ("Update Available", new Color32(111, 174, 234, 255)),
            _ => ("Local Mod", Muted)
        };

        private void DrawOperation(ModRow row, ReleaseInfo release, Rect area)
        {
            if (row.State == ModState.PendingRestart)
            {
                var item = newInstalls.Find(candidate => SameName(candidate.File, row.File));
                if (item.Path == null) return;
                PendingText(new Rect(area.x, area.y, area.width, 40), item.Origin == "Local backup" ? "Restore" : "Install");
                var cancel = new Rect(area.xMax - 92, area.y + 33, 92, 30);
                if (CancelButton(cancel, MainControlsEnabled)) CancelInstall(item);
                return;
            }
            if (removals.Contains(row))
            {
                PendingText(new Rect(area.x, area.y, area.width, 40), "Uninstall");
                var cancel = new Rect(area.xMax - 92, area.y + 33, 92, 30);
                if (CancelButton(cancel, MainControlsEnabled)) CancelRemoval(row);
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
                        PendingText(new Rect(area.x, area.y, area.width, 40), transferKinds[row]);
                        var cancel = new Rect(area.xMax - 92, area.y + 33, 92, 30);
                        if (CancelButton(cancel, MainControlsEnabled)) CancelTransfer(row);
                        break;
                    case TransferPhase.Failed:
                        if (Control(new Rect(area.xMax - 200, area.y, 200, 29), "View error", ErrorColor, MainControlsEnabled))
                            failedDetails = row;
                        if (Control(new Rect(area.xMax - 167, area.y + 31, 85, 29), "Dismiss", RemoveColor, MainControlsEnabled))
                        {
                            transfers.Remove(row);
                            attempts.Remove(row);
                            reinstallMessages.Remove(row);
                            fileMessages.Remove(row);
                        }
                        GUI.Label(area, new GUIContent("", transfer.Error ?? "Transfer failed"));
                        var retry = new Rect(area.xMax - 74, area.y + 31, 74, 29);
                        if (attempts.ContainsKey(row) && Control(retry, "Retry", Muted, MainControlsEnabled))
                            RetryTransfer(row);
                        break;
                }
                return;
            }

            if (rowMessages.TryGetValue(row, out var message))
                DrawMessage(area, message, ErrorColor);
            else if (IsPendingPreview(row) || QueuedDependencyEnable(row) || QueuedRemovalDisable(row))
            {
                PendingText(new Rect(area.x, area.y, area.width, 40), VisualEnabled(row) ? "Enable" : "Disable");
                if (CancelButton(new Rect(area.xMax - 92, area.y + 33, 92, 30), MainControlsEnabled))
                    CancelActivation(row);
            }
            else if (release?.Status == ReleaseStatus.Available && CanDownload(row, Latest(row)))
            {
                var button = new Rect(area.xMax - 113, area.center.y - 18, 113, 36);
                if (Control(button, "Update", Green, CanManage(row) && MainControlsEnabled, icon: downloadIcon))
                    BeginTransfer(row, Latest(row), false);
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
            versionScroll = Vector2.zero;
            historyVersions = null;
        }

        private const float HistoryRowHeight = 42;
        private const float HistoryChrome = 73;

        private VersionItem[] HistoryItems(ModRow row) =>
            CanManage(row) && historyVersions != null ? historyVersions :
            releases.TryGetValue(row, out var info) && info.Versions.Length > 0 ? info.Versions :
            new[] { new VersionItem(row.Version, "", true, false) };

        private float HistoryFooterHeight(ModRow row) => !IsManager(row) && CanManage(row) ? 60 : 12;

        private float HistoryContentHeight(ModRow row, int versionCount)
        {
            float details = measuredHistory == row ? measuredDetailsHeight : 680 + 24 * DetailDependencyCount(row);
            float reinstall = reinstallMessages.ContainsKey(row) ? 48 : 0;
            float manual = CanManage(row) ? (fileMessages.ContainsKey(row) ? 103 : 53) : 0;
            return details + reinstall + manual + Mathf.Min(5, versionCount) * HistoryRowHeight;
        }

        private Rect HistoryRect()
        {
            var panel = Logical(PanelRect);
            float screenHeight = Screen.height / Scale;
            var row = history;
            float desired = row == null ? panel.height - 56 :
                HistoryChrome + HistoryContentHeight(row, HistoryItems(row).Length) + HistoryFooterHeight(row);
            float height = Mathf.Min(desired, screenHeight * .90f);
            float top = Mathf.Clamp(panel.center.y - height / 2, 8, screenHeight - height - 8);
            return new Rect(panel.x + 19, top, panel.width - 38, height);
        }

        private bool DismissOutsideClick(Vector2 pointer)
        {
            if (!open || failedDetails != null || addPage != AddPage.Closed || activationProposal != null || (updateReview.Count > 0 || transferReview != null) || Logical(LauncherRect).Contains(pointer) || Logical(RevealedPanel()).Contains(pointer) ||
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
            DrawModalSurface(popup, "Manage Mod", 17);
            Text(new Rect(popup.x + 26, popup.y + 8, popup.width - 90, 58), "Manage Mod", 28, Ink, true);
            if (CloseButton(popup)) { history = null; return; }
            var versions = HistoryItems(row);
            PrepareConnection(row);
            bool canUpdate = CanManage(row);
            bool hasFileMessage = fileMessages.TryGetValue(row, out string fileMessage);
            float footer = HistoryFooterHeight(row);
            var viewport = new Rect(popup.x + 20, popup.y + 67, popup.width - 40, Mathf.Max(1, popup.height - HistoryChrome - footer));
            float contentHeight = HistoryContentHeight(row, versions.Length);
            float versionHeight = Mathf.Min(5, versions.Length) * HistoryRowHeight;
            historyScroll.y = Mathf.Clamp(historyScroll.y, 0, Mathf.Max(0, contentHeight - viewport.height));
            historyScroll = GUI.BeginScrollView(viewport, historyScroll,
                new Rect(0, 0, viewport.width - 16, contentHeight), false, false);
            try
            {
                float versionStart = DrawModDetails(row, viewport.width);
                measuredHistory = row;
                measuredDetailsHeight = versionStart;
                if (reinstallMessages.TryGetValue(row, out string reinstallMessage))
                {
                    DrawMessage(new Rect(6, versionStart, viewport.width - 30, 46), reinstallMessage, Pending);
                    versionStart += 48;
                }
                var versionView = new Rect(0, versionStart, viewport.width - 18, versionHeight);
                versionScroll = GUI.BeginScrollView(versionView, versionScroll,
                    new Rect(0, 0, versionView.width - 16, versions.Length * HistoryRowHeight), false, false);
                try
                {
                for (int i = 0; i < versions.Length; i++)
                {
                    var item = versions[i];
                    float y = i * HistoryRowHeight;
                    string marker = item.Installed ? "Currently installed" : item.Latest ? "Latest release" : "";
                    string source = string.IsNullOrEmpty(marker) ? item.Source :
                        string.IsNullOrEmpty(item.Source) ? marker : $"{marker} / {item.Source}";
                    float versionWidth = Mathf.Clamp(viewport.width * .18f, 100, 170);
                    Text(new Rect(6, y, versionWidth - 12, HistoryRowHeight), $"v{item.Version}", 17, Ink);
                    Text(new Rect(versionWidth, y, viewport.width - versionWidth - 224, HistoryRowHeight), source, 17, Muted);
                    if (item.Installed && CanManage(row) && displayedOptions.Repository != null)
                    {
                        var reinstall = HistoryActionRect(viewport.width, y + 4);
                        bool verified = ReinstallAsset(row).Digest != null;
                        if (Control(reinstall, "Reinstall from GitHub", Green,
                            verified && !Busy(row) && !staged.ContainsKey(row) && !removals.Contains(row), hoverColor: Green)) Reinstall(row);
                        if (!verified)
                            if (reinstall.Contains(Event.current.mousePosition))
                                hoverExplanation = sourceErrors.TryGetValue(row, out string reason) ? reason :
                                    "No verified GitHub asset matches the installed version. Refresh to retry.";
                    }
                    else if (!item.Installed)
                    {
                        var restore = new Rect(viewport.width - 161, y + 4, 108, 34);
                        if (CanManage(row) && activeTransfer == null && historyVersions != null && (item.Source == "Local backup" || CanDownload(row, item.Version)))
                        {

                            if (Control(restore, "Restore", Green))
                            {
                                BeginTransfer(row, item.Version, true);

                            }
                        }
                        else DisabledControl(restore, "Restore", 17);
                    }
                    Rule(6, y + HistoryRowHeight - 1, viewport.width - 42);
                }
                }
                finally { GUI.EndScrollView(); }
                if (canUpdate)
                {
                    float y = versionStart + versionHeight + 8;
                    Rule(6, y, viewport.width - 42);
                    y += 9;
                    Text(new Rect(6, y, viewport.width - 254, 34), "Manual update", 17, Muted);
                    if (Control(HistoryActionRect(viewport.width, y), picking ? "Selecting..." : "Update from File", Ink,
                        !picking && !removals.Contains(row) && !staged.ContainsKey(row) && !Busy(row)))
                        BeginManual(row, null);
                    if (hasFileMessage)
                    {
                        var resultArea = new Rect(6, y + 36, viewport.width - 42, 44);
                        if (staged.ContainsKey(row)) PendingText(resultArea, "Update");
                        else DrawMessage(resultArea, fileMessage, ErrorColor);
                    }
                }
            }
            finally { GUI.EndScrollView(); }
            DrawRemove(row, popup);
        }

        private static Rect HistoryActionRect(float width, float y) => new(width - 243, y, 190, 34);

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
            Rounded(rect, outlined && MainControlsEnabled && rect.Contains(Event.current.mousePosition) ? ChipColor : Surface, outlined ? new Color32(69, 69, 69, 255) : ChipColor, 15.75f);
            Text(rect, label, 20, outlined ? Ink : Muted, true, TextAnchor.MiddleCenter);
            return outlined && MainControlsEnabled && Click(rect, label);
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
            bool target = VisualEnabled(row);
            if (!hasMotion || motion.Target != target) position = target ? 1 : 0;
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
            if (!CanMoveActivation(row)) { GUI.Label(track, new GUIContent("", "Package management is unavailable for this mod")); return; }
            if (MainControlsEnabled && Click(track, help))
            {
                if (preview) CancelActivation(row);
                else PreviewToggle(row);
            }
        }

        private void PreviewToggle(ModRow row) => PlanActivation(row);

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
            addMenuIcons = new[] { LoadIcon("folder-open"), LoadIcon("github"), LoadIcon("search"), LoadIcon("archive-restore") };
            addMenuChevron = LoadIcon("chevron-right");
            addMenuClose = LoadIcon("x");
            warningIcon = LoadIcon("dialog-warning");
            shieldIcon = LoadIcon("dialog-shield");
            errorIcon = LoadIcon("dialog-error");
            navigationBackIcon = LoadIcon("arrow-left");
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
