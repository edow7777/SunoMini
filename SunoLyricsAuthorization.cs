using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class SunoLyricsAuthorization
{
    private const string Issuer = "https://studio-api-prod.suno.com/api/v2/external/oauth";
    private const string Resource = "https://api.suno.com/mcp";
    private const string Scope = "api:v0 library:read profile:read offline_access";
    private const string CallbackPath = "/suno-mini/oauth/callback";
    private const int MaxResponseBytes = 64 * 1024;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SunoMini official lyrics OAuth 1");
    private readonly HttpClient http;
    private readonly Action<Uri> openBrowser;
    private readonly string credentialsPath;
    private readonly object guard = new object();
    private readonly SemaphoreSlim operations = new SemaphoreSlim(1);
    private CancellationTokenSource connectionLifetime = new CancellationTokenSource();
    private Grant grant;
    private string lastConnectIssue;

    private sealed class Grant
    {
        internal string ClientId;
        internal string AccessToken;
        internal string RefreshToken;
        internal DateTimeOffset Expires;
        internal bool AllowProviderVisuals;
        internal bool CurrentBaseScope;
        internal Grant CleanupPrevious;
        internal Grant CleanupDerived;
    }

    internal SunoLyricsAuthorization(string dataDirectory)
        : this(dataDirectory, new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }, OpenSystemBrowser)
    {
    }

    internal SunoLyricsAuthorization(string dataDirectory, HttpMessageHandler handler, Action<Uri> browser)
    {
        credentialsPath = Path.Combine(dataDirectory, "suno-lyrics-oauth.dpapi");
        http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        openBrowser = browser;
        grant = ReadGrant();
    }

    internal bool IsConnected
    {
        get { lock (guard) return grant != null && grant.CurrentBaseScope && (grant.Expires > DateTimeOffset.UtcNow || grant.RefreshToken != null); }
    }

    internal string LastConnectIssue
    {
        get { lock (guard) return lastConnectIssue; }
    }

    internal bool HasStoredGrant
    {
        get { lock (guard) return grant != null; }
    }

    internal bool AllowsProviderVisuals
    {
        get { lock (guard) return grant != null && grant.CurrentBaseScope && grant.AllowProviderVisuals; }
    }

    internal Task<bool> ConnectAsync(CancellationToken cancellation)
    {
        return ConnectAsync(cancellation, false);
    }

    internal Task<bool> ConnectAsync(CancellationToken cancellation, bool allowProviderVisuals)
    {
        return ConnectAsync(cancellation, allowProviderVisuals, false);
    }

    internal async Task<bool> ConnectAsync(CancellationToken cancellation, bool allowProviderVisuals, bool forceReconnect)
    {
        using (var lifetime = BeginOperation(cancellation))
        {
            lifetime.CancelAfter(TimeSpan.FromMinutes(10));
            var token = lifetime.Token;
            bool entered = false;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                await operations.WaitAsync(token).ConfigureAwait(false);
                entered = true;
                lock (guard) lastConnectIssue = null;
                if (IsConnected && !forceReconnect) return true;
                if (!forceReconnect)
                {
                    await ExpireAccessOnlyGrantAsync().ConfigureAwait(false);
                    var migration = await MigrateStoredGrantAsync(allowProviderVisuals, token).ConfigureAwait(false);
                    if (migration != StoredGrantMigration.Unavailable)
                        return migration == StoredGrantMigration.Connected;
                }
                token.ThrowIfCancellationRequested();
                listener.Start(4);
                var redirect = new Uri("http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + CallbackPath);
                var registration = new Dictionary<string, object>
                {
                    { "client_name", "SunoMini lyrics" },
                    { "application_type", "native" },
                    { "redirect_uris", new[] { redirect.AbsoluteUri } },
                    { "grant_types", new[] { "authorization_code", "refresh_token" } },
                    { "response_types", new[] { "code" } },
                    { "token_endpoint_auth_method", "none" },
                    { "scope", Scope }
                };
                var body = await PostAsync("/register/", new StringContent(Json().Serialize(registration), Encoding.UTF8, "application/json"), token).ConfigureAwait(false);
                string clientId = Value(body, "client_id");
                string authMethod = Value(body, "token_endpoint_auth_method");
                // Registration describes client capabilities. Validate the scopes issued with the actual token.
                if (clientId == null || Value(body, "client_secret") != null ||
                    (authMethod != null && authMethod != "none")) return false;

                var state = RandomValue();
                var verifier = RandomValue();
                var authorize = new Uri(Issuer + "/authorize/?" + Query(new Dictionary<string, string>
                {
                    { "response_type", "code" }, { "client_id", clientId },
                    { "redirect_uri", redirect.AbsoluteUri }, { "scope", Scope },
                    { "state", state }, { "code_challenge", Challenge(verifier) },
                    { "code_challenge_method", "S256" }, { "resource", Resource }
                }));
                token.ThrowIfCancellationRequested();
                openBrowser(authorize);

                var code = await ReceiveCodeAsync(listener, redirect, state, token).ConfigureAwait(false);
                if (code == null) return false;
                var exchange = await PostAsync("/token/", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    { "grant_type", "authorization_code" }, { "client_id", clientId },
                    { "code", code }, { "redirect_uri", redirect.AbsoluteUri },
                    { "code_verifier", verifier }, { "resource", Resource }
                }), token).ConfigureAwait(false);
                var next = await ResolveConnectGrantAsync(exchange, clientId, allowProviderVisuals, token).ConfigureAwait(false);
                return next != null && PublishGrant(next, token);
            }
            catch (Exception error) { if (!IsConnectionError(error)) throw; return false; }
            finally
            {
                listener.Stop();
                if (entered) operations.Release();
            }
        }
    }

    internal async Task<string> GetAccessTokenAsync(CancellationToken cancellation)
    {
        using (var lifetime = BeginOperation(cancellation))
        {
            var token = lifetime.Token;
            bool entered = false;
            try
            {
                await operations.WaitAsync(token).ConfigureAwait(false);
                entered = true;
                Grant current;
                lock (guard)
                {
                    current = grant;
                    if (current == null || !current.CurrentBaseScope) return null;
                    var refreshLeadSeconds = current.RefreshToken != null ? 30 : 0;
                    if (current.AccessToken != null && current.Expires > DateTimeOffset.UtcNow.AddSeconds(refreshLeadSeconds))
                    {
                        token.ThrowIfCancellationRequested();
                        return current.AccessToken;
                    }
                }
                if (current.RefreshToken == null)
                {
                    await ExpireAccessOnlyGrantAsync().ConfigureAwait(false);
                    return null;
                }

                var fields = new Dictionary<string, string>
                {
                    { "grant_type", "refresh_token" }, { "client_id", current.ClientId },
                    { "refresh_token", current.RefreshToken }, { "resource", Resource }
                };
                if (current.AllowProviderVisuals) fields.Add("scope", Scope);
                var response = await PostAsync("/token/", new FormUrlEncodedContent(fields), token).ConfigureAwait(false);
                bool rejectedScope = !HasAcceptableScope(response, current.AllowProviderVisuals);
                var next = ParseGrant(response, current.ClientId, current.RefreshToken, current.AllowProviderVisuals);
                if (next != null)
                {
                    if (current.AllowProviderVisuals && !next.AllowProviderVisuals)
                        KeepVerifiedAccessOnly(next, current, Credentials(response, current.ClientId));
                    if (PublishGrant(next, token)) return next.AccessToken;
                }
                string error = Value(response, "error");
                if (error == "invalid_grant" || error == "invalid_client" || rejectedScope)
                {
                    lock (guard)
                    {
                        if (!token.IsCancellationRequested && ReferenceEquals(current, grant))
                        {
                            grant = null;
                            DeleteGrant();
                        }
                    }
                }
                if (rejectedScope) await RevokeGrantsAsync(current, Credentials(response, current.ClientId)).ConfigureAwait(false);
                return null;
            }
            catch (Exception error) { if (!IsConnectionError(error)) throw; return null; }
            finally { if (entered) operations.Release(); }
        }
    }

    internal void ClearInvalidAccessToken()
    {
        ClearInvalidAccessToken(null);
    }

    internal void ClearInvalidAccessToken(string rejectedToken)
    {
        Grant accessOnly = null;
        lock (guard)
        {
            if (grant == null || (rejectedToken != null && grant.AccessToken != rejectedToken)) return;
            if (grant.RefreshToken == null)
            {
                accessOnly = grant;
                grant = null;
            }
            else grant.AccessToken = null;
        }
        if (accessOnly != null) Task.Run(() => RevokeGrantsAsync(accessOnly, accessOnly.CleanupPrevious, accessOnly.CleanupDerived));
    }

    internal void Disconnect()
    {
        Grant disconnected;
        lock (guard)
        {
            connectionLifetime.Cancel();
            connectionLifetime.Dispose();
            connectionLifetime = new CancellationTokenSource();
            lastConnectIssue = null;
            disconnected = grant;
            grant = null;
            DeleteGrant();
        }
        if (disconnected != null) Task.Run(() => RevokeGrantsAsync(disconnected, disconnected.CleanupPrevious, disconnected.CleanupDerived));
    }

    private async Task RevokeAsync(Grant disconnected, CancellationToken cancellation)
    {
        var token = RevocationToken(disconnected);
        if (token == null) return;
        try
        {
            await PostAsync("/revoke_token/", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                { "token", token }, { "client_id", disconnected.ClientId },
                { "token_type_hint", disconnected.RefreshToken != null ? "refresh_token" : "access_token" }
            }), cancellation).ConfigureAwait(false);
        }
        catch (Exception error) { if (!IsConnectionError(error)) throw; }
    }

    private async Task<Grant> ResolveConnectGrantAsync(Dictionary<string, object> response, string clientId, bool allowProviderVisuals, CancellationToken token)
    {
        if (HasAcceptableScope(response, false)) return ParseGrant(response, clientId, null, allowProviderVisuals);

        var previous = Credentials(response, clientId);
        Dictionary<string, object> narrowed = null;
        var scope = ReadScopes(response);
        bool attemptedNarrowing = previous.RefreshToken != null &&
            Array.TrueForAll(Scope.Split(' '), item => Array.IndexOf(scope, item) >= 0);
        if (attemptedNarrowing)
        {
            try
            {
                narrowed = await PostAsync("/token/", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    { "grant_type", "refresh_token" }, { "client_id", clientId },
                    { "refresh_token", previous.RefreshToken }, { "resource", Resource },
                    { "scope", Scope }
                }), token).ConfigureAwait(false);
            }
            catch (Exception error) { if (!IsConnectionError(error)) throw; }
        }

        Grant next = null;
        if (narrowed != null && narrowed.ContainsKey("scope") && HasAcceptableScope(narrowed, false) &&
            Array.IndexOf(ReadScopes(narrowed), "api:v0") >= 0)
            next = ParseGrant(narrowed, clientId, null, allowProviderVisuals);

        var latest = Credentials(narrowed, clientId);
        if (next == null && allowProviderVisuals && !token.IsCancellationRequested)
        {
            if (HasExactVisualsScope(narrowed))
            {
                // Explicitly permitted scope on the newest token response. Never substitute an older rotated credential.
                bool previousWasAllowed = HasExactVisualsScope(response);
                var accepted = ParseGrant(narrowed, clientId, previousWasAllowed ? previous.RefreshToken : null, true);
                if (accepted != null)
                {
                    if (!previousWasAllowed)
                        await RevokeGrantsAsync(previous, Credentials(null, clientId)).ConfigureAwait(false);
                    return accepted;
                }
            }
            else
            {
                string denial = Value(narrowed, "error");
                bool noReplacement = !attemptedNarrowing || denial == "invalid_scope" || denial == "unsupported_grant_type";
                if (noReplacement && HasExactVisualsScope(response))
                {
                    var accepted = ParseGrant(response, clientId, null, true);
                    if (accepted != null) return accepted;
                }
            }
        }
        if (next != null)
        {
            KeepVerifiedAccessOnly(next, previous, latest);
            return next;
        }
        await RevokeGrantsAsync(previous, latest).ConfigureAwait(false);
        string issue = HasExactVisualsScope(response) ? "unexpected_scope_visuals" : "unexpected_scope";
        lock (guard) { if (!token.IsCancellationRequested) lastConnectIssue = issue; }
        return null;
    }

    private static void KeepVerifiedAccessOnly(Grant next, Grant previous, Grant latest)
    {
        // Keep broader refresh credentials only for eventual cleanup. Revoking them now may also
        // invalidate the scope-confirmed access token before it can be used.
        next.RefreshToken = null;
        latest.AccessToken = null;
        next.CleanupPrevious = previous;
        next.CleanupDerived = latest;
    }

    private async Task ExpireAccessOnlyGrantAsync()
    {
        Grant expired;
        lock (guard)
        {
            expired = grant;
            if (expired == null || expired.RefreshToken != null || expired.Expires > DateTimeOffset.UtcNow) return;
            grant = null;
        }
        await RevokeGrantsAsync(expired, expired.CleanupPrevious, expired.CleanupDerived).ConfigureAwait(false);
    }

    private static Grant Credentials(Dictionary<string, object> response, string clientId)
    {
        return new Grant
        {
            ClientId = clientId,
            AccessToken = Value(response, "access_token"),
            RefreshToken = Value(response, "refresh_token")
        };
    }

    private static string RevocationToken(Grant rejected)
    {
        return rejected.RefreshToken ?? rejected.AccessToken;
    }

    private async Task RevokeGrantsAsync(params Grant[] credentials)
    {
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
        {
            var requests = new List<Task>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in credentials)
            {
                if (item == null) continue;
                string token = RevocationToken(item);
                if (token != null && seen.Add(token)) requests.Add(RevokeAsync(item, deadline.Token));
            }
            await Task.WhenAll(requests).ConfigureAwait(false);
        }
    }

    private enum StoredGrantMigration { Unavailable, Deferred, Connected }

    private async Task<StoredGrantMigration> MigrateStoredGrantAsync(bool allowProviderVisuals, CancellationToken token)
    {
        Grant legacy;
        lock (guard)
        {
            token.ThrowIfCancellationRequested();
            legacy = grant;
        }
        if (legacy == null || legacy.CurrentBaseScope) return StoredGrantMigration.Unavailable;

        Dictionary<string, object> response;
        try
        {
            response = await PostAsync("/token/", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                { "grant_type", "refresh_token" }, { "client_id", legacy.ClientId },
                { "refresh_token", legacy.RefreshToken }, { "resource", Resource }, { "scope", Scope }
            }), token).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            if (!IsConnectionError(error)) throw;
            response = null;
        }

        string denial = Value(response, "error");
        bool terminalDenial = denial == "invalid_grant" || denial == "invalid_client" ||
            denial == "invalid_scope" || denial == "unauthorized_client" ||
            denial == "access_denied" || denial == "unsupported_grant_type" || denial == "invalid_request";
        if (response == null || (denial != null && !terminalDenial))
        {
            lock (guard) { if (!token.IsCancellationRequested) lastConnectIssue = "migration_transient"; }
            return StoredGrantMigration.Deferred;
        }

        // A prior visual grant is portable only with both recorded and current explicit permission.
        bool mayKeepVisualRefresh = allowProviderVisuals && legacy.AllowProviderVisuals;
        Grant migrated = response.ContainsKey("scope")
            ? ParseGrant(response, legacy.ClientId, mayKeepVisualRefresh ? legacy.RefreshToken : null, allowProviderVisuals)
            : null;
        if (migrated != null)
        {
            if (!migrated.AllowProviderVisuals || !mayKeepVisualRefresh)
                KeepVerifiedAccessOnly(migrated, legacy, Credentials(response, legacy.ClientId));
            if (PublishGrant(migrated, token)) return StoredGrantMigration.Connected;
            var issued = Credentials(response, legacy.ClientId);
            await RevokeGrantsAsync(legacy, issued).ConfigureAwait(false);
            return StoredGrantMigration.Deferred;
        }

        lock (guard)
        {
            if (!token.IsCancellationRequested && ReferenceEquals(grant, legacy))
            {
                grant = null;
                DeleteGrant();
            }
        }
        await RevokeGrantsAsync(legacy, Credentials(response, legacy.ClientId)).ConfigureAwait(false);
        return StoredGrantMigration.Unavailable;
    }

    private CancellationTokenSource BeginOperation(CancellationToken external)
    {
        lock (guard) return CancellationTokenSource.CreateLinkedTokenSource(external, connectionLifetime.Token);
    }

    private bool PublishGrant(Grant next, CancellationToken token)
    {
        lock (guard)
        {
            if (token.IsCancellationRequested) return false;
            if (next.RefreshToken != null) SaveGrant(next);
            else if (grant != null && grant.RefreshToken != null) DeleteGrant();
            grant = next;
            return true;
        }
    }

    private static bool IsConnectionError(Exception error)
    {
        return error is OperationCanceledException || error is HttpRequestException || error is IOException ||
            error is SocketException || error is ObjectDisposedException || error is UnauthorizedAccessException ||
            error is System.ComponentModel.Win32Exception || error is CryptographicException;
    }

    private async Task<Dictionary<string, object>> PostAsync(string path, HttpContent content, CancellationToken token)
    {
        using (content)
        using (var request = new HttpRequestMessage(HttpMethod.Post, Issuer + path))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            request.Content = content;
            request.Headers.Accept.ParseAdd("application/json");
            using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
            {
                int status = (int)response.StatusCode;
                if ((status < 200 || status >= 300) && status != 400 && status != 401) return null;
                if (response.Content == null || response.Content.Headers.ContentLength > MaxResponseBytes) return null;
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (timeout.Token.Register(stream.Dispose))
                using (var buffer = new MemoryStream())
                {
                    var chunk = new byte[4096];
                    int count;
                    while ((count = await stream.ReadAsync(chunk, 0, chunk.Length, timeout.Token).ConfigureAwait(false)) != 0)
                    {
                        if (buffer.Length + count > MaxResponseBytes) return null;
                        buffer.Write(chunk, 0, count);
                    }
                    var data = Decode(buffer.ToArray());
                    if (data == null) return null;
                    if (status >= 200 && status < 300) return data;
                    return new Dictionary<string, object> { { "error", Value(data, "error") } };
                }
            }
        }
    }

    private static Grant ParseGrant(Dictionary<string, object> body, string clientId, string previousRefresh, bool allowProviderVisuals)
    {
        string access = Value(body, "access_token");
        string type = Value(body, "token_type");
        object rawExpiry;
        int seconds;
        if (access == null || !HasAcceptableScope(body, allowProviderVisuals) || !string.Equals(type, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            !body.TryGetValue("expires_in", out rawExpiry) ||
            !int.TryParse(Convert.ToString(rawExpiry, CultureInfo.InvariantCulture), out seconds) || seconds <= 0)
            return null;
        return new Grant
        {
            ClientId = clientId,
            AccessToken = access,
            RefreshToken = Value(body, "refresh_token") ?? previousRefresh,
            Expires = DateTimeOffset.UtcNow.AddSeconds(seconds),
            CurrentBaseScope = true,
            AllowProviderVisuals = allowProviderVisuals && (HasExactVisualsScope(body) ||
                (previousRefresh != null && !body.ContainsKey("scope")))
        };
    }

    private static bool HasAcceptableScope(Dictionary<string, object> fields, bool allowProviderVisuals)
    {
        // OAuth omits scope when it matches the authorization request.
        if (fields == null || !fields.ContainsKey("scope")) return true;
        if (allowProviderVisuals && HasExactVisualsScope(fields)) return true;
        var granted = ReadScopes(fields);
        var requested = Scope.Split(' ');
        foreach (string item in granted)
            if (Array.IndexOf(requested, item) < 0) return false;
        return Array.IndexOf(granted, "api:v0") >= 0 && Array.IndexOf(granted, "library:read") >= 0 &&
            Array.IndexOf(granted, "profile:read") >= 0;
    }

    private static bool HasExactVisualsScope(Dictionary<string, object> fields)
    {
        var granted = ReadScopes(fields);
        var requested = Scope.Split(' ');
        return granted.Length == requested.Length + 1 && Array.IndexOf(granted, "visuals") >= 0 &&
            Array.TrueForAll(requested, item => Array.IndexOf(granted, item) >= 0);
    }

    private static string[] ReadScopes(Dictionary<string, object> fields)
    {
        string scope = Value(fields, "scope");
        return scope == null ? new string[0] : scope.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
    }

    private Grant ReadGrant()
    {
        try
        {
            if (!File.Exists(credentialsPath) || new FileInfo(credentialsPath).Length > MaxResponseBytes) return null;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(credentialsPath), Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var data = Decode(bytes);
                string clientId = Value(data, "client_id");
                string refresh = Value(data, "refresh_token");
                if (clientId == null || refresh == null) return null;
                object allowProviderVisuals;
                bool allowed = data.TryGetValue("allow_provider_visuals", out allowProviderVisuals) && object.Equals(allowProviderVisuals, true);
                return new Grant
                {
                    ClientId = clientId,
                    RefreshToken = refresh,
                    AllowProviderVisuals = allowed,
                    CurrentBaseScope = Value(data, "approved_base_scope") == Scope
                };
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }
        catch (Exception error) { if (!IsConnectionError(error)) throw; return null; }
    }

    private void SaveGrant(Grant replacement)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(credentialsPath));
        var record = new Dictionary<string, object>
        {
            { "client_id", replacement.ClientId }, { "refresh_token", replacement.RefreshToken },
            { "allow_provider_visuals", replacement.AllowProviderVisuals },
            { "approved_base_scope", Scope }
        };
        var clear = Encoding.UTF8.GetBytes(Json().Serialize(record));
        var temporary = credentialsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var protectedBytes = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(protectedBytes, 0, protectedBytes.Length);
                file.Flush(true);
            }
            if (File.Exists(credentialsPath)) File.Replace(temporary, credentialsPath, null);
            else File.Move(temporary, credentialsPath);
        }
        finally
        {
            Array.Clear(clear, 0, clear.Length);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private void DeleteGrant()
    {
        try { File.Delete(credentialsPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static async Task<string> ReceiveCodeAsync(TcpListener listener, Uri redirect, string state, CancellationToken token)
    {
        using (token.Register(listener.Stop))
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                token.ThrowIfCancellationRequested();
                using (var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false))
                using (var exchange = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    exchange.CancelAfter(TimeSpan.FromSeconds(2));
                    using (exchange.Token.Register(client.Close))
                    {
                        Dictionary<string, object> callback = null;
                        try
                        {
                            var stream = client.GetStream();
                            callback = await ReadCallbackAsync(stream, redirect, state, exchange.Token).ConfigureAwait(false);
                            await ReplyAsync(stream, callback != null, exchange.Token).ConfigureAwait(false);
                        }
                        catch (Exception error) { if (!IsConnectionError(error)) throw; }
                        if (callback != null) return Value(callback, "code");
                    }
                }
            }
        }
        return null;
    }

    private static async Task<Dictionary<string, object>> ReadCallbackAsync(NetworkStream stream, Uri redirect, string expectedState, CancellationToken token)
    {
        var bytes = new byte[8192];
        int used = 0;
        string head = null;
        while (used < bytes.Length)
        {
            int next = await stream.ReadAsync(bytes, used, bytes.Length - used, token).ConfigureAwait(false);
            if (next == 0) return null;
            used += next;
            string input = Encoding.ASCII.GetString(bytes, 0, used);
            int end = input.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end < 0) continue;
            head = input.Substring(0, end);
            break;
        }
        if (head == null) return null;
        string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
        string[] request = lines[0].Split(' ');
        if (request.Length != 3 || request[0] != "GET" ||
            (request[2] != "HTTP/1.1" && request[2] != "HTTP/1.0") ||
            !request[1].StartsWith(CallbackPath + "?", StringComparison.Ordinal)) return null;
        string host = null;
        for (int i = 1; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) continue;
            if (host != null) return null;
            host = lines[i].Substring(5).Trim();
        }
        if (!string.Equals(host, redirect.Authority, StringComparison.OrdinalIgnoreCase)) return null;
        var parameters = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (string field in request[1].Substring(CallbackPath.Length + 1).Split('&'))
        {
            int split = field.IndexOf('=');
            if (split < 1) return null;
            string key = Uri.UnescapeDataString(field.Substring(0, split).Replace("+", " "));
            string value = Uri.UnescapeDataString(field.Substring(split + 1).Replace("+", " "));
            if (parameters.ContainsKey(key)) return null;
            parameters.Add(key, value);
        }
        string issuer = Value(parameters, "iss");
        if (!StateMatches(Value(parameters, "state"), expectedState) ||
            (parameters.ContainsKey("iss") && issuer != Issuer)) return null;
        bool hasCode = Value(parameters, "code") != null;
        bool hasError = Value(parameters, "error") != null;
        return hasCode != hasError ? parameters : null;
    }

    private static async Task ReplyAsync(NetworkStream stream, bool valid, CancellationToken token)
    {
        const string accepted = "SunoMini received the authorization response. You can close this tab.";
        const string rejected = "This SunoMini authorization response could not be verified.";
        string body = valid ? accepted : rejected;
        string status = valid ? "200 OK" : "400 Bad Request";
        var response = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: " + body.Length + "\r\n\r\n" + body);
        await stream.WriteAsync(response, 0, response.Length, token).ConfigureAwait(false);
    }

    private static bool StateMatches(string provided, string expected)
    {
        if (provided == null || provided.Length != expected.Length) return false;
        int difference = 0;
        for (int i = 0; i < expected.Length; i++) difference |= provided[i] ^ expected[i];
        return difference == 0;
    }

    private static string RandomValue()
    {
        byte[] bytes = new byte[32];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
        return Base64Url(bytes);
    }

    private static string Challenge(string verifier)
    {
        using (var sha256 = SHA256.Create()) return Base64Url(sha256.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
    }

    private static string Base64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string Query(Dictionary<string, string> parameters)
    {
        var pairs = new List<string>();
        foreach (var item in parameters) pairs.Add(Uri.EscapeDataString(item.Key) + "=" + Uri.EscapeDataString(item.Value));
        return string.Join("&", pairs);
    }

    private static void OpenSystemBrowser(Uri uri)
    {
        using (var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })) { }
    }

    private static JavaScriptSerializer Json()
    {
        return new JavaScriptSerializer { MaxJsonLength = MaxResponseBytes, RecursionLimit = 12 };
    }

    private static Dictionary<string, object> Decode(byte[] bytes)
    {
        try { return Json().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes)); }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static string Value(Dictionary<string, object> fields, string key)
    {
        object value;
        if (fields == null || !fields.TryGetValue(key, out value)) return null;
        string result = value as string;
        if (string.IsNullOrWhiteSpace(result) || result.Length > 8192) return null;
        foreach (char c in result) if (char.IsControl(c)) return null;
        return result;
    }
}
