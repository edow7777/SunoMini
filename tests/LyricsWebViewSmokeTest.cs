using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

sealed class OfflineLyricsPlayer : PlayerForm {
    public Action StartFixture;

    public OfflineLyricsPlayer() : base(new string[0],0) {
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(-20000, -20000);
        Opacity = 0;
    }

    protected override void OnShown(EventArgs e) {
        BeginInvoke(StartFixture);
    }

    public void StartNormally() {
        base.OnShown(EventArgs.Empty);
    }
}

static class LyricsWebViewSmokeTest {
    const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    const string SongId = "00000000-0000-4000-8000-000000000a71";
    const string NextSongId = "00000000-0000-4000-8000-000000000072";
    const string AlbumUrl = "https://suno.com/album/ca996aaf-d397-4a36-b7f3-3b333ef51fc0";
    const string LyricsPath = "/a/api/gen/" + SongId + "/aligned_lyrics/v2/";
    const string LyricsUrl = "https://suno.com" + LyricsPath;
    const string Title = "Offline song fixture";
    const string Line = "Offline timing fixture";
    const string LocalLine = "Local timing fixture";
    const string FallbackLine = "Fallback timing fixture";
    const string PublicLine = "Public lyric shown in the official panel";
    const string OwnerDraft = "Owner draft visible only in the signed-in fixture";
    const string IsolatedPublicLine = "Public lyric read from the isolated guest profile";
    const string OwnerCookie = "fixture_owner_session";
    const string GuestCookie = "fixture_guest_preference";
    const double Start = 1.25;
    const double End = 4.5;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    static T Get<T>(PlayerForm form, string field) {
        return (T)typeof(PlayerForm).GetField(field, Private).GetValue(form);
    }

    static T ReaderField<T>(OfficialLyricsReader reader, string field) {
        return (T)typeof(OfficialLyricsReader).GetField(field, Private).GetValue(reader);
    }

    static object Call(PlayerForm form, string method, params object[] args) {
        return typeof(PlayerForm).GetMethod(method, Private).Invoke(form, args);
    }

    static void Check(bool passed, string description) {
        if (!passed) throw new Exception(description);
    }

    static Task WaitFor(Func<bool> predicate, string description, int attempts=60) {
        return WaitFor(()=>Task.FromResult(predicate()),description,attempts);
    }

