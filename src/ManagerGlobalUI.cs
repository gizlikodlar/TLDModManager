using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using UnityEngine;

namespace TldModManager
{
    internal sealed class LocalChangelog
    {
        public LocalChangelog() { }
        public ReleaseNote Current { get; set; }
        public ReleaseNote[] Previous { get; set; } = Array.Empty<ReleaseNote>();

        internal static LocalChangelog Load()
        {
            using var stream = typeof(ManagerMod).Assembly.GetManifestResourceStream("Manager.Changelog.json");
            return JsonSerializer.Deserialize<LocalChangelog>(stream);
        }
    }

    internal sealed class ReleaseNote
    {
        public ReleaseNote() { }
        public string Version { get; set; }
        public string Title { get; set; }
        public ReleaseNoteItem[] Items { get; set; } = Array.Empty<ReleaseNoteItem>();
    }

    internal sealed class ReleaseNoteItem
    {
        public ReleaseNoteItem() { }
        public string Title { get; set; }
        public string Body { get; set; }
    }

    public sealed partial class ManagerMod
    {
        private enum GlobalPage { Closed, Settings, News, Notifications, GitHub }
        private enum SettingsSection { UpdateChecks, GitHubQuota, ColorTheme, Notifications, Effects, About }
        private GlobalPage globalPage;
        private SettingsSection settingsSection;
        private Texture2D treeIcon, newsIcon, categoryChevron;
        private string versionLabel;
        private bool unreadNews;
        private LocalChangelog changelog;
        private UpdatePreferences settingsDraft;
        private string settingsError;
        private bool resetToastOnApply;
        private bool previousNews;
        private Vector2 globalScroll;
        private GUIStyle wrappedNoteStyle;
        private GUIStyle wrappedSettingTitleStyle;
        private readonly Dictionary<ReleaseNoteItem, float> newsItemHeights = new();
        private float measuredNewsWidth;
        private const string IntervalDescription =
            "Every main menu entry checks whenever you reach the main menu.\n" +
            "With 1 hour selected, a menu entry checks only after an hour has passed since the last check.\n" +
            "Waiting in the menu or playing does not start another check.";
        private static readonly string[] IntervalLabels =
            { "Every main menu entry", "5 minutes", "15 minutes", "30 minutes", "1 hour", "3 hours", "6 hours", "12 hours", "24 hours" };
        private static string SeenVersionPath => Path.Combine(DllPackage.Root, "LastReadChangelog.txt");

