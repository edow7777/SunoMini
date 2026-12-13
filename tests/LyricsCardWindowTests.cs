using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

static class LyricsCardWindowTests {
    const string First = "まだ空の色を覚えている";
    const string Second = "こぼれる窓明かりを数えて";
    const string Wrapped = "小さな月が川面に映るころ、忘れかけた街の息づかいを思い出す。";

    static void Check(bool condition, string description) {
        if (!condition) throw new Exception(description);
        Console.WriteLine("PASS " + description);
    }

    static void WaitFor(Func<bool> ready, string description) {
        var clock = Stopwatch.StartNew();
        while (!ready() && clock.ElapsedMilliseconds < 2000) {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Check(ready(), description);
    }

    static void Paint(LyricsCardWindow window, string directory, string name) {
        using (var picture = new Bitmap(window.Width, window.Height)) {
            window.DrawToBitmap(picture, new Rectangle(Point.Empty, picture.Size));
            if (directory != null) picture.Save(Path.Combine(directory, name + ".png"), ImageFormat.Png);
        }
    }

    static T Find<T>(Control window, string name) where T : Control {
        return (T)window.Controls.Find(name, false).Single();
    }

    static T Read<T>(Control view, string name) {
        return (T)view.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
    }

    static void Input(Control view, string method, EventArgs args) {
        view.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(view, new object[] {args});
    }

    static Track TimedTrack() {
        var rows = new LyricLine[52];
        for (int i = 0; i < rows.Length; i++) {
            rows[i] = new LyricLine {
                text = i % 3 == 0 ? Wrapped : i % 3 == 1 ? Second : "ゆっくり夜がほどけていく",
                start = 5 + 3 * i
            };
        }
        rows[0].text = First;
        rows[0].end = 7.85;
        rows[7].text = "";
        return new Track {
            id = "track-a", title = "夜更けの街灯", artist = "つばめレコード", duration = 162,
            media = new TrackMedia {id = "track-a", lyricsStatus = "ready", lines = rows}
        };
    }

    static void Run(LyricsCardWindow window, string directory) {
        var view = Find<Control>(window, "lyricsCardContent");
        var follow = Find<Button>(window, "lyricsCardFollow");
        var top = Find<CheckBox>(window, "lyricsCardTopMost");
        Check(!follow.Visible && view.AccessibilityObject.Value.Contains("再生待ち"), "waiting has no follow control");

        Track track = TimedTrack();
        var rows = track.media.lines;
        track.position = 6;
        window.UpdateTrack(track, true, null);
        Check(window.CurrentLyric == First, "ready track shows the current line");
        Paint(window, null, null);

        track.position = 7.9;
        track.positionObservedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 10000;
        track.positionRate = 1;
        window.UpdateTrack(track, true, null);
        Check(window.CurrentLyric == null, "explicit end clears the line and pause holds the exact position");
        track.playing = true;
        track.position = 0;
        window.UpdateTrack(track, true, null);
        Check(window.CurrentLyric == null, "stale anchor cannot extrapolate past the 1200 ms limit");
        track.position = 7.75;
        track.positionRate = 5;
        window.UpdateTrack(track, true, null);
        Check(window.CurrentLyric == First, "an invalid playback rate cannot start the clock");

        track.position = 7.65;
        track.positionRate = 1;
        track.positionObservedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        window.UpdateTrack(track, true, null);
        Check(window.CurrentLyric == First, "fresh anchor starts from the observed position");
        WaitFor(() => window.CurrentLyric == Second, "playing advances to the next cue without another snapshot");

        track.playing = false;
        track.position = rows[7].start + .1;
        window.UpdateTrack(track, true, null);
        Check(window.CurrentLyric == null, "blank LRC cue is an interlude");

        track.position = rows[12].start + .2;
        window.UpdateTrack(track, true, null);
        WaitFor(() => Read<double>(view, "scroll") == Read<double>(view, "destination"), "auto-follow settles after seeking");
        Check(window.CurrentLyric == rows[12].text && Read<double>(view, "scroll") > 0, "forward seek follows its current lyric");

        track.position = rows[13].start + .2;
        double before = Read<double>(view, "scroll");
        window.UpdateTrack(track, true, null);
        Check(Read<double>(view, "scroll") == before && Read<double>(view, "destination") > before,
            "adjacent cue animates instead of jumping");
        WaitFor(() => Read<double>(view, "scroll") > before, "scroll advances on the WinForms timer");

        track.playing = true;
        track.positionRate = 0;
        track.position = rows[15].start + .2;
        window.UpdateTrack(track, true, null);
        WaitFor(() => Read<double>(view, "scroll") == Read<double>(view, "destination"), "current cue scroll settles");
        Paint(window, directory, "timed-lyrics");

        double beforeManual = Read<double>(view, "scroll");
        Input(view, "OnKeyDown", new KeyEventArgs(Keys.End));
        double manual = Read<double>(view, "scroll");
        Check(follow.Text == "再生に追従" && manual > beforeManual,
            "keyboard scrolling switches to manual reading");
        track.media.lines = rows.Select(row => new LyricLine {text = row.text, start = row.start, end = row.end}).ToArray();
        window.UpdateTrack(track, true, null);
        Check(Read<double>(view, "scroll") == manual, "an identical snapshot preserves the reading position");
        track.position = 6;
        window.UpdateTrack(track, true, null);
        Check(window.CurrentLyric == First && Read<double>(view, "scroll") == manual,
            "backward seek updates the active line while manual reading stays in place");
        follow.PerformClick();
        WaitFor(() => Read<double>(view, "scroll") == 0, "return to following recenters the selected line");

        Rectangle thumb = (Rectangle)view.GetType().GetMethod("ScrollThumb", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(view, null);
        Input(view, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, thumb.X, thumb.Y + 2, 0));
        Input(view, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 0, thumb.X, view.Height - 20, 0));
        Input(view, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, thumb.X, view.Height - 20, 0));
        Check(Read<double>(view, "scroll") > 0 && follow.Text == "再生に追従", "scroll thumb drags independently of playback");
        follow.PerformClick();
        track.position = rows[31].start + .2;
        window.UpdateTrack(track, true, null);
        WaitFor(() => Read<double>(view, "scroll") > 0 && Read<double>(view, "scroll") == Read<double>(view, "destination"),
            "following reaches the middle of the document");
        track.position = .5;
        window.UpdateTrack(track, true, null);
        WaitFor(() => Read<double>(view, "scroll") == 0, "seek to the intro returns to the top");
        Check(window.CurrentLyric == null, "intro has no active line");

