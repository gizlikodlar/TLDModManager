using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private GUIStyle messageStyle;
        private string interactionError;
        private Vector2 interactionErrorScroll;

        private void ReportInteractionError(string message, Exception error)
        {
            interactionError = message;
            interactionErrorScroll = Vector2.zero;
            LoggerInstance.Error(message + " " + error);
        }

        private void RunDesktopAction(string errorMessage, Action action)
        {
            try { action(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.Runtime.InteropServices.ExternalException)
            {
                ReportInteractionError(errorMessage, error);
            }
        }

        private void OpenDocumentation(string url) =>
            RunDesktopAction("Could not open the publisher page.", () => Application.OpenURL(url));

        private static bool CountsAsOperationFailure(Exception error) =>
            error is not OperationCanceledException && error is not DllPackage.GitHubRateLimitException &&
            (error is not HttpRequestException http ||
                (http.StatusCode.HasValue && (int)http.StatusCode.Value < 500 &&
                 http.StatusCode.Value is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)));

        internal enum MessageKind { Information, Success, Warning, Error }

        private readonly record struct OperationMessage(string Text, MessageKind Kind = MessageKind.Information);

        private static OperationMessage OperationError(Exception error) =>
            new(FriendlyError(error), CountsAsOperationFailure(error) ? MessageKind.Error : MessageKind.Warning);

        private Color MessageColor(MessageKind kind) => kind switch
        {
            MessageKind.Success => SuccessColor,
            MessageKind.Warning => Pending,
            MessageKind.Error => ErrorColor,
            _ => Muted
        };

        private void DrawMessage(Rect area, string text, MessageKind kind) => DrawMessage(area, new OperationMessage(text, kind));

        private void DrawMessage(Rect area, OperationMessage message)
        {
            if (string.IsNullOrWhiteSpace(message.Text)) return;
            messageStyle ??= new GUIStyle(LabelStyle(16, false, TextAnchor.UpperLeft)) { wordWrap = true };
            messageStyle.normal.textColor = MessageColor(message.Kind);
            GUI.Label(area, new GUIContent(message.Text, message.Text), messageStyle);
        }

        private static string FriendlyError(Exception error) => error switch
        {
            DllPackage.GitHubRateLimitException limit => limit.Message,
            HttpRequestException http when http.StatusCode == HttpStatusCode.NotFound =>
                "GitHub repository or release not found. Check the address and selected release.",
            HttpRequestException http when http.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests =>
                "GitHub refused or rate-limited the request. Try again later.",
            HttpRequestException => "Could not reach GitHub or download the release asset. Try again.",
            OperationCanceledException => "The request timed out or was canceled.",
            BadImageFormatException => "The selected file is not a valid managed mod DLL.",
            Mono.Cecil.AssemblyResolutionException => "The DLL references an assembly that could not be resolved.",
            JsonException => "The server returned invalid release data.",
            UnauthorizedAccessException => "Windows denied access to the package file.",
            InvalidDataException => "The archive is damaged or uses unsupported compression. " + error.Message,
            IOException => error.Message,
            _ => "The package could not be verified. See the MelonLoader log for details."
        };
    }
}
