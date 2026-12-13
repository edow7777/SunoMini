using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

internal sealed class LyricsCardWindow : Form {
    const int ClockLimit = 1200;
    static readonly Color Background = Color.FromArgb(17, 20, 23);
    static readonly Color Surface = Color.FromArgb(26, 31, 35);
    static readonly Color Edge = Color.FromArgb(45, 53, 58);
    static readonly Color Ink = Color.FromArgb(240, 244, 241);
    static readonly Color Muted = Color.FromArgb(157, 174, 170);
    static readonly Color Mint = Color.FromArgb(187, 231, 208);
    static readonly Color Highlight = Color.FromArgb(39, 61, 53);
    static readonly LyricLine[] NoCues = new LyricLine[0];

    readonly Font interfaceFont = new Font("Yu Gothic UI", 10);
    readonly Font titleFont = new Font("Yu Gothic UI", 20, FontStyle.Bold);
    readonly Font readingFont = new Font("Yu Gothic UI", 15);
    readonly Font emptyTitleFont = new Font("Yu Gothic UI", 16, FontStyle.Bold);
    readonly Label playback = NewLabel(Mint), title = NewLabel(Ink), artist = NewLabel(Muted);
    readonly Label availability = NewLabel(Muted);
    readonly CheckBox front = new CheckBox();
    readonly Button follow = new Button();
    readonly Timer pulse = new Timer();
    readonly LyricsView view;

    string songId, guidance, sourceText;
    LyricLine[] sourceLines;
    LyricLine[] cues = NoCues;
    bool playing;
    double position, duration, rate;
    long observedAt;

    internal LyricsCardWindow() {
        Text = "歌詞カード — SunoMini";
        Name = "lyricsCard";
        BackColor = Background;
        ForeColor = Ink;
        Font = interfaceFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(518, 642);
        FormBorderStyle = FormBorderStyle.Sizable;

        title.Font = titleFont;

        front.Name = "lyricsCardTopMost";
        front.Text = "最前面";
        front.Appearance = Appearance.Button;
        front.TextAlign = ContentAlignment.MiddleCenter;
        front.TabIndex = 0;
        StyleButton(front);
        front.FlatAppearance.CheckedBackColor = Highlight;
        front.CheckedChanged += delegate {
            TopMost = front.Checked;
            front.ForeColor = front.Checked ? Mint : Ink;
        };

        follow.Name = "lyricsCardFollow";
        follow.TabIndex = 2;
        follow.Visible = false;
        StyleButton(follow);
        follow.Click += delegate {
            view.SetFollowing(!view.Following);
            RefreshCue(false);
        };

        view = new LyricsView(readingFont, emptyTitleFont) { TabIndex = 1 };
        view.FollowChanged += UpdateFollowButton;
        Controls.AddRange(new Control[] { playback, title, artist, front, view, availability, follow });
        pulse.Tick += delegate {
            view.AdvanceScroll();
            RefreshCue(false);
        };
        UpdateTrack(null, true, null);
        Arrange();
    }

    internal string CurrentLyric { get { return view.CurrentLyric; } }

    internal void UpdateTrack(Track track, bool enabled, string status) {
        string id = track == null || String.IsNullOrEmpty(track.id) ? null : track.id;
        bool changedSong = id != songId;
        songId = id;
        guidance = status ?? "";
        playing = id != null && track.playing;
        position = id != null && IsFinite(track.position) ? track.position : 0;
        duration = id != null && IsFinite(track.duration) && track.duration > 0 ? track.duration : 86400;
        observedAt = id == null ? 0 : track.positionObservedAt;
        rate = id == null ? 0 : track.positionRate;

        SetText(playback, id == null ? "" : playing ? "再生中" : "一時停止中");
        Color playbackColor = playing ? Mint : Muted;
        if (playback.ForeColor != playbackColor) playback.ForeColor = playbackColor;
        SetText(title, id == null ? "" : String.IsNullOrWhiteSpace(track.title) ? "タイトルなし" : track.title);
        SetText(artist, id == null ? "" : track.artist ?? "");

        TrackMedia media = enabled && id != null && track.media != null && track.media.id == id ? track.media : null;
        LyricLine[] lines = media == null ? null : media.lines;
        string text = media == null ? null : media.publicLyrics;
        bool changedContent = changedSong || !SameLines(sourceLines, lines) || sourceText != text;
        sourceLines = lines;
        sourceText = text;
        if (changedContent) {
            bool wasTimed = cues.Length > 0;
            cues = lines == null ? NoCues : lines
                .Where(line => line != null && IsFinite(line.start) && line.start >= 0)
                .OrderBy(line => line.start)
                .ToArray();
            if (!cues.Any(line => !String.IsNullOrWhiteSpace(line.text))) cues = NoCues;

            string[] rows = cues.Length > 0
                ? cues.Select(line => line.text ?? "").ToArray()
                : String.IsNullOrWhiteSpace(text) ? null : text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            view.SetRows(rows, changedSong, cues.Length > 0);
            view.SetFollowing(cues.Length > 0 && (changedSong || !wasTimed || view.Following));
            UpdateFollowButton();
        }

        if (!view.HasRows) {
            if (!enabled)
                view.SetMessage(MessageOr("歌詞表示はオフです"), String.IsNullOrWhiteSpace(guidance)
                    ? "本体の「歌詞同期」で設定できます。" : "");
            else if (id == null)
                view.SetMessage("再生待ち", "本体で曲を再生すると、歌詞が表示されます。");
            else
                view.SetMessage(MessageOr("この曲の歌詞はありません"), "");
        }
        if (changedSong) Arrange();
        RefreshCue(changedContent);
    }