    static async Task WaitFor(Func<Task<bool>> predicate, string description, int attempts=60) {
        for (int attempt = 0; attempt < attempts; attempt++) {
            if (await predicate()) return;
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
        var settings = Get<SavedSettings>(form, "settings");
        Check(settings.officialLyricsConsent == null, "The test requires an undecided, fresh player.");
        var browser = Get<WebView2>(form, "web");
        int servedLyrics = 0;
        bool offerTiming=true;
        var fixtureBody = Json.Serialize(new {
            clip_id = SongId,
            aligned_words = new object[0],
            is_streamed = false,
            waveform_data = new float[0],
            aligned_lyrics = new[] {new {section = "Verse", words = new[] {
                new {text = "Offline ", start_s = Start, end_s = 2.0},
                new {text = "timing fixture", start_s = 2.5, end_s = End}
            }}}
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
                } else if (offerTiming && e.Request.Method == "GET" && e.Request.Uri == LyricsUrl) {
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

        bool showedModal = false;
        using (var promptGuard = new Timer {Interval = 20}) {
            promptGuard.Tick += delegate {
                Form unexpected = null;
                foreach (Form window in Application.OpenForms) {
                    if (window != form && window.Modal) {
                        unexpected = window;
                        break;
                    }
                }
                if (unexpected != null) {
                    showedModal = true;
                    unexpected.Close();
                }
            };
            promptGuard.Start();
            form.StartNormally();
            await WaitFor(() => {
                var current = Get<Snapshot>(form, "current");
                return current != null && current.ready && current.track != null &&
                    current.track.id == SongId && current.track.title == Title;
            }, "The offline fixture track did not become current after normal startup.");
        }
        Check(!showedModal && settings.officialLyricsConsent == null,
            "Normal startup must load the playlist without asking for or granting lyrics consent.");
        Check(Get<Label>(form, "lyricsTrackStatus").Text.Contains("歌詞同期"),
            "The main player must point to the lyrics setting when use is undecided.");
        Console.WriteLine("PASS fresh normal startup loads a playlist with lyrics consent still undecided.");
        // The application observer is attached to the primary control. Keep it as the sole browser.
        typeof(PlayerForm).GetField("playbackEnvironment", Private).SetValue(form, null);

        await (Task)Call(form, "ApplyLyricsConsent", true);
        Check(Get<object>(form, "lyricsReader") == null, "The fixture must use only the intercepted primary browser.");
        var pollTimer=Get<Timer>(form,"timer");
        pollTimer.Stop();
        typeof(PlayerForm).GetField("current",Private).SetValue(form,null);
        await browser.CoreWebView2.ExecuteScriptAsync("void fetch(" + Json.Serialize(LyricsPath) +
            ", {credentials: 'omit'}).then(response => response.json())");
        try {
            await WaitFor(() => Json.Serialize(Get<LyricsObservationLog>(form,"lyricsObservation").Snapshot(SongId))
                .Contains("Accepted"), "Early response was lost while the native poll had no active song.");
        } finally {pollTimer.Start();}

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
            media.lines[0].start == Start && media.lines[0].end == End &&
            media.lines[0].words != null && media.lines[0].words.Length == 2 &&
            media.lines[0].words[0].end == 2.0 && media.lines[0].words[1].start == 2.5,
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
        // At the active-song boundary the normal player must initiate this request
        // by itself. No fixture script fetch, prefilled LRC or manual retry is used.
        await (Task)Call(form,"Poll");
        Check(servedLyrics==1,"No timing request is allowed after revocation.");
        await (Task)Call(form,"ApplyLyricsConsent",true);
        int autoPolls=0;
        await WaitFor(async () => {
            await (Task)Call(form,"Poll");
            string report=(string)Call(form,"StateWithLyricsDiagnostics");
            if(++autoPolls==15) Console.WriteLine("Timing test: replies="+servedLyrics+" requested="+Get<string>(form,"requestedTimingSong")+" "+report);
            return servedLyrics>=2 && report.Contains(Line);
        },"Selecting the song without a local timing file did not request and publish v2 word timing.");
        for(int n=0;n<4;n++)await (Task)Call(form,"Poll");
        Check(servedLyrics==2,"Repeated playback polls must not issue duplicate timing requests.");
        Console.WriteLine("PASS consented playback automatically loaded v2 word timings once, with no manual fetch.");
        offerTiming=false;
        await (Task)Call(form,"ApplyLyricsConsent",false);
        await (Task)Call(form,"Poll");
        await CheckReaderLifecycle(form, browser);
        await CheckSignedInPublicFallback(form, browser);
        await CheckBackgroundGuestInvitation(form);
    }

    static void ServeOfflineSong(WebView2 view, string id, bool fetchLyrics, bool pageAvailable=true,
        string timedLine=FallbackLine, bool cookiePrompt=false, bool signedIn=false, string visibleLine=PublicLine,
        string preferenceCookie=null, bool welcomePrompt=false) {
        string songUrl = "https://suno.com/song/" + id;
        Action configure = delegate {
            var core = view.CoreWebView2;
            if (core == null) return;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs e) {
                string body = "", contentType = "text/plain", reason = "Fixture refused";
                int status = 403;
                if (pageAvailable && e.Request.Method == "GET" && e.Request.Uri == songUrl) {
                    var clip = new {id=id,is_public=true,metadata=new {prompt="Do not show the raw prompt",has_vocal=true}};
                    string frame = "0:" + Json.Serialize(clip);
                    body = "<!doctype html><meta charset='utf-8'><title>Offline song page</title>" +
                        "<link rel='canonical' href='" + songUrl + "'><main id='site'" + (cookiePrompt||welcomePrompt?" aria-hidden='true'":"") +
                        (signedIn ? "><button>Owner profile</button>" : "><button>Log in</button>") +
                        "<div role='tablist'><button role='tab' aria-selected='true'>Lyrics</button></div>" +
                        "<div><div><section><div hidden>Do not show the editor</div>" +
                        "<p class='whitespace-pre-wrap'>" + visibleLine + "</p></section></div></div></main>" +
                        "<script>self.__next_f=[];</script>" +
                        "<script>self.__next_f.push(" + Json.Serialize(new object[] {1,frame}) + ");</script>";
                    if(cookiePrompt)
                        body+="<div id='cmp-first-layer' role='dialog' aria-hidden='true' aria-modal='true' aria-labelledby='cmp-first-layer-title' aria-describedby='cmp-first-layer-message'>" +
                            "<h2 id='cmp-first-layer-title'>We use cookies</h2><p id='cmp-first-layer-message'>Optional cookies used here.</p>" +
                            "<button id='cmp-first-layer-btn-customize' onclick=\"this.parentElement.hidden=true;" +
                            "document.getElementById('cmp-second-layer').hidden=false\">Customize</button>" +
                            "<button id='cmp-first-layer-btn-deny-all'>Reject All</button>" +
                            "<button id='cmp-first-layer-btn-accept-all'>Accept All</button></div>" +
                            "<div id='cmp-second-layer' hidden role='dialog' aria-modal='true' aria-labelledby='cmp-second-layer-message'>" +
                            "<h2 id='cmp-second-layer-message'>Cookie preferences</h2><button id='cmp-second-layer-btn-save'>Save</button>" +
                            "<button id='cmp-second-layer-btn-deny-all' onclick=\"window.cookieChoice='reject';this.parentElement.remove();" +
                            (preferenceCookie==null?"":"document.cookie='" + preferenceCookie + "=reject; path=/; Secure';") +
                            "document.getElementById('guest-welcome').hidden=false\">Reject All</button></div>";
                    if(cookiePrompt||welcomePrompt)
                        body+="<div id='guest-welcome'" + (welcomePrompt?"":" hidden") + " role='dialog' aria-modal='true' aria-labelledby='welcome-title'>" +
                            "<h2 id='welcome-title'>Join Fixture artist on Suno</h2><p>Like what you hear? Make your own music.</p>" +
                            "<button aria-label='Close' onclick=\"window.welcomeClicks=(window.welcomeClicks||0)+1;this.parentElement.remove();" +
                            "document.getElementById('site').removeAttribute('aria-hidden')\">Close</button></div>";
                    contentType = "text/html";
                    reason = "OK";
                    status = 200;
                } else if (fetchLyrics && e.Request.Method == "GET" && e.Request.Uri == LyricsUrl) {
                    body = Json.Serialize(new {clip_id = id, aligned_lyrics = new[] {
                        new {text = timedLine, start_s = Start, end_s = End}
                    }});
                    contentType = "application/json";
                    reason = "OK";
                    status = 200;
                }
                e.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream(Encoding.UTF8.GetBytes(body), false), status, reason,
                    "Content-Type: " + contentType + "; charset=utf-8\r\nCache-Control: no-store");
            };
        };
        if (view.CoreWebView2 != null) configure();
        else view.CoreWebView2InitializationCompleted += delegate { configure(); };
    }

    static async Task CheckReaderLifecycle(PlayerForm form, WebView2 browser) {
        Get<Timer>(form, "timer").Stop();
        await WaitFor(() => !Get<bool>(form, "polling"), "The previous playback poll did not finish.");
        typeof(PlayerForm).GetField("playbackEnvironment", Private).SetValue(form, browser.CoreWebView2.Environment);
        Call(form, "FollowLyrics", SongId, true, false);
        Call(form, "FollowLyrics", SongId, false, true);
        Check(Get<OfficialLyricsReader>(form, "lyricsReader") == null, "Revoked consent allowed the official reader to open.");
        string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "suno-lyrics", SongId + ".lrc");
        Directory.CreateDirectory(Path.GetDirectoryName(localPath));
        File.WriteAllText(localPath, "[00:01.25]" + LocalLine);

        await (Task)Call(form, "ApplyLyricsConsent", true);
        Check(Get<OfficialLyricsReader>(form, "lyricsReader") == null, "Fallback started before the first local lookup.");
        await WaitFor(() => {
            Call(form, "Render");
            return Get<string>(form, "publicState").Contains(LocalLine);
        }, "The measured local timing did not reach playback.");
        Check(Get<OfficialLyricsReader>(form, "lyricsReader") == null, "Fallback started with current local timing.");

        Call(form, "ToggleLyrics");
        File.Delete(localPath);
        var offAction=Get<Button>(form, "lyricsTrackAction");
        Check(Get<Label>(form, "lyricsTrackStatus").Text.Contains("OFF")&&offAction.Enabled&&offAction.Text=="歌詞を表示",
            "Lyrics OFF must offer an accessible way to re-enable display without starting a lookup.");
        await WaitFor(() => {
            Call(form, "Render");
            return !Get<string>(form, "publicState").Contains(LocalLine);
        }, "The removed local timing did not expire.");
        Check(Get<OfficialLyricsReader>(form, "lyricsReader") == null, "Fallback started with lyrics turned off.");

        Get<Snapshot>(form, "current").track.media = new TrackMedia {
            id = NextSongId, lyricsStatus = "ready", lines = new[] {new LyricLine {text = "Stale timing", start = Start}}
        };
        offAction.PerformClick();
        await WaitFor(() => {
            Call(form, "Render");
            return Get<OfficialLyricsReader>(form, "lyricsReader") != null;
        }, "Timing for another song prevented the current song's fallback.");
        var reader = Get<OfficialLyricsReader>(form, "lyricsReader");
        var page = ReaderField<Form>(reader, "page");
        page.Opacity=0;
        page.StartPosition=FormStartPosition.Manual;
        page.Location=form.Location;
        var fallback = ReaderField<WebView2>(reader, "view");
        Check(fallback != null && !page.Visible, "The fallback view should load with its window hidden.");
        ServeOfflineSong(fallback, SongId, true, cookiePrompt:true);
        Call(form, "Render");
        Check(ReaderField<WebView2>(reader, "view") == fallback, "A repeated render restarted the in-flight fallback.");
        var songUrl = new Uri("https://suno.com/song/" + SongId);
        await WaitFor(() => fallback.Source == songUrl && fallback.CoreWebView2 != null &&
            fallback.CoreWebView2.DocumentTitle == "Offline song page", "The hidden WebView did not reach its offline song page.");
        var lyricStatus = Get<Label>(form, "lyricsTrackStatus");
        var retryAction = Get<Button>(form, "lyricsTrackAction");
        await WaitFor(() => {
            Call(form, "Render");
            return retryAction.Text=="Cookie設定を開く";
        }, "The cookie prompt did not reach the player as an actionable state.");
        Check(!page.Visible&&lyricStatus.Text.Contains("Cookie設定")&&
            !Get<string>(form, "publicState").Contains(PublicLine)&&
            !Get<string>(form, "publicState").Contains(lyricStatus.Text)&&
            await fallback.CoreWebView2.ExecuteScriptAsync("window.cookieChoice ?? null")=="null",
            "The app disclosed lyrics behind the cookie prompt, made a choice, or included the operator message in OBS.");
        retryAction.PerformClick();
        Check(page.Visible&&ReaderField<WebView2>(reader, "view")==fallback,
            "Cookie settings did not open the exact official reader requiring a choice.");
        await fallback.CoreWebView2.ExecuteScriptAsync("document.getElementById('cmp-first-layer-btn-customize').click()");
        page.Close();
        Check(!page.Visible&&retryAction.Text=="Cookie設定を開く","Closing while customizing removed the action needed to resume the cookie choice.");
        retryAction.PerformClick();
        Check(page.Visible&&ReaderField<WebView2>(reader, "view")==fallback,"Reopening cookie options replaced the official view.");
        await fallback.CoreWebView2.ExecuteScriptAsync("document.getElementById('cmp-second-layer-btn-deny-all').click()");
        await WaitFor(() => {
            Call(form, "Render");
            return retryAction.Text=="公式画面を開く"&&lyricStatus.Text.Contains("案内を閉じる");
        }, "The verified guest invitation did not remain actionable after the cookie choice.");
        Check(!Get<string>(form, "publicState").Contains(PublicLine),"The app published lyrics through the guest invitation.");
        await fallback.CoreWebView2.ExecuteScriptAsync("document.querySelector('#guest-welcome button[aria-label=Close]').click()");
        await WaitFor(() => {
            Call(form, "Render");
            return Get<string>(form, "publicState").Contains(PublicLine);
        }, "The verified guest WebView did not resume extracting visible Lyrics after the explicit choices.");
        Check(page.Visible,"The official reader closed while the user had its settings page open.");
        page.Close();
        var untimed = Get<string>(form, "publicState");
        Check(!untimed.Contains("Do not show the raw prompt") && !untimed.Contains("Do not show the editor") &&
            reader.PublicLyricsFor(NextSongId) == null, "The public text escaped the selected visible panel or song.");
        Check(lyricStatus.Text.Contains("時刻情報なし") && retryAction.Enabled &&
            retryAction.AccessibleName==retryAction.Text,
            "The current song's untimed fallback did not offer an operator retry.");
        retryAction.PerformClick();
        var initialFallback=fallback;
        fallback=ReaderField<WebView2>(reader, "view");
        Check(fallback!=null&&initialFallback.IsDisposed&&fallback!=initialFallback&&
            Get<string>(form, "publicState").Contains(PublicLine)&&lyricStatus.Text.Contains("再取得中"),
            "Retrying public text did not preserve the current text until the fresh hidden view was ready.");
        ServeOfflineSong(fallback, SongId, true);
        await WaitFor(() => fallback.Source == songUrl && fallback.CoreWebView2 != null &&
            fallback.CoreWebView2.DocumentTitle == "Offline song page", "The same-song retry did not load the official route.");
        await fallback.CoreWebView2.ExecuteScriptAsync("void fetch(" + Json.Serialize(LyricsPath) +
            ", {credentials: 'omit'}).then(response => response.json())");
        try {
            // A parallel automatic lookup may have already supplied an accepted
            // HTTP status without any words. Wait for this exact song and line.
            await WaitFor(async () => await browser.CoreWebView2.ExecuteScriptAsync(
                "window.SunoMiniMedia.ensure("+Json.Serialize(SongId)+").lines[0]?.text")==Json.Serialize(FallbackLine),
                "The hidden WebView did not deliver its timed lyric response.");
        } catch (TimeoutException) {
            Console.Error.WriteLine(Json.Serialize(Get<LyricsObservationLog>(form, "lyricsObservation").Snapshot(SongId)));
            throw;
        }
        await (Task)Call(form, "Poll");
        var published = Get<string>(form, "publicState");
        Check(published.Contains(FallbackLine) && !published.Contains("Stale timing") &&
            !published.Contains(PublicLine) && reader.PublicLyricsFor(SongId) == null,
            "The active song's fallback timings did not replace the untimed text in playback state.");
        Check(ReaderField<WebView2>(reader, "view") == null && fallback.IsDisposed,
            "The fallback stayed open after its timings reached the main page.");
        var activeTrack = Get<Snapshot>(form, "current").track;
        activeTrack.id = SongId.ToUpperInvariant();
        Call(form, "Render");
        Check(ReaderField<WebView2>(reader, "view") == null, "Main-page timing did not suppress redundant fallback.");
        var publishedTrack = Json.Deserialize<Snapshot>(Get<string>(form, "publicState")).track;
        Check(publishedTrack.media.id == publishedTrack.id && publishedTrack.media.lines[0].text == FallbackLine &&
            activeTrack.media.id == SongId, "Equivalent UUID casing did not preserve ready timing on the published media.");

        retryAction.PerformClick();
        var failedView = ReaderField<WebView2>(reader, "view");
        Check(failedView!=null&&lyricStatus.Text.Contains("再取得中")&&
            Get<string>(form, "publicState").Contains(FallbackLine),
            "Retrying timed lyrics temporarily dropped the current timed lines.");
        ServeOfflineSong(failedView, SongId, false, false);
        await WaitFor(() => {
            Call(form, "Render");
            return lyricStatus.Text.Contains("再取得できません");
        }, "A failed official song-page retry did not report the current track's error.", 110);
        Check(Get<string>(form, "publicState").Contains(FallbackLine)&&
            !Get<string>(form, "publicState").Contains(lyricStatus.Text),
            "The failed retry leaked its operator status or cleared working OBS lyrics.");

        const string updatedLine="Measured timing returned by a fresh retry";
        retryAction.PerformClick();
        var updatedView = ReaderField<WebView2>(reader, "view");
        ServeOfflineSong(updatedView, SongId, true, timedLine: updatedLine);
        await WaitFor(() => updatedView.Source == songUrl && updatedView.CoreWebView2 != null&&
            updatedView.CoreWebView2.DocumentTitle == "Offline song page", "The second same-song retry did not open the route.");
        await updatedView.CoreWebView2.ExecuteScriptAsync("void fetch(" + Json.Serialize(LyricsPath) +
            ", {credentials: 'omit'}).then(response => response.json())");
        await WaitFor(async () => {
            await (Task)Call(form, "Poll");
            return Get<string>(form, "publicState").Contains(updatedLine) && lyricStatus.Text=="歌詞同期済み";
        }, "A fresh same-ID timed response did not replace the existing lines and clear the retry status.");
        activeTrack=Get<Snapshot>(form, "current").track;
        activeTrack.id = NextSongId;
        Call(form, "Render");
        Check(!Get<string>(form, "publicState").Contains(updatedLine)&&
            !lyricStatus.Text.Contains("再取得できません"), "Changing songs retained the previous retry's text or status.");
        activeTrack.id = SongId.ToUpperInvariant();
        Call(form, "Render");

        Call(form, "ShowOfficialLyrics");
        var manual = ReaderField<WebView2>(reader, "view");
        Check(page.Visible && manual != null, "Manual opening failed while fallback was suppressed.");
        ServeOfflineSong(manual, SongId, false);
        await WaitFor(() => manual.Source == new Uri("https://suno.com/song/" + SongId),
            "The manual song page did not navigate to the current song.");
        Call(form, "ToggleLyrics");
        Check(ReaderField<WebView2>(reader, "view") == manual, "Turning lyrics off closed the visible song page.");
        Get<Snapshot>(form, "current").track.id = NextSongId;
        Call(form, "Render");
        var nextView = ReaderField<WebView2>(reader, "view");
        Check(page.Visible && manual.IsDisposed && nextView != null && nextView != manual,
            "The visible song page did not follow the track change.");
        ServeOfflineSong(nextView, NextSongId, false);
        await WaitFor(() => nextView.Source == new Uri("https://suno.com/song/" + NextSongId),
            "The visible song page did not navigate for the new track.");
        page.Close();
        Check(!page.Visible && ReaderField<WebView2>(reader, "view") == null && nextView.IsDisposed,
            "Closing the manual page with lyrics off retained its WebView.");
        Console.WriteLine("PASS offline public fallback, same-song retry retention and replacement, failure status, track change, and manual navigation.");
    }

