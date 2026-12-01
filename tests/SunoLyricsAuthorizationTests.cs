using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class SunoLyricsAuthorizationTests
{
    private static void Main(string[] args)
    {
        RunAsync(args[0]).GetAwaiter().GetResult();
        Console.WriteLine("Suno native OAuth mock tests passed.");
    }

    private static async Task RunAsync(string directory)
    {
        var service = new Service();
        var browserResult = new TaskCompletionSource<bool>();
        Action<Uri> browserAction = uri =>
        {
            var browser = Task.Run(() => BrowserAsync(uri, service));
            browser.ContinueWith(t => browserResult.TrySetResult(t.Status == TaskStatus.RanToCompletion && t.Result));
        };
        var client = new SunoLyricsAuthorization(directory, service, browserAction);

        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
        {
            Check(!client.IsConnected, "Initially disconnected.");
            Check(await client.GetAccessTokenAsync(timeout.Token) == null && service.RegistrationCalls == 0,
                "Passive lookup must not authorize.");
            Check(await client.ConnectAsync(timeout.Token), "Explicit connect via loopback.");
            Check(await browserResult.Task, "Wrong origin, issuer, state and duplicate query were rejected.");
            Check(service.RegisteredRedirect != null && service.RegistrationCalls == 1 && service.CodeCalls == 1,
                "Public native registration and code were processed once.");
            Check(await client.GetAccessTokenAsync(timeout.Token) == "test-access", "Access retrieved without another request.");

            var path = Path.Combine(directory, "suno-lyrics-oauth.dpapi");
            Check(File.Exists(path) && !Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("test-refresh"),
                "DPAPI grant contains no plaintext refresh token.");
            var originalGrant = File.ReadAllBytes(path);
            var cancelledReconnect = new SunoLyricsAuthorization(directory, service, _ => { throw new OperationCanceledException(); });
            Check(!await cancelledReconnect.ConnectAsync(timeout.Token, true, true) && cancelledReconnect.IsConnected &&
                Convert.ToBase64String(File.ReadAllBytes(path)) == Convert.ToBase64String(originalGrant),
                "Cancelled forced reconnect retains the working grant.");
            var rejectedService = new Service { BroadGrant = true };
            var rejectedReconnect = new SunoLyricsAuthorization(directory, rejectedService, uri => { Task.Run(() => BrowserAsync(uri, rejectedService)); });
            Check(!await rejectedReconnect.ConnectAsync(timeout.Token, true, true) && rejectedReconnect.IsConnected &&
                Convert.ToBase64String(File.ReadAllBytes(path)) == Convert.ToBase64String(originalGrant),
                "Rejected forced reconnect retains the working grant.");
            var reloaded = new SunoLyricsAuthorization(directory, service, _ => { throw new InvalidOperationException("Unexpected browser."); });
            service.FailRefresh = true;
            Check(await reloaded.GetAccessTokenAsync(timeout.Token) == null && reloaded.IsConnected && File.Exists(path),
                "Network loss keeps the persisted grant for a later retry.");
            service.FailRefresh = false;
            Check(reloaded.IsConnected && await reloaded.GetAccessTokenAsync(timeout.Token) == "test-refreshed", "DPAPI reload and refresh.");
            client.ClearInvalidAccessToken("older-rejected-credential");
            Check(await client.GetAccessTokenAsync(timeout.Token) == "test-access", "Late rejection cannot clear a fresh credential.");
            client.ClearInvalidAccessToken("test-access");
            Check(await client.GetAccessTokenAsync(timeout.Token) == "test-refreshed" && service.RefreshCalls == 2,
                "Invalid access token can be replaced via refresh.");
            client.Disconnect();
            Check(!client.IsConnected && !File.Exists(path), "Disconnect clears local grant immediately.");
            Check(await service.Revocation.Task, "Explicit disconnect made bounded remote revocation request.");
            var again = new SunoLyricsAuthorization(directory, service, _ => { throw new InvalidOperationException("Unexpected browser."); });
            Check(!again.IsConnected, "Disconnected grant stays removed after restart.");

            service.BlockCode = new TaskCompletionSource<bool>();
            var pending = client.ConnectAsync(timeout.Token);
            Check(await Task.WhenAny(service.CodeEntered.Task, Task.Delay(5000)) == service.CodeEntered.Task, "Mock exchange was reached.");
            client.Disconnect();
            service.BlockCode.SetResult(true);
            Check(!await pending && !client.IsConnected && !File.Exists(path), "A canceled grant cannot resurrect local authorization.");
            service.BlockCode = null;
            service.BroadGrant = true;
            Check(!await client.ConnectAsync(timeout.Token) && !client.IsConnected && !File.Exists(path),
                "A provider grant with write and credit scope is rejected.");
            Check(await Task.WhenAny(service.RejectedAccessRevocation.Task, Task.Delay(3000)) == service.RejectedAccessRevocation.Task &&
                await service.RejectedAccessRevocation.Task, "The rejected access token gets a best-effort revoke.");
            service.BroadGrant = false;
            Check(await client.ConnectAsync(timeout.Token), "Reconnect after rejecting an overbroad grant.");
            service.BroadGrant = true;
            client.ClearInvalidAccessToken();
            Check(await client.GetAccessTokenAsync(timeout.Token) == null && !client.IsConnected && !File.Exists(path),
                "An overbroad refresh cannot replace an existing grant.");
            Check(await Task.WhenAny(service.RejectedRefreshRevocation.Task, Task.Delay(3000)) == service.RejectedRefreshRevocation.Task &&
                await service.RejectedRefreshRevocation.Task, "The rejected refresh token gets a best-effort revoke.");
            service.BroadGrant = false;
            Check(await client.ConnectAsync(timeout.Token), "Connect before testing a revoked authorization.");
            service.Revoked = true;
            client.ClearInvalidAccessToken();
            Check(await client.GetAccessTokenAsync(timeout.Token) == null && !client.IsConnected && !File.Exists(path),
                "Explicit invalid_grant clears the persisted authorization.");

            service.Revoked = false;
            service.NarrowOutcome = "narrow";
            Check(await client.ConnectAsync(timeout.Token) && client.LastConnectIssue == null, "An explicit narrowed grant works.");
            Check(await client.GetAccessTokenAsync(timeout.Token) == "test-narrow-access" && !File.Exists(path),
                "Only narrowed access is kept in memory; neither refresh is persisted.");
            Check(service.NarrowCalls == 1 && service.InitialVisualRevokeCalls == 0 && service.RotatedVisualRevokeCalls == 0,
                "Successful narrowing does not revoke the grant before use.");
            client.Disconnect();
            await WaitUntilAsync(() => service.InitialVisualRevokeCalls == 1 && service.RotatedVisualRevokeCalls == 1,
                "Disconnect purges deferred refresh credentials.");

            foreach (string failure in new[] { "still-wide", "scope-omitted" })
            {
                service.NarrowOutcome = failure;
                int before = service.NarrowCalls;
                Check(!await client.ConnectAsync(timeout.Token) && client.LastConnectIssue == "unexpected_scope_visuals",
                    "The provider must explicitly confirm removal of the visual permission.");
                Check(!client.IsConnected && !File.Exists(path), "No rejected credentials are exposed or persisted.");
                Check(service.NarrowCalls == before + 1 && service.InitialVisualRevokeCalls == before + 1 &&
                    service.RotatedVisualRevokeCalls == before + 1, "Both rejected refresh generations are cleaned up before return.");
            }

            service.NarrowOutcome = "still-wide";
            Check(await client.ConnectAsync(timeout.Token, true) && client.AllowsProviderVisuals && File.Exists(path),
                "Explicit consent accepts and stores exactly the five-scope grant.");
            Check(await client.GetAccessTokenAsync(timeout.Token) == "test-narrow-access", "Use the latest accepted access token.");
            var visualsReloaded = new SunoLyricsAuthorization(directory, service, _ => { throw new InvalidOperationException("Unexpected browser."); });
            Check(visualsReloaded.IsConnected && visualsReloaded.AllowsProviderVisuals, "DPAPI reload preserves actual optional-scope consent.");
            service.NarrowOutcome = "routine-narrow";
            Check(await visualsReloaded.GetAccessTokenAsync(timeout.Token) == "test-narrow-access" &&
                !visualsReloaded.AllowsProviderVisuals && !File.Exists(path), "Explicit narrowing drops the stored visual grant.");
            client.Disconnect();
            Check(!client.AllowsProviderVisuals, "Disconnect clears optional consent.");

            service.NarrowOutcome = "unexpected-extra";
            Check(!await client.ConnectAsync(timeout.Token, true) && !client.AllowsProviderVisuals && !File.Exists(path),
                "Visuals approval never permits credits or any extra scope.");

            service.NarrowOutcome = "still-wide-without-refresh";
            Check(await client.ConnectAsync(timeout.Token, true) && client.AllowsProviderVisuals && File.Exists(path),
                "Latest exact optional response can reuse the still-valid approved refresh if no replacement was returned.");
            visualsReloaded = new SunoLyricsAuthorization(directory, service, _ => { throw new InvalidOperationException("Unexpected browser."); });
            service.NarrowOutcome = "routine-prior";
            Check(await visualsReloaded.GetAccessTokenAsync(timeout.Token) == "test-narrow-access" && visualsReloaded.AllowsProviderVisuals,
                "Reload uses the approved predecessor where refresh was omitted.");
            service.NarrowOutcome = "routine-broad";
            visualsReloaded.ClearInvalidAccessToken();
            Check(await visualsReloaded.GetAccessTokenAsync(timeout.Token) == null &&
                !visualsReloaded.AllowsProviderVisuals && !File.Exists(path), "Routine refresh refuses optional scopes plus an unapproved extra.");

            service.NarrowOutcome = null;
            service.MigrationMode = "denied";
            WriteLegacyGrant(path, true);
            var legacy = new SunoLyricsAuthorization(directory, service, browserAction);
            int previousRefreshCalls = service.RefreshCalls;
            Check(legacy.HasStoredGrant && !legacy.IsConnected && !legacy.AllowsProviderVisuals &&
                await legacy.GetAccessTokenAsync(timeout.Token) == null && service.RefreshCalls == previousRefreshCalls,
                "Old grants do not passively refresh or claim to be ready without profile permission.");
            Check(await legacy.ConnectAsync(timeout.Token) && legacy.IsConnected && service.LegacyRevokeCalls == 1,
                "A fresh explicit connection retires the old authorization and acquires the current grant.");
            legacy.Disconnect();
            service.OmitProfile = true;
            Check(!await legacy.ConnectAsync(timeout.Token) && !legacy.IsConnected && !File.Exists(path),
                "Explicit token scope without required profile permission is rejected.");

            int registrations = service.RegistrationCalls;
            int cleanupCalls = service.LegacyRevokeCalls;
            int migrationCalls = service.MigrationCalls;
            WriteLegacyGrant(path, null);
            string protectedBefore = Convert.ToBase64String(File.ReadAllBytes(path));
            service.MigrationMode = "transient";
            legacy = new SunoLyricsAuthorization(directory, service, browserAction);
            Check(!await legacy.ConnectAsync(timeout.Token, true) && legacy.LastConnectIssue == "migration_transient" &&
                legacy.HasStoredGrant && !legacy.IsConnected && service.RegistrationCalls == registrations &&
                service.MigrationCalls == migrationCalls + 1 && service.LegacyRevokeCalls == cleanupCalls &&
                Convert.ToBase64String(File.ReadAllBytes(path)) == protectedBefore,
                "A transient scope verification preserves the exact stored record without starting browser sign-in.");

            service.MigrationMode = "visuals";
            Check(await legacy.ConnectAsync(timeout.Token, true) && legacy.AllowsProviderVisuals &&
                await legacy.GetAccessTokenAsync(timeout.Token) == "test-migrated-access" && !File.Exists(path) &&
                service.RegistrationCalls == registrations && service.MigrationCalls == migrationCalls + 2 &&
                service.LegacyRevokeCalls == cleanupCalls && service.LegacySuccessorRevokeCalls == 0,
                "Current explicit visuals consent accepts a verified access-only grant without revoking during first use.");
            legacy.Disconnect();
            await WaitUntilAsync(() => service.LegacyRevokeCalls == cleanupCalls + 1 && service.LegacySuccessorRevokeCalls == 1,
                "Disconnect purges cleanup-only migration refresh credentials.");

            WriteLegacyGrant(path, true);
            legacy = new SunoLyricsAuthorization(directory, service, browserAction);
            Check(await legacy.ConnectAsync(timeout.Token, true) && legacy.AllowsProviderVisuals && File.Exists(path) &&
                service.RegistrationCalls == registrations && service.MigrationCalls == migrationCalls + 3,
                "Previously recorded visuals consent plus current consent can persist a verified current grant.");
            var migratedReload = new SunoLyricsAuthorization(directory, service, browserAction);
            Check(migratedReload.IsConnected && migratedReload.AllowsProviderVisuals, "The upgraded base scope marker is persisted.");
            legacy.Disconnect();

            WriteLegacyGrant(path, null);
            service.MigrationMode = "narrow";
            legacy = new SunoLyricsAuthorization(directory, service, browserAction);
            Check(await legacy.ConnectAsync(timeout.Token) && !legacy.AllowsProviderVisuals && !File.Exists(path) &&
                service.RegistrationCalls == registrations && service.MigrationCalls == migrationCalls + 4,
                "An explicitly verified narrow token is available in memory without historical consent metadata.");
            legacy.Disconnect();
        }
    }

    private static void WriteLegacyGrant(string path, bool? previousVisuals)
    {
        var fields = new Dictionary<string, object>
        {
            { "client_id", "test-client" }, { "refresh_token", "test-legacy-refresh" }
        };
        if (previousVisuals.HasValue) fields["allow_provider_visuals"] = previousVisuals.Value;
        byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(fields));
        File.WriteAllBytes(path, ProtectedData.Protect(bytes, Encoding.UTF8.GetBytes("SunoMini official lyrics OAuth 1"),
            DataProtectionScope.CurrentUser));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string failure)
    {
        for (int i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        Check(condition(), failure);
    }

    private static async Task<bool> BrowserAsync(Uri uri, Service service)
    {
        var authorize = Fields(uri.Query.TrimStart('?'));
        Check(uri.Host == "studio-api-prod.suno.com" && uri.AbsolutePath.EndsWith("/authorize/"), "Provider browser host.");
        Check(authorize["scope"] == "api:v0 library:read profile:read offline_access" && authorize["resource"] == "https://api.suno.com/mcp" &&
            authorize["response_type"] == "code" && authorize["code_challenge_method"] == "S256", "Authorized operations and PKCE.");
        service.Challenge = authorize["code_challenge"];
        string redirect = authorize["redirect_uri"];
        var redirectUri = new Uri(redirect);
        Check(redirectUri.Host == "127.0.0.1" && redirect == service.RegisteredRedirect, "Loopback exact redirect.");
        string query = "?code=synthetic-code&state=" + Uri.EscapeDataString(authorize["state"]);
        using (var browser = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }))
        using (var wrongHost = new HttpRequestMessage(HttpMethod.Get, redirect + query))
        {
            wrongHost.Headers.Host = "other.example";
            Check((await browser.SendAsync(wrongHost)).StatusCode == HttpStatusCode.BadRequest, "Reject mismatched Host.");
            Check((await browser.GetAsync(redirect + "?code=synthetic-code&state=bad")).StatusCode == HttpStatusCode.BadRequest,
                "Reject wrong state.");
            Check((await browser.GetAsync(redirect + query + "&iss=other")).StatusCode == HttpStatusCode.BadRequest,
                "Reject wrong issuer.");
            Check((await browser.GetAsync(redirect + query + "&state=duplicate")).StatusCode == HttpStatusCode.BadRequest,
                "Reject duplicate state.");
            return (await browser.GetAsync(redirect + query)).StatusCode == HttpStatusCode.OK;
        }
    }

    private static Dictionary<string, string> Fields(string encoded)
    {
        var fields = new Dictionary<string, string>();
        foreach (var pair in encoded.Split('&'))
        {
            int split = pair.IndexOf('=');
            fields.Add(Uri.UnescapeDataString(pair.Substring(0, split)),
                Uri.UnescapeDataString(pair.Substring(split + 1).Replace("+", " ")));
        }
        return fields;
    }

    private static void Check(bool condition, string explanation)
    {
        if (!condition) throw new InvalidOperationException(explanation);
    }

    private sealed class Service : HttpMessageHandler
    {
        internal string RegisteredRedirect;
        internal int RegistrationCalls;
        internal int CodeCalls;
        internal int RefreshCalls;
        internal bool FailRefresh;
        internal bool BroadGrant;
        internal bool Revoked;
        internal int LegacyRevokeCalls;
        internal int LegacySuccessorRevokeCalls;
        internal int MigrationCalls;
        internal string MigrationMode;
        internal bool OmitProfile;
        internal string NarrowOutcome;
        internal int NarrowCalls;
        internal int InitialVisualRevokeCalls;
        internal int RotatedVisualRevokeCalls;
        internal string Challenge;
        internal TaskCompletionSource<bool> BlockCode;
        internal readonly TaskCompletionSource<bool> CodeEntered = new TaskCompletionSource<bool>();
        internal readonly TaskCompletionSource<bool> Revocation = new TaskCompletionSource<bool>();
        internal readonly TaskCompletionSource<bool> RejectedAccessRevocation = new TaskCompletionSource<bool>();
        internal readonly TaskCompletionSource<bool> RejectedRefreshRevocation = new TaskCompletionSource<bool>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = await request.Content.ReadAsStringAsync();
            var uri = request.RequestUri;
            Check(uri.Scheme == "https" && uri.Host == "studio-api-prod.suno.com" && request.Method == HttpMethod.Post,
                "Only expected HTTPS provider requests.");
            if (uri.AbsolutePath.EndsWith("/register/"))
            {
                RegistrationCalls++;
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                Check((string)data["token_endpoint_auth_method"] == "none" && (string)data["application_type"] == "native" &&
                    (string)data["scope"] == "api:v0 library:read profile:read offline_access", "Client has no secret or write scope.");
                RegisteredRedirect = (string)((System.Collections.ArrayList)data["redirect_uris"])[0];
                return Reply("{\"client_id\":\"test-client\",\"token_endpoint_auth_method\":\"none\",\"scope\":\"api:v0 library:read profile:read offline_access library:write credits:spend download profile:read\"}");
            }

            var fields = Fields(body);
            Check(fields["client_id"] == "test-client" && !fields.ContainsKey("client_secret"), "Public token endpoint request.");
            if (uri.AbsolutePath.EndsWith("/revoke_token/"))
            {
                if (fields["token"] == "test-legacy-refresh")
                    Interlocked.Increment(ref LegacyRevokeCalls);
                else if (fields["token"] == "test-legacy-successor")
                    Interlocked.Increment(ref LegacySuccessorRevokeCalls);
                else if (fields["token"] == "test-broad")
                    RejectedAccessRevocation.TrySetResult(fields["token_type_hint"] == "access_token");
                else if (fields["token"] == "test-broad-refresh")
                    RejectedRefreshRevocation.TrySetResult(fields["token_type_hint"] == "refresh_token");
                else
                {
                    if (fields["token"] == "test-visual-original")
                    {
                        Check(fields["token_type_hint"] == "refresh_token", "Revoke original refresh by type.");
                        await Task.Delay(35, cancellationToken);
                        Interlocked.Increment(ref InitialVisualRevokeCalls);
                    }
                    else if (fields["token"] == "test-visual-rotated")
                    {
                        Check(fields["token_type_hint"] == "refresh_token", "Revoke rotated refresh by type.");
                        await Task.Delay(35, cancellationToken);
                        Interlocked.Increment(ref RotatedVisualRevokeCalls);
                    }
                    else
                        Revocation.TrySetResult(fields["token"] == "test-refresh-rotated");
                }
                return Reply("{}");
            }

            Check(uri.AbsolutePath.EndsWith("/token/") && fields["resource"] == "https://api.suno.com/mcp", "Token resource binding.");
            if (fields["grant_type"] == "refresh_token")
            {
                if (fields["refresh_token"] == "test-legacy-refresh")
                {
                    Check(fields["scope"] == "api:v0 library:read profile:read offline_access", "Migration asks for current read scopes only.");
                    MigrationCalls++;
                    if (MigrationMode == "transient") throw new HttpRequestException("Mock network failure.");
                    if (MigrationMode == "denied")
                        return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"invalid_grant\"}") };
                    string scope = "api:v0 library:read profile:read offline_access" + (MigrationMode == "visuals" ? " visuals" : "");
                    return Reply("{\"access_token\":\"test-migrated-access\",\"refresh_token\":\"test-legacy-successor\",\"scope\":\"" +
                        scope + "\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
                }
                if (NarrowOutcome != null)
                {
                    string expectedRefresh = NarrowOutcome == "routine-narrow" || NarrowOutcome == "routine-broad" ?
                        "test-visual-rotated" : "test-visual-original";
                    Check(fields["refresh_token"] == expectedRefresh && fields["scope"] == "api:v0 library:read profile:read offline_access",
                        "Narrow refresh sends the matching credential only to the issuer and requests approved scopes.");
                    NarrowCalls++;
                    string scope = "";
                    if (NarrowOutcome == "narrow" || NarrowOutcome == "routine-narrow")
                        scope = "\"scope\":\"api:v0 library:read profile:read offline_access\",";
                    else if (NarrowOutcome == "unexpected-extra" || NarrowOutcome == "routine-broad")
                        scope = "\"scope\":\"api:v0 library:read profile:read offline_access visuals credits:spend\",";
                    else if (NarrowOutcome != "scope-omitted")
                        scope = "\"scope\":\"api:v0 library:read profile:read offline_access visuals\",";
                    string refresh = NarrowOutcome == "still-wide-without-refresh" ? "" : "\"refresh_token\":\"test-visual-rotated\",";
                    return Reply("{\"access_token\":\"test-narrow-access\"," + refresh + scope +
                        "\"token_type\":\"Bearer\",\"expires_in\":3600}");
                }
                if (FailRefresh) throw new HttpRequestException("Mock network failure.");
                RefreshCalls++;
                if (Revoked) return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"invalid_grant\"}") };
                if (BroadGrant) return Broad(true);
                return Reply("{\"access_token\":\"test-refreshed\",\"refresh_token\":\"test-refresh-rotated\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
            }

            CodeCalls++;
            Check(fields["code"] == "synthetic-code" && fields["redirect_uri"] == RegisteredRedirect, "Callback exchange binds exact redirect.");
            using (var sha = SHA256.Create())
            {
                var actual = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(fields["code_verifier"])))
                    .TrimEnd('=').Replace('+', '-').Replace('/', '_');
                Check(actual == Challenge, "S256 code challenge matches fresh verifier.");
            }
            var blocker = BlockCode;
            if (blocker != null)
            {
                CodeEntered.TrySetResult(true);
                await blocker.Task;
            }
            if (NarrowOutcome != null)
                return Reply("{\"access_token\":\"test-visual-access\",\"refresh_token\":\"test-visual-original\",\"scope\":\"api:v0 library:read profile:read offline_access visuals\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
            if (BroadGrant) return Broad(false);
            if (OmitProfile) return Reply("{\"access_token\":\"test-no-profile\",\"scope\":\"api:v0 library:read offline_access\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
            return Reply("{\"access_token\":\"test-access\",\"refresh_token\":\"test-refresh\",\"scope\":\"api:v0 library:read profile:read offline_access\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
        }

        private static HttpResponseMessage Broad(bool withRefresh)
        {
            string refresh = withRefresh ? "\"refresh_token\":\"test-broad-refresh\"," : "";
            return Reply("{\"access_token\":\"test-broad\"," + refresh + "\"scope\":\"api:v0 library:read profile:read library:write credits:spend\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
        }

        private static HttpResponseMessage Reply(string body)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }
}
