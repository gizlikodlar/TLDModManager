using System;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TldModManager
{
    internal static class GitHubSession
    {
        internal const string ClientId = "Ov23liUmXLUngOdIkCiG";
        internal const string VerificationUrl = "https://github.com/login/device";
        private const string PublicRepoScope = "public_repo";
        private const string CodeEndpoint = "https://github.com/login/device/code";
        private const string TokenEndpoint = "https://github.com/login/oauth/access_token";
        private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 65536 };
        private static readonly object Gate = new();
        private static readonly SemaphoreSlim RefreshGate = new(1);
        private static Credentials current;
        private static long generation;
        private static bool initialized;
        private static DateTimeOffset refreshRetryAt;

        internal sealed class Credentials
        {
            public string Access { get; set; }
            public string Refresh { get; set; }
            public DateTimeOffset AccessUntil { get; set; }
            public DateTimeOffset RefreshUntil { get; set; }
            public string Login { get; set; }
            public long AccountId { get; set; }
            public bool PublicWrite { get; set; }
        }

        internal readonly record struct Challenge(string Code, DateTimeOffset Expires);
        internal readonly record struct RequestSession(long Generation, string Access);
        internal static string Login { get { lock (Gate) return current?.Login; } }
        internal static bool CanWrite { get { lock (Gate) return current?.PublicWrite == true; } }
        internal static long Generation { get { lock (Gate) return generation; } }
        internal static void IfCurrent(long epoch, Action action)
        {
            lock (Gate) if (epoch == generation) action();
        }

        internal static void Initialize()
        {
            lock (Gate)
            {
                if (initialized) return;
                initialized = true;
                try
                {
                    var saved = GitHubCredentials.Read();
                    if (saved?.AccountId > 0 && ValidValue(saved.Login, 100) && ValidToken(saved.Access) &&
                        ValidToken(saved.Refresh) && saved.RefreshUntil > DateTimeOffset.UtcNow)
                    {
                        current = saved;
                        generation++;
                    }
                }
                catch (Exception error) when (error is Win32Exception or JsonException) { }
            }
        }

        internal static async Task SignIn(Action<Challenge> ready, CancellationToken cancellation, Action verifying = null)
        {
            Initialize();
            long initial;
            long? account;
            lock (Gate) { initial = generation; account = current?.AccountId; }
            var challenge = await Post(CodeEndpoint, cancellation, ("client_id", ClientId),
                ("scope", PublicRepoScope)).ConfigureAwait(false);
            string code = Field(challenge, "user_code"), device = Field(challenge, "device_code");
            if (!ValidValue(code, 32) || !ValidValue(device, 256) || Field(challenge, "verification_uri") != VerificationUrl)
                throw new IOException(Field(challenge, "error") == "device_flow_disabled"
                    ? "GitHub Device Flow is disabled for this application."
                    : "GitHub did not accept the application or return a valid device code.");
            var expires = DateTimeOffset.UtcNow.AddSeconds(Number(challenge, "expires_in", 900));
            int interval = Number(challenge, "interval", 900);
            ready(new Challenge(code, expires));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(expires - DateTimeOffset.UtcNow);
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(interval), deadline.Token).ConfigureAwait(false);
                    var payload = await Post(TokenEndpoint, deadline.Token, ("client_id", ClientId),
                        ("device_code", device), ("grant_type", "urn:ietf:params:oauth:grant-type:device_code")).ConfigureAwait(false);
                    string error = Field(payload, "error");
                    if (error == "authorization_pending") continue;
                    if (error == "slow_down")
                    {
                        interval = Math.Max(interval + 5, OptionalNumber(payload, "interval"));
                        continue;
                    }
                    if (error == "expired_token") throw new IOException("The GitHub device code expired. Start sign-in again.");
                    if (error == "access_denied") throw new IOException("GitHub sign-in was declined.");
                    if (error != null) throw new IOException("GitHub could not authorize this application.");
                    verifying?.Invoke();
                    var credentials = ReadTokens(payload, allowWrite: true);
                    using var quota = await Identify(credentials, deadline.Token).ConfigureAwait(false);
                    if (!credentials.PublicWrite)
                        throw new IOException("GitHub did not grant public repository write access.");
                    if (account.HasValue && account != credentials.AccountId)
                        throw new IOException("Authorize with the signed-in GitHub account or sign out to switch accounts.");
                    lock (Gate)
                    {
                        deadline.Token.ThrowIfCancellationRequested();
                        if (generation != initial) throw new OperationCanceledException();
                        GitHubCredentials.Write(credentials);
                        current = credentials;
                        generation++;
                        refreshRetryAt = default;
                        DllPackage.ObserveAccountQuota(generation, quota);
                    }
                    return;
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && deadline.IsCancellationRequested)
            { throw new IOException("The GitHub device code expired. Start sign-in again."); }
        }

        internal static async Task<RequestSession> ForRequest(CancellationToken token)
        {
            Initialize();
            await RefreshGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                Credentials previous;
                long epoch;
                lock (Gate) { previous = current; epoch = generation; }
                if (previous == null) return new(epoch, null);
                if (previous.AccessUntil > DateTimeOffset.UtcNow.AddMinutes(1)) return new(epoch, previous.Access);
                if (previous.RefreshUntil <= DateTimeOffset.UtcNow) return Invalidate(new(epoch, previous.Access));
                lock (Gate)
                    if (epoch == generation && refreshRetryAt > DateTimeOffset.UtcNow)
                        return new(epoch, previous.AccessUntil > DateTimeOffset.UtcNow ? previous.Access : null);
                try
                {
                    var result = await Post(TokenEndpoint, token, ("client_id", ClientId),
                        ("grant_type", "refresh_token"), ("refresh_token", previous.Refresh)).ConfigureAwait(false);
                    if (Field(result, "error") == "bad_refresh_token") return Invalidate(new(epoch, previous.Access));
                    var next = ReadTokens(result, previous.PublicWrite);
                    using var quota = await Identify(next, token).ConfigureAwait(false);
                    if (next.AccountId != previous.AccountId) return Invalidate(new(epoch, previous.Access));
                    lock (Gate)
                    {
                        if (epoch != generation) return new(generation, null);
                        next.PublicWrite &= current.PublicWrite;
                        try { GitHubCredentials.Write(next); }
                        catch (Win32Exception) { return Invalidate(new(epoch, previous.Access)); }
                        current = next;
                        DllPackage.ObserveAccountQuota(epoch, quota);
                        return new(epoch, next.Access);
                    }
                }
                catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    lock (Gate)
                    {
                        if (epoch == generation) refreshRetryAt = DateTimeOffset.UtcNow.AddMinutes(1);
                        return epoch == generation && previous.AccessUntil > DateTimeOffset.UtcNow
                            ? new(epoch, previous.Access) : new(generation, null);
                    }
                }
            }
            finally { RefreshGate.Release(); }
        }

        internal static RequestSession Invalidate(RequestSession request)
        {
            lock (Gate)
            {
                if (request.Generation == generation && current?.Access == request.Access && request.Access != null)
                {
                    try { GitHubCredentials.Delete(); }
                    catch (Win32Exception) { }
                    current = null;
                    generation++;
                }
                return new(generation, null);
            }
        }

        internal static void SignOut()
        {
            lock (Gate)
            {
                GitHubCredentials.Delete();
                current = null;
                generation++;
            }
        }

        internal static long DeveloperAccountId(RequestSession session)
        {
            lock (Gate)
                return session.Generation == generation && current?.PublicWrite == true && current.Access == session.Access
                    ? current.AccountId : 0;
        }

        internal static bool CanManageRepository(string repository)
        {
            var canonical = ReleaseChecks.Repository("https://github.com/" + repository);
            if (canonical == null || !string.Equals(canonical, repository, StringComparison.OrdinalIgnoreCase))
                return false;
            int slash = canonical.IndexOf('/');
            lock (Gate)
                return current?.PublicWrite == true && current.Login.Length == slash &&
                    canonical.StartsWith(current.Login, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool TrustedRest(Uri uri) => uri != null && uri.IsAbsoluteUri &&
            uri.Scheme == "https" && uri.IdnHost == "api.github.com" && uri.IsDefaultPort &&
            uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

        private static bool TryReadScope(string scope, ref bool publicWrite)
        {
            switch (scope.Trim())
            {
                case "":
                case "offline_access":
                    return true;
                case PublicRepoScope:
                    publicWrite = true;
                    return true;
                default:
                    return false;
            }
        }

        private static bool ResponseScopes(HttpResponseMessage response, bool allowWrite, out bool? publicWrite)
        {
            publicWrite = null;
            if (!response.Headers.TryGetValues("X-OAuth-Scopes", out var headers)) return true;
            bool granted = false;
            foreach (string header in headers)
                foreach (string scope in header.Split(','))
                    if (!TryReadScope(scope, ref granted)) return false;
            publicWrite = granted;
            return !granted || allowWrite;
        }

        internal static bool ObserveScopes(RequestSession request, HttpResponseMessage response)
        {
            lock (Gate)
            {
                if (request.Generation != generation || current == null || current.Access != request.Access) return true;
                if (!ResponseScopes(response, current.PublicWrite, out bool? publicWrite)) return false;
                if (publicWrite == false && current.PublicWrite)
                {
                    current.PublicWrite = false;
                    try { GitHubCredentials.Write(current); }
                    catch (Win32Exception) { }
                }
                return true;
            }
        }

        internal static HttpRequestMessage ReleaseRequest(Uri uri, RequestSession session)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (TrustedRest(uri) && uri.AbsolutePath.StartsWith("/repos/", StringComparison.Ordinal) &&
                session.Access != null && session.Generation == Generation)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Access);
            return request;
        }

        private static async Task<HttpResponseMessage> Identify(Credentials credentials, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credentials.Access);
            request.Headers.UserAgent.ParseAdd("TldModManager");
            var response = await Http.SendAsync(request, token).ConfigureAwait(false);
            try
            {
                response.EnsureSuccessStatusCode();
                if (!ResponseScopes(response, credentials.PublicWrite, out bool? publicWrite))
                    throw new IOException("GitHub returned permissions outside the selected access level.");
                if (publicWrite == false) credentials.PublicWrite = false;
                using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
                credentials.Login = Field(data.RootElement, "login");
                if (!ValidValue(credentials.Login, 100) || !data.RootElement.TryGetProperty("id", out var id) ||
                    !id.TryGetInt64(out long account) || account <= 0)
                    throw new IOException("GitHub did not return a valid account identity.");
                credentials.AccountId = account;
                return response;
            }
            catch { response.Dispose(); throw; }
        }

        private static async Task<JsonElement> Post(string endpoint, CancellationToken token,
            params (string Key, string Value)[] values)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.UserAgent.ParseAdd("TldModManager");
            request.Content = new FormUrlEncodedContent(Array.ConvertAll(values, item =>
                new System.Collections.Generic.KeyValuePair<string, string>(item.Key, item.Value)));
            using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            if (!response.IsSuccessStatusCode && Field(doc.RootElement, "error") == null)
                response.EnsureSuccessStatusCode();
            return doc.RootElement.Clone();
        }

        private static Credentials ReadTokens(JsonElement response, bool allowWrite)
        {
            string access = Field(response, "access_token"), refresh = Field(response, "refresh_token");
            string scopes = Field(response, "scope");
            if (!ValidToken(access) || !ValidToken(refresh) ||
                !string.Equals(Field(response, "token_type"), "bearer", StringComparison.OrdinalIgnoreCase) ||
                scopes == null)
                throw new IOException("GitHub did not return a valid expiring session.");
            bool publicWrite = false;
            foreach (string scope in scopes.Split(','))
                if (!TryReadScope(scope, ref publicWrite))
                    throw new IOException("GitHub returned permissions outside the selected access level.");
            if (publicWrite && !allowWrite)
                throw new IOException("GitHub returned permissions outside the selected access level.");
            var now = DateTimeOffset.UtcNow;
            return new Credentials { Access = access, Refresh = refresh, PublicWrite = publicWrite,
                AccessUntil = now.AddSeconds(Number(response, "expires_in", 86400)),
                RefreshUntil = now.AddSeconds(Number(response, "refresh_token_expires_in", 31_536_000)) };
        }

        private static string Field(JsonElement value, string key) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) &&
            field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        private static int OptionalNumber(JsonElement value, string key) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) &&
            field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out int result) ? result : 0;
        private static int Number(JsonElement value, string key, int maximum)
        {
            int number = OptionalNumber(value, key);
            return number > 0 && number <= maximum ? number : throw new IOException("GitHub returned an invalid session lifetime.");
        }

        private static bool ValidValue(string value, int limit)
        {
            if (string.IsNullOrEmpty(value) || value.Length > limit) return false;
            foreach (char c in value)
                if (c is not (>= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '-' or '_')) return false;
            return true;
        }
        private static bool ValidToken(string value) => ValidValue(value, 512);
    }
}