    static async Task<bool> HasCookie(WebView2 view, string url, string name) {
        var cookies = await view.CoreWebView2.CookieManager.GetCookiesAsync(url);
        return cookies.Any(cookie => cookie.Name == name);
    }

    static async Task<Snapshot> ReadObs(PlayerForm form) {
        var endpoint = (IPEndPoint)Get<TcpListener>(form, "listener").LocalEndpoint;
        using (var client = new WebClient { Encoding = Encoding.UTF8 }) {
            string state = await client.DownloadStringTaskAsync("http://127.0.0.1:" + endpoint.Port + "/state");
            Check(!state.Contains(OwnerDraft), "Signed-in draft text was sent to OBS.");
            return Json.Deserialize<Snapshot>(state);
        }
    }

    static async Task CheckSignedInPublicFallback(PlayerForm form, WebView2 browser) {
        const string isolatedTiming = "Timing delivered to the signed-in reader fixture";
        const string ignoredTiming = "Timing delivered to the untrusted public text fixture";
        string songUrl = "https://suno.com/song/" + SongId;
        await (Task)Call(form, "ApplyLyricsConsent", false);
        await (Task)Call(form, "Poll");
        var owner = browser.CoreWebView2.CookieManager.CreateCookie(OwnerCookie, "fixture-owner", "suno.com", "/");
        owner.IsSecure=true;
        owner.IsHttpOnly=true;
        browser.CoreWebView2.CookieManager.AddOrUpdateCookie(owner);
        Check(await HasCookie(browser, songUrl, OwnerCookie), "The primary profile did not store the test owner cookie.");

        var lyricStatus = Get<Label>(form, "lyricsTrackStatus");
        var action = Get<Button>(form, "lyricsTrackAction");
        OfficialLyricsReader reader = null;
        WebView2 signedIn = null, guest = null;
        await (Task)Call(form, "ApplyLyricsConsent", true);
        if(!Get<SavedSettings>(form, "settings").lyricsEnabled)action.PerformClick();
        await WaitFor(() => {
            Call(form, "Render");
            reader=Get<OfficialLyricsReader>(form, "lyricsReader");
            return reader!=null;
        }, "The signed-in fallback reader was not created.");
        signedIn=ReaderField<WebView2>(reader, "view");
        Check(signedIn!=null,"The signed-in default WebView was not created with the reader.");
        ServeOfflineSong(signedIn, SongId, true, timedLine:isolatedTiming, signedIn:true, visibleLine:OwnerDraft);
        var page=ReaderField<Form>(reader, "page");
        page.ControlAdded+=delegate(object sender, ControlEventArgs e) {
            var candidate=ReaderField<WebView2>(reader, "publicView");
            if(candidate==null||candidate!=e.Control)return;
            guest=candidate;
            ServeOfflineSong(guest, SongId, true, timedLine:ignoredTiming, cookiePrompt:true,
                visibleLine:IsolatedPublicLine, preferenceCookie:GuestCookie);
        };
        try {
            await WaitFor(() => {
                Call(form, "Render");
                return guest!=null&&action.Text=="Cookie設定を開く";
            }, "The signed-in song panel did not lead to a guest-profile cookie prompt.", 90);
        } catch(TimeoutException) {
            Console.Error.WriteLine("Signed-in fixture: "+signedIn.Source+" / "+(signedIn.CoreWebView2==null?"not initialized":signedIn.CoreWebView2.DocumentTitle));
            Console.Error.WriteLine("Guest fixture: "+(guest==null?"not created":(guest.Source+" / "+(guest.CoreWebView2==null?"not initialized":guest.CoreWebView2.DocumentTitle))));
            Console.Error.WriteLine("Lyric status: "+lyricStatus.Text);
            throw;
        }
        page.Opacity=0;
        page.StartPosition=FormStartPosition.Manual;
        page.Location=form.Location;
        Check(!page.Visible&&signedIn!=guest&&guest.CoreWebView2.Profile.ProfileName!=signedIn.CoreWebView2.Profile.ProfileName,
            "The signed-in and public lyrics readers did not use distinct browser profiles.");
        Check(await HasCookie(signedIn, songUrl, OwnerCookie), "The timed reader lost access to the current account's test cookie.");
        Check(!await HasCookie(guest, songUrl, OwnerCookie), "The public reader inherited the signed-in owner's test cookie.");
        Check((await signedIn.CoreWebView2.ExecuteScriptAsync("document.querySelector('section p').textContent")).Contains(OwnerDraft),
            "The signed-in fixture did not actually display the owner's draft.");
        var before = await ReadObs(form);
        Check(before.track!=null&&before.track.id==SongId&&(before.track.media==null||String.IsNullOrEmpty(before.track.media.publicLyrics)),
            "OBS received public text before the new guest profile's cookie choice.");

        action.PerformClick();
        Check(page.Visible&&guest.Visible&&!signedIn.Visible, "The cookie action did not open the exact guest view requiring a choice.");
        await guest.CoreWebView2.ExecuteScriptAsync("document.getElementById('cmp-first-layer-btn-customize').click();"+
            "document.getElementById('cmp-second-layer-btn-deny-all').click();");
        await WaitFor(() => {
            Call(form, "Render");
            return action.Text=="公式画面を開く"&&lyricStatus.Text.Contains("案内を閉じる");
        }, "The isolated guest invitation remained inaccessible after the explicit cookie choice.");
        await guest.CoreWebView2.ExecuteScriptAsync("document.querySelector('#guest-welcome button[aria-label=Close]').click()");
        await WaitFor(async () => {
            Call(form, "Render");
            var state = await ReadObs(form);
            return state.track!=null&&state.track.media!=null&&state.track.media.publicLyrics==IsolatedPublicLine&&lyricStatus.Text.Contains("時刻情報なし");
        }, "Main UI and OBS did not publish the exact guest-visible text after the operator dismissed the prompts.");
        Check(await HasCookie(guest, songUrl, GuestCookie), "The guest preference was not written to the public profile.");
        Check(!await HasCookie(signedIn, songUrl, GuestCookie), "The guest preference leaked to the shared signed-in profile.");
        Console.WriteLine("PASS signed-in draft stayed out of OBS while the isolated public reader published the visible guest lyrics and retained its own cookie choice.");

        string fetch = "void fetch(" + Json.Serialize(LyricsPath) + ").then(response=>response.json()).then(payload=>{ " +
            "window.fixtureTimingReceived=payload.aligned_lyrics[0].text; });";
        await guest.CoreWebView2.ExecuteScriptAsync(fetch);
        await WaitFor(async () => await guest.CoreWebView2.ExecuteScriptAsync("window.fixtureTimingReceived") == Json.Serialize(ignoredTiming),
            "The isolated guest fixture did not actually receive the unobserved timed response.");
        await (Task)Call(form, "Poll");
        var publicState = await ReadObs(form);
        Check(publicState.track!=null&&publicState.track.media!=null&&publicState.track.media.publicLyrics==IsolatedPublicLine&&
            (publicState.track.media.lines==null||publicState.track.media.lines.Length==0),
            "The public-text reader published timing from its isolated browser instead of the authorized playback path.");
        await signedIn.CoreWebView2.ExecuteScriptAsync(fetch);
        await WaitFor(async () => {
            await (Task)Call(form, "Poll");
            var state = await ReadObs(form);
            return state.track!=null&&state.track.media!=null&&state.track.media.lines!=null&&
                state.track.media.lines.Any(line=>line.text==isolatedTiming)&&lyricStatus.Text=="歌詞同期済み";
        }, "Authorized timing did not replace public text in the main status and OBS state.");
        await (Task)Call(form, "ApplyLyricsConsent", false);
        var revoked = await ReadObs(form);
        Check(revoked.track!=null&&revoked.track.id==SongId&&Get<OfficialLyricsReader>(form,"lyricsReader")==null&&
            (revoked.track.media==null||String.IsNullOrEmpty(revoked.track.media.publicLyrics)&&
                (revoked.track.media.lines==null||revoked.track.media.lines.Length==0)),
            "Revoking consent left isolated public text or shared timing available while the track remained selected.");
        Console.WriteLine("PASS isolated public text stayed untimed, authorized timing replaced it, and revocation cleared both paths.");
    }

