using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed class LyricsConsentPlayer : PlayerForm {
    public LyricsConsentPlayer() : base(new string[0]) {}
    protected override void OnShown(EventArgs e) {}
}

static class LyricsConsentTests {
    const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    static int checks;

    static object Call(PlayerForm form, string method, params object[] args) {
        return typeof(PlayerForm).GetMethod(method, PrivateInstance).Invoke(form, args);
    }

    static object Get(PlayerForm form, string name) {
        return typeof(PlayerForm).GetField(name, PrivateInstance).GetValue(form);
    }

    static void Set(PlayerForm form, string name, object value) {
        typeof(PlayerForm).GetField(name, PrivateInstance).SetValue(form, value);
    }

    static void Check(bool pass, string description) {
        if (!pass) throw new Exception(description);
        checks++;
        Console.WriteLine("PASS " + description);
    }

    static SavedSettings Load(PlayerForm form, string settingDirectory) {
        Set(form, "settingsDirectory", settingDirectory);
        return (SavedSettings)Call(form, "LoadSettings");
    }

    static void Apply(PlayerForm form, bool allowed) {
        ((Task)Call(form, "ApplyLyricsConsent", allowed)).GetAwaiter().GetResult();
    }

    static string SelectedRegistration(PlayerForm form) {
        var control = Get(form, "playlists");
        return ((PlaylistEntry)control.GetType().GetProperty("SelectedItem").GetValue(control, null)).Url;
    }

    static Track PublishedTrack(PlayerForm form) {
        return new JavaScriptSerializer().Deserialize<Snapshot>((string)Call(form, "StateWithLyricsDiagnostics")).track;
    }

    static Track WaitForSource(PlayerForm form, string source) {
        var until = DateTime.UtcNow.AddSeconds(8);
        do {
            Call(form, "Render");
            Track track = PublishedTrack(form);
            if (track.media != null && track.media.lyricsSource == source) return track;
            Thread.Sleep(30);
        } while (DateTime.UtcNow < until);
        throw new Exception("Timed out waiting for lyrics source: " + source);
    }

    static void ChooseLyricsDisplay(CheckBox toggle, DialogResult choice) {
        Form prompt = null;
        using (var timer = new System.Windows.Forms.Timer {Interval = 20}) {
            timer.Tick += delegate {
                foreach (Form window in Application.OpenForms) {
                    if (window.Text == "歌詞を表示") {
                        prompt = window;
                        break;
                    }
                }
                if (prompt == null) return;
                foreach (Control control in prompt.Controls) {
                    var button = control as Button;
                    if (button != null && button.DialogResult == choice) {
                        button.PerformClick();
                        return;
                    }
                }
                prompt.Close();
            };
            timer.Start();
            toggle.Checked = true;
        }
        Check(prompt != null && prompt.IsDisposed, "the first display toggle opens the basic lyrics consent dialog");
    }

    static void CheckCoverOptIn(LyricsConsentPlayer form, string directory, SavedSettings settings) {
        Set(form, "settings", settings);
        settings.lyricsEnabled = false;
        form.Show();
        Call(form, "EnsureCoverWindow");
        var cover = (CoverWindow)Get(form, "coverWindow");
        var settingsButton=(Button)Get(form,"lyricsSettings");
        cover.Show(form);
        try {
            var fields = typeof(CoverWindow);
            var toggle = (CheckBox)fields.GetField("lyrics", PrivateInstance).GetValue(cover);
            var official = (Button)fields.GetField("suno", PrivateInstance).GetValue(cover);
            Check(toggle.Enabled && !toggle.Checked && !official.Enabled, "fresh lyrics controls show OFF and wait for an explicit opt-in");
            Check(settingsButton.Text=="歌詞設定","An undecided profile offers the initial settings action");
            ChooseLyricsDisplay(toggle, DialogResult.Cancel);
            Check(!toggle.Checked && Load(form, directory).officialLyricsConsent == null, "later leaves the cover OFF and consent undecided");
            ChooseLyricsDisplay(toggle, DialogResult.Yes);
            Check(settingsButton.Text=="許可済み"&&settingsButton.Enabled,"Basic consent is visible immediately and settings remain accessible");
            var enabled = Load(form, directory);
            Check(toggle.Checked && enabled.lyricsEnabled && enabled.officialLyricsConsent == true,
                "one confirmation saves consent and turns the existing OFF display preference ON");
            var authorization = Get(form, "lyricsAuthorization");
            Check(!(bool)authorization.GetType().GetProperty("IsConnected", PrivateInstance).GetValue(authorization, null),
                "basic opt-in works without linking a Suno library");
            toggle.Checked = false;
            Check(!Load(form, directory).lyricsEnabled, "subsequent OFF persists without another consent dialog");
            toggle.Checked = true;
            Check(toggle.Checked && Load(form, directory).lyricsEnabled, "subsequent ON works without another consent dialog");
            Apply(form, false);
            Check(!toggle.Enabled && !toggle.Checked && !official.Enabled, "explicit refusal keeps both cover lyrics actions unavailable");
            Check(!((bool)Get(form, "sunoTabSelected")), "lyrics preferences leave the main player tab selected");
        } finally {
            cover.Dispose();
        }
    }

