using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MelonLoader;
using MelonLoader.Utils;
using ModSettings;

[assembly: MelonOptionalDependencies("ModSettings", "SharpCompress")]

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private UpdatePreferences preferences = UpdatePreferences.Default;
        private Action syncModSettings;
        private bool automaticUpdateChecks = true;
        private AutomaticCheckInterval automaticInterval = UpdatePreferences.DefaultInterval;
        private bool includeDisabledMods = UpdatePreferences.DefaultIncludeDisabled;
        private bool initializationCompleted;

        public override void OnInitializeMelon()
        {
            menuTransitionOwner = this;
            EnsureMenuTransitionHooks();
            bool succeeded = !menuHooksFailed;
            try { AcceptPreferences(UpdatePreferences.Load()); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                succeeded = false;
                LoggerInstance.Warning("Could not read Mod Manager settings: " + error.Message);
            }
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetName().Name != "ModSettings") continue;
                try { RegisterUpdateSettings(); }
                catch (Exception error)
                {
                    succeeded = false;
                    LoggerInstance.Warning("Mod Settings registration failed: " + error.Message);
                }
                break;
            }
            if (succeeded && !initializationCompleted)
            {
                initializationCompleted = true;
                LoggerInstance.Msg(MelonLoader.Logging.ColorARGB.LightGreen, "Initialization completed successfully.");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void RegisterUpdateSettings()
        {
            var bridge = new UpdateCheckSettings(SavePreferences);
            bridge.Sync(preferences);
            bridge.AddToModSettings("TLD Mod Manager");
            syncModSettings = () => bridge.Sync(preferences);
        }

        private void AcceptPreferences(UpdatePreferences values)
        {
            preferences = values;
            paletteReady = false;
            scrollbarColorReady = false;
            ApplyUpdateSettings(values.Automatic, values.Interval, values.IncludeDisabled);
        }

        private void SavePreferences(UpdatePreferences values)
        {
            values.Save();
            AcceptPreferences(values);
            try { syncModSettings?.Invoke(); }
            catch (Exception error) { LoggerInstance.Warning("Could not synchronize Mod Settings: " + error.Message); }
        }

        private void ApplyUpdateSettings(bool enabled, AutomaticCheckInterval interval, bool includeDisabled)
        {
            bool excludeMore = includeDisabledMods && !includeDisabled;
            automaticUpdateChecks = enabled;
            automaticInterval = interval;
            includeDisabledMods = includeDisabled;
            if (!enabled) pendingMenuEntry = null;
            if ((activeCheckIsAutomatic || activeCheckIsTargeted) && (!enabled || excludeMore))
                releaseCancellation?.Cancel();
        }
    }

    internal sealed class UpdateCheckSettings : ModSettingsBase
    {
        [Name("Automatic Update Checks")]
        public bool AutomaticUpdateChecks = true;

        [Name("Minimum Time Between Automatic Checks")]
        [Description("Only check for updates when entering the main menu if the selected time has elapsed since the last check. No periodic checks during gameplay.")]
        [Choice("Every main menu entry", "5 minutes", "15 minutes", "30 minutes", "1 hour",
            "3 hours", "6 hours", "12 hours", "24 hours")]
        public int MinimumAutomaticCheckInterval = (int)UpdatePreferences.DefaultInterval;

        [Name("Include Disabled Mods")]
        [Description("Include disabled mods in automatic checks. Manual checks always include them.")]
        public bool IncludeDisabledMods = UpdatePreferences.DefaultIncludeDisabled;

        [Name("Color Theme")]
        [Description("Edit Custom colors from Global Settings -> Color Theme in the Mods panel.")]
        [Choice("Modern Dark", "Hearth", "Glacier", "Modern Green", "Custom", "Midnight")]
        public int ColourPalette = (int)UpdatePreferences.DefaultPalette;

        [Name("Holiday Snow Effect")]
        public bool HolidaySnowEffect = true;

        private string customPaletteHex = "";

        private readonly Action<UpdatePreferences> apply;

        internal UpdateCheckSettings(Action<UpdatePreferences> apply) => this.apply = apply;

        internal void Sync(UpdatePreferences values)
        {
            AutomaticUpdateChecks = values.Automatic;
            MinimumAutomaticCheckInterval = (int)values.Interval;
            IncludeDisabledMods = values.IncludeDisabled;
            ColourPalette = (int)values.Palette;
            customPaletteHex = values.CustomPaletteHex;
            HolidaySnowEffect = values.HolidaySnowEffect;
            RefreshGUI();
        }

        protected override void OnConfirm()
        {
            apply(new UpdatePreferences(AutomaticUpdateChecks,
                AutomaticCheckOptions.Interval(MinimumAutomaticCheckInterval), IncludeDisabledMods,
                UpdatePreferences.GetPalette(ColourPalette), customPaletteHex, HolidaySnowEffect));
        }
    }

    internal enum PaletteChoice { ModernDark, Hearth, Glacier, ModernGreen, Custom, Midnight }

    internal readonly record struct UpdatePreferences(bool Automatic, AutomaticCheckInterval Interval,
        bool IncludeDisabled, PaletteChoice Palette, string CustomPaletteHex = "", bool HolidaySnowEffect = true)
    {
        internal const string FileName = "TldModManager.json";
        internal const int CurrentPaletteSchema = 2;
        private static string SettingsPath => Path.Combine(MelonEnvironment.ModsDirectory, FileName);
        internal const PaletteChoice DefaultPalette = PaletteChoice.Midnight;
        internal const AutomaticCheckInterval DefaultInterval = AutomaticCheckInterval.EveryMenu;
        internal const bool DefaultIncludeDisabled = true;
        internal static UpdatePreferences Default => new(true, DefaultInterval, DefaultIncludeDisabled, DefaultPalette);

        internal static PaletteChoice GetPalette(int value) =>
            value >= 0 && value <= (int)PaletteChoice.Midnight ? (PaletteChoice)value : DefaultPalette;

        internal static UpdatePreferences Load()
        {
            string path = SettingsPath;
            if (!File.Exists(path)) return Default;
            string json = File.ReadAllText(path);
            var values = ReadSettings(json, out bool oldPaletteIndex);
            if (oldPaletteIndex || AutomaticCheckOptions.LegacySettings(json).HasValue) values.Save();
            return values;
        }

        internal static UpdatePreferences Parse(string json) => ReadSettings(json, out _);

        private static UpdatePreferences ReadSettings(string json, out bool oldPaletteIndex)
        {
            oldPaletteIndex = false;
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Default;
            var legacy = AutomaticCheckOptions.LegacySettings(json);
            bool enabled = !root.TryGetProperty("AutomaticUpdateChecks", out var automatic) ||
                automatic.ValueKind != JsonValueKind.False;
            var interval = root.TryGetProperty("MinimumAutomaticCheckInterval", out var minimum) &&
                minimum.ValueKind == JsonValueKind.Number && minimum.TryGetInt32(out int value)
                ? AutomaticCheckOptions.Interval(value) : DefaultInterval;
            bool disabled = root.TryGetProperty("IncludeDisabledMods", out var included) &&
                included.ValueKind == JsonValueKind.True;
            var palette = DefaultPalette;
            if (root.TryGetProperty("ColourPalette", out var colour) && colour.ValueKind == JsonValueKind.Number &&
                colour.TryGetInt32(out int choice))
            {
                bool current = root.TryGetProperty("PaletteSchemaVersion", out var schema) &&
                    schema.ValueKind == JsonValueKind.Number && schema.TryGetInt32(out int version) &&
                    version >= CurrentPaletteSchema;
                oldPaletteIndex = !current && choice is 4 or 5;
                palette = oldPaletteIndex
                    ? (choice == 4 ? DefaultPalette : PaletteChoice.Custom)
                    : GetPalette(choice);
            }
            string custom = root.TryGetProperty("CustomPaletteHex", out var hex) && hex.ValueKind == JsonValueKind.String
                ? ThemeHex.Normalize(hex.GetString()) : "";
            if (palette == PaletteChoice.Custom && string.IsNullOrEmpty(custom)) palette = DefaultPalette;
            bool snow = !root.TryGetProperty("HolidaySnowEffect", out var snowEffect) || snowEffect.ValueKind != JsonValueKind.False;
            return new(legacy?.Enabled ?? enabled, legacy?.Interval ?? interval, disabled, palette, custom, snow);
        }

        internal void Save() => WriteAtomically(SettingsPath, JsonSerializer.Serialize(new
        {
            AutomaticUpdateChecks = Automatic,
            MinimumAutomaticCheckInterval = (int)Interval,
            IncludeDisabledMods = IncludeDisabled,
            ColourPalette = (int)Palette,
            PaletteSchemaVersion = CurrentPaletteSchema,
            CustomPaletteHex,
            HolidaySnowEffect
        }));

        internal static void WriteAtomically(string path, string content)
        {
            string staging = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(staging, content);
                File.Move(staging, path, true);
            }
            finally { File.Delete(staging); }
        }
    }

    internal static class AutomaticCheckOptions
    {
        internal static AutomaticCheckInterval Interval(int value) =>
            value >= 0 && value <= (int)AutomaticCheckInterval.Hours24 ? (AutomaticCheckInterval)value : UpdatePreferences.DefaultInterval;

        internal static (bool Enabled, AutomaticCheckInterval Interval)? LegacySettings(string json)
        {
            using var document = JsonDocument.Parse(json);
            var settings = document.RootElement;
            if (settings.ValueKind != JsonValueKind.Object || settings.TryGetProperty("MinimumAutomaticCheckInterval", out _) ||
                settings.TryGetProperty("AutomaticUpdateChecks", out _)) return null;
            if (settings.TryGetProperty("UpdateInterval", out var combined) && combined.ValueKind == JsonValueKind.Number &&
                combined.TryGetInt32(out int old))
            {
                return (old != 0, old switch
                {
                    1 => AutomaticCheckInterval.EveryMenu,
                    2 => AutomaticCheckInterval.Minutes30,
                    4 => AutomaticCheckInterval.Hours3,
                    5 => AutomaticCheckInterval.Hours6,
                    6 => AutomaticCheckInterval.Hours12,
                    7 => AutomaticCheckInterval.Hours24,
                    _ => AutomaticCheckInterval.Hour
                });
            }
            if (!settings.TryGetProperty("Automatic", out var automatic)) return null;
            bool startup = !settings.TryGetProperty("Startup", out var start) || start.ValueKind != JsonValueKind.False;
            bool menu = settings.TryGetProperty("MenuReturn", out var returned) && returned.ValueKind == JsonValueKind.True;
            if (automatic.ValueKind == JsonValueKind.False || (!startup && !menu)) return (false, AutomaticCheckInterval.Hour);
            return (true, startup && menu ? AutomaticCheckInterval.EveryMenu : AutomaticCheckInterval.Hour);
        }
    }
}
