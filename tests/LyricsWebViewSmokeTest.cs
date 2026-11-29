using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

sealed class OfflineLyricsPlayer : PlayerForm {
    public Action StartFixture;

    public OfflineLyricsPlayer() : base(new string[0]) {
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-20000, -20000);
        Opacity = 0;
    }

    protected override void OnShown(EventArgs e) {
        BeginInvoke(StartFixture);
    }
}

static class LyricsWebViewSmokeTest {
    const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    const string SongId = "00000000-0000-4000-8000-000000000071";
    const string AlbumUrl = "https://suno.com/album/ca996aaf-d397-4a36-b7f3-3b333ef51fc0";
    const string LyricsPath = "/a/api/gen/" + SongId + "/aligned_lyrics/v2/";
    const string LyricsUrl = "https://suno.com" + LyricsPath;
    const string Title = "Offline song fixture";
    const string Line = "Offline timing fixture";
    const double Start = 1.25;
    const double End = 4.5;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    static T Get<T>(PlayerForm form, string field) {
        return (T)typeof(PlayerForm).GetField(field, Private).GetValue(form);
    }

    static object Call(PlayerForm form, string method, params object[] args) {
        return typeof(PlayerForm).GetMethod(method, Private).Invoke(form, args);
    }

    static void Check(bool passed, string description) {
        if (!passed) throw new Exception(description);
    }

    static async Task WaitFor(Func<bool> predicate, string description) {
        for (int attempt = 0; attempt < 60; attempt++) {
            if (predicate()) return;
            await Task.Delay(180);
        }
        throw new TimeoutException(description);
    }

    static string FixturePage() {
        return "<!doctype html><meta charset='utf-8'>" +
            "<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; connect-src 'self'\">" +
            "<main><h1>Offline album</h1><ul aria-label='1 song'>" +
            "<li role='group' data-clip-status='complete'><a href='/song/" + SongId + "'>" + Title + "</a>" +
            "<button>Play</button></li></ul></main>" +
            "<a aria-label='Playbar: Title for sample' href='/song/" + SongId + "'>" + Title + "</a>" +
            "<audio id='active-audio-play'></audio>";
    }

    static async Task Run(OfflineLyricsPlayer form) {
        await (Task)Call(form, "ApplyLyricsConsent", false);
        var browser = Get<WebView2>(form, "web");
        int servedLyrics = 0;
        var fixtureBody = Json.Serialize(new {
            clip_id = SongId,
            aligned_lyrics = new[] {new {text = Line, start_s = Start, end_s = End}}
        });
        browser.CoreWebView2InitializationCompleted += delegate {
            var core = browser.CoreWebView2;
            if (core == null) return;
            core.IsMuted = true;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs e) {
                string body = "", contentType = "text/plain", reason = "Fixture refused";
                int status = 403;
                if (e.Request.Method == "GET" && e.Request.Uri == AlbumUrl) {
                    body = FixturePage();
                    contentType = "text/html";
                    reason = "OK";
                    status = 200;
                } else if (e.Request.Method == "GET" && e.Request.Uri == LyricsUrl) {
                    body = fixtureBody;
                    contentType = "application/json";
                    reason = "OK";
                    status = 200;
                    servedLyrics++;
                }
                var bytes = new MemoryStream(Encoding.UTF8.GetBytes(body), false);
                e.Response = core.Environment.CreateWebResourceResponse(bytes, status, reason,
                    "Content-Type: " + contentType + "; charset=utf-8\r\nCache-Control: no-store");
            };
        };

        await (Task)Call(form, "Initialize");
        // The application observer is attached to the primary control. Keep it as the sole browser.
        typeof(PlayerForm).GetField("playbackEnvironment", Private).SetValue(form, null);
        await WaitFor(() => {
            var current = Get<Snapshot>(form, "current");
            return current != null && current.ready && current.track != null &&
                current.track.id == SongId && current.track.title == Title;
        }, "The offline fixture track did not become current.");

        await (Task)Call(form, "ApplyLyricsConsent", true);
        Check(Get<object>(form, "lyricsReader") == null, "The fixture must use only the intercepted primary browser.");
        await browser.CoreWebView2.ExecuteScriptAsync("void fetch(" + Json.Serialize(LyricsPath) +
            ", {credentials: 'omit'}).then(response => response.json())");

        string published = null;
        try {
            await WaitFor(() => {
                published = (string)Call(form, "StateWithLyricsDiagnostics");
                return published.Contains(Line);
            }, "The native WebView2 response did not reach the OBS state.");
        } catch (TimeoutException) {
            Console.Error.WriteLine("Intercepted lyric responses: " + servedLyrics);
            Console.Error.WriteLine(Json.Serialize(Get<LyricsObservationLog>(form, "lyricsObservation").Snapshot(SongId)));
            throw;
        }
        Check(servedLyrics == 1, "Exactly one synthetic lyric response must be served.");
        var state = Json.Deserialize<Dictionary<string,object>>(published);
        var track = (Dictionary<string,object>)state["track"];
        var media = Json.Deserialize<TrackMedia>(Json.Serialize(track["media"]));
        Check((bool)state["connected"] && (bool)state["lyricsEnabled"] && (string)track["id"] == SongId,
            "OBS state did not expose the opted-in fixture track.");
        Check(media.lyricsSource == "webview" && media.lyricsHttpStatus == 200 && media.lyricsStatus == "ready" &&
            media.lines.Length == 1 && media.lines[0].text == Line &&
            media.lines[0].start == Start && media.lines[0].end == End,
            "OBS state did not contain the native source and exact lyric timing.");
        Console.WriteLine("PASS actual WebView2 response reached the OBS state with exact line timing.");

        await (Task)Call(form, "ApplyLyricsConsent", false);
        published = (string)Call(form, "StateWithLyricsDiagnostics");
        state = Json.Deserialize<Dictionary<string,object>>(published);
        Check(!published.Contains(Line) && !(bool)state["lyricsEnabled"] && state["lyricsDiagnostics"] == null &&
            (bool)state["connected"] && ((Dictionary<string,object>)state["track"])["title"].Equals(Title),
            "Revocation did not remove lyric content while retaining the active track.");
        string cacheSize = await browser.CoreWebView2.ExecuteScriptAsync("window.SunoMiniMedia.ensure(" +
            Json.Serialize(SongId) + ").lines.length");
        Check(cacheSize == "0", "Revocation did not clear the browser's lyric cache.");
        Console.WriteLine("PASS revocation cleared the OBS lyrics, diagnostics and browser lyric cache.");
    }

    [STAThread]
    static int Main() {
        string profile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "webview-smoke-profile");
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", profile);
        Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            "--disable-background-networking --no-proxy-server --host-resolver-rules=\"MAP * ~NOTFOUND\"");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        int result = 1;
        using (var form = new OfflineLyricsPlayer()) {
            form.StartFixture = async delegate {
                try {
                    await Run(form);
                    result = 0;
                } catch (Exception error) {
                    Console.Error.WriteLine(error);
                } finally {
                    form.Close();
                }
            };
            Application.Run(form);
        }
        return result;
    }
}