    [STAThread]
    static int Main() {
        try {
            Application.EnableVisualStyles();
            var directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lyrics-consent-settings");
            Directory.CreateDirectory(directory);
            using (var form = new LyricsConsentPlayer()) {
                var initial = Load(form, directory);
                Check(initial.officialLyricsConsent == null && initial.lyricsEnabled, "fresh settings start undecided despite the enabled lyrics display preference");
                File.WriteAllText(Path.Combine(directory, "playlists.json"), "{\"playlists\":[],\"lyricsEnabled\":true}");
                var legacy = Load(form, directory);
                Check(legacy.officialLyricsConsent == null && legacy.lyricsEnabled, "legacy display preference does not grant access");
                CheckCoverOptIn(form, directory, Load(form, directory));
                Set(form, "settings", legacy);

                Apply(form, false);
                Check(((Button)Get(form,"lyricsSettings")).Text=="歌詞不使用","Opting out updates the settings label");
                Check(Load(form, directory).officialLyricsConsent == false, "declining saves an explicit choice");
                ((Task)Call(form, "ReadLyricsResponse", null, null, null)).GetAwaiter().GetResult();
                var ledger = (LyricsObservationLog)Get(form, "lyricsObservation");
                Check(ledger.CachedSongCount == 0, "the declined response callback exits before reading the response");
                Apply(form, true);
                Check(Load(form, directory).officialLyricsConsent == true, "allowing saves consent");

                const string song = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
                const string lyric = "synthetic synchronized line";
                var track = new Track {
                    id = song, title = "Official page consent fixture", artist = "Fixture artist", playing = true, duration = 120,
                    media = new TrackMedia {
                        id = song, image = "https://cdn1.suno.ai/fixture.jpg", lyricsStatus = "ready", lyricsSource = "webview",
                        lines = new[] {new LyricLine {text = lyric, start = 0, end = 3}}
                    }
                };
                var snapshot = new Snapshot {
                    ready = true, track = track, tracks = new[] {track}, index = 0, playlistUrl = SelectedRegistration(form)
                };
                Set(form, "current", snapshot);
                Check(Call(form, "CurrentLyricsSongId") == null, "the reader cannot follow an unready playback document");
                Set(form, "documentReady", true);
                track.id = song.ToUpperInvariant();
                Check((string)Call(form, "CurrentLyricsSongId") == song, "an accepted playing snapshot resolves to the canonical song ID");
                track.id = "../not-a-song";
                Check(Call(form, "CurrentLyricsSongId") == null, "the reader rejects a non-UUID track target");
                track.id = song;
                snapshot.playlistUrl = "https://suno.com/playlist/11111111-2222-3333-4444-555555555555";
                Check(Call(form, "CurrentLyricsSongId") == null, "the reader rejects a snapshot from another registration");
                snapshot.playlistUrl = SelectedRegistration(form);
                const string otherSong = "12345678-bbbb-cccc-dddd-eeeeeeeeeeee";
                string localDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "suno-lyrics");
                Directory.CreateDirectory(localDirectory);
                string localPath = Path.Combine(localDirectory, song + ".json");
                string wrongSongPayload = "{\"status\":\"complete\",\"audio_id\":\"" + otherSong + "\",\"words\":[" +
                    "{\"word\":\"[Verse]\\n\",\"success\":true,\"start_s\":0,\"end_s\":1}," +
                    "{\"word\":\"measured\",\"success\":true,\"start_s\":4.25,\"end_s\":5}," +
                    "{\"word\":\" unmeasured\",\"success\":false,\"start_s\":5,\"end_s\":10}," +
                    "{\"word\":\"!\\r\\n\\r\\nAnother \u884c\",\"success\":true,\"start_s\":12,\"end_s\":14}," +
                    "{\"word\":\"\\nonly the text\",\"success\":false,\"start_s\":15,\"end_s\":20}]}";
                File.WriteAllText(localPath, wrongSongPayload);
                Call(form, "Render");
                Check(((string)Get(form, "publicState")).Contains(lyric), "opted-in rendering publishes synchronized lines to OBS");
                Thread.Sleep(300);
                Call(form, "Render");
                Check(PublishedTrack(form).media.lyricsSource == "webview", "a wrong-ID local payload keeps the public-page fallback");
                File.WriteAllText(localPath, wrongSongPayload.Replace(otherSong, song));
                track.position=4.5;track.positionObservedAt=1785000000123;track.positionRate=1;
                var measured = WaitForSource(form, "suno-mcp");
                var lines = measured.media.lines;
                Check(measured.id == song && measured.media.id == song && measured.media.lyricsHttpStatus == 0 &&
                    measured.media.image == track.media.image && measured.playing && lines.Length == 2,
                    "valid local alignment is recovered on retry and is published only for the current track with its cover and playback");
                Check(measured.position == 4.5 && measured.positionObservedAt == 1785000000123 && measured.positionRate == 1,
                    "the native state and local media copy preserve the source audio measurement");
                Check(lines[0].text == "measured unmeasured!" && lines[0].start == 4.25 && lines[0].end == 5 && lines[0].words.Length == 1 &&
                    lines[1].text == "Another \u884c" && lines[1].start == 12 && lines[1].end == 14 && lines[1].words.Length == 1,
                    "newline boundaries and text are preserved with measured timings only and headers omitted");
                track.position = 13;track.playing = false;track.positionRate=0;
                var paused = WaitForSource(form, "suno-mcp");
                Check(!paused.playing && paused.position == 13 && paused.media.lines.Length == 2, "the measured timeline remains attached to paused media time");
                string manualPath=Path.Combine(localDirectory,song+".lrc");
                const string manualText="Manual \u6b4c\u8a5e";
                string manualCue="[ti:Fixture]\r\n[00:10.25][00:20.5]"+manualText+
                    "\r\n[00:14.000]\r\n[00:24]Last cue\r\n[offset:+250]";
                File.WriteAllText(manualPath,manualCue,new System.Text.UTF8Encoding(true));
                var manual=WaitForSource(form,"local-lrc");
                var manualLines=manual.media.lines;
                Check(manualLines.Length==4&&manualLines[0].start==10&&manualLines[0].text==manualText&&
                    manualLines[1].start==13.75&&manualLines[1].text==""&&manualLines[2].start==20.25&&
                    manualLines[2].text==manualText&&manualLines[3].start==23.75&&manualLines[3].text=="Last cue",
                    "exact-song LRC overrides automatic timing with offset, repeated cues and an explicit blank");
                Check(Array.TrueForAll(manualLines,line=>line.end==null&&line.words.Length==0),
                    "the local line onset has no fabricated end time or word timing");
                Check(manual.media.image==track.media.image&&!manual.playing&&manual.position==13,
                    "the LRC preserves the paused playback and cover");
                File.WriteAllText(manualPath,"[ti:Metadata only]\r\n[00:62.0]Corrupt timing");
                WaitForSource(form,"suno-mcp");
                Check(PublishedTrack(form).media.lines[0].text=="measured unmeasured!",
                    "a corrupt user LRC restores the existing official fallback");
                track.id = otherSong;
                track.media = new TrackMedia {id=otherSong,image="https://cdn1.suno.ai/fixture.jpg",lines=new LyricLine[0]};
                Call(form, "Render");
                Check(PublishedTrack(form).id == otherSong && PublishedTrack(form).media.lines.Length == 0,
                    "changing track cannot publish the previous local alignment");
                track.id=song;track.media.id=song;track.playing=true;
                WaitForSource(form, "suno-mcp");
                File.WriteAllText(manualPath,manualCue);
                WaitForSource(form,"local-lrc");
                var optedInSnapshot = (string)Get(form, "publicState");

                var previousGeneration = (int)Get(form, "lyricsConsentVersion");
                ledger.Observe("https://studio-api-prod.suno.com/api/gen/" + song + "/aligned_lyrics/v2/", 200);
                Apply(form, false);
                Check(Load(form, directory).officialLyricsConsent == false, "revoking clears saved access");
                Check(Load(form, directory).lyricsEnabled, "consent decisions preserve the separate display preference");
                Check(ledger.CachedSongCount == 0 && (int)Get(form, "lyricsConsentVersion") != previousGeneration,
                    "revoking clears response diagnostics and invalidates pending observations");
                var published = (string)Get(form, "publicState");
                Check(!published.Contains("measured unmeasured!") && !published.Contains(lyric) && !published.Contains(manualText) && track.media.lines.Length == 0,
                    "revoking clears cached lyrics and the OBS snapshot");
                Check(published.Contains("\"lyricsEnabled\":false") && published.Contains("fixture.jpg") &&
                    published.Contains("\"playing\":true"), "revoking keeps the cover and active playback in the OBS snapshot");
                Set(form, "publicState", optedInSnapshot);
                Check(!((string)Call(form, "StateWithLyricsDiagnostics")).Contains(manualText),
                    "the state endpoint also suppresses stale lines while revocation is applied");
                Call(form, "FollowLyrics", song, true, false);
                Call(form, "FollowLyrics", song, false, true);
                Check(Get(form, "lyricsReader") == null, "declined or revoked access cannot start the official reader");
            }
            using (var restarted = new LyricsConsentPlayer()) {
                Check(Load(restarted, directory).officialLyricsConsent == false, "revocation persists across player instances");
            }
            Console.WriteLine("Lyrics consent: " + checks + " PASS");
            return 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
