using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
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
                Set(form, "settings", legacy);

                Apply(form, false);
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
                Call(form, "Render");
                var optedInSnapshot = (string)Get(form, "publicState");
                Check(optedInSnapshot.Contains(lyric), "opted-in rendering publishes synchronized lines to OBS");

                var previousGeneration = (int)Get(form, "lyricsConsentVersion");
                ledger.Observe("https://studio-api-prod.suno.com/api/gen/" + song + "/aligned_lyrics/v2/", 200);
                Apply(form, false);
                Check(Load(form, directory).officialLyricsConsent == false, "revoking clears saved access");
                Check(Load(form, directory).lyricsEnabled, "consent decisions preserve the separate display preference");
                Check(ledger.CachedSongCount == 0 && (int)Get(form, "lyricsConsentVersion") != previousGeneration,
                    "revoking clears response diagnostics and invalidates pending observations");
                var published = (string)Get(form, "publicState");
                Check(!published.Contains(lyric) && track.media.lines.Length == 0, "revoking clears cached lyrics and the OBS snapshot");
                Check(published.Contains("\"lyricsEnabled\":false") && published.Contains("fixture.jpg") &&
                    published.Contains("\"playing\":true"), "revoking keeps the cover and active playback in the OBS snapshot");
                Set(form, "publicState", optedInSnapshot);
                Check(!((string)Call(form, "StateWithLyricsDiagnostics")).Contains(lyric),
                    "the state endpoint also suppresses stale lines while revocation is applied");
                Call(form, "FollowLyrics", song);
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