    static bool SameLines(LyricLine[] first, LyricLine[] second) {
        if (ReferenceEquals(first, second)) return true;
        if (first == null || second == null || first.Length != second.Length) return false;
        for (int i = 0; i < first.Length; i++) {
            LyricLine a = first[i], b = second[i];
            if (ReferenceEquals(a, b)) continue;
            if (a == null || b == null || a.text != b.text || a.start != b.start || a.end != b.end)
                return false;
        }
        return true;
    }

    string MessageOr(string fallback) { return String.IsNullOrWhiteSpace(guidance) ? fallback : guidance; }

    static Label NewLabel(Color ink) {
        return new Label {
            ForeColor = ink, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false
        };
    }

    static void StyleButton(ButtonBase button) {
        button.FlatStyle = FlatStyle.Flat;
        button.BackColor = Surface;
        button.ForeColor = Ink;
        button.FlatAppearance.BorderColor = Edge;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(44, 53, 57);
        button.FlatAppearance.MouseDownBackColor = Highlight;
        button.Cursor = Cursors.Hand;
        button.UseVisualStyleBackColor = false;
    }

    static void SetText(Control control, string text) {
        if (control.Text != text) control.Text = text;
    }

    int Px(int value) { return (int)Math.Round(value * DeviceDpi / 96.0); }

    void Arrange() {
        if (view == null || view.Parent != this) return;
        int inset = Px(24);
        bool hasTrack = songId != null;
        playback.Visible = title.Visible = artist.Visible = hasTrack;
        int header = Px(hasTrack ? 117 : 63);
        int actionY = ClientSize.Height - Px(46);
        front.SetBounds(ClientSize.Width - inset - Px(80), Px(15), Px(80), Px(30));
        playback.SetBounds(inset, Px(15), Math.Max(0, front.Left - inset - Px(12)), Px(30));
        title.SetBounds(inset, Px(45), Math.Max(0, ClientSize.Width - inset * 2), Px(37));
        artist.SetBounds(inset, Px(81), title.Width, Px(24));
        view.SetBounds(Px(14), header, Math.Max(0, ClientSize.Width - Px(28)),
            Math.Max(0, ClientSize.Height - header - Px(56)));
        follow.SetBounds(ClientSize.Width - inset - Px(116), actionY + Px(4), Px(116), Px(32));
        int statusRight = cues.Length == 0 ? ClientSize.Width - inset : follow.Left - Px(10);
        availability.SetBounds(inset, actionY, Math.Max(0, statusRight - inset), Px(40));
    }