        private void InitializeGlobalPresentation()
        {
            string version = Info?.Version ??
                typeof(ManagerMod).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            versionLabel = "v" + version;
            aboutVersionLabel = "Version " + version;
            try { unreadNews = !File.Exists(SeenVersionPath) || File.ReadAllText(SeenVersionPath).Trim() != versionLabel; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { unreadNews = true; }
        }

        private void OpenGlobalPage(GlobalPage page)
        {
            globalPage = page;
            repositoryField = 0;
            installedMenu = InstalledMenu.Closed;
            globalScroll = default;
            if (page == GlobalPage.Notifications) { notificationScroll = default; return; }
            if (page == GlobalPage.GitHub) { RefreshGitHubAccountQuota(); return; }
            if (page == GlobalPage.Settings)
            {
                settingsSection = SettingsSection.UpdateChecks;
                settingsDraft = preferences;
                settingsError = null;
                resetToastOnApply = false;
                editingCustomTheme = false;
                themeHexDraft = null;
                packedThemeDraft = null;
                expandedThemeColor = -1;
                return;
            }

            changelog ??= LocalChangelog.Load();
            previousNews = false;
            if (!unreadNews) return;
            unreadNews = false;
            try { UpdatePreferences.WriteAtomically(SeenVersionPath, versionLabel); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { LoggerInstance.Warning("Could not save the read release version: " + error.Message); }
        }

        private void CloseGlobalPage()
        {
            globalPage = GlobalPage.Closed;
            installedMenu = InstalledMenu.Closed;
            if (repositoryField == InstalledSearchField || repositoryField >= CustomHexField) repositoryField = 0;
        }

        private void DrawGlobalPage()
        {
            if (globalPage == GlobalPage.Notifications) { DrawNotifications(); return; }
            if (globalPage == GlobalPage.GitHub) { DrawGitHubAccount(); return; }
            drawingSettings = globalPage == GlobalPage.Settings;
            try { DrawGlobalPageContents(); }
            finally { drawingSettings = false; }
        }

        private void DrawGlobalPageContents()
        {
            bool news = globalPage == GlobalPage.News;
            string title = news ? "What's New" : "Global Settings";
            Rect popup = DialogBounds(news ? 700 : settingsSection == SettingsSection.About ? 920 : 710);
            DrawModalSurface(popup, title, 16);
            float x = popup.x + 26, width = popup.width - 52;
            if (CloseButton(popup)) { CloseGlobalPage(); return; }
            if (news)
            {
                Icon(newsIcon, new Rect(x, popup.y + 20, 26, 26), Green);
                Text(new Rect(x + 40, popup.y + 10, width - 90, 48), title, 29, Ink, true);
                Rule(x, popup.y + 66, width);
                DrawNews(popup, x, width);
                return;
            }
            Icon(settingsIcon, new Rect(x, popup.y + 16, 21, 21), Green);
            Text(new Rect(x + 31, popup.y + 7, width - 90, 40), title, 21, Ink, true);
            Rule(x, popup.y + 53, width);
            DrawGlobalSettings(popup, x, width);
        }

        private void DrawGlobalSettings(Rect popup, float x, float width)
        {
            const float gap = 38;
            const float footerHeight = 98;
            const float buttonHeight = 44;
            float sidebarWidth = (width - gap) * .236f;
            float top = popup.y + 72;
            float footerTop = popup.yMax - footerHeight;
            float height = footerTop - top - 12;
            SettingsSectionButton(new Rect(x, top, sidebarWidth, 40), "Update Checks", SettingsSection.UpdateChecks);
            SettingsSectionButton(new Rect(x, top + 48, sidebarWidth, 40), "GitHub API Quota", SettingsSection.GitHubQuota);
            SettingsSectionButton(new Rect(x, top + 96, sidebarWidth, 40), "Color Theme", SettingsSection.ColorTheme);
            SettingsSectionButton(new Rect(x, top + 144, sidebarWidth, 40), "Notifications", SettingsSection.Notifications);
            SettingsSectionButton(new Rect(x, top + 192, sidebarWidth, 40), "Effects", SettingsSection.Effects);
            SettingsSectionButton(new Rect(x, top + 240, sidebarWidth, 40), "About", SettingsSection.About);
            Rounded(new Rect(x + sidebarWidth + gap / 2, top, 1, height), Border, radius: 0);
            var view = new Rect(x + sidebarWidth + gap, top, width - sidebarWidth - gap, height);
            if (settingsSection == SettingsSection.UpdateChecks) DrawUpdateSettings(view);
            else if (settingsSection == SettingsSection.GitHubQuota) DrawGitHubQuota(view);
            else if (settingsSection == SettingsSection.Notifications)
            {
                Text(new Rect(view.x, view.y, view.width, 40), "Toast Notifications", 21, Ink, true);
                Note(new Rect(view.x, view.y + 45, view.width, 54), "Show brief alerts in the main menu. All notifications stay available in the Notification Center.", Muted);
                if (Control(new Rect(view.x, view.y + 108, 105, 40),
                    Notifications.Toasts || resetToastOnApply ? "On" : "Off", Green, primary: true))
                {
                    if (resetToastOnApply) resetToastOnApply = false;
                    else
                    {
                        Notifications.SetToasts(!Notifications.Toasts);
                        SaveNotifications();
                    }
                }
            }
            else if (settingsSection == SettingsSection.Effects)
            {
                Text(new Rect(view.x, view.y, view.width, 40), "Holiday Snow Effect", 21, Ink, true);
                Note(new Rect(view.x, view.y + 45, view.width, 54), "Show light snowfall behind the Mods panel controls.", Muted);
                var track = new Rect(view.x, view.y + 108, 60, 33);
                DrawSwitch(track, settingsDraft.HolidaySnowEffect ? 1 : 0);
                string hint = settingsDraft.HolidaySnowEffect ? "Turn holiday snow off" : "Turn holiday snow on";
                if (Click(track, hint))
                    settingsDraft = settingsDraft with { HolidaySnowEffect = !settingsDraft.HolidaySnowEffect };
            }
            else if (settingsSection == SettingsSection.About) DrawAbout(view);
            else DrawThemeSettings(view);

            Rule(x, footerTop, width);
            float y = footerTop + (footerHeight - buttonHeight) / 2;
            if (settingsError == null && Control(new Rect(x, y, 172, buttonHeight), "Reset to Default", Ink,
                size: 17))
            {
                settingsDraft = UpdatePreferences.Default with { CustomPaletteHex = settingsDraft.CustomPaletteHex };
                themeHexDraft = null;
                packedThemeDraft = null;
                editingCustomTheme = false;
                repositoryField = 0;
                resetToastOnApply = !Notifications.Toasts;
            }
            bool invalidTheme = settingsDraft.Palette == PaletteChoice.Custom && themeHexDraft != null && packedThemeDraft == null;
            var values = settingsDraft with { CustomPaletteHex = packedThemeDraft ?? settingsDraft.CustomPaletteHex };
            string errorMessage = invalidTheme ? "Enter a valid HEX code for every color." : settingsError;
            if (errorMessage != null) Note(new Rect(x, y, width - 280, buttonHeight), errorMessage, ErrorColor);
            if (Control(new Rect(x + width - 262, y, 118, buttonHeight), "Cancel", Ink)) { CloseGlobalPage(); return; }
            if (!Control(new Rect(x + width - 132, y, 132, buttonHeight), "Apply", Green,
                !invalidTheme && (values != preferences || resetToastOnApply || settingsError != null), primary: true)) return;
            try
            {
                SavePreferences(values);
                if (resetToastOnApply)
                {
                    Notifications.SetToasts(true);
                    SaveNotifications();
                }
                CloseGlobalPage();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { settingsError = "Could not save settings."; LoggerInstance.Warning(error.Message); }
        }

        private void SettingsSectionButton(Rect area, string title, SettingsSection section)
        {
            bool active = settingsSection == section;
            if (active || area.Contains(Event.current.mousePosition))
                Rounded(area, active ? Palette.AccentFill : Palette.Hover, active ? Green : Border, 7);
            Text(new Rect(area.x + 13, area.y, area.width - 26, area.height), title, 18, active ? Ink : Muted, active);
            if (Click(area, title) && !active)
            {
                settingsSection = section;
                globalScroll = default;
                repositoryField = 0;
            }
        }

        private void DrawUpdateSettings(Rect view)
        {
            const string automaticHelp = "Checks for mod updates when you enter the main menu. Turn this off to check manually from the Mods panel.";
            const string disabledHelp = "Include disabled mods in automatic checks. Manual checks always include them.";
            const string automaticTitle = "Automatic Update Checks";
            const string intervalTitle = "Minimum Time Between Automatic Checks";
            const string disabledTitle = "Include Disabled Mods";
            const float automaticTop = 57;
            const float textGap = 7;
            const float gap = 8;
            const float intervalPitch = 42;
            const int columns = 4;
            float width = view.width - 22;
            float toggleTextWidth = width - 83;
            var heading = wrappedSettingTitleStyle ??=
                new GUIStyle(LabelStyle(21, true, TextAnchor.UpperLeft)) { wordWrap = true };
            float automaticTitleHeight = Mathf.Max(28, NoteHeight(automaticTitle, toggleTextWidth, heading));
            float automaticNote = automaticTop + automaticTitleHeight + textGap;
            float automaticHeight = NoteHeight(automaticHelp, toggleTextWidth);
            float intervalTop = automaticNote + automaticHeight + 34;
            float intervalTitleHeight = NoteHeight(intervalTitle, width, heading);
            float intervalNote = intervalTop + intervalTitleHeight + textGap;
            float intervalHeight = NoteHeight(IntervalDescription, width);
            float intervalGrid = intervalNote + intervalHeight + 15;
            int intervalRows = 1 + (IntervalLabels.Length - 1 + columns - 1) / columns;
            float disabledTop = intervalGrid + intervalRows * intervalPitch + 24;
            float disabledTitleHeight = Mathf.Max(28, NoteHeight(disabledTitle, toggleTextWidth, heading));
            float disabledNote = disabledTop + disabledTitleHeight + textGap;
            float disabledHeight = NoteHeight(disabledHelp, toggleTextWidth);

            globalScroll = BeginSmoothScrollView(ScrollSurface.Global, view, globalScroll,
                new Rect(0, 0, width, disabledNote + disabledHeight + 12));
            try
            {
                Text(new Rect(0, 0, width, 38), "Update Checks", 29, Ink, true);
                Rule(0, 46, width);
                if (SettingsToggle(automaticTop, width, automaticTitleHeight, automaticTitle, settingsDraft.Automatic, heading))
                    settingsDraft = settingsDraft with { Automatic = !settingsDraft.Automatic };
                Note(new Rect(0, automaticNote, toggleTextWidth, automaticHeight), automaticHelp, Muted);

                Rule(0, intervalTop - 12, width);
                Note(new Rect(0, intervalTop, width, intervalTitleHeight), intervalTitle, Ink, heading);
                Note(new Rect(0, intervalNote, width, intervalHeight), IntervalDescription, Muted);
                float cell = (width - gap * (columns - 1)) / columns;
                for (int i = 0; i < IntervalLabels.Length; i++)
                {
                    int option = i - 1;
                    var area = i == 0
                        ? new Rect(0, intervalGrid, width, 34)
                        : new Rect(option % columns * (cell + gap), intervalGrid + (1 + option / columns) * intervalPitch, cell, 34);
                    bool selected = (int)settingsDraft.Interval == i;
                    if (Control(area, IntervalLabels[i], Ink, selected: selected, size: 17, primary: selected))
                        settingsDraft = settingsDraft with { Interval = (AutomaticCheckInterval)i };
                }

                Rule(0, disabledTop - 12, width);
                if (SettingsToggle(disabledTop, width, disabledTitleHeight, disabledTitle, settingsDraft.IncludeDisabled, heading))
                    settingsDraft = settingsDraft with { IncludeDisabled = !settingsDraft.IncludeDisabled };
                Note(new Rect(0, disabledNote, toggleTextWidth, disabledHeight), disabledHelp, Muted);
            }
            finally { EndSmoothScrollView(); }
        }

        private void DrawGitHubQuota(Rect view)
        {
            float x = view.x, y = view.y, width = view.width - 22;
            Text(new Rect(x, y, width, 38), "GitHub API Quota", 29, Ink, true);
            Rule(x, y + 46, width);
            var quota = DllPackage.QuotaSnapshot();
            QuotaRow(61, "Remaining Requests", quota.Remaining?.ToString() ?? "Unknown", Ink);
            QuotaRow(101, "Request Limit", quota.Limit?.ToString() ?? "Unknown", Ink);
            QuotaRow(141, "Rate Limit Reset", quota.Reset?.ToLocalTime().ToString("g") ?? "Unknown", Ink);
            QuotaRow(181, "Cooldown", quota.WaitUntil is DateTimeOffset until
                ? $"Waiting until {until.ToLocalTime():g}" : "No active cooldown", quota.WaitUntil.HasValue ? Pending : Ink);
            QuotaRow(221, "Used Requests", quota.Used?.ToString() ?? "Unknown", Ink);

            void QuotaRow(float offset, string label, string value, Color color)
            {
                Text(new Rect(x, y + offset, width * .46f, 34), label, 18, Muted);
                Text(new Rect(x + width * .47f, y + offset, width * .53f, 34), value, 18, color,
                    alignment: TextAnchor.MiddleRight);
                Rule(x, y + offset + 36, width);
            }
        }

        private bool SettingsToggle(float y, float width, float height, string title, bool enabled, GUIStyle heading)
        {
            Note(new Rect(0, y, width - 83, height), title, Ink, heading);
            var track = new Rect(width - 59, y + 1, 59, 26);
            Rounded(track, enabled ? Palette.Enabled : Palette.Disabled, radius: 13);
            Rounded(new Rect(track.x + (enabled ? 34 : 4), track.y + 3, 20, 20), Ink, radius: 10);
            return Click(new Rect(0, y, width, height), title);
        }

        private void DrawNews(Rect popup, float x, float width)
        {
            float y = popup.y + 81;
            var view = new Rect(x, y, width, popup.yMax - y - 71);
            float innerWidth = width - 18;
            if (measuredNewsWidth != innerWidth)
            {
                measuredNewsWidth = innerWidth;
                newsItemHeights.Clear();
            }
            float contentHeight = NewsHeight(changelog.Current, innerWidth);
            if (previousNews)
                foreach (var entry in changelog.Previous) contentHeight += NewsHeight(entry, innerWidth);
            globalScroll = BeginSmoothScrollView(ScrollSurface.Global, view, globalScroll, new Rect(0, 0, innerWidth, contentHeight));
            try
            {
                float top = DrawNewsRelease(changelog.Current, versionLabel, 0, innerWidth);
                if (previousNews)
                    foreach (var entry in changelog.Previous) top = DrawNewsRelease(entry, entry.Version, top, innerWidth);
            }
            finally { EndSmoothScrollView(); }
            Rule(x, popup.yMax - 64, width);
            if (Control(new Rect(x, popup.yMax - 54, width, 38),
                previousNews ? "Hide previous releases" : "View previous releases", Ink))
            {
                previousNews = !previousNews;
                globalScroll.y = previousNews ? NewsHeight(changelog.Current, innerWidth) : 0;
            }
        }

        private float NewsHeight(ReleaseNote release, float width)
        {
            float height = 74;
            foreach (var item in release.Items) height += 43 + NewsItemHeight(item, width);
            return height;
        }

        private float DrawNewsRelease(ReleaseNote release, string version, float y, float width)
        {
            Text(new Rect(0, y, width, 36), version, 26, Ink, true);
            Text(new Rect(0, y + 37, width, 26), release.Title, 20, Muted);
            y += 74;
            foreach (var item in release.Items)
            {
                Rounded(new Rect(5, y + 10, 7, 7), Green, radius: 4);
                Text(new Rect(27, y, width - 42, 28), item.Title, 21, Ink, true);
                float height = NewsItemHeight(item, width);
                Note(new Rect(27, y + 30, width - 42, height), item.Body, Muted);
                y += 43 + height;
            }
            return y;
        }

        private GUIStyle NoteStyle() => wrappedNoteStyle ??=
            new GUIStyle(LabelStyle(17, false, TextAnchor.UpperLeft)) { wordWrap = true };

        private float NoteHeight(string value, float width, GUIStyle style = null)
        {
            noteMeasure.text = value;
            return Mathf.Ceil((style ?? NoteStyle()).CalcHeight(noteMeasure, width)) + 4;
        }

        private float NewsItemHeight(ReleaseNoteItem item, float width)
        {
            if (!newsItemHeights.TryGetValue(item, out float height))
                newsItemHeights[item] = height = NoteHeight(item.Body, width - 42);
            return height;
        }

        private GUIContent noteMeasure => noteContent ??= new GUIContent();
        private GUIContent noteContent;

        private void Note(Rect area, string value, Color colour, GUIStyle style = null)
        {
            style ??= NoteStyle();
            style.normal.textColor = colour;
            GUI.Label(area, value, style);
        }

        private bool HeaderIcon(Rect area, Texture2D icon, string label)
        {
            bool hover = area.Contains(Event.current.mousePosition);
            Rounded(area, hover ? Palette.Hover : ChipColor, Border, 8);
            Icon(icon, new Rect(area.center.x - 11, area.center.y - 11, 22, 22), hover ? Ink : Muted);
            return Click(area, label);
        }
    }
}