        window.UpdateTrack(track, false, "歌詞表示はOFF");
        string unavailable = view.AccessibilityObject.Value;
        Check(!follow.Visible && window.CurrentLyric == null && unavailable.Contains("OFF") && !unavailable.Contains(First),
            "OFF clears both the painted and accessible lyrics");
        Paint(window, directory, "lyrics-off");

        window.UpdateTrack(track, true, null);
        window.UpdateTrack(track, false, "本体の「歌詞同期」から利用を許可してください");
        Check(!follow.Visible && view.AccessibilityObject.Value.Contains("許可") && !view.AccessibilityObject.Value.Contains(First),
            "revoked consent clears the document and shows the supplied instruction");
        track.id = "track-b";
        window.UpdateTrack(track, true, "この曲の歌詞を取得中…");
        Check(window.CurrentLyric == null && !view.AccessibilityObject.Value.Contains(First),
            "a song change rejects the previous song's media");
        track.title = "月が見える帰り道";
        track.media = new TrackMedia {
            id = track.id, publicLyrics = First + "\r\n\r\n" + Wrapped + "\r\n" +
                new String('W', 160) + "\r\n" + String.Join("\r\n", rows.Select(row => row.text)) + "\r\n静かな朝へ"
        };
        track.playing = false;
        window.UpdateTrack(track, true, null);
        window.Size = window.MinimumSize;
        Application.DoEvents();
        Paint(window, directory, "text-lyrics-minimum");
        Check(!follow.Visible && window.CurrentLyric == null && view.AccessibilityObject.Value.EndsWith("静かな朝へ"),
            "minimum width keeps untimed lyrics complete without offering sync");
        int[] offsets = Read<int[]>(view, "rowTops");
        Check(offsets[4] - offsets[3] > (offsets[1] - offsets[0]) * 2, "long unbroken text wraps to additional lines");
        Input(view, "OnKeyDown", new KeyEventArgs(Keys.End));
        Check(Read<double>(view, "scroll") > 0, "untimed lyrics scroll to their last paragraph");
        Paint(window, directory, "text-lyrics-end");

        top.Checked = true;
        Check(window.TopMost, "topmost switch raises only the lyric card");
        top.Checked = false;
        Check(!window.TopMost, "topmost switch can be cleared");
        window.UpdateTrack(null, true, null);
        Check(window.CurrentLyric == null && !view.AccessibilityObject.Value.Contains(First),
            "null track clears all prior text");
        window.Close();
        Check(window.IsDisposed, "closing releases the card");
    }

    [STAThread]
    static int Main(string[] args) {
        try {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var window = new LyricsCardWindow {
                ShowInTaskbar = false, Opacity = 0, StartPosition = FormStartPosition.Manual,
                Location = new Point(Screen.PrimaryScreen.Bounds.Right + 50, 50)
            }) {
                window.Show();
                Application.DoEvents();
                Run(window, args.Length == 0 ? null : args[0]);
            }
            return 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