    void UpdateFollowButton() {
        bool timed = cues.Length > 0;
        follow.Visible = timed;
        SetText(follow, view.Following ? "追従を停止" : "再生に追従");
        follow.ForeColor = view.Following ? Ink : Mint;
        Arrange();
    }

    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        MinimumSize = SizeFromClientSize(new Size(Px(342), Px(365)));
        Arrange();
    }

    protected override void OnSizeChanged(EventArgs e) {
        base.OnSizeChanged(e);
        Arrange();
        if (view != null && Visible && !Disposing) RefreshCue(false);
    }

    protected override void OnVisibleChanged(EventArgs e) {
        base.OnVisibleChanged(e);
        if (view != null && !Disposing && !IsDisposed) {
            if (Visible) RefreshCue(true);
            else pulse.Stop();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e) {
        // Wheel events can reach the form when a toolbar button has focus.
        HandledMouseEventArgs handled = e as HandledMouseEventArgs;
        if ((handled == null || !handled.Handled) && view.ClientRectangle.Contains(view.PointToClient(MousePosition)))
            view.ScrollWheel(e.Delta);
        base.OnMouseWheel(e);
    }

    static bool IsFinite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }

    bool ClockMoves { get { return playing && observedAt > 0 && rate > 0 && rate <= 4; } }

    double PositionAt(double now) {
        double elapsed = ClockMoves ? Math.Max(0, Math.Min(ClockLimit, now - observedAt)) / 1000.0 * rate : 0;
        return Math.Max(0, Math.Min(duration, position + elapsed));
    }

    int CueAt(double time) {
        int low = 0, high = cues.Length - 1;
        while (low <= high) {
            int middle = (low + high) / 2;
            if (cues[middle].start <= time) low = middle + 1;
            else high = middle - 1;
        }
        return high;
    }

    void RefreshCue(bool snap) {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        double time = PositionAt(now);
        int index = CueAt(time);
        LyricLine cue = index < 0 ? null : cues[index];
        double? end = cue == null ? null : cue.end;
        bool active = cue != null && !String.IsNullOrWhiteSpace(cue.text) && (!end.HasValue || time <= end.Value);
        view.ShowCurrent(active ? index : -1, index, snap);

        string status = "";
        if (cues.Length > 0) {
            status = MessageOr("歌詞同期済み");
            if (!active) status = (cue == null ? "前奏" : "間奏") + "・" + status;
        } else if (view.HasRows) {
            status = MessageOr("歌詞を全文表示中・時刻情報なし");
        }
        SetText(availability, status);

        int delay = 0;
        if (Visible && WindowState != FormWindowState.Minimized) {
            if (view.Animating) delay = 16;
            else if (ClockMoves) {
                double next = index + 1 < cues.Length ? cues[index + 1].start : Double.PositiveInfinity;
                if (active && end.HasValue) next = Math.Min(next, end.Value + .001);
                if (next > time && next <= PositionAt((double)observedAt + ClockLimit)) {
                    double milliseconds = observedAt - (double)now + (next - position) / rate * 1000;
                    if (milliseconds <= Int32.MaxValue)
                        delay = Math.Max(1, (int)Math.Ceiling(milliseconds));
                }
            }
        }
        if (delay == 0) pulse.Stop();
        else {
            if (pulse.Interval != delay) pulse.Interval = delay;
            if (!pulse.Enabled) pulse.Start();
        }
    }

    protected override void Dispose(bool disposing) {
        if (disposing) {
            pulse.Stop();
            pulse.Dispose();
        }
        base.Dispose(disposing);
        if (disposing) {
            interfaceFont.Dispose();
            titleFont.Dispose();
            readingFont.Dispose();
            emptyTitleFont.Dispose();
        }
    }

    sealed class LyricsView : Control {
        readonly Font readingFont, emptyTitleFont;
        readonly StringFormat lyricFormat = new StringFormat();
        readonly StringFormat messageFormat = new StringFormat { Alignment = StringAlignment.Center };
        static readonly string[] NoRows = new string[0];
        string[] rows = NoRows;
        string message = "", detail = "";
        int[] rowTops;
        int measuredWidth, measuredHeight, current = -1, cueAnchor = -1;
        double scroll, destination;
        int dragOffset;
        bool dragging, timed;

        internal LyricsView(Font reader, Font emptyTitle) {
            readingFont = reader;
            emptyTitleFont = emptyTitle;
            Name = "lyricsCardContent";
            AccessibleName = "歌詞全文";
            AccessibleDescription = "ホイールまたは上下キーでスクロールします。";
            AccessibleRole = AccessibleRole.Document;
            TabStop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }

        internal event Action FollowChanged;
        internal bool HasRows { get { return rows.Length > 0; } }
        internal bool Following { get; private set; }
        internal bool Animating { get { return scroll != destination; } }
        internal string CurrentLyric { get { return current >= 0 ? rows[current] : null; } }

        int Px(int value) { return (int)Math.Round(value * DeviceDpi / 96.0); }
        int TextWidth { get { return Math.Max(1, Math.Min(Width - Px(72), Px(670))); } }
        int MaxScroll { get { return rowTops == null ? 0 : Math.Max(0, rowTops[rows.Length] + Px(16) - Height); } }

        internal void SetRows(string[] value, bool reset, bool synchronized) {
            if (dragging) Capture = false;
            rows = value ?? NoRows;
            timed = synchronized;
            rowTops = null;
            current = cueAnchor = -1;
            if (reset || !HasRows) scroll = 0;
            destination = scroll;
            Invalidate();
        }

        internal void SetMessage(string main, string sub) {
            if (message == main && detail == sub) return;
            message = main;
            detail = sub;
            Invalidate();
        }

        internal void SetFollowing(bool value) {
            if (Following == value) return;
            Following = value;
            if (Following) FollowCurrent(false);
            else destination = scroll;
            if (FollowChanged != null) FollowChanged();
        }

        internal void ShowCurrent(int row, int anchor, bool snap) {
            if (row == current && anchor == cueAnchor && !snap) return;
            current = row;
            cueAnchor = anchor;
            if (Following) FollowCurrent(snap);
            Invalidate();
        }

        void FollowCurrent(bool snap) {
            if (rowTops == null) return;
            destination = 0;
            if (cueAnchor >= 0) {
                int height = rowTops[cueAnchor + 1] - rowTops[cueAnchor];
                double middle = height > Height / 2 ? -Px(8) : height / 2.0 - Height * .43;
                destination = Math.Max(0, Math.Min(MaxScroll, rowTops[cueAnchor] + middle));
            }
            if (snap || Math.Abs(destination - scroll) > Height * 1.25) scroll = destination;
        }

        internal void AdvanceScroll() {
            if (!Animating) return;
            double distance = destination - scroll;
            scroll = Math.Abs(distance) < 1 ? destination : scroll + distance * .28;
            Invalidate();
        }

        // Measure a document only for new content or width. Paint only the viewport's rows.
        int RowAt(int y) {
            int index = Array.BinarySearch(rowTops, y);
            if (index < 0) index = ~index - 1;
            return Math.Max(0, Math.Min(rows.Length - 1, index));
        }

        void MeasureRows(Graphics g, int width) {
            if (rowTops != null && measuredWidth == width && measuredHeight == Height) return;
            if (rowTops == null || measuredWidth != width) {
                int anchor = rowTops == null ? -1 : RowAt((int)scroll);
                double within = anchor < 0 ? 0 : scroll - rowTops[anchor];
                rowTops = new int[rows.Length + 1];
                rowTops[0] = Px(16);
                for (int i = 0; i < rows.Length; i++) {
                    int height = String.IsNullOrWhiteSpace(rows[i]) ? Px(16)
                        : (int)Math.Ceiling(g.MeasureString(rows[i], readingFont, width, lyricFormat).Height) + Px(16);
                    rowTops[i + 1] = rowTops[i] + height;
                }
                if (anchor >= 0) scroll = rowTops[anchor] + Math.Min(within, rowTops[anchor + 1] - rowTops[anchor] - 1);
                measuredWidth = width;
            }
            measuredHeight = Height;
            scroll = destination = Math.Max(0, Math.Min(MaxScroll, scroll));
            if (Following) FollowCurrent(true);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Background); }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Skin.Fill(g, new RectangleF(0, 0, Width, Height), Px(13), Surface);
            Skin.Line(g, new RectangleF(.5f, .5f, Width - 1, Height - 1), Px(13), Edge);
            if (Width <= Px(72) || Height <= 0) return;

            if (!HasRows) {
                PaintMessage(g);
            } else {
                int width = TextWidth;
                MeasureRows(g, width);
                int offset = (int)Math.Round(scroll);
                int x = (Width - width) / 2;
                using (var normal = new SolidBrush(timed ? Muted : Ink))
                using (var accent = new SolidBrush(Mint)) {
                    for (int i = RowAt(offset); i < rows.Length && rowTops[i] - offset < Height; i++) {
                        if (String.IsNullOrWhiteSpace(rows[i])) continue;
                        int y = rowTops[i] - offset;
                        int height = rowTops[i + 1] - rowTops[i];
                        if (i == current) {
                            Skin.Fill(g, new RectangleF(x - Px(16), y, width + Px(32), height), Px(9), Highlight);
                            Skin.Fill(g, new RectangleF(x - Px(16), y + Px(8), Px(3), height - Px(16)), Px(2), Mint);
                        }
                        g.DrawString(rows[i], readingFont, i == current ? accent : normal,
                            new RectangleF(x, y + Px(8), width, height - Px(8)), lyricFormat);
                    }
                }
                if (MaxScroll > 0) {
                    Skin.Fill(g, ScrollTrack(), Px(3), Edge);
                    Skin.Fill(g, ScrollThumb(), Px(3), dragging ? Mint : Muted);
                }
            }
            if (Focused && ShowFocusCues)
                Skin.Line(g, new RectangleF(2, 2, Width - 4, Height - 4), Px(11), Mint);
        }

        void PaintMessage(Graphics g) {
            if (message.Length == 0) return;
            int width = Math.Min(Width - Px(52), Px(358));
            float headingHeight = g.MeasureString(message, emptyTitleFont, width, messageFormat).Height;
            float bodyHeight = detail.Length == 0 ? 0 : g.MeasureString(detail, Font, width, messageFormat).Height + Px(12);
            float x = (Width - width) / 2f, y = Math.Max(Px(14), (Height - headingHeight - bodyHeight) / 2f);
            using (var heading = new SolidBrush(Ink))
            using (var body = new SolidBrush(Muted)) {
                g.DrawString(message, emptyTitleFont, heading, new RectangleF(x, y, width, headingHeight), messageFormat);
                if (bodyHeight > 0)
                    g.DrawString(detail, Font, body, new RectangleF(x, y + headingHeight + Px(12), width, bodyHeight), messageFormat);
            }
        }

        Rectangle ScrollTrack() {
            return new Rectangle(Width - Px(13), Px(13), Px(5), Math.Max(1, Height - Px(26)));
        }

        Rectangle ScrollThumb() {
            Rectangle track = ScrollTrack();
            int thumb = Math.Min(track.Height, Math.Max(Px(28), (int)(track.Height * (double)Height / (Height + MaxScroll))));
            int top = track.Y + (MaxScroll == 0 ? 0 : (int)Math.Round(scroll / MaxScroll * (track.Height - thumb)));
            return new Rectangle(track.X, top, track.Width, thumb);
        }

        void ManualScroll(double offset) {
            if (MaxScroll <= 0) return;
            SetFollowing(false);
            scroll = destination = Math.Max(0, Math.Min(MaxScroll, offset));
            Invalidate();
        }

        internal void ScrollWheel(int delta) {
            int lines = SystemInformation.MouseWheelScrollLines;
            double distance = lines < 0 ? Height * .85 : lines * readingFont.Height;
            if (delta != 0 && lines != 0) ManualScroll(scroll - delta / 120.0 * distance);
        }

        protected override void OnMouseWheel(MouseEventArgs e) {
            ScrollWheel(e.Delta);
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (MaxScroll <= 0 || e.X < Width - Px(20)) return;
            Rectangle thumb = ScrollThumb();
            if (e.Y >= thumb.Top && e.Y < thumb.Bottom) {
                SetFollowing(false);
                dragging = true;
                dragOffset = e.Y - thumb.Top;
                Capture = true;
                Invalidate();
            } else {
                ManualScroll(scroll + Height * .85 * (e.Y < thumb.Top ? -1 : 1));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if (!dragging) return;
            Rectangle track = ScrollTrack();
            int travel = track.Height - ScrollThumb().Height;
            if (travel > 0) ManualScroll((double)(e.Y - track.Top - dragOffset) / travel * MaxScroll);
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if (dragging && e.Button == MouseButtons.Left) Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e) {
            base.OnMouseCaptureChanged(e);
            if (!Capture && dragging) {
                dragging = false;
                Invalidate();
            }
        }

        protected override bool IsInputKey(Keys keyData) {
            switch (keyData & Keys.KeyCode) {
                case Keys.Up: case Keys.Down: case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End:
                    return true;
                default:
                    return base.IsInputKey(keyData);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            double offset;
            switch (e.KeyCode) {
                case Keys.Up: offset = scroll - readingFont.Height; break;
                case Keys.Down: offset = scroll + readingFont.Height; break;
                case Keys.PageUp: offset = scroll - Height * .85; break;
                case Keys.PageDown: offset = scroll + Height * .85; break;
                case Keys.Home: offset = 0; break;
                case Keys.End: offset = MaxScroll; break;
                default: base.OnKeyDown(e); return;
            }
            ManualScroll(offset);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        protected override AccessibleObject CreateAccessibilityInstance() {
            return new LyricsAccessibleObject(this);
        }

        sealed class LyricsAccessibleObject : ControlAccessibleObject {
            readonly LyricsView view;
            internal LyricsAccessibleObject(LyricsView owner) : base(owner) { view = owner; }
            public override string Value {
                get {
                    if (view.HasRows) return String.Join(Environment.NewLine, view.rows);
                    return view.detail.Length == 0 ? view.message : view.message + " " + view.detail;
                }
                set { }
            }
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                lyricFormat.Dispose();
                messageFormat.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
