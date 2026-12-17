using System.Collections.Generic;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private readonly record struct DialogRow(string Label, string Value = null, Color? Tint = null, bool Heading = false, bool Divider = false, string Button = null, System.Action Action = null);
        private readonly record struct DialogNotice(string Text, Color Color, bool Shield = false);


        private string installErrorName, installErrorMessage;
        private ReleaseChecks.Entry? installErrorEntry;
        private DllPackage.Asset? installErrorAsset;
        private System.Exception installErrorCause;
        private System.Action installErrorRetry;
        private Vector2 catalogChoiceScroll;
        private bool countInstallFailure;
        private Vector2 errorDialogScroll;
        private Texture2D warningIcon, shieldIcon, errorIcon, navigationBackIcon;
        private readonly Dictionary<string, (int Frame, float Started)> dialogAnimations = new();
        private Rect dialogParent;

        private bool IsReviewPage => addPage is AddPage.Review or AddPage.Uninstall;
        private bool ModalOpen => history != null || addPage != AddPage.Closed || activationProposal != null || updateReview.Count > 0 ||
            transferReview != null || disconnectReview != null || failedDetails != null || installErrorMessage != null ||
            globalPage != GlobalPage.Closed || recoveryPlan != null || transferDependencyReview != null ||
            interactionError != null || repositoryReview.HasValue || catalogInstallChoices != null || packageRepairReview != null ||
            packageVerificationOpen;

        private void ClearInstallError()
        {
            installErrorMessage = null;
            countInstallFailure = false;
            installErrorName = null;
            installErrorEntry = null;
            installErrorAsset = null;
            installErrorCause = null;
            installErrorRetry = null;
            errorDialogScroll = Vector2.zero;
        }

        private static bool IsRetryableInstallError(System.Exception error) =>
            error is DllPackage.GitHubRateLimitException or System.OperationCanceledException ||
            error is System.Net.Http.HttpRequestException http &&
                (http.StatusCode == null || (int)http.StatusCode.Value >= 500 ||
                 http.StatusCode is System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.TooManyRequests);

        private void CloseCatalogChoices()
        {
            DiscardCatalogChoices(catalogInstallChoices);
            catalogInstallChoices = null;
            catalogBlockedRelease = null;
            catalogChoiceScroll = default;
        }

        private void DrawCatalogChoices()
        {
            var choices = catalogInstallChoices;
            var rows = new List<DialogRow>();
            if (catalogBlockedRelease is BlockedCatalogRelease blocked)
            {
                string label = blocked.Version == null ? "Latest Version" : $"v{blocked.Version} - Latest Version";
                rows.Add(new(label, "Blocked", ErrorColor, Heading: true));
                string message = FriendlyError(blocked.Cause);
                for (var cause = blocked.Cause; cause != null; cause = cause.InnerException)
                {
                    if (cause is not DllPackage.AssemblyRequirementFailure assembly) continue;
                    bool loader = assembly.Name == "MelonLoader";
                    string required = loader ? DisplayMelonLoaderVersion(assembly.RequiredVersion) : assembly.RequiredVersion;
                    string installed = loader ? DisplayMelonLoaderVersion(assembly.AvailableVersion) : assembly.AvailableVersion;
                    rows.Add(new("Required", assembly.Name + " " + required));
                    rows.Add(new("Installed", assembly.Name + " " + installed));
                    if (LoaderUpgradeAdvice.For(assembly) is string advice)
                        rows.Add(new(advice, Tint: Pending));
                    break;
                }
                rows.Add(new("Technical details", Heading: true));
                rows.Add(new(message));
                rows.Add(new("", Button: blocked.Version == null ? "Install" : $"Install v{blocked.Version}", Divider: true));
            }
            foreach (var choice in choices)
            {
                string version = choice.Version;
                rows.Add(new($"v{version} - {choice.Label}", choice.Release.HasValue ? "Catalog release" : "Verified",
                    choice.Experimental ? Pending : Green, Heading: true));
                bool unconfirmed = choice.Experimental || choice.Label is "Latest GitHub Release" or "Alternative Version";
                rows.Add(new("Game compatibility", choice.Compatibility, unconfirmed ? Pending : null));
                rows.Add(new("", Button: $"Review v{version}", Action: () =>
                {
                    if (choice.Release is ReleaseChecks.Entry release)
                    {
                        CloseCatalogChoices();
                        PrepareCatalogInstall(release, versionSelected: true);
                    }
                    else SelectCatalogInstall(choice.Plan);
                }, Divider: true));
            }
            var notices = choices.Count == 1 && choices[0].Experimental
                ? new[] { new DialogNotice("No verified stable release is available for this installation.", Pending) }
                : System.Array.Empty<DialogNotice>();
            DrawDialog("Choose an installation version", rows, notices,
                ref catalogChoiceScroll, null, false, CloseCatalogChoices, null);
        }

        private void DrawErrorDialog(string title, string mod, string message, ref Vector2 scroll, System.Action close,
            ReleaseChecks.Entry? catalogEntry = null, ModRow installed = null, DllPackage.Asset? selectedAsset = null,
            System.Exception cause = null, System.Action retryTransfer = null)
        {
            var rows = new List<DialogRow> { new(mod, Heading: true) };
            foreach (string label in new[] { "Selected file", "Declared mod name", "Declared assembly", "Declared mod version", "Declared developer" })
                if (cause?.Data[label] is string value) rows.Add(new(label, value));
            var warnings = new List<DialogNotice>();
            var actions = new List<(string, System.Action)>();
            for (var detail = cause; detail != null; detail = detail.InnerException)
            {
                if (detail is not ManualDependencyInstall missing) continue;
                title = "Manual dependency installation required";
                rows.Add(new("Required dependency", missing.RequiredName, ErrorColor));
                rows.Add(new("Required assembly version", missing.MinimumAssemblyVersion ?? "Not declared"));
                rows.Add(new("Catalog package version", missing.Entry.Version ?? "Unknown"));
                rows.Add(new("Manual installation reason", missing.Message));
                string dependencyRepo = ReleaseChecks.Repository("https://github.com/" + missing.Entry.Repository);
                if (dependencyRepo != null)
                    actions.Add(("Open Dependency Releases", () => OpenDocumentation("https://github.com/" + dependencyRepo + "/releases")));
                break;
            }
            string repository = catalogEntry?.Repository ?? (installed == null ? null : ReleaseChecks.Options(installed).Repository);
            if (repository == null && selectedAsset?.Url is System.Uri url &&
                url.Host == "github.com" && url.Segments.Length >= 3)
                repository = url.Segments[1].TrimEnd('/') + "/" + url.Segments[2].TrimEnd('/');
            string publisher = ReleaseChecks.Repository("https://github.com/" + repository);
            if (catalogEntry is ReleaseChecks.Entry entry)
            {
                if (!string.IsNullOrWhiteSpace(entry.Author)) rows.Add(new("Author / Developer", entry.Author));
                if (!string.IsNullOrWhiteSpace(entry.Version)) rows.Add(new("Catalog version", entry.Version));
                if (!string.IsNullOrWhiteSpace(entry.Tag)) rows.Add(new("Catalog GitHub tag", entry.Tag));
                if (!string.IsNullOrWhiteSpace(entry.File) && entry.File.Contains(".", System.StringComparison.Ordinal))
                    rows.Add(new("Catalog release asset", entry.File));
            }
            if (publisher != null)
            {
                rows.Add(new("Repository", publisher));
                actions.Add(("View GitHub Releases", () => OpenDocumentation("https://github.com/" + publisher + "/releases")));
            }
            if (installed != null) rows.Add(new("Installed version", installed.Version));
            if (selectedAsset is DllPackage.Asset asset)
            {
                rows.Add(new("Selected version", asset.Version));
                if (asset.Url != null)
                {
                    var parts = asset.Url.Segments;
                    rows.Add(new("GitHub release tag", System.Uri.UnescapeDataString(parts[^2].TrimEnd('/'))));
                    rows.Add(new("Release asset", System.Uri.UnescapeDataString(parts[^1])));
                }
                rows.Add(new("Package size", $"{asset.Size:N0} bytes"));
            }
            foreach (string label in new[] { "Expected target game", "Detected target game", "Expected DLL version", "Detected DLL version" })
                if (cause?.Data[label] is string value) rows.Add(new(label, value));
            bool unsupportedStructure = message.Contains("Manual package structure:", System.StringComparison.Ordinal);
            bool unresolvedCompanion = selectedAsset is DllPackage.Asset release && release.HasCompanionAssets && release.Companion == null;
            bool manual = installed == null && (unsupportedStructure ||
                message.Contains("exceeds the supported file size limit", System.StringComparison.Ordinal) ||
                unresolvedCompanion);
            if (manual)
            {
                title = "Manual installation required";
                rows.Add(new(message.StartsWith("Manual package structure: Standalone ", System.StringComparison.Ordinal) ?
                    message.Substring("Manual package structure: ".Length) : unsupportedStructure || unresolvedCompanion ?
                    "This mod contains a multi-file package structure that is not currently supported by TLD Mod Manager. Please download and install this mod manually by following the author's installation instructions." :
                    "This package exceeds the supported download size. Follow the author's manual installation instructions."));
            }
            const string requirement = "Assembly requirement: ";
            const string available = ". Available: ";
            int start = message.IndexOf(requirement, System.StringComparison.Ordinal);
            int separator = message.IndexOf(available, System.StringComparison.Ordinal);
            if (start >= 0 && separator > start)
            {
                var required = message.Substring(start + requirement.Length, separator - start - requirement.Length).Split(',');
                var availableAssembly = message.Substring(separator + available.Length).TrimEnd('.').Split(',');
                bool loader = required[0] == "MelonLoader";
                rows.Add(new DialogRow(loader ? "Incompatible MelonLoader version" : "Assembly requirement not met", Tint: ErrorColor));
                rows.Add(new DialogRow("Assembly", required[0]));
                if (required.Length > 1)
                {
                    string requiredVersion = required[1].Trim().Replace("Version=", "");
                    rows.Add(new DialogRow("Required version", loader ? DisplayMelonLoaderVersion(requiredVersion) : requiredVersion));
                }
                string availableVersion = availableAssembly.Length > 1 ? availableAssembly[1].Trim().Replace("Version=", "") : availableAssembly[0];
                rows.Add(new DialogRow("Available assembly version", loader ? DisplayMelonLoaderVersion(availableVersion) : availableVersion));

            }
            else rows.Add(new DialogRow(cause?.Data["Release version"] is false ? "Catalog version and GitHub tag do not match" :
                "Operation could not be completed", Tint: ErrorColor));
            DllPackage.AssemblyRequirementFailure assemblyFailure = null;
            for (var problem = cause; problem != null; problem = problem.InnerException)
                if (problem is DllPackage.AssemblyRequirementFailure failure) { assemblyFailure = failure; break; }
            if (LoaderUpgradeAdvice.For(assemblyFailure) is string advice)
                rows.Add(new DialogRow(advice, Tint: Pending, Divider: true));
            rows.Add(new("Validation Results", Heading: true));
            Validation("Repository identity", "does not match the catalog mod identity");
            Validation("SHA-256 integrity", "SHA-256 checksum mismatch", "Invalid SHA-256 checksum format", "SHA-256 checksum unavailable");
            Validation("Target game", "Target game mismatch");
            if (cause?.Data["Target game evidence"] is string evidence) rows.Add(new("Target game evidence", evidence, Pending));
            if (cause?.Data["Release version"] is false) Validation("Release version");
            Validation("DLL version", "DLL version mismatch");
            Validation("Package structure", "Manual package structure:");
            Validation("MelonLoader requirements", "Assembly requirement: MelonLoader", "incompatible MelonLoader");
            if (assemblyFailure != null && assemblyFailure.Name != "MelonLoader")
                Validation("Runtime assembly requirements", "Assembly requirement:");
            Validation("Dependencies");
            rows.Add(new DialogRow("Technical details", Heading: true));
            string displayMessage = message;
            if (message.StartsWith(requirement + "MelonLoader,", System.StringComparison.Ordinal) ||
                message.StartsWith("The DLL requires MelonLoader ", System.StringComparison.Ordinal))
            {
                var versions = System.Text.RegularExpressions.Regex.Matches(message,
                    @"(?<=Version=|exactly |at least |Installed: )\d+\.\d+\.\d+\.\d+\b");
                for (int i = versions.Count - 1; i >= 0; i--)
                {
                    var version = versions[i];
                    displayMessage = displayMessage.Remove(version.Index, version.Length)
                        .Insert(version.Index, DisplayMelonLoaderVersion(version.Value));
                }
            }
            rows.Add(new DialogRow(displayMessage));
            rows.Add(new("No game files were modified.", Tint: Green));
            actions.Insert(0, ("Copy Details", () =>
            {
                var details = new List<string> { title };
                foreach (var row in rows)
                    if (row.Label != displayMessage) details.Add(row.Value == null ? row.Label :
                        row.Label + ": " + (row.Label == "Repository" ? row.Value : SafeCopiedError(row.Value)));
                details.Add(SafeCopiedError(message));
                RunDesktopAction("Could not copy the error details to the clipboard.",
                    () => GUIUtility.systemCopyBuffer = string.Join("\n", details));
            }));
            var retry = installed == null ? installErrorRetry :
                cause != null && IsRetryableInstallError(cause) ? retryTransfer : null;
            if (retry != null && DllPackage.QuotaSnapshot().WaitUntil == null)
                actions.Add(("Retry", () => { close(); retry(); }));
            DrawDialog(title, rows, warnings.ToArray(), ref scroll, "Close", true, null, close, extraActions: actions);

            void Validation(string label, params string[] failures)
            {
                if (cause?.Data[label] is DllPackage.TargetGameStatus target)
                {
                    rows.Add(new(label, target switch
                    {
                        DllPackage.TargetGameStatus.Match => "Match",
                        DllPackage.TargetGameStatus.Mismatch => "Mismatch",
                        _ => "Not declared"
                    }, target == DllPackage.TargetGameStatus.Match ? Green :
                        target == DllPackage.TargetGameStatus.Mismatch ? ErrorColor : Pending));
                    return;
                }
                bool? passed = cause?.Data[label] is bool result ? result :
                    System.Array.Exists(failures, text => message.Contains(text, System.StringComparison.OrdinalIgnoreCase)) ? false : null;
                rows.Add(new(label, passed == true ? "Passed" : passed == false ? "Failed" : "Not checked",
                    passed == true ? Green : passed == false ? ErrorColor : Muted));
            }
        }

        private static string SafeCopiedError(string message)
        {
            if (message.Contains("\\", System.StringComparison.Ordinal) || message.Contains("://", System.StringComparison.Ordinal) ||
                System.Text.RegularExpressions.Regex.IsMatch(message, @"(?:[A-Za-z]:/|(?:^|\s)/(?:Users|home|tmp|mnt)/)"))
                return "Some technical details were omitted because they may contain a local path or URL.";
            return message;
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
            if (row.Button != null) return 48;
            var style = LabelStyle(row.Heading ? 21 : 17, row.Heading, TextAnchor.UpperLeft, wordWrap: true);
            float left = row.Value == null ? width : width * .48f;
            noteMeasure.text = row.Label;
            float result = style.CalcHeight(noteMeasure, left);
            if (row.Value != null)
            {
                noteMeasure.text = row.Value;
                result = Mathf.Max(result, style.CalcHeight(noteMeasure, width * .49f));
            }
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
            DrawHolidaySnow(popup, radius, PopupSnowflakeCount);
        }

        private void DrawDialog(string title, List<DialogRow> rows, DialogNotice[] notices,
            ref Vector2 scrollPosition, string confirm, bool destructive, System.Action cancel, System.Action apply,
            string cancelLabel = null, IList<(string Label, System.Action Action)> extraActions = null,
            float[] offsets = null, ScrollSurface scrollSurface = ScrollSurface.Dialog, bool confirmEnabled = true,
            bool inlinePrimaryActions = false, bool confirmBusy = false)
        {
            float contentWidth = DialogBounds(0).width - 70;
            float contentHeight = offsets == null ? DialogRowsHeight(rows, contentWidth) : offsets[^1];
            const float buttonHeight = 36, bottomPadding = 22, buttonGap = 10, dividerGap = 12;
            bool hasExtraActions = extraActions?.Count > 0;
            bool inlineActions = hasExtraActions && inlinePrimaryActions && string.IsNullOrEmpty(confirm);
            bool stackedActions = hasExtraActions && !inlineActions;
            float footer = buttonHeight + bottomPadding + dividerGap + 10 + notices.Length * 42 +
                (stackedActions ? buttonHeight + buttonGap : 0);
            var popup = DialogBounds(75 + contentHeight + footer);
            DrawModalSurface(popup, title, 17);
            float x = popup.x + 24, width = popup.width - 48;
            Text(new Rect(x, popup.y + 10, width - 55, 50), title, 26, Ink, true);
            var close = cancelLabel == "Rollback" ? () => recoveryPlan = null : cancel ?? (confirm == "Close" ? apply : null);
            if (close != null && CloseButton(popup)) { close(); return; }
            Rule(x, popup.y + 62, width);
            var view = new Rect(x, popup.y + 70, width, Mathf.Max(1, popup.height - 70 - footer));
            scrollPosition = BeginSmoothScrollView(scrollSurface, view, scrollPosition, new Rect(0, 0, width - 18, contentHeight));
            try
            {
                int index = 0;
                if (offsets != null)
                {
                    int position = System.Array.BinarySearch(offsets, scrollPosition.y);
                    index = position >= 0 ? position : System.Math.Max(0, ~position - 1);
                }
                float y = offsets == null ? 0 : offsets[index];
                for (; index < rows.Count && (offsets == null || y < scrollPosition.y + view.height); index++)
                {
                    var row = rows[index];
                    float height = offsets == null ? DialogRowHeight(row, contentWidth) : offsets[index + 1] - offsets[index];
                    if (row.Button != null)
                    {
                        const float buttonWidth = 222;
                        if (Control(new Rect(contentWidth - buttonWidth, y + 3, buttonWidth, 36), row.Button,
                            Green, enabled: row.Action != null, primary: true, dialogButton: true))
                        {
                            row.Action?.Invoke();
                            return;
                        }
                        if (row.Divider) Rule(0, y + height - 1, contentWidth);
                        y += height;
                        continue;
                    }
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
            finally { EndSmoothScrollView(); }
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
            float mainButtonY = popup.yMax - bottomPadding - buttonHeight;
            float firstButtonY = stackedActions ? mainButtonY - buttonGap - buttonHeight : mainButtonY;
            string cancelText = cancelLabel ?? "Cancel";
            var buttonStyle = LabelStyle(18, false, TextAnchor.MiddleCenter);
            noteMeasure.text = cancelText;
            float cancelWidth = cancel == null ? 0 : Mathf.Max(112, Mathf.Ceil(buttonStyle.CalcSize(noteMeasure).x) + 28);
            Rule(x, firstButtonY - dividerGap, width);
            if (hasExtraActions)
            {
                float cancelSpace = inlineActions && cancel != null ? cancelWidth + buttonGap : 0;
                float gap = inlineActions ? buttonGap : 8;
                float buttonWidth = (width - cancelSpace - (extraActions.Count - 1) * gap) / extraActions.Count;
                for (int i = 0; i < extraActions.Count; i++)
                {
                    var action = extraActions[i];
                    if (!Control(new Rect(x + cancelSpace + i * (buttonWidth + gap), firstButtonY, buttonWidth, buttonHeight),
                        action.Label, inlineActions ? Green : Ink, primary: inlineActions, size: 16, dialogButton: true)) continue;
                    action.Action();
                    return;
                }
            }
            noteMeasure.text = confirm;
            float confirmWidth = string.IsNullOrEmpty(confirm) ? 0 : Mathf.Max(222, Mathf.Ceil(buttonStyle.CalcSize(noteMeasure).x) + 28);
            float available = width - (cancelWidth > 0 && confirmWidth > 0 ? buttonGap : 0);
            float fit = cancelWidth + confirmWidth > available ? available / (cancelWidth + confirmWidth) : 1;
            var cancelArea = new Rect(x, mainButtonY, cancelWidth * fit, buttonHeight);
            bool back = cancelText == "Back";
            if (cancel != null && Control(cancelArea, cancelText, back ? Ink : RemoveColor,
                destructive: !back, dialogButton: true)) cancel();
            if (!string.IsNullOrEmpty(confirm))
            {
                Color tone = destructive ? RemoveColor : Green;
                float fittedWidth = confirmWidth * fit;
                var actionArea = new Rect(x + width - fittedWidth, mainButtonY, fittedWidth, buttonHeight);
                if (confirmBusy)
                {
                    DrawButtonFrame(actionArea, Palette.Row, Border);
                    DrawSpinner(new Rect(actionArea.x + 12, actionArea.center.y - 9, 18, 18));
                    Text(new Rect(actionArea.x + 37, actionArea.y, actionArea.width - 49, actionArea.height),
                        confirm, 17, Muted, alignment: TextAnchor.MiddleCenter);
                }
                else if (Control(actionArea, confirm, tone,
                    enabled: confirmEnabled, primary: !destructive, destructive: destructive, dialogButton: true))
                    apply?.Invoke();
            }
        }

        private void DialogText(Rect area, string value, int size, Color color, bool bold, TextAnchor alignment)
        {
            var style = LabelStyle(size, bold, alignment, wordWrap: true);
            style.normal.textColor = color;
            GUI.Label(area, value, style);
        }

    }
}