    static async Task CheckBackgroundGuestInvitation(PlayerForm form) {
        var settings = Get<SavedSettings>(form, "settings");
        Check(settings.officialLyricsConsent == false && Get<OfficialLyricsReader>(form, "lyricsReader") == null,
            "A player with consent revoked must not start a lyrics reader.");
        await (Task)Call(form, "ApplyLyricsConsent", true);
        OfficialLyricsReader reader = null;
        await WaitFor(() => {
            Call(form, "Render");
            reader = Get<OfficialLyricsReader>(form, "lyricsReader");
            return reader != null;
        }, "Ordinary startup did not create a reader for the selected song after consent.");

        var shared = ReaderField<WebView2>(reader, "view");
        var page = ReaderField<Form>(reader, "page");
        WebView2 isolated = null;
        Check(shared != null && !page.Visible, "The public song page was not loaded in the background.");
        ServeOfflineSong(shared, SongId, false, welcomePrompt:true);
        page.ControlAdded += delegate(object sender, ControlEventArgs e) {
            if (e.Control != ReaderField<WebView2>(reader, "publicView")) return;
            isolated = (WebView2)e.Control;
            ServeOfflineSong(isolated, SongId, false, visibleLine:IsolatedPublicLine, welcomePrompt:true);
        };
        await WaitFor(async () => {
            Call(form, "Render");
            var state = await ReadObs(form);
            return isolated != null && state.track != null && state.track.media != null &&
                state.track.media.publicLyrics == IsolatedPublicLine;
        }, "Ordinary startup did not clear the hidden guest invitation and publish the public lyrics.");
        Check(!page.Visible && await shared.CoreWebView2.ExecuteScriptAsync("window.welcomeClicks || 0") == "0" &&
            await isolated.CoreWebView2.ExecuteScriptAsync("window.welcomeClicks || 0") == "1",
            "The ordinary player must leave the shared profile alone and click Close only once in the isolated view.");
        Console.WriteLine("PASS ordinary startup dismisses only the background public reader's guest invitation and publishes the lyrics to OBS.");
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
