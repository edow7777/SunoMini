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
        var client = new SunoLyricsAuthorization(directory, service, uri =>
        {
            var browser = Task.Run(() => BrowserAsync(uri, service));
            browser.ContinueWith(t => browserResult.TrySetResult(t.Status == TaskStatus.RanToCompletion && t.Result));
        });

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
            Check(service.NarrowCalls == 1 && service.InitialVisualRevokeCalls == 1 && service.RotatedVisualRevokeCalls == 1,
                "Successful downscoping made one request and awaited broader refresh cleanup.");
            client.Disconnect();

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
        }
    }

    private static async Task<bool> BrowserAsync(Uri uri, Service service)
    {
        var authorize = Fields(uri.Query.TrimStart('?'));
        Check(uri.Host == "studio-api-prod.suno.com" && uri.AbsolutePath.EndsWith("/authorize/"), "Provider browser host.");
        Check(authorize["scope"] == "api:v0 library:read offline_access" && authorize["resource"] == "https://api.suno.com/mcp" &&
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
                    (string)data["scope"] == "api:v0 library:read offline_access", "Client has no secret or write scope.");
                RegisteredRedirect = (string)((System.Collections.ArrayList)data["redirect_uris"])[0];
                return Reply("{\"client_id\":\"test-client\",\"token_endpoint_auth_method\":\"none\",\"scope\":\"api:v0 library:read offline_access library:write credits:spend download profile:read\"}");
            }

            var fields = Fields(body);
            Check(fields["client_id"] == "test-client" && !fields.ContainsKey("client_secret"), "Public token endpoint request.");
            if (uri.AbsolutePath.EndsWith("/revoke_token/"))
            {
                if (fields["token"] == "test-broad")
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
                if (NarrowOutcome != null)
                {
                    Check(fields["refresh_token"] == "test-visual-original" && fields["scope"] == "api:v0 library:read offline_access",
                        "Exceptional refresh returns only the newly issued credential to the issuer and requests approved scopes.");
                    NarrowCalls++;
                    string scope = NarrowOutcome == "narrow" ? "\"scope\":\"api:v0 library:read offline_access\"," :
                        NarrowOutcome == "still-wide" ? "\"scope\":\"api:v0 library:read offline_access visuals\"," : "";
                    return Reply("{\"access_token\":\"test-narrow-access\",\"refresh_token\":\"test-visual-rotated\"," + scope +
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
                return Reply("{\"access_token\":\"test-visual-access\",\"refresh_token\":\"test-visual-original\",\"scope\":\"api:v0 library:read offline_access visuals\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
            if (BroadGrant) return Broad(false);
            return Reply("{\"access_token\":\"test-access\",\"refresh_token\":\"test-refresh\",\"scope\":\"api:v0 library:read offline_access\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
        }

        private static HttpResponseMessage Broad(bool withRefresh)
        {
            string refresh = withRefresh ? "\"refresh_token\":\"test-broad-refresh\"," : "";
            return Reply("{\"access_token\":\"test-broad\"," + refresh + "\"scope\":\"api:v0 library:read library:write credits:spend\",\"token_type\":\"Bearer\",\"expires_in\":3600}");
        }

        private static HttpResponseMessage Reply(string body)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }
}
