using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

[assembly: MelonPriority(-100)]
[assembly: AssemblyVersion("1.4.8.0")]
[assembly: AssemblyFileVersion("1.4.8.0")]
[assembly: AssemblyInformationalVersion("1.4.8")]
[assembly: MelonInfo(typeof(TldModManager.ManagerMod), "TLD Mod Manager", "1.4.8", "gizlikodlar")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace TldModManager
{
    public sealed partial class ManagerMod : MelonMod
    {
        private readonly CancellationTokenSource shutdown = new();
        private Task<ReleaseChecks.Report> releaseCheck;
        private CancellationTokenSource releaseCancellation;
        private bool activeCheckIsAutomatic;
        private int releaseResultIndex;
        private long releaseActivityId;
        private bool menuSeen;
        private bool CheckingForUpdates => releaseCheck != null || pendingCheckReason != null;
        private int readingUpdateCatalog;
        private readonly record struct LauncherActivity(string[] Labels, bool BlocksLauncher = false);
        private static readonly string[] CatalogActivity = ActivityLabels("Loading catalog");
        private static readonly string[] DependencyActivity = ActivityLabels("Checking dependencies");
        private static readonly string[] UpdateActivity = ActivityLabels("Checking for updates");
        private static readonly string[] DownloadActivity = ActivityLabels("Downloading packages");
        private static readonly string[] VerificationActivity = ActivityLabels("Verifying packages");
        private static readonly string[] ManagerUpdateActivity = ActivityLabels("Updating Mod Manager");
        private static readonly string[] RestartActivity = ActivityLabels("Preparing restart");
        private static readonly string[] RecoveryActivity = ActivityLabels("Checking package recovery");
        private static readonly string[] DetailsActivity = ActivityLabels("Loading mod details");
        private static readonly string[] RepositoryActivity = ActivityLabels("Checking repository");
        private readonly GUIContent launcherTitle = new("Mods");
        internal static string[] ActivityLabels(string label) => new[]
        {
            label + ".<color=#00000000>..</color>",
            label + "..<color=#00000000>.</color>",
            label + "..."
        };

        private string[] ReleaseActivityLabels() => Volatile.Read(ref readingUpdateCatalog) != 0 ? CatalogActivity : UpdateActivity;

        private string[] TransferActivityLabels(ModRow row) => IsManager(row) ? ManagerUpdateActivity :
            transfers.TryGetValue(row, out var transfer) && transfer.Phase == TransferPhase.Downloading && transfer.Received >= 0
                ? DownloadActivity : VerificationActivity;

        private LauncherActivity CurrentLauncherActivity()
        {
            if (inventoryRefresh is { IsCompleted: false }) return new(VerificationActivity, menuEntryPreparing);
            if (packageRepairTask is { IsCompleted: false }) return new(VerificationActivity);
            if (releaseCheck != null)
                return new(ReleaseActivityLabels(), menuEntryPreparing);
            if (dependencyScan is { IsCompleted: false }) return new(DependencyActivity, menuEntryPreparing);
            if (preparingTransferRow is ModRow row && activeTransfer is { IsCompleted: false })
                return new(TransferActivityLabels(row));
            if (catalogDownload != null && addBusy && catalogDownload.Percent != DownloadInactive)
                return new(DownloadActivity);
            if (restartStartFrame.HasValue || exitPlanPreparation != null) return new(RestartActivity);
            if (journalScan is { IsCompleted: false }) return new(RecoveryActivity);
            if (loadingSources.Count != 0) return new(CatalogActivity);
            if (connections != 0 || checkingReinstall.Count != 0) return new(RepositoryActivity);
            if (importingPackage != null) return new(VerificationActivity);
            if ((addBusy && !choosingInstallFile) || Volatile.Read(ref launcherWork) != 0)
                return new(DetailsActivity);
            return default;
        }


        private int launcherWork;

        private void TrackLauncherWork(Task task)
        {
            System.Threading.Interlocked.Increment(ref launcherWork);
            task.ConfigureAwait(false).GetAwaiter().OnCompleted(() => System.Threading.Interlocked.Decrement(ref launcherWork));
        }
        private bool hasVerifiedUpdateSnapshot;
        private bool visible;
        private int menuTransitionFrame = -1;
        private int menuReadyFrame = -1;
        private Il2CppSystem.Func<bool> quitGuard;
        private bool quitGuardAttempted;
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
        private GUIStyle scrollTrack;
        private GUIStyle scrollThumb;
        private bool scrollbarColorReady;
        private Font regularFont;
        private Font mediumFont;
        private Font semiboldFont;
        private readonly Dictionary<(int, bool, TextAnchor, bool?), GUIStyle> labels = new();
        private readonly List<UICamera> suspendedCameras = new();
        private readonly List<UICamera> suspendedKeyboards = new();
        private readonly List<(Rect Bounds, Action Draw)> overlayLayers = new();
        private GUIStyle tooltipStyle;
        private GUIContent tooltipMeasure;

        private const float ReferenceWidth = 1165;
        private const float RowPitch = 100;
        private const float Inset = 24;
        // Keep the existing 16:9 size and right anchor on wider displays.
        internal static float InterfaceScale(int width, int height) =>
            Math.Min(width, height * (16f / 9f)) * PanelWidthRatio / ReferenceWidth;
        private static float Scale => InterfaceScale(Screen.width, Screen.height);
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
        private const float PanelChrome = InstalledHeaderHeight + 126;
        private Rect PanelRect
        {
            get
            {
                float height = Screen.height * MaxPanelHeightRatio;
                float width = ReferenceWidth * WidthFactor * Scale;
                return new Rect(Screen.width - width - 96 * Scale, LauncherRect.y - height - 24 * Scale, width, height);
            }
        }

        private bool reportedMenuFailure;
        private bool overlayFailed;

        private void RegisterQuitGuard()
        {
            if (quitGuardAttempted) return;
            quitGuardAttempted = true;
            try
            {
                quitGuard = (System.Func<bool>)AllowQuit;
                Application.wantsToQuit += quitGuard;
            }
            catch (Exception error)
            {
                quitGuard = null;
                LoggerInstance.Warning("Quit guard could not be registered: " + error.Message);
            }
        }

        private bool AllowQuit()
        {
            ApplyOnExit();
            return true;
        }

        private bool PreparingOperations =>
            activeTransfer != null || queuedTransfers.Count != 0 || addBusy || picking || transferDependencyReview != null ||
            packageRepairTask != null || exitPlanPreparation != null;

        private void RequestGameExit()
        {
            try { Application.Quit(); }
            catch (Exception error)
            {
                interactionError = "A game or mod shutdown callback failed. Review the MelonLoader log. " +
                    error.GetBaseException().Message;
                LoggerInstance.Error("Game shutdown callback failed: " + error);
            }
        }
        private static ManagerMod escapeOwner;
        private bool escapeHookAttempted;
        private bool menuHooksAttempted;
        private bool menuHooksFailed;

        private void EnsureEscapeCapture()
        {
            if (escapeHookAttempted) return;
            escapeHookAttempted = true;
            try
            {
                var target = HarmonyLib.AccessTools.Method(typeof(InputManager), "GetEscapePressed");
                HarmonyInstance.Patch(target, prefix: new HarmonyLib.HarmonyMethod(
                    typeof(ManagerMod), nameof(SuppressGameEscape)));
                escapeOwner = this;
            }
            catch (Exception error)
            {
                LoggerInstance.Warning("Game Escape capture unavailable: " + error.Message);
            }
        }

        private static bool SuppressGameEscape(ref bool __result)
        {
            if (escapeOwner == null || !escapeOwner.visible || !escapeOwner.open) return true;
            __result = false;
            return false;
        }

        private void EnsureMenuTransitionHooks()
        {
            if (menuHooksAttempted) return;
            menuHooksAttempted = true;
            Patch(typeof(InterfaceManager), nameof(InterfaceManager.CloseOverlaysDueToSceneLoad), nameof(SceneLoadOverlayPrefix));
            Patch(typeof(Panel_MainMenu), nameof(Panel_MainMenu.FadeOutPanel), nameof(MenuFadeOutPrefix));
            Patch(typeof(Panel_MainMenu), nameof(Panel_MainMenu.OnSandbox), nameof(MenuFadeOutPrefix));
            Patch(typeof(Panel_MainMenu), nameof(Panel_MainMenu.OnStory), nameof(MenuFadeOutPrefix));
            Patch(typeof(Panel_Loading), nameof(Panel_Loading.Enable), nameof(LoadingEnabledPrefix), typeof(bool));

            void Patch(Type owner, string method, string prefix, params Type[] parameters)
            {
                try
                {
                    var target = HarmonyLib.AccessTools.Method(owner, method, parameters);
                    HarmonyInstance.Patch(target, prefix: new HarmonyLib.HarmonyMethod(typeof(ManagerMod), prefix));
                }
                catch (Exception error)
                {
                    menuHooksFailed = true;
                    LoggerInstance.Warning($"Menu transition hook {method} unavailable: {error.Message}");
                }
            }
        }

        private static ManagerMod menuTransitionOwner;
        private static void SceneLoadOverlayPrefix() => menuTransitionOwner?.HandleMenuTransition(sceneLoad: true);
        private static void MenuFadeOutPrefix() => menuTransitionOwner?.HandleMenuTransition(sceneLoad: false);
        private static void LoadingEnabledPrefix(bool __0)
        {
            if (__0) menuTransitionOwner?.HandleMenuTransition(sceneLoad: true);
        }

        private void HandleMenuTransition(bool sceneLoad)
        {
            menuTransitionFrame = Time.frameCount;
            if (sceneLoad) LeaveMainMenu();
            HideMenuOverlay();
        }

        private void HideMenuOverlay()
        {
            menuReadyFrame = -1;
            if (!visible) return;
            launcherMessages.Clear();
            visible = false;
            open = false;
            progress = 0;
            hoverExplanation = null;
            history = null;
            startupPackageReviewRequested = false;
            ClosePackageVerification();
            CloseGlobalPage();
            UpdatePointerCapture(false);
        }

        private bool MainMenuAvailable()
        {
            try
            {
                if (!GameManager.IsMainMenuActive())
                {
                    LeaveMainMenu();
                    return false;
                }
                var menu = InterfaceManager.GetPanel<Panel_MainMenu>();
                var loading = InterfaceManager.GetPanel<Panel_Loading>();
                var options = InterfaceManager.GetPanel<Panel_OptionsMenu>();
                if (menuTransitionFrame == Time.frameCount || !menu || !loading || !options ||
                    !InterfaceManager.IsMainMenuEnabled() || InterfaceManager.IsPanelLoadingEnabledOrLoading() ||
                    loading.HasPendingSceneLoads || MoviePlayer.IsPlaying() ||
                    menu.IsSubMenuEnabled() || options.IsEnabled() || IsOutsideHomePanel(menu)) return false;
                var fade = menu.m_Sprite_FadeOverlay;
                return Panel_MainMenu.m_HasMainMenuFadedIn && menu.HasFadedIn() && CameraFade.IsFadedIn &&
                    (!fade || !fade.isActiveAndEnabled || fade.alpha <= 0) && !menu.ShouldDisableMainMenuButtons();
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

        private static bool IsOutsideHomePanel(Panel_MainMenu menu) =>
            (menu.m_SelectFeatWindow && menu.m_SelectFeatWindow.activeInHierarchy) ||
            InterfaceManager.IsPanelEnabled<Panel_Sandbox>() ||
            InterfaceManager.IsPanelEnabled<Panel_ChooseSandbox>() ||
            InterfaceManager.IsPanelEnabled<Panel_SelectExperience>() ||
            InterfaceManager.IsPanelEnabled<Panel_SelectSurvivor>() ||
            InterfaceManager.IsPanelEnabled<Panel_SelectRegion_Map>() ||
            InterfaceManager.IsPanelEnabled<Panel_SelectWorldMap>() ||
            InterfaceManager.IsPanelEnabled<Panel_Challenges>() ||
            InterfaceManager.IsPanelEnabled<Panel_ChooseChallenge>() ||
            InterfaceManager.IsPanelEnabled<Panel_SelectChallengeType>() ||
            InterfaceManager.IsPanelEnabled<Panel_SaveStory>() ||
            InterfaceManager.IsPanelEnabled<Panel_Confirmation>() ||
            InterfaceManager.IsPanelEnabled<Panel_PauseMenu>();

        public override void OnUpdate()
        {
            bool canDraw = MainMenuAvailable();
            if (overlayFailed || !canDraw) HideMenuOverlay();
            else
            {
                if (menuReadyFrame < 0) menuReadyFrame = Time.frameCount;
                visible = Time.frameCount > menuReadyFrame;
            }
            CompleteExitPlanPreparation();
            if (exitPlanPreparation != null) return;
            CompleteOperations();
            CompletePackageRepair();
            if (restartStartFrame is int frame && Time.frameCount >= frame)
            {
                restartStartFrame = null;
                PrepareRestart();
            }
            if (!visible) return;
            ReportRestartMenuReady();
            UpdateAutomaticRefresh();
            CompleteReleaseCheck();
            RegisterQuitGuard();
            EnsureEscapeCapture();
            CheckInterruptedTransactions();
            UpdateNotifications();
            ShowReadyPackageVerification();
            if (exitPlanDirty && inventoryRefresh == null && !PreparingOperations && !exitPlanHandled)
                StartExitPlanPreparation();
            if (menuEntryPreparing && (Time.realtimeSinceStartupAsDouble >= menuEntryLauncherDeadline ||
                inventoryRefresh == null && releaseCheck == null && pendingMenuEntry == null &&
                dependencyScan is not { IsCompleted: false }))
                menuEntryPreparing = false;
            if (releaseCheck != null) launcherMessages.SetPhase(releaseActivityId, ReleaseActivityLabels());
            if (preparingTransferRow != null) launcherMessages.SetPhase(transferActivityId, TransferActivityLabels(preparingTransferRow));
            if (catalogDownload != null && addBusy && catalogDownload.Percent != DownloadInactive)
                launcherMessages.SetPhase(addActivityId, DownloadActivity);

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
            if (releaseCheck != null && !activeCheckIsAutomatic && !activeCheckIsTargeted && !releaseCancellation.IsCancellationRequested) return;
            if (pendingCheckReason == "manual") return;
            pendingCheckReason = "manual";
            RequestInventoryRefresh();
        }

        private bool activeCheckIsTargeted;

        private void BeginReleaseCheck(string reason, List<ModRow> targets = null)
        {
            activeCheckIsTargeted = targets != null;
            activeCheckIsAutomatic = reason != "manual" && !activeCheckIsTargeted;
            if (activeCheckIsAutomatic && !automaticUpdateChecks) return;
            bool automatic = activeCheckIsAutomatic;
            bool includeDisabled = includeDisabledMods;
            const bool extended = true;
            var snapshot = targets ?? rows.FindAll(row => row.State != ModState.PendingRestart);
            if (targets == null)
                changedReleaseRows.RemoveWhere(row => !automatic || includeDisabled || row.State != ModState.Disabled);
            bool allowAutomatic = automaticUpdateChecks;
            var interval = automaticInterval;
            releaseCancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            var token = releaseCancellation.Token;
            void CatalogLoading(bool loading) => Volatile.Write(ref readingUpdateCatalog, loading ? 1 : 0);
            releaseActivityId = StartLauncherActivity(UpdateActivity);
            releaseCheck = Task.Run<Task<ReleaseChecks.Report>>(() => targets != null
                ? ReleaseChecks.ReadChangedAsync(snapshot, allowAutomatic, includeDisabled, interval, token, CatalogLoading)
                : automatic
                ? ReleaseChecks.ReadAutomaticAsync(snapshot, includeDisabled, token, extended, CatalogLoading)
                : ReleaseChecks.ReadAsync(snapshot, token, extended, CatalogLoading), token).Unwrap();
            LoggerInstance.Msg($"Started unified catalog version check ({reason}).");
        }

        private void CompleteReleaseCheck()
        {
            if (releaseCheck == null || !releaseCheck.IsCompleted) return;
            if (releaseCheck.IsCompletedSuccessfully && !releaseCancellation.IsCancellationRequested)
            {
                var report = releaseCheck.Result;
                if (releaseResultIndex == 0)
                {
                    var stats = report.Metadata;
                    LoggerInstance.Msg($"GitHub Releases: {stats.Requests} HTTP requests in {stats.HttpTime.TotalMilliseconds:F0} ms, " +
                        $"{stats.CacheHits} cache hits, {stats.CooldownSkips} cooldown skips.");
                    if (!activeCheckIsTargeted || report.CatalogHttp.CacheHit) LogCatalogStatistics(report.CatalogHttp);
                    if ((report.CatalogHttp.Extended || report.CatalogHttp.Unified &&
                        !sourceResults.ContainsKey(ExtendedCommunityUrl)) &&
                        !ReferenceEquals(compatibilityEntries, report.Catalog) &&
                        report.Catalog.Exists(entry => entry.CatalogError == null))
                    {
                        compatibilityEntries = report.Catalog;
                        compatibilityEntriesSource = report.CatalogHttp.Unified ? UnifiedCatalogUrl : ExtendedCommunityUrl;
                        InvalidateExitPlan();
                        InvalidateDependencyDetails();
                    }
                }
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                int end = Math.Min(report.Releases.Length, releaseResultIndex + 16);
                while (releaseResultIndex < end)
                {
                    var result = report.Releases[releaseResultIndex++];
                    if (inventoryRows.Contains(result.Row) && Equals(result.ObservedFile, result.Row.FileStamp) &&
                        ReleaseChecks.IsCurrent(result))
                    {
                        if (result.Error == null && (result.CatalogVersion != null || result.Assets.Count > 0)) hasVerifiedUpdateSnapshot = true;
                        RecordSource(result);
                    }
                    if (System.Diagnostics.Stopwatch.GetTimestamp() - start >= System.Diagnostics.Stopwatch.Frequency / 500)
                        break;
                }
                if (releaseResultIndex < report.Releases.Length) return;
                FinishLauncherActivity(releaseActivityId, !report.CatalogHttp.Stale && report.CatalogHttp.RequestIssue == null);
            }
            else if (releaseCheck.IsFaulted)
            {
                var error = releaseCheck.Exception.GetBaseException();
                string message = error is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                    ? FileAccessIssue(error, "local update data", "read") : "Could not check for updates.";
                PublishNotification("catalog:unified", "Update check failed", message, NotificationLevel.Warning);
                FinishLauncherActivity(releaseActivityId, false);
                ReportLauncherMessage(message, MessageKind.Warning);
                LoggerInstance.Warning(error.Message);
            }
            else FinishLauncherActivity(releaseActivityId, false);
            LoggerInstance.Msg($"Release metadata check complete: {CheckedReleaseCount}/{rows.Count} checked, {AvailableUpdateCount()} updates.");
            releaseCheck = null;
            releaseCancellation.Dispose();
            releaseCancellation = null;
            activeCheckIsAutomatic = false;
            releaseResultIndex = 0;
            if (history != null) LoadHistory(history);
        }

        private void LogCatalogStatistics(ReleaseChecks.CatalogStatistics stats)
        {
            if (stats.Unified)
            {
                string message = stats.Stale
                    ? (stats.RequestIssue ?? "The unified catalog is unavailable.") + " Updates require a current snapshot."
                    : stats.RequestIssue == null ? null : stats.RequestIssue + " The last verified catalog is still in use.";
                if (stats.CacheIssue != null) message = message == null ? stats.CacheIssue : message + " " + stats.CacheIssue;
                PublishNotification("catalog:unified", "Unified Catalog", message, NotificationLevel.Warning);
                ReportLauncherMessage(message, MessageKind.Warning);
                LoggerInstance.Msg($"Unified Catalog: {stats.ExtendedRequests} direct JSON requests, cache hit {stats.CacheHit}, stale {stats.Stale}.");
                return;
            }
            PublishNotification(stats.Extended ? "catalog:extended" : "catalog:community",
                stats.Extended ? "Community Catalog" : "Community Catalog",
                stats.Stale ? "Catalog refresh could not obtain current data. The last available snapshot is used when possible." : null,
                NotificationLevel.Warning);
            if (stats.Extended)
            {
                LoggerInstance.Msg($"Extended catalog: {stats.ExtendedRequests} direct JSON requests, cache hit {stats.CacheHit}, stale {stats.Stale}.");
                return;
            }
            LoggerInstance.Msg($"Community catalog: {stats.Requests} HTTP requests " +
                $"(policy {stats.PolicyTime.TotalMilliseconds:F0} ms, details {stats.DetailsTime.TotalMilliseconds:F0} ms), " +
                $"cache hit {stats.CacheHit}, shared refresh {stats.Shared}, stale {stats.Stale}.");
        }

        private const int BusyRingFrames = 96;
        private Texture2D[] busyRing;

        private void DrawSpinner(Rect rect)
        {
            if (Event.current.type != EventType.Repaint) return;
            busyRing ??= CreateBusyRing();
            // Select a pre-rendered orientation. IMGUI positions and clips the same local rect in every frame.
            float phase = Mathf.Repeat(Time.unscaledTime * .75f, 1f);
            int frame = Mathf.Min(BusyRingFrames - 1, Mathf.FloorToInt(phase * BusyRingFrames));
            Icon(busyRing[frame], rect, Muted);
        }

        private static Texture2D[] CreateBusyRing()
        {
            const float radius = 24, halfStroke = 4, arc = 4.45f;
            const float turn = 2 * MathF.PI;
            const int size = 64;
            var frames = new Texture2D[BusyRingFrames];
            var pixels = new Color32[size * size];
            for (int frame = 0; frame < BusyRingFrames; frame++)
            {
                float rotation = frame * (turn / BusyRingFrames);
                var start = radius * new Vector2(MathF.Cos(-rotation), MathF.Sin(-rotation));
                var end = radius * new Vector2(MathF.Cos(arc - rotation), MathF.Sin(arc - rotation));
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float px = x + .5f - size / 2f, py = y + .5f - size / 2f;
                    float angle = (MathF.Atan2(py, px) + rotation + turn) % turn;
                    bool onArc = angle <= arc;
                    float startX = px - start.x, startY = py - start.y;
                    float endX = px - end.x, endY = py - end.y;
                    float fromStart = startX * startX + startY * startY;
                    float fromEnd = endX * endX + endY * endY;
                    float distance = onArc ? MathF.Abs(MathF.Sqrt(px * px + py * py) - radius) :
                        MathF.Sqrt(MathF.Min(fromStart, fromEnd));
                    float opacity = .32f + .68f * (onArc ? angle / arc : fromStart < fromEnd ? 0 : 1);
                    pixels[y * size + x] = new Color32(255, 255, 255,
                        (byte)MathF.Round(255 * opacity * Math.Clamp(halfStroke + .5f - distance, 0, 1)));
                }
                var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                frames[frame] = texture;
            }
            return frames;
        }

        private void UpdatePointerCapture(bool capture)
        {
            if (!capture)
            {
                foreach (var camera in suspendedCameras)
                    if (camera) camera.useMouse = true;
                suspendedCameras.Clear();
                RestoreGameKeyboard();
                return;
            }
            if (!open) RestoreGameKeyboard();
            if (suspendedCameras.Count > 0 && (!open || suspendedKeyboards.Count > 0)) return;
            foreach (var camera in UnityEngine.Object.FindObjectsByType<UICamera>(FindObjectsSortMode.None))
            {
                if (!camera) continue;
                if (camera.useMouse)
                {
                    suspendedCameras.Add(camera);
                    camera.useMouse = false;
                }
                if (open && camera.useKeyboard)
                {
                    suspendedKeyboards.Add(camera);
                    camera.useKeyboard = false;
                }
            }
        }

        private void RestoreGameKeyboard()
        {
            foreach (var camera in suspendedKeyboards)
                if (camera) camera.useKeyboard = true;
            suspendedKeyboards.Clear();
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
            repositoryField = 0;
            installedSearch = "";
            installedFilterChanged = true;
            if (!value) { disconnectReview = null; ClearUpdateReview(); activationProposal = null; history = null; ClosePackageVerification(); CloseGlobalPage(); if (addPage != AddPage.Closed) ShowAdd(AddPage.Closed); return; }
            history = null;
            scroll = Vector2.zero;
            LoggerInstance.Msg($"Opened overlay with {rows.Count - PendingNewInstallCount} installed entries.");
        }

        private bool shutdownCompleted;

        public override void OnDeinitializeMelon()
        {
            bool succeeded = true;
            try { if (quitGuard != null) Application.wantsToQuit -= quitGuard; }
            catch (Exception error)
            {
                succeeded = false;
                LoggerInstance.Warning("Quit guard cleanup: " + error.Message);
            }
            ApplyOnExit();
            succeeded &= SaveNotifications();
            if (ReferenceEquals(escapeOwner, this)) escapeOwner = null;
            if (ReferenceEquals(menuTransitionOwner, this)) menuTransitionOwner = null;
            shutdown.Cancel();
            CloseArchiveVariants();
            releaseCancellation?.Dispose();
            shutdown.Dispose();
            UpdatePointerCapture(false);
            if (holidaySnowTexture) UnityEngine.Object.Destroy(holidaySnowTexture);
            if (stackIcon) UnityEngine.Object.Destroy(stackIcon);
            if (downloadIcon) UnityEngine.Object.Destroy(downloadIcon);
            if (refreshIcon) UnityEngine.Object.Destroy(refreshIcon);
            if (busyRing != null)
                foreach (var frame in busyRing) UnityEngine.Object.Destroy(frame);
            if (lockIcon) UnityEngine.Object.Destroy(lockIcon);
            if (regularFont) UnityEngine.Object.Destroy(regularFont);
            if (mediumFont) UnityEngine.Object.Destroy(mediumFont);
            if (semiboldFont) UnityEngine.Object.Destroy(semiboldFont);
            if (settingsIcon) UnityEngine.Object.Destroy(settingsIcon);
            if (bellIcon) UnityEngine.Object.Destroy(bellIcon);
            if (treeIcon) UnityEngine.Object.Destroy(treeIcon);
            if (newsIcon) UnityEngine.Object.Destroy(newsIcon);
            if (categoryChevron) UnityEngine.Object.Destroy(categoryChevron);
            if (categoryIcons != null)
                foreach (var categoryIcon in categoryIcons.Values) UnityEngine.Object.Destroy(categoryIcon);
            if (addMenuIcons != null)
                foreach (var icon in addMenuIcons) UnityEngine.Object.Destroy(icon);
            if (addMenuChevron) UnityEngine.Object.Destroy(addMenuChevron);
            if (addMenuClose) UnityEngine.Object.Destroy(addMenuClose);
            foreach (var icon in new[] { warningIcon, shieldIcon, errorIcon, navigationBackIcon })
                if (icon) UnityEngine.Object.Destroy(icon);
            if (scrollTrack != null) UnityEngine.Object.Destroy(scrollTrack.normal.background);
            if (scrollThumb != null) UnityEngine.Object.Destroy(scrollThumb.normal.background);
            DestroyThemePickerTextures();
            // The transaction helper has its own outcome after exit. This message
            // describes completion of the Manager's in-process cleanup only.
            if (succeeded && !shutdownCompleted)
            {
                shutdownCompleted = true;
                try { LoggerInstance?.Msg(MelonLoader.Logging.ColorARGB.LightGreen, "Shutdown completed successfully."); }
                catch (Exception error) { LogExitWarning("Could not log shutdown completion: " + error.Message); }
            }
        }

        private string hoverExplanation;
        private ModRow failedDetails;
        private Vector2 failedScroll;

        public override void OnGUI()
        {
            if (!visible || Scale <= 0) return;
            if (!MainMenuAvailable())
            {
                HideMenuOverlay();
                return;
            }
            try
            {
                if (exitPlanPreparation != null)
                {
                    DrawLayer(true, DrawOverlay);
                    return;
                }
                var input = Event.current;
                if (open && input.type == EventType.KeyDown && input.keyCode == KeyCode.Escape)
                {
                    input.Use();
                    CloseTopOverlay();
                }
                DrawOverlay();
            }
            catch (Exception error) when (error.GetType().FullName != "UnityEngine.ExitGUIException" &&
                !(error.Message?.StartsWith("UnityEngine.ExitGUIException", StringComparison.Ordinal) ?? false))
            {
                overlayFailed = true;
                UpdatePointerCapture(false);
                visible = false;
                LoggerInstance.Error("Mod Manager overlay disabled for this session: " + error);
            }
        }

        private void CloseTopOverlay()
        {
            if (interactionError != null) interactionError = null;
            else if (transferDependencyReview != null) CancelPreparedTransfer();
            else if (packageRepairReview != null) packageRepairReview = null;
            else if (recoveryPlan != null) recoveryPlan = null;
            else if (packageVerificationOpen) ClosePackageVerification();
            else if (globalPage != GlobalPage.Closed) CloseGlobalPage();
            else if (installErrorMessage != null) ClearInstallError();
            else if (failedDetails != null) failedDetails = null;
            else if (repositoryReview.HasValue) repositoryReview = null;
            else if (disconnectReview != null) disconnectReview = null;
            else if (updateReview.Count > 0 || transferReview != null) ClearUpdateReview();
            else if (deleteBackupReview != null) deleteBackupReview = null;
            else if (activationProposal != null) activationProposal = null;
            else if (variantCatalogEntry.HasValue) CloseArchiveVariants();
            else if (catalogInstallChoices != null) CloseCatalogChoices();
            else if (browseMenu >= 0) browseMenu = -1;
            else if (addPage == AddPage.Uninstall) BackFromUninstall();
            else if (addPage == AddPage.Review)
            {
                if (!addBusy) ShowAdd(reviewReturn);
            }
            else if (addPage is AddPage.Catalog or AddPage.GitHub or AddPage.Removed) ShowAdd(AddPage.Menu);
            else if (addPage != AddPage.Closed) ShowAdd(AddPage.Closed);
            else if (history != null) history = null;
            else if (installedMenu != InstalledMenu.Closed) installedMenu = InstalledMenu.Closed;
            else SetOpen(false);
        }

        private void DrawOverlay()
        {
            EnsureTextures();
            if (!scrollbarColorReady)
            {
                var texture = scrollThumb.normal.background;
                texture.SetPixel(0, 0, Palette.Scrollbar);
                texture.Apply();
                scrollbarColorReady = true;
            }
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
                var activity = CurrentLauncherActivity();
                bool checking = activity.Labels != null;
                bool hover = !activity.BlocksLauncher && !ModalOpen && launcher.Contains(Event.current.mousePosition);
                float z = LauncherScale;
                Rounded(launcher, open || hover ? ChipColor : Surface, radius: 19 * z);
                var (updates, pending, failures) = LauncherNotifications();
                if (activity.BlocksLauncher) updates = pending = failures = 0;
                float iconWidth = 22 * z, titleGap = 16 * z, badgeGap = 10 * z;
                float titleWidth = LabelStyle(29, true, TextAnchor.MiddleLeft, wordWrap: false).CalcSize(launcherTitle).x;
                float center = launcher.center.y;
                float statusWidth = LauncherBadgeWidth(updates, z) + LauncherBadgeWidth(pending, z) +
                    LauncherBadgeWidth(failures, z);
                float contentWidth = iconWidth + titleGap + titleWidth + (statusWidth > 0 ? badgeGap + statusWidth : 0);
                float x = launcher.center.x - contentWidth / 2;
                var menuIcon = new Rect(x, center - iconWidth / 2, iconWidth, iconWidth);
                if (checking) DrawSpinner(menuIcon);
                else Icon(stackIcon, menuIcon, Muted);

                float titleX = x + iconWidth + titleGap;
                DrawLauncherLabel(titleX, center, titleWidth, "Mods", 29, activity.BlocksLauncher ? Muted : Ink, true);
                if (Event.current.type == EventType.Repaint)
                {
                    float statusLeft = Mathf.Max(12, launcher.x - 400);
                    var status = new Rect(statusLeft, launcher.y, Mathf.Max(0, launcher.x - statusLeft - 14), launcher.height);
                    DrawLauncherMessages(status, Time.unscaledTimeAsDouble);
                }
                float badgeX = titleX + titleWidth + badgeGap;
                if (updates > 0)
                {
                    DrawLauncherBadge(badgeX, center, z, downloadIcon, updates, UpdateBlue, "Updates available");
                    badgeX += LauncherBadgeWidth(updates, z);
                }
                if (pending > 0)
                {
                    DrawLauncherBadge(badgeX, center, z, refreshIcon, pending, Pending, "Changes pending restart");
                    badgeX += LauncherBadgeWidth(pending, z);
                }
                if (failures > 0)
                    DrawLauncherBadge(badgeX, center, z, errorIcon, failures, ErrorColor, "Failed operations");
                // A background verification may finish after the overlay closes.
                // Opening the panel exposes its review without approving or dismissing it.
                if (!activity.BlocksLauncher && (!ModalOpen || (!open && progress == 0)) &&
                    Click(launcher, "Open installed mods"))
                {
                    DismissNotificationToast();
                    SetOpen(!open);
                    startupPackageReviewRequested = open;
                    if (open) ShowReadyPackageVerification();
                }
                if (!activity.BlocksLauncher) DrawNotificationToast();

                if (progress > 0)
                {
                    RefreshInstalledView();
                    float contentHeight = installedView.Count * RowPitch;
                    var panel = Logical(PanelRect);
                    var reveal = Logical(RevealedPanel());
                    DrawLayers(panel, reveal, contentHeight);
                }
                if (!string.IsNullOrEmpty(hoverExplanation) && Event.current.type == EventType.Repaint)
                {
                    var pointer = Event.current.mousePosition;
                    float width = Mathf.Min(390, Screen.width / Scale - 24);
                    var style = tooltipStyle ??= new GUIStyle(LabelStyle(16, false, TextAnchor.MiddleLeft)) { wordWrap = true };
                    tooltipMeasure ??= new GUIContent();
                    tooltipMeasure.text = hoverExplanation;
                    float height = Mathf.Max(35, style.CalcHeight(tooltipMeasure, width - 24) + 16);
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
            var layers = overlayLayers;
            layers.Clear();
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
            if (page == AddPage.Removed && deleteBackupReview != null)
                layers.Add((default, DrawBackupDeletion));
            if (disconnectReview != null) layers.Add((default, DrawDisconnectReview));
            if (repositoryReview.HasValue) layers.Add((default, DrawRepositoryReview));
            if (failedDetails != null) layers.Add((default, DrawFailedDetails));
            if (catalogInstallChoices != null) layers.Add((default, DrawCatalogChoices));
            if (variantCatalogEntry.HasValue) layers.Add((default, DrawArchiveVariants));
            if (installErrorMessage != null)
                layers.Add((default, () => DrawErrorDialog("Installation blocked", installErrorName, installErrorMessage,
                    ref errorDialogScroll, ClearInstallError, installErrorEntry, selectedAsset: installErrorAsset, cause: installErrorCause)));
            if (globalPage != GlobalPage.Closed) layers.Add((default, DrawGlobalPage));
            if (packageVerificationOpen)
                layers.Add((default, drawPackageVerification ??= DrawPackageVerification));
            if (recoveryPlan != null) layers.Add((default, DrawRecoveryNotice));
            if (transferDependencyReview != null) layers.Add((default, DrawTransferDependencyReview));
            if (packageRepairReview != null) layers.Add((default, DrawPackageRepairReview));
            if (interactionError != null)
                layers.Add((default, () => DrawDialog("Operation could not be completed",
                    new List<DialogRow> { new(interactionError) }, Array.Empty<DialogNotice>(),
                    ref interactionErrorScroll, "Close", false, null, () => interactionError = null)));

            // Editors on dismissed layers no longer own keyboard focus.
            if (layers.Count == 0 && repositoryField != InstalledSearchField) repositoryField = 0;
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
                    if (shade.width > 0) Rounded(shade, ShadeColor(.60f), radius: i == 0 ? 0 : 17);
                    var layer = layers[i];
                    DrawLayer(i < layers.Count - 1, layer.Draw);
                    if (layer.Bounds.width > 0) dialogParent = layer.Bounds;
                }
            }
            finally { dialogParent = default; }

            var evt = Event.current;
            if (layers.Count > 0 && (evt.isMouse || evt.isKey || evt.type == EventType.ScrollWheel)) evt.Use();
            layers.Clear();
        }

        private void DrawLayer(bool blocked, System.Action draw)
        {
            if (!blocked)
            {
                holidaySnowForeground = true;
                try { draw(); }
                finally { holidaySnowForeground = false; }
                return;
            }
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
            var row = failedDetails;
            DllPackage.Asset? asset = attempts.TryGetValue(row, out var attempted) ? attempted : null;
            var entry = ReleaseChecks.FindCatalogEntry(compatibilityEntries, row, ReleaseChecks.Options(row).Repository);
            DrawErrorDialog("Transfer failed", row.Name, failure.Error ?? "Transfer failed.",
                ref failedScroll, () => failedDetails = null, catalogEntry: entry.Name == null ? null : entry,
                installed: row, selectedAsset: asset, cause: failure.Cause,
                retryTransfer: asset.HasValue ? () => RetryTransfer(row) : null);
        }

        private static Rect Logical(Rect rect) => new(rect.x / Scale, rect.y / Scale, rect.width / Scale, rect.height / Scale);

        private int AvailableUpdateCount() => LauncherNotifications().Updates;

        private float LauncherBadgeWidth(int count, float scale) => count <= 0 ? 0 :
            26 * scale + LabelStyle(22, false, TextAnchor.MiddleLeft, wordWrap: false).CalcSize(new GUIContent(count.ToString())).x;

        private void DrawLauncherLabel(float x, float center, float width, string label, int size, Color color, bool bold = false)
        {
            // A measured single line can round down by a pixel under GUI.matrix.
            const float labelHeight = 76 * LauncherScale;
            Text(new Rect(x, center - labelHeight / 2, width, labelHeight), label, size, color, bold, wordWrap: false);
        }

        private void DrawLauncherBadge(float x, float center, float scale, Texture2D icon, int count, Color color, string hint)
        {
            var area = new Rect(x, center - 14 * scale, LauncherBadgeWidth(count, scale), 28 * scale);
            Icon(icon, new Rect(x + 3.5f * scale, center - 8 * scale, 16 * scale, 16 * scale), color);
            DrawLauncherLabel(x + 22.5f * scale, center - 2, area.width - 22.5f * scale, count.ToString(), 22, color);
            if (!ModalOpen && area.Contains(Event.current.mousePosition)) hoverExplanation = hint;
        }

        private (int Updates, int Pending, int Failures) LauncherNotifications()
        {
            int updates = 0;
            int changes = 0;
            foreach (var row in rows)
            {
                bool pending = IsRowPendingRestart(row);
                if (pending) changes++;
                else if (Latest(row) != null)
                    updates++;
            }
            int failures = countInstallFailure && installErrorMessage != null ? 1 : 0;
            foreach (var transfer in transfers.Values)
                if (transfer.CountFailure) failures++;
            return (updates, changes, failures);
        }

        private enum ReleaseStatus { Unknown, Current, Available }
        private enum TransferPhase { Downloading, Verifying, Ready, Failed }
        private sealed class VersionItem
        {
            internal readonly string Version;
            internal readonly string Label;
            internal readonly string WrappedLabel;
            internal readonly string Source;
            internal readonly bool Installed;
            internal readonly bool Latest;
            internal readonly DllPackage.Asset? LocalBackup;

            internal VersionItem(string version, string source, bool installed, bool latest, DllPackage.Asset? localBackup = null)
            {
                Version = version;
                Label = $"v{version}";
                int separator = Label.IndexOf('-');
                WrappedLabel = separator > 0 ? Label.Insert(separator + 1, "\n") : Label;
                Source = source;
                Installed = installed;
                Latest = latest;
                LocalBackup = localBackup;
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
            internal readonly Exception Cause;

            internal TransferView(TransferPhase phase, long received, long? total, string error, bool countFailure = false, Exception cause = null)
            {
                Phase = phase;
                Received = received;
                Total = total;
                Error = error;
                CountFailure = countFailure;
                Cause = cause;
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

        private (string, Color) InstalledVersionStatus(ModRow row)
        {
            if (sourceErrors.TryGetValue(row, out string reason) && reason == ReleaseChecks.SourceDisconnected)
                return ("Source disconnected", Muted);
            if (ModVersion.Parse(row.Version) is not ModVersion installed) return ("Version unknown", Muted);
            if (reason != null)
            {
                if (sources.TryGetValue(row, out var detected) && detected.CatalogIdentity.HasValue &&
                    detected.Error == reason && ModVersion.Parse(detected.CatalogVersion) is ModVersion compared)
                {
                    if (compared > installed) return ("Update Available", UpdateBlue);
                    if (compared == installed) return ("Up to date", SuccessColor);
                }
                return reason switch
                {
                    ReleaseChecks.ChecksOff => ("Checks off", Muted),
                    ReleaseChecks.DisabledCheck => ("Disabled mod not checked", Muted),
                    ReleaseChecks.CheckDeferred => ("Check deferred", Muted),
                    ReleaseChecks.InstalledVersionUnsupported or ReleaseChecks.DiscoveryVersionUnavailable or
                        ReleaseChecks.DiscoverySourceUnverified or ReleaseChecks.DiscoveryChecksumUnavailable or
                        ReleaseChecks.DiscoveryMismatch or ReleaseChecks.DiscoveryConflict or ReleaseChecks.NoDiscoverySource =>
                        ("Update source unknown", Pending),
                    _ when reason.StartsWith(ReleaseChecks.QuotaDeferredPrefix, StringComparison.Ordinal) =>
                        ("GitHub rate limit", Muted),
                    _ when reason.StartsWith("Newer GitHub release ", StringComparison.Ordinal) =>
                        ("Update source unknown", Pending),
                    _ => ("Unable to verify", ReleaseChecks.IsDiscoveryStatus(reason) ? Muted : ErrorColor)
                };
            }

            releases.TryGetValue(row, out var release);
            if (sources.TryGetValue(row, out var source))
            {
                if (source.InstalledPrereleaseOnly) return ("Prerelease installed", Muted);
                if (source.CatalogVersion != null)
                {
                    var catalog = ModVersion.Parse(source.CatalogVersion);
                    if (catalog == null) return ("Update source unknown", Pending);
                    if (release?.Status == ReleaseStatus.Available && catalog > installed)
                        return ("Update Available", UpdateBlue);
                    if (source.GitHubConfirmsCurrent) return ("Up to date", SuccessColor);
                    return release?.Status == ReleaseStatus.Current && catalog == installed
                        ? ("Up to date", SuccessColor) : ("Unable to verify", Muted);
                }
                if (source.Assets is { Count: > 0 })
                {
                    if (release?.Status == ReleaseStatus.Available) return ("Update Available", UpdateBlue);
                    if (release?.Status == ReleaseStatus.Current &&
                        source.Assets.Exists(asset => ModVersion.Parse(asset.Version) == installed))
                        return ("Up to date", SuccessColor);
                }
                return ("Unable to verify", Muted);
            }
            if (checkedWithoutSource.Contains(row)) return ("Unable to verify", Muted);
            if (!automaticUpdateChecks) return ("Checks off", Muted);
            if (!includeDisabledMods && row.State == ModState.Disabled) return ("Disabled mod not checked", Muted);
            return ("Not checked", Muted);
        }

        private bool DrawOperation(ModRow row, ReleaseInfo release, Rect area)
        {
            if (HasQueuedRepair(row))
            {
                if (DrawPendingAction(area, "Repair")) CancelPackageRepair(row);
                return true;
            }
            var replacement = newInstalls.Find(candidate => candidate.ReplacedDependency == row);
            if (replacement.Path != null)
            {
                if (DrawPendingAction(area, "Update")) CancelInstall(replacement);
                return true;
            }
            if (row.State == ModState.PendingRestart)
            {
                var item = newInstalls.Find(candidate => SameName(candidate.File, row.File));
                if (item.Path == null) return false;
                if (DrawPendingAction(area, item.Origin == "Local backup" ? "Restore" : "Install"))
                    CancelInstall(item);
                return true;
            }
            if (IsRemovalQueued(row))
            {
                if (DrawPendingAction(area, "Uninstall")) CancelRemoval(row);
                return true;
            }
            if (transfers.TryGetValue(row, out var transfer))
            {
                if (IsRowTransferring(row, "Update"))
                {
                    var preparation = TransferPreparation(row);
                    var button = new Rect(area.xMax - 108, area.y, 108, area.height);
                    DrawPreparationActions(button, RowDownloadPercent(row), preparation, area.x);
                    Control(button, "Update", UpdateBlue, busy: true, size: 17);
                    return true;
                }
                switch (transfer.Phase)
                {
                    case TransferPhase.Downloading:
                        bool known = transfer.Total > 0;
                        float ratio = known ? Mathf.Clamp01((float)transfer.Received / transfer.Total.Value) : 0;
                        string label = transfer.Received < 0 ? "Preparing..." : known ? $"Downloading {ratio:P0}" : "Downloading...";
                        DrawInlineStatus(ref area, label, Ink);
                        if (transfer.Received < 0) break;
                        DrawInlineStatus(ref area,
                            $"{Size(Math.Max(0, transfer.Received))} / {(known ? Size(transfer.Total.Value) : "Unknown")}", Muted);
                        DrawDownloadBar(new Rect(area.x, area.center.y - 2, Mathf.Min(100, area.width), 4), known, ratio);
                        break;
                    case TransferPhase.Verifying:
                        DrawInlineStatus(ref area, "Verifying...", Muted);
                        break;
                    case TransferPhase.Ready:
                        if (DrawPendingAction(area, transferKinds[row])) CancelTransfer(row);
                        break;
                    case TransferPhase.Failed:
                        bool canRetry = attempts.ContainsKey(row);
                        DrawInlineStatus(ref area, "Transfer failed", ErrorColor, canRetry ? 278 : 202);
                        if (Control(TakeInlineSpace(ref area, 104), "View error", ErrorColor, MainControlsEnabled, size: 17))
                            failedDetails = row;
                        if (canRetry && Control(TakeInlineSpace(ref area, 66), "Retry", Ink, MainControlsEnabled, size: 17))
                            RetryTransfer(row);
                        if (Control(TakeInlineSpace(ref area, 82), "Dismiss", RemoveColor, MainControlsEnabled, size: 17, destructive: true))
                        {
                            transfers.Remove(row);
                            attempts.Remove(row);
                            reinstallMessages.Remove(row);
                            fileMessages.Remove(row);
                        }
                        break;
                }
                return true;
            }

            if (row.PackageIntegrity?.CanRepair == true)
            {
                DrawInlineStatus(ref area, row.PackageIntegrity.Label, Pending);
            }
            else if (rowMessages.TryGetValue(row, out var message))
                DrawInlineStatus(ref area, message, ErrorColor);
            else if (IsPendingPreview(row) || QueuedDependencyEnable(row) || QueuedRemovalDisable(row))
            {
                if (DrawPendingAction(area, VisualEnabled(row) ? "Enable" : "Disable"))
                    CancelActivation(row);
            }
            else if (CanReviewDetectedUpdate(row) ||
                release?.Status == ReleaseStatus.Available && (CanUpdateAll(row) || CanVerifyManagerUpdate(row)))
            {
                DrawInlineStatus(ref area, "Update Available", UpdateBlue, 118);
                if (Control(TakeInlineSpace(ref area, 108), "Update", UpdateBlue, CanManage(row) && MainControlsEnabled,
                    size: 17, icon: downloadIcon))
                    BeginTransfer(row, Latest(row), false);
            }
            else return false;
            return true;
        }

        private bool DrawPendingAction(Rect area, string action)
        {
            DrawInlineStatus(ref area, PendingLabel(action), Pending, 78);
            return Control(TakeInlineSpace(ref area, 70), "Cancel", RemoveColor, MainControlsEnabled, size: 17, destructive: true);
        }

        private GUIStyle inlineStatusStyle;

        private void DrawInlineStatus(ref Rect area, string text, Color color, float reserve = 0)
        {
            var bounds = TakeInlineStatusSpace(ref area, text, reserve, out float desired);
            inlineStatusStyle.normal.textColor = color;
            GUI.Label(bounds, text, inlineStatusStyle);
            if (desired > bounds.width && bounds.Contains(Event.current.mousePosition)) hoverExplanation = text;
        }

        private Rect TakeInlineStatusSpace(ref Rect area, string text, float reserve, out float desired)
        {
            inlineStatusStyle ??= new GUIStyle(LabelStyle(17, false, TextAnchor.MiddleLeft)) { wordWrap = false };
            noteMeasure.text = text;
            desired = inlineStatusStyle.CalcSize(noteMeasure).x + 1;
            return TakeInlineSpace(ref area, Mathf.Min(desired, Mathf.Max(0, area.width - reserve)));
        }

        private static Rect TakeInlineSpace(ref Rect area, float width)
        {
            width = Mathf.Min(width, area.width);
            var slot = new Rect(area.x, area.y, width, area.height);
            float used = Mathf.Min(area.width, width + 8);
            area = new Rect(area.x + used, area.y, area.width - used, area.height);
            return slot;
        }

        private static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" :
            bytes < 1048576 ? $"{bytes / 1024d:0.#} KB" : $"{bytes / 1048576d:0.#} MB";

        private void OpenHistory(ModRow row, Vector2 anchor)
        {
            history = row;
            connectionRow = null;
            confirmRemoval = null;
            LoadHistory(row);
            remoteHistoryLoading = default;
            remoteHistoryRow = null;
            LoadCatalogReleaseHistory(row);
            historyAnchor = anchor;
            historyScroll = Vector2.zero;
            versionScroll = Vector2.zero;
            historyVersions = null;
        }

        private const float HistoryRowHeight = 42;
        private const float HistoryChrome = 73;
        private ModRow historyFallbackRow;
        private VersionItem[] historyFallback;

        private VersionItem[] HistoryItems(ModRow row)
        {
            if (CanManage(row) && historyVersions != null) return historyVersions;
            if (releases.TryGetValue(row, out var info) && info.Versions.Length > 0) return info.Versions;
            if (historyFallbackRow != row)
            {
                historyFallbackRow = row;
                historyFallback = new[] { new VersionItem(row.Version, "", true, false) };
            }
            return historyFallback;
        }

        private float HistoryFooterHeight(ModRow row) => !IsManager(row) && (row.ManagedFlatPackage || row.HasGeneratedComponents || CanManage(row)) ? 60 : 12;

        private LoadingState VersionListState(ModRow row, int count)
        {
            if (historyLoadingRow == row && historyLoading.Phase != LoadingPhase.Ready) return historyLoading;
            if (remoteHistoryRow == row && count <= 1) return remoteHistoryLoading;
            return default;
        }

        private float VersionListHeight(ModRow row, int count) =>
            VersionListState(row, count).Phase is LoadingPhase.Pending or LoadingPhase.Empty or LoadingPhase.Failed ? 70 :
            Mathf.Min(5, count) * HistoryRowHeight;

        private float HistoryContentHeight(ModRow row, int versionCount)
        {
            float details = measuredHistory == row ? measuredDetailsHeight : 680 + 24 * DetailDependencyCount(row);
            float reinstall = reinstallMessages.ContainsKey(row) ? 48 : 0;
            float manual = !IsManager(row) && CanManage(row) ? (fileMessages.ContainsKey(row) ? 103 : 53) : 0;
            return details + reinstall + manual + VersionListHeight(row, versionCount);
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
            bool hasFileMessage = fileMessages.TryGetValue(row, out var fileMessage);
            float footer = HistoryFooterHeight(row);
            var viewport = new Rect(popup.x + 20, popup.y + 67, popup.width - 40, Mathf.Max(1, popup.height - HistoryChrome - footer));
            float contentHeight = HistoryContentHeight(row, versions.Length);
            float versionHeight = VersionListHeight(row, versions.Length);
            historyScroll.y = Mathf.Clamp(historyScroll.y, 0, Mathf.Max(0, contentHeight - viewport.height));
            historyScroll = BeginSmoothScrollView(ScrollSurface.ModDetails, viewport, historyScroll,
                new Rect(0, 0, viewport.width - 16, contentHeight), false, false);
            try
            {
                float versionStart = DrawModDetails(row, viewport.width);
                measuredHistory = row;
                measuredDetailsHeight = versionStart;
                if (reinstallMessages.TryGetValue(row, out var reinstallMessage))
                {
                    DrawMessage(new Rect(6, versionStart, viewport.width - 30, 46), reinstallMessage);
                    versionStart += 48;
                }
                var versionView = new Rect(0, versionStart, viewport.width - 18, versionHeight);
                if (!DrawLoadingState(versionView, VersionListState(row, versions.Length), "Loading version history...",
                    "No versions found.", "Could not load version history.", showAnimation: !ConnectionLoading(row) && !DependencyDetailsPending))
                {
                versionScroll = BeginSmoothScrollView(ScrollSurface.VersionHistory, versionView, versionScroll,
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
                    float labelsRight = versionView.width - 16;
                    if (item.Installed && !IsManager(row) && CanManage(row) && displayedOptions.Repository != null)
                    {
                        var reinstall = HistoryActionRect(viewport.width, y + 4);
                        labelsRight = reinstall.xMin - 8;
                        bool verified = ReinstallAsset(row).Digest != null;
                        bool checking = checkingReinstall.TryGetValue(row, out var preparation);
                        bool reinstallBusy = checking || IsRowTransferring(row, "Reinstall");
                        if (reinstallBusy)
                        {
                            var left = DrawPreparationActions(reinstall,
                                checking ? DownloadInactive : RowDownloadPercent(row),
                                checking ? preparation : TransferPreparation(row), 106);
                            labelsRight = Mathf.Min(labelsRight, left.xMin - 8);
                        }
                        if (Control(reinstall, "Reinstall from GitHub", Green,
                            !Busy(row) && !IsRowPendingRestart(row), primary: true, busy: reinstallBusy)) Reinstall(row);
                        if (!verified)
                            if (reinstall.Contains(Event.current.mousePosition))
                                hoverExplanation = sourceErrors.TryGetValue(row, out string reason) ? reason :
                                    "Verify the installed version against GitHub before reinstalling.";
                    }
                    else if (!item.Installed && !item.LocalBackup.HasValue && item.Latest && item.Version == Latest(row) &&
                        sources.TryGetValue(row, out var catalogSource) && catalogSource.CatalogDiscovery.HasValue &&
                        (CanUpdateAll(row) || IsRowTransferring(row, "Update")))
                    {
                        var update = new Rect(viewport.width - 161, y + 4, 108, 34);
                        labelsRight = update.xMin - 8;
                        bool updating = IsRowTransferring(row, "Update");
                        if (updating)
                        {
                            var left = DrawPreparationActions(update, RowDownloadPercent(row), TransferPreparation(row), 106);
                            labelsRight = Mathf.Min(labelsRight, left.xMin - 8);
                        }
                        if (Control(update, "Update", UpdateBlue, primary: true, busy: updating))
                            BeginTransfer(row, item.Version, false);
                    }
                    else if (!item.Installed)
                    {
                        var restore = new Rect(viewport.width - 161, y + 4, 108, 34);
                        labelsRight = restore.xMin - 8;
                        if (!IsManager(row) && CanManage(row) && !IsRowPendingRestart(row) && activeTransfer == null && historyVersions != null && (item.LocalBackup.HasValue || CanDownload(row, item.Version)))
                        {

                            if (Control(restore, "Restore", Green, primary: true))
                            {
                                BeginTransfer(row, item.Version, true, item.LocalBackup);

                            }
                        }
                        else DisabledControl(restore, "Restore", 17);
                    }
                    DrawHistoryRowLabels(item, source, y, labelsRight);
                    Rule(6, y + HistoryRowHeight - 1, viewport.width - 42);
                }
                }
                finally { EndSmoothScrollView(); }
                }
                if (canUpdate && !IsManager(row))
                {
                    float y = versionStart + versionHeight + 8;
                    Rule(6, y, viewport.width - 42);
                    y += 9;
                    Text(new Rect(6, y, viewport.width - 254, 34), "Manual update", 17, Muted);
                    if (Control(HistoryActionRect(viewport.width, y), picking ? "Selecting..." : "Update from File", Ink,
                        !picking && !IsRowPendingRestart(row) && !Busy(row)))
                        BeginManual(row, null);
                    if (hasFileMessage)
                    {
                        var resultArea = new Rect(6, y + 36, viewport.width - 42, 44);
                        if (staged.ContainsKey(row)) PendingText(resultArea, "Update");
                        else DrawMessage(resultArea, fileMessage);
                    }
                }
            }
            finally { EndSmoothScrollView(); }
            DrawRemove(row, popup);
        }

        private void DrawHistoryRowLabels(VersionItem item, string source, float y, float right)
        {
            var area = new Rect(6, y, Mathf.Max(0, right - 6), HistoryRowHeight);
            var style = LabelStyle(17, false, TextAnchor.MiddleLeft);
            noteMeasure.text = source;
            float reserve = Mathf.Min(style.CalcSize(noteMeasure).x, area.width * .4f) + 8;
            float available = Mathf.Max(0, area.width - reserve);
            string text = item.Label;
            noteMeasure.text = text;
            if (style.CalcSize(noteMeasure).x > available && item.WrappedLabel != item.Label)
            {
                text = item.WrappedLabel;
                style = LabelStyle(15, false, TextAnchor.MiddleLeft);
                noteMeasure.text = text;
            }
            float desired = style.CalcSize(noteMeasure).x + 1;
            var label = TakeInlineSpace(ref area, Mathf.Min(desired, available));
            style.normal.textColor = Ink;
            GUI.Label(label, text, style);
            if (desired > label.width && label.Contains(Event.current.mousePosition)) hoverExplanation = item.Label;
            DrawInlineStatus(ref area, source, Muted);
        }

        private bool IsRowTransferring(ModRow row, string operation) =>
            preparingTransferRow == row && Busy(row) && transferKinds.TryGetValue(row, out var kind) && kind == operation;

        private int RowDownloadPercent(ModRow row) =>
            transfers.TryGetValue(row, out var transfer) && transfer.Phase == TransferPhase.Downloading && transfer.Received >= 0
                ? DownloadPercent(transfer.Received, transfer.Total) : DownloadInactive;

        private static Rect HistoryActionRect(float width, float y) => new(width - 243, y, 190, 34);

        private bool IsPendingPreview(ModRow row) =>
            toggles.TryGetValue(row, out var motion) && motion.Target != IsEnabled(row);


        private bool ActionPill(Rect rect, string label, bool outlined)
        {
            Rounded(rect, outlined && MainControlsEnabled && rect.Contains(Event.current.mousePosition) ? Palette.Hover : ChipColor,
                outlined ? Border : ChipColor, 12);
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
            DrawSwitch(track, position, locked);
            if (locked)
            {
                Icon(lockIcon, new Rect(track.x + 9, track.center.y - 8, 16, 16), Ink);
                GUI.Label(track, new GUIContent("", "TLD Mod Manager stays enabled"));
                return;
            }

            string help = preview ? "Cancel the queued switch change" : "Apply when the game closes";
            if (!CanMoveActivation(row)) { GUI.Label(track, new GUIContent("", row.Path != null && string.Equals(System.IO.Path.GetDirectoryName(row.Path), MelonLoader.Utils.MelonEnvironment.PluginsDirectory, StringComparison.OrdinalIgnoreCase) ? "Early-load plugins are managed outside Mod Manager" : "Package management is unavailable for this mod")); return; }
            if (MainControlsEnabled && Click(track, help))
            {
                if (preview) CancelActivation(row);
                else PreviewToggle(row);
            }
        }

        private void PreviewToggle(ModRow row) => PlanActivation(row);

        private void DisabledControl(Rect rect, string text, int size = 13)
        {
            Rounded(rect, ChipColor, Palette.UnavailableBorder, 12);
            Text(rect, text, size, Muted, alignment: TextAnchor.MiddleCenter);
            GUI.Label(rect, new GUIContent("", "Unavailable in this preview"));
        }

        private static bool Click(Rect rect, string tooltip) => GUI.Button(rect, new GUIContent("", tooltip), GUIStyle.none);

        private GUIStyle LabelStyle(int size, bool bold, TextAnchor alignment, bool? wordWrap = null)
        {
            if (labels.TryGetValue((size, bold, alignment, wordWrap), out var style)) return style;
            var font = bold ? semiboldFont : regularFont;
            style = new GUIStyle(GUI.skin.label)
            {
                font = font,
                fontSize = size, fontStyle = bold && !font ? FontStyle.Bold : FontStyle.Normal,
                alignment = alignment, clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0)
            };
            if (wordWrap.HasValue) style.wordWrap = wordWrap.Value;
            labels.Add((size, bold, alignment, wordWrap), style);
            return style;
        }

        private void Text(Rect rect, string value, int size, Color color, bool bold = false, TextAnchor alignment = TextAnchor.MiddleLeft,
            bool? wordWrap = null)
        {
            var style = LabelStyle(size, bold, alignment, wordWrap);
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

        private static void Rounded(Rect rect, Color color, Color? border = null, float radius = 8, float? borderWidth = null)
        {
            var texture = Texture2D.whiteTexture;
            if (border.HasValue)
            {
                GUI.DrawTexture(rect, texture, ScaleMode.StretchToFill, true, 0, border.Value, 0, radius);
                float inset = borderWidth ?? 1;
                rect = Rect.MinMaxRect(rect.xMin + inset, rect.yMin + inset, rect.xMax - inset, rect.yMax - inset);
                if (borderWidth.HasValue) radius = Mathf.Max(0, radius - inset);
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
            bellIcon = LoadIcon("bell", "Manager");
            treeIcon = LoadIcon("trees", "Manager");
            newsIcon = LoadIcon("spark", "Manager");
            categoryChevron = LoadIcon("chevron-down");
            categoryIcons = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
            foreach (string name in InstalledCategories.IconNames)
                categoryIcons.Add(name, LoadIcon(name, "Manager"));
            addMenuIcons = new[] { LoadIcon("folder-open"), LoadIcon("github"), LoadIcon("search"), LoadIcon("archive-restore") };
            addMenuChevron = LoadIcon("chevron-right");
            addMenuClose = LoadIcon("x");
            warningIcon = LoadIcon("dialog-warning");
            shieldIcon = LoadIcon("dialog-shield");
            errorIcon = LoadIcon("dialog-error");
            navigationBackIcon = LoadIcon("arrow-left");
            scrollTrack = new GUIStyle(GUIStyle.none) { fixedWidth = 6 };
            scrollThumb = new GUIStyle(GUIStyle.none) { fixedWidth = 6, fixedHeight = 15 };
            scrollTrack.normal.background = Solid(Color.clear);
            scrollThumb.normal.background = Solid(Palette.Scrollbar);
            scrollbarColorReady = true;
            InitializeGlobalPresentation();
        }

        private static Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1);
            texture.SetPixel(0, 0, color);
            texture.Apply();
            return texture;
        }

        private static Texture2D LoadIcon(string name, string resource = "Lucide")
        {
            using var stream = typeof(ManagerMod).Assembly.GetManifestResourceStream($"{resource}.{name}.png");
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
