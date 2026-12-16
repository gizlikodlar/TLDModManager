using System;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private CancellationTokenSource gitHubSignIn;
        private GitHubSession.Challenge gitHubChallenge;
        private LoadingState gitHubLoading;
        private bool gitHubSigningOut;
        private bool gitHubDeveloperTab;
        private string gitHubMessage;
        private bool gitHubMessageError, gitHubVerifying;
        private (int? Remaining, int? Limit) headerQuota;
        private string headerQuotaLabel = "Unknown";
        private int quotaCountdownSeconds = -2;
        private string quotaCountdown = "";
        private Texture2D GitHubIcon => addMenuIcons[1];

        private Color QuotaColor(int? remaining, int? limit) => !remaining.HasValue || !(limit > 0) ? Muted :
            remaining.Value == 0 ? ErrorColor : remaining.Value * 5L <= limit.Value ? Pending : SuccessColor;

        private void DrawGitHubHeader(Rect area, bool enabled)
        {
            var quota = DllPackage.QuotaSnapshot();
            var numbers = (quota.Remaining, quota.Limit);
            if (numbers != headerQuota)
            {
                headerQuota = numbers;
                headerQuotaLabel = quota.Remaining.HasValue && quota.Limit.HasValue
                    ? $"{quota.Remaining}/{quota.Limit}" : "Unknown";
            }
            if (Control(area, "", Ink, enabled))
            {
                gitHubDeveloperTab = GitHubSession.CanWrite;
                if (gitHubDeveloperTab) SelectDeveloperTab();
                OpenGlobalPage(GlobalPage.GitHub);
            }
            Icon(GitHubIcon, new Rect(area.x + 9, area.center.y - 9, 18, 18), enabled ? Ink : Muted);
            Text(new Rect(area.x + 34, area.y, 55, area.height), "GitHub", 16, enabled ? Ink : Muted);
            Text(new Rect(area.x + 84, area.y, area.width - 94, area.height), headerQuotaLabel, 15,
                enabled ? QuotaColor(quota.Remaining, quota.Limit) : Muted, alignment: TextAnchor.MiddleRight);
        }

        private void DrawGitHubAccount()
        {
            bool canWrite = GitHubSession.CanWrite;
            if (!canWrite) gitHubDeveloperTab = false;
            if (gitHubDeveloperTab && selectedDeveloperMod.Id != null &&
                developerGeneration == GitHubSession.Generation &&
                GitHubSession.CanManageRepository(selectedDeveloperMod.Repository))
            {
                DrawDeveloperModDraft();
                return;
            }
            // Keep the header anchored when switching tabs. Only the lower edge moves.
            var popup = DialogBounds(680);
            float developerHeight = Mathf.Clamp(297 + (developerMods?.Count ?? 6) * 62, 512, 680);
            popup.height = Mathf.Min(popup.height, gitHubDeveloperTab ? developerHeight : 512);
            DrawModalSurface(popup, "GitHub", 16);
            if (CloseButton(popup)) { CloseGlobalPage(); return; }
            float x = popup.x + 26, width = popup.width - 52, y = popup.y;
            Icon(GitHubIcon, new Rect(x, y + 14, 28, 28), Ink);
            Text(new Rect(x + 40, y + 6, width - 90, 44), "GitHub", 27, Ink, true);
            float tabWidth = (width - 10) / 2;
            if (Control(new Rect(x, y + 63, tabWidth, 43), "Account", Ink,
                primary: !gitHubDeveloperTab, readOnly: !gitHubDeveloperTab))
                gitHubDeveloperTab = false;
            if (Control(new Rect(x + tabWidth + 10, y + 63, tabWidth, 43), "Developer Tools",
                canWrite ? Ink : Muted, canWrite && gitHubSignIn == null && !gitHubSigningOut,
                primary: gitHubDeveloperTab, readOnly: gitHubDeveloperTab, icon: canWrite ? null : lockIcon))
                SelectDeveloperTab();
            Rule(x, y + 119, width);

            float footer = popup.yMax - 61;
            Text(new Rect(x, footer, width - 125, 42), canWrite ? "Read & Write access" :
                GitHubSession.Login != null ? "Read-only access" : "Anonymous access", 16, Muted);
            if (Control(new Rect(x + width - 112, footer, 112, 42), "Close", Ink, dialogButton: true))
            { CloseGlobalPage(); return; }
            if (gitHubDeveloperTab)
            {
                DrawDeveloperTools(x, y, width, footer - 11);
                return;
            }

            string login = GitHubSession.Login;
            Icon(GitHubIcon, new Rect(x, y + 138, 30, 30), Ink);
            Text(new Rect(x + 41, y + 130, width - 190, 27), login ?? "GitHub Account", 21, Ink, true);
            Text(new Rect(x + 41, y + 157, width - 190, 30), login == null ? "Not signed in | Anonymous access" : "Signed in",
                17, login == null ? Muted : SuccessColor);

            var sessionButton = new Rect(x + width - 132, y + 139, 132, 40);
            if (gitHubSignIn != null)
            {
                if (Control(sessionButton, "Cancel", ErrorColor, destructive: true, dialogButton: true))
                    gitHubSignIn.Cancel();
            }
            else if (Control(sessionButton, login == null ? "Sign In" : "Sign Out",
                login == null ? Green : ErrorColor, !gitHubSigningOut, primary: login == null,
                destructive: login != null, dialogButton: true, busy: gitHubSigningOut))
            {
                if (login == null) BeginGitHubSignIn();
                else BeginGitHubSignOut();
            }

            var quota = DllPackage.QuotaSnapshot();
            bool known = quota.Remaining.HasValue && quota.Limit > 0;
            float fraction = known ? Mathf.Clamp01((float)quota.Remaining.Value / quota.Limit.Value) : 0;
            Color color = QuotaColor(quota.Remaining, quota.Limit);
            Text(new Rect(x, y + 194, width, 27), "API Rate Limit", 17, Muted);
            Text(new Rect(x, y + 221, width * .7f, 43),
                known ? $"{quota.Remaining:N0} / {quota.Limit:N0}" : "Unknown", 32, color, true);
            if (known) Text(new Rect(x + width * .72f, y + 221, width * .28f, 43),
                fraction.ToString("0.#%"), 19, color, alignment: TextAnchor.MiddleRight);
            var bar = new Rect(x, y + 274, width, 14);
            Rounded(bar, ChipColor, radius: 7);
            if (fraction > 0) Rounded(new Rect(bar.x, bar.y, fraction * width, bar.height), color, radius: 7);
            Text(new Rect(x, y + 293, width / 2, 29),
                quota.Used.HasValue ? $"Used: {quota.Used:N0} requests" : "Used: Unknown", 16, Muted);
            Text(new Rect(x + width / 2, y + 293, width / 2, 29), GitHubResetLabel(quota.Reset), 16,
                Muted, alignment: TextAnchor.MiddleRight);
            Rule(x, y + 330, width);

            if (gitHubSignIn != null && (gitHubVerifying || gitHubSignIn.IsCancellationRequested))
                DrawLoadingState(new Rect(x, y + 337, width, 76), gitHubLoading,
                    gitHubVerifying ? "Verifying the GitHub account and granted permissions..." : "Canceling GitHub sign-in...");
            else if (gitHubSignIn != null && gitHubChallenge.Code != null)
            {
                int seconds = Math.Max(0, (int)Math.Ceiling((gitHubChallenge.Expires - DateTimeOffset.UtcNow).TotalSeconds));
                Text(new Rect(x, y + 334, width, 23), "Waiting for approval on GitHub", 16, Muted);
                Text(new Rect(x, y + 355, width, 23), $"GitHub device code: {gitHubChallenge.Code}", 19, Ink, true);
                if (Control(new Rect(x, y + 378, 133, 34), "Copy Code", Ink, dialogButton: true))
                    RunDesktopAction("Could not copy the GitHub device code.", () => GUIUtility.systemCopyBuffer = gitHubChallenge.Code);
                if (Control(new Rect(x + 145, y + 378, 143, 34), "Open GitHub", Ink, dialogButton: true))
                    OpenDocumentation(GitHubSession.VerificationUrl);
                Text(new Rect(x + 300, y + 378, width - 300, 34), $"Expires in {seconds / 60}m {seconds % 60:00}s",
                    16, Muted, alignment: TextAnchor.MiddleRight);
            }
            else if (gitHubSignIn != null)
                DrawLoadingState(new Rect(x, y + 337, width, 76), gitHubLoading, "Requesting GitHub device code...");
            else if (gitHubMessage != null)
                Text(new Rect(x, y + 339, width, 42), gitHubMessage, 16, gitHubMessageError ? ErrorColor : Muted);

            if (!canWrite && gitHubSignIn == null && !gitHubSigningOut)
            {
                Text(new Rect(x, y + 391, width - (login == null ? 0 : 204), 24),
                    "GitHub sign-in requests read and write access to public repositories.", 16, Muted);
                Text(new Rect(x, y + 415, width - (login == null ? 0 : 204), 24),
                    "In Mod Manager, developer actions are limited to repositories you own.", 16, Muted);
                if (login != null && Control(new Rect(x + width - 194, y + 396, 194, 40),
                    "Enable Write Access", Ink, dialogButton: true))
                    BeginGitHubSignIn();
            }
        }

        private string GitHubResetLabel(DateTimeOffset? reset)
        {
            int seconds = reset.HasValue ? Math.Max(0, (int)Math.Min(int.MaxValue,
                Math.Ceiling((reset.Value - DateTimeOffset.UtcNow).TotalSeconds))) : -1;
            if (quotaCountdownSeconds == seconds) return quotaCountdown;
            quotaCountdownSeconds = seconds;
            quotaCountdown = seconds < 0 ? "Reset time unknown" :
                $"Resets in {seconds / 60}m {seconds % 60:00}s";
            return quotaCountdown;
        }

        private void RefreshGitHubAccountQuota()
        {
            if (gitHubSignIn != null) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    int? status = await DllPackage.RefreshAccountQuota(shutdown.Token).ConfigureAwait(false);
                    if (status.HasValue)
                        operationEvents.Enqueue(() => LoggerInstance.Msg($"GitHub Account quota: GET /rate_limit returned HTTP {status.Value}."));
                }
                catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
                catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
                {
                    operationEvents.Enqueue(() => LoggerInstance.Warning("GitHub Account quota request failed."));
                }
            });
        }

        private void BeginGitHubSignIn()
        {
            var attempt = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            gitHubSignIn = attempt;
            gitHubVerifying = false;
            LoggerInstance.Msg("GitHub Device Flow started with requested scope public_repo.");
            gitHubLoading = LoadingState.Begin();
            gitHubChallenge = default;
            gitHubMessage = null;
            _ = Task.Run(async () =>
            {
                string message;
                bool failed = false;
                try
                {
                    await GitHubSession.SignIn(challenge => operationEvents.Enqueue(() =>
                    {
                        if (gitHubSignIn != attempt || attempt.IsCancellationRequested) return;
                        gitHubChallenge = challenge;
                        OpenDocumentation(GitHubSession.VerificationUrl);
                    }), attempt.Token, () => operationEvents.Enqueue(() =>
                    {
                        if (gitHubSignIn != attempt) return;
                        gitHubVerifying = true;
                        LoggerInstance.Msg("GitHub Device Flow received a token response; verifying account and scopes.");
                    })).ConfigureAwait(false);
                    message = "Public repository write access verified.";
                }
                catch (OperationCanceledException) when (attempt.IsCancellationRequested) { message = "GitHub sign-in canceled."; }
                catch (OperationCanceledException) { message = "GitHub sign-in did not complete. Try again."; failed = true; }
                catch (Win32Exception) { message = "Windows Credential Manager could not save the session."; failed = true; }
                catch (IOException error) { message = error.Message; failed = true; }
                catch (Exception) { message = "GitHub sign-in could not be completed. Try again."; failed = true; }
                operationEvents.Enqueue(() =>
                {
                    if (gitHubSignIn == attempt)
                    {
                        gitHubChallenge = default;
                        gitHubVerifying = false;
                        gitHubSignIn = null;
                        gitHubMessage = message;
                        gitHubMessageError = failed;
                        LoggerInstance.Msg("GitHub Device Flow: " + message);
                        if (!failed && !attempt.IsCancellationRequested)
                        {
                            SelectDeveloperTab();
                            RefreshGitHubAccountQuota();
                        }
                    }
                    attempt.Dispose();
                });
            });
        }

        private void BeginGitHubSignOut()
        {
            selectedDeveloperMod = default;
            gitHubSigningOut = true;
            gitHubMessage = null;
            _ = Task.Run(() =>
            {
                string message;
                try { GitHubSession.SignOut(); message = "Signed out. GitHub requests are anonymous."; }
                catch (Win32Exception) { message = "Windows Credential Manager could not remove the session. Try again."; }
                operationEvents.Enqueue(() =>
                {
                    gitHubSigningOut = false;
                    gitHubMessage = message;
                    gitHubMessageError = GitHubSession.Login != null;
                    if (!gitHubMessageError) RefreshGitHubAccountQuota();
                });
            });
        }
    }
}
