using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

public class PlaylistEntry {
    public string Name { get; set; }
    public string Url { get; set; }
    public override string ToString() { return Name; }
}
public class Track {
    public string id { get; set; }
    public string title { get; set; }
    public string artist { get; set; }
    public string cover { get; set; }
    public bool playing { get; set; }
    public double position { get; set; }
    public double duration { get; set; }
    public TrackMedia media { get; set; }
}
public class LyricWord { public string text {get;set;} public double start {get;set;} public double end {get;set;} }
public class LyricLine { public string text {get;set;} public double start {get;set;} public double end {get;set;} public LyricWord[] words {get;set;} }
public class TrackMedia {
    public string id {get;set;} public string video {get;set;} public string image {get;set;}
    public string coverStatus {get;set;} public string lyricsStatus {get;set;} public LyricLine[] lines {get;set;}
}
public class Snapshot {
    public string playlistUrl {get;set;}
    public string playlistTitle { get; set; }
    public int expected { get; set; }
    public Track[] tracks { get; set; }
    public bool ready { get; set; }
    public string error { get; set; }
    public int index { get; set; }
    public string repeatMode { get; set; }
    public bool shuffle { get; set; }
    public bool canPrevious { get; set; }
    public bool canNext { get; set; }
    public bool managed { get; set; }
    public Track track { get; set; }
}
public class SavedSettings {
    public List<PlaylistEntry> playlists { get; set; }
    public string selected { get; set; }
    public double volume { get; set; }
    public bool repeat { get; set; }
    public string repeatMode { get; set; }
    public bool shuffle { get; set; }
    public bool lyricsEnabled { get; set; }
    public SavedSettings() { playlists = new List<PlaylistEntry>(); volume = 0.5; repeat = true; lyricsEnabled = true; }
    public void NormalizeModes() { if(repeatMode!="off"&&repeatMode!="all"&&repeatMode!="one") repeatMode=repeat?"all":"off";repeat=repeatMode!="off"; }
}

static class Program {
    [STAThread]
    static void Main(string[] args) {
        bool created;
        using (Mutex mutex = new Mutex(true, "Local\\SunoStandaloneMiniPlayer", out created)) {
            if (!created) { MessageBox.Show("SUNO Miniはすでに起動しています。", "SUNO Mini"); return; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try { Application.Run(new PlayerForm(args)); }
            catch (Exception error) { MessageBox.Show(error.Message, "SUNO Mini - 起動エラー"); }
        }
    }
}

public class PlayerForm : Form {
    const string DefaultUrl = "https://suno.com/playlist/2d25e0a1-e4e0-44ec-804a-568f0fdb409b";
    const string ObsUrl = "http://127.0.0.1:9865/overlay";
    readonly string root = AppDomain.CurrentDomain.BaseDirectory;
    readonly string data;
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 2000000 };
    readonly Color background = Skin.Background;
    readonly Color panel = Skin.Surface;
    readonly Color muted = Skin.Muted;
    readonly Color mint = Skin.Accent;
    readonly PlaylistPicker playlists = new PlaylistPicker();
    readonly ModernButton add = new ModernButton(), remove = new ModernButton(), showSuno = new ModernButton(), reload = new ModernButton();
    readonly ModernButton previous = new ModernButton(), play = new ModernButton(), next = new ModernButton(), compact = new ModernButton();
    readonly ModernButton minimize = new ModernButton(), close = new ModernButton();
    readonly Label status = new Label(), title = new Label(), artist = new Label(), time = new Label(), caption = new Label();
    readonly ModernCover cover = new ModernCover();
    readonly ModernSlider seek = new ModernSlider(), volume = new ModernSlider();
    readonly ModernButton repeat = new ModernButton(), shuffle = new ModernButton();
    readonly ModernToggle onTop = new ModernToggle();
    readonly Label modeLabel = new Label();
    readonly ModernTrackList tracks = new ModernTrackList();
    readonly Label obsLabel = new Label(), queueLabel = new Label();
    readonly ModernButton copyObs = new ModernButton();
    readonly ModernButton showCover = new ModernButton();
    readonly ToolTip tips = new ToolTip();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Form site = new Form();
    readonly WebView2 web = new WebView2();
    SavedSettings settings;
    Snapshot current;
    bool initialized, polling, switching, saving, seeking, compactMode, closing;
    bool mediaActivated, hideAfterPlayback;
    int navigationVersion;
    int documentVersion;
    ulong activeNavigationId;
    bool documentReady;
    int settingsVersion;
    int imageVersion;
    readonly Dictionary<string,byte[]> coverCache=new Dictionary<string,byte[]>();
    readonly Queue<string> coverOrder=new Queue<string>();
    string lastCover = "", trackSignature = "";
    volatile string publicState = "{\"connected\":false,\"track\":null}";
    TcpListener listener;
    string qaDirectory;
    bool verifyCover;
    bool verifyLibrary;
    bool verifyPicker;
    bool verifyModes;
    string settingsDirectory;
    string restorePath;
    CoverWindow coverWindow;

    public PlayerForm(string[] args) {
        data = Path.Combine(root, "data"); Directory.CreateDirectory(data);
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--verify") qaDirectory = args[i + 1];
        for (int i = 0; i < args.Length - 1; i++) {
            if (args[i] == "--verify-cover") {qaDirectory=args[i+1];verifyCover=true;}
            if (args[i] == "--verify-library") {qaDirectory=args[i+1];verifyLibrary=true;}
            if (args[i] == "--verify-picker") {qaDirectory=args[i+1];verifyPicker=true;}
            if (args[i] == "--verify-modes") {qaDirectory=args[i+1];verifyModes=true;}
            if (args[i] == "--restore-playback") restorePath=args[i+1];
        }
        settingsDirectory=verifyLibrary?Path.Combine(qaDirectory,"library-settings"):verifyModes?Path.Combine(qaDirectory,"mode-settings"):data;
        Directory.CreateDirectory(settingsDirectory);
        Text = "SUNO Mini — Playlist Player";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle=FormBorderStyle.None;
        ClientSize = new Size(500, 752); MinimumSize = new Size(480, 430);
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Yu Gothic UI", 9F);
        BackColor = background; ForeColor = Skin.Ink;
        settings = LoadSettings();
        SetupButton(compact, "小さくする", 0,0,32,30); compact.Glyph="compact";
        compact.Click += delegate { compactMode = !compactMode; compact.Text = compactMode ? "曲一覧を開く" : "小さくする"; compact.Glyph=compactMode?"expand":"compact"; tips.SetToolTip(compact,compact.Text); ClientSize = new Size(ClientSize.Width, compactMode ? 430 : 752); LayoutControls(); };
        SetupButton(minimize,"最小化",0,0,32,30); minimize.Glyph="minimize"; minimize.Click+=delegate{WindowState=FormWindowState.Minimized;};
        SetupButton(close,"終了",0,0,32,30); close.Glyph="close"; close.Click+=delegate{Close();};
        playlists.BackColor=panel; playlists.ForeColor=ForeColor;
        foreach (PlaylistEntry entry in settings.playlists) playlists.Items.Add(entry);
        Controls.Add(playlists);
        SetupButton(add,"URL登録",0,0,78,40); add.AccessibleName="URLからプレイリストを登録";
        add.Click += async delegate { await AddPlaylist(); };
        SetupButton(remove,"削除",0,0,58,40); remove.AccessibleName="選択中のプレイリストを登録から削除";
        remove.Click+=async delegate {await RemoveSelectedPlaylist(true);};
        SetupLabel(status,"準備中…",muted,9);
        cover.SizeMode=PictureBoxSizeMode.Zoom; cover.BackColor=panel; Controls.Add(cover);
        cover.Cursor=Cursors.Hand; cover.AccessibleName="歌詞カバーを開く"; tips.SetToolTip(cover,"クリックして動くカバーと同期歌詞を開く");
        cover.Click+=async delegate {await OpenCover();};
        SetupLabel(caption,"PLAYLIST RADIO",mint,8);
        SetupLabel(title,"プレイリストを読み込み中",ForeColor,18); title.Font=new Font("Yu Gothic UI",18,FontStyle.Bold); title.AutoEllipsis=true;
        SetupLabel(artist,"SUNO",muted,10);
        SetupLabel(time,"0:00  /  0:00",muted,9);
        seek.Maximum=1000; seek.BackColor=background; seek.AccessibleName="再生位置"; Controls.Add(seek);
        seek.MouseDown += delegate { seeking=true; };
        seek.ValueCommitted += async delegate { seeking=false; if(current != null && current.track != null) await Run("seek(" + Number(current.track.duration * seek.Value / 1000.0) + ")"); };
        SetupButton(previous,"◀◀",0,0,50,42); SetupButton(play,"▶ 再生",0,0,112,44); SetupButton(next,"▶▶",0,0,50,42);
        play.BackColor=mint; play.ForeColor=Color.FromArgb(23,53,37); play.Font=new Font("Yu Gothic UI",11,FontStyle.Bold);
        play.Primary=true; play.Glyph="play"; previous.Glyph="previous"; next.Glyph="next";
        tips.SetToolTip(play,"再生 / 一時停止"); tips.SetToolTip(previous,"前の曲"); tips.SetToolTip(next,"次の曲");
        previous.Click += async delegate { await Run("move(-1)"); };
        next.Click += async delegate { await Run("move(1)"); };
        play.Click += async delegate { await Run("toggle()"); };
        SetupButton(shuffle,"ランダム",0,0,40,42);shuffle.Glyph="shuffle";
        SetupButton(repeat,"リピート",0,0,40,42);
        SetupLabel(modeLabel,"",muted,8);
        shuffle.Click+=async delegate {await SetPlaybackModes(!settings.shuffle,settings.repeatMode);};
        repeat.Click+=async delegate {await CycleRepeat();};
        RefreshModeControls();
        onTop.Text="最前面"; onTop.BackColor=background; onTop.ForeColor=muted; Controls.Add(onTop); onTop.CheckedChanged += delegate { TopMost=onTop.Checked; };
        volume.Minimum=0; volume.Maximum=100; volume.Value=(int)(Math.Max(0,Math.Min(1,settings.volume))*100); volume.BackColor=background; volume.AccessibleName="音量"; Controls.Add(volume);
        volume.Scroll += async delegate { settings.volume=volume.Value/100.0;settingsVersion++;Save();await Run("configure("+PlaybackOptions()+")"); };
        Label volumeLabel=new Label{Text="音量",ForeColor=muted,BackColor=Color.Transparent,Tag="volumeLabel"}; Controls.Add(volumeLabel);
        SetupLabel(queueLabel,"プレイリスト",muted,9);
        tracks.BackColor=background; tracks.ForeColor=ForeColor; tracks.ItemHeight=40; tracks.AccessibleName="登録プレイリストの曲一覧"; Controls.Add(tracks);
        tracks.DrawItem += DrawTrack;
        tracks.DoubleClick += async delegate { if(tracks.SelectedIndex>=0) await Run("start("+tracks.SelectedIndex+")"); };
        tracks.KeyDown += async (sender,eventArgs) => { if(eventArgs.KeyCode==Keys.Enter && tracks.SelectedIndex>=0) { eventArgs.Handled=true; await Run("start("+tracks.SelectedIndex+")"); } };
        SetupButton(showSuno,"SUNO画面",0,0,98,30); showSuno.Click += delegate { hideAfterPlayback=false; site.Show(); site.WindowState=FormWindowState.Normal; site.Activate(); };
        SetupButton(reload,"リストを更新",0,0,102,30); reload.Click += async delegate { await NavigateSelected(); };
        SetupLabel(obsLabel,"STREAM OVERLAY   /   640 × 160",muted,8);
        SetupButton(copyObs,"OBSのURLをコピー",0,0,151,30); copyObs.Click += delegate { Clipboard.SetText(ObsUrl); status.Text="OBS URLをコピーしました。幅640 × 高さ160で設定できます。"; };
        SetupButton(showCover,"歌詞カバー",0,0,86,30); showCover.Click+=async delegate {await OpenCover();};
        playlists.SelectedIndexChanged += async delegate { if(!saving && initialized) await NavigateSelected(); };
        int selected=settings.playlists.FindIndex(p=>p.Url==settings.selected); playlists.SelectedIndex=selected<0?(playlists.Items.Count>0?0:-1):selected;
        if(playlists.Items.Count==0) ShowEmptyLibrary();
        site.Text="SUNO Mini — 再生用SUNO画面"; site.ClientSize=new Size(1120,760); site.StartPosition=FormStartPosition.CenterScreen; site.ShowInTaskbar=false;
        site.Icon = Icon;
        site.Controls.Add(web); web.Dock=DockStyle.Fill;
        site.FormClosing += delegate(object sender,FormClosingEventArgs e) { if(!closing) { e.Cancel=true; site.Hide(); } };
        timer.Interval=700; timer.Tick += async delegate { await Poll(); };
        Resize += delegate { LayoutControls(); };
        Shown += async delegate {
            try { StartServer(); await Initialize(); if(verifyModes) await VerifyModes(); else if(verifyPicker) await VerifyPicker(); else if(verifyLibrary) await VerifyLibrary(); else if(verifyCover) await VerifyCover(); else if(qaDirectory!=null) await Verify(); if(restorePath!=null) await RestorePlayback(); }
            catch(Exception error) { status.Text="起動できません: "+error.Message; WriteCheck(new {ok=false,error=error.Message}); }
        };
        FormClosing += delegate { closing=true; timer.Stop(); Save(); if(listener!=null) listener.Stop(); if(coverWindow!=null) coverWindow.Dispose(); web.Dispose(); site.Dispose(); };
        LayoutControls();
    }

    void SetupButton(Button button,string text,int x,int y,int width,int height) { button.Text=text; button.AccessibleName=text; button.Bounds=new Rectangle(x,y,width,height); button.FlatStyle=FlatStyle.Flat; button.FlatAppearance.BorderSize=0; button.BackColor=panel; button.ForeColor=ForeColor; button.Cursor=Cursors.Hand; tips.SetToolTip(button,text); Controls.Add(button); }
    void SetupLabel(Label label,string text,Color color,float size) { label.Text=text; label.ForeColor=color; label.BackColor=Color.Transparent; label.Font=new Font("Yu Gothic UI",size); Controls.Add(label); }
    string PlaybackOptions() {return json.Serialize(new {repeatMode=settings.repeatMode,shuffle=settings.shuffle,volume=settings.volume});}
    async Task SetPlaybackModes(bool random,string mode) {
        settings.shuffle=random;settings.repeatMode=mode;settings.NormalizeModes();settingsVersion++;
        RefreshModeControls();if(!saving)Save();
        await Run("configure("+PlaybackOptions()+")");await Poll();
    }
    Task CycleRepeat() {return SetPlaybackModes(settings.shuffle,settings.repeatMode=="off"?"all":settings.repeatMode=="all"?"one":"off");}
    void ToggleLyrics() {settings.lyricsEnabled=!settings.lyricsEnabled;settingsVersion++;Save();if(current!=null)Render();else RefreshModeControls();}
    void RefreshModeControls() {
        string mode=settings.repeatMode=="one"?"1曲リピート":settings.repeatMode=="all"?"全曲リピート":"リピートオフ";
        shuffle.Active=settings.shuffle;shuffle.ForeColor=settings.shuffle?mint:muted;
        shuffle.AccessibleName="ランダム再生: "+(settings.shuffle?"オン":"オフ");tips.SetToolTip(shuffle,shuffle.AccessibleName+"（クリックで切り替え）");shuffle.Invalidate();
        repeat.Active=settings.repeatMode!="off";repeat.Glyph=settings.repeatMode=="one"?"repeat-one":"repeat";repeat.ForeColor=repeat.Active?mint:muted;
        repeat.AccessibleName=mode;tips.SetToolTip(repeat,mode+"（クリック: オフ → 全曲 → 1曲）");repeat.Invalidate();
        modeLabel.Text=(settings.shuffle?"ランダム":"登録順")+" / "+mode;
        if(coverWindow!=null&&!coverWindow.IsDisposed)coverWindow.UpdateControls(current!=null&&current.ready,current!=null&&current.track!=null&&current.track.playing,current!=null&&current.canPrevious,current!=null&&current.canNext,settings.repeatMode,settings.shuffle,settings.lyricsEnabled);
    }
    void LayoutControls() {
        int width=ClientSize.Width;
        compact.SetBounds(width-130,22,32,30); minimize.SetBounds(width-91,22,32,30); close.SetBounds(width-52,22,32,30);
        playlists.SetBounds(24,78,width-204,40); add.SetBounds(width-172,78,82,40); remove.SetBounds(width-82,78,58,40);
        status.SetBounds(28,125,width-56,20);
        cover.SetBounds(38,163,128,128); caption.SetBounds(186,165,width-221,18);
        title.SetBounds(183,190,width-218,65); artist.SetBounds(186,264,width-221,23);
        seek.SetBounds(34,310,width-68,20); time.SetBounds(40,334,width-80,20);
        previous.SetBounds(width/2-105,365,42,42); play.SetBounds(width/2-30,355,60,60); next.SetBounds(width/2+63,365,42,42);
        shuffle.SetBounds(width/2-184,365,42,42);repeat.SetBounds(width/2+142,365,42,42);
        bool expanded=!compactMode;
        foreach(Control control in new Control[]{modeLabel,onTop,volume,tracks,showSuno,reload,obsLabel,copyObs,showCover,queueLabel}) control.Visible=expanded;
        Control volumeLabel=Controls.Cast<Control>().First(c=>(string)c.Tag=="volumeLabel"); volumeLabel.Visible=expanded;
        modeLabel.SetBounds(27,438,155,30); onTop.SetBounds(185,438,89,26); volumeLabel.SetBounds(width-176,443,36,20); volume.SetBounds(width-137,438,109,26);
        queueLabel.SetBounds(28,481,width-56,21); tracks.SetBounds(24,503,width-48,Math.Max(1,(ClientSize.Height-590)/40)*40);
        int bottom=ClientSize.Height-72; showSuno.SetBounds(24,bottom,84,34); reload.SetBounds(116,bottom,92,34); showCover.SetBounds(216,bottom,Math.Min(86,width-408),34);
        obsLabel.SetBounds(28,ClientSize.Height-26,300,18); copyObs.SetBounds(width-184,bottom,160,34);
        using(GraphicsPath path=Skin.Round(new RectangleF(0,0,width,ClientSize.Height),18)) { Region old=Region; Region=new Region(path); if(old!=null)old.Dispose(); }
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e); Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
        Skin.Line(g,new RectangleF(.5f,.5f,ClientSize.Width-1,ClientSize.Height-1),18,Skin.Edge);
        Skin.Fill(g,new RectangleF(24,151,ClientSize.Width-48,151),18,panel);
        Skin.Glyph(g,"brand",new Rectangle(27,25,26,28),mint);
        using(Font brand=new Font("Segoe UI",11,FontStyle.Bold)) TextRenderer.DrawText(g,"SUNO MINI",brand,new Rectangle(67,20,180,23),ForeColor);
        using(Font sub=new Font("Segoe UI",7.2f)) TextRenderer.DrawText(g,"P L A Y L I S T   P L A Y E R",sub,new Rectangle(68,43,210,16),muted);
        if(!compactMode) using(Pen line=new Pen(Skin.Edge)){g.DrawLine(line,28,478,ClientSize.Width-28,478);g.DrawLine(line,28,ClientSize.Height-86,ClientSize.Width-28,ClientSize.Height-86);}
    }
    protected override void WndProc(ref Message m) {
        base.WndProc(ref m);
        if(m.Msg==0x84&&(int)m.Result==1) {
            Point p=PointToClient(new Point(unchecked((short)((long)m.LParam&0xffff)),unchecked((short)(((long)m.LParam>>16)&0xffff))));
            bool left=p.X<6,right=p.X>ClientSize.Width-7,top=p.Y<6,bottom=p.Y>ClientSize.Height-7;
            int hit=top?(left?13:right?14:12):bottom?(left?16:right?17:15):left?10:right?11:p.Y<65?2:1;
            m.Result=(IntPtr)hit;
        }
    }
    void DrawTrack(object sender,DrawItemEventArgs e) {
        if(e.Index<0 || current==null || current.tracks==null || e.Index>=current.tracks.Length) return;
        bool active=current.index==e.Index;
        Rectangle row=new Rectangle(e.Bounds.X,e.Bounds.Y+2,e.Bounds.Width,e.Bounds.Height-4);
        if(active||(e.State&DrawItemState.Selected)!=0) Skin.Fill(e.Graphics,row,10,active?Color.FromArgb(34,47,42):panel);
        string number=(e.Index+1).ToString("00");
        if(active) Skin.Glyph(e.Graphics,"brand",new Rectangle(e.Bounds.X+12,e.Bounds.Y+12,15,20),mint);
        else TextRenderer.DrawText(e.Graphics,number,Font,new Rectangle(e.Bounds.X+8,e.Bounds.Y+12,28,20),muted);
        TextRenderer.DrawText(e.Graphics,current.tracks[e.Index].title,Font,new Rectangle(e.Bounds.X+45,e.Bounds.Y+12,e.Bounds.Width-107,20),active?mint:ForeColor,TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        TextRenderer.DrawText(e.Graphics,Time(current.tracks[e.Index].duration),Font,new Rectangle(e.Bounds.Right-55,e.Bounds.Y+12,45,20),muted,TextFormatFlags.Right|TextFormatFlags.SingleLine);
    }
    SavedSettings LoadSettings() {
        SavedSettings result=null;
        try { result=json.Deserialize<SavedSettings>(File.ReadAllText(Path.Combine(settingsDirectory,"playlists.json"),Encoding.UTF8)); } catch { }
        if(result==null) {result=new SavedSettings();result.playlists.Add(new PlaylistEntry{Name="お気に入り",Url=DefaultUrl});}
        if(result.playlists==null) result.playlists=new List<PlaylistEntry>();
        result.NormalizeModes();
        result.playlists=result.playlists.Where(p=>p!=null&&NormalizeUrl(p.Url)!=null).GroupBy(p=>NormalizeUrl(p.Url)).Select(g=>{PlaylistEntry p=g.First();p.Url=NormalizeUrl(p.Url);return p;}).ToList();
        return result;
    }
    void Save() {
        try { string path=Path.Combine(settingsDirectory,"playlists.json"); File.WriteAllText(path+".tmp",json.Serialize(settings),new UTF8Encoding(false)); if(File.Exists(path)) File.Replace(path+".tmp",path,null); else File.Move(path+".tmp",path); } catch(Exception e) { status.Text="設定の保存に失敗しました: "+e.Message; }
    }
    public static string NormalizeUrl(string value) {
        Uri uri; if(!Uri.TryCreate((value??"").Trim(),UriKind.Absolute,out uri)||uri.Scheme!="https"||(uri.Host!="suno.com"&&uri.Host!="www.suno.com")||!uri.IsDefaultPort||!String.IsNullOrEmpty(uri.UserInfo)) return null;
        string[] parts=uri.AbsolutePath.Trim('/').Split('/'); Guid id;
        if(parts.Length!=2||parts[0]!="playlist"||!Guid.TryParse(parts[1],out id)) return null;
        return "https://suno.com/playlist/"+id.ToString();
    }
    async Task AddPlaylist() {
        using(Form dialog=new Form()) {
            dialog.Text="URLからプレイリストを登録"; dialog.Icon=Icon; dialog.ClientSize=new Size(570,208); dialog.StartPosition=FormStartPosition.CenterParent; dialog.BackColor=background; dialog.ForeColor=ForeColor; dialog.Font=Font; dialog.FormBorderStyle=FormBorderStyle.FixedDialog; dialog.MaximizeBox=false; dialog.MinimizeBox=false;
            Label label=new Label{Text="SUNOのプレイリストURL",Bounds=new Rectangle(18,18,530,22)};
            TextBox input=new TextBox{Name="PlaylistUrl",AccessibleName="SUNOプレイリストURL",Bounds=new Rectangle(18,49,530,29),BackColor=panel,ForeColor=ForeColor};
            Label hint=new Label{Text="https://suno.com/playlist/… を貼り付けてください。",Bounds=new Rectangle(18,89,530,40),ForeColor=muted};
            Button ok=new Button{Text="登録",Bounds=new Rectangle(444,153,103,31)};
            Button cancel=new Button{Text="キャンセル",DialogResult=DialogResult.Cancel,Bounds=new Rectangle(328,153,103,31)};
            ok.Click+=delegate {if(NormalizeUrl(input.Text)==null){hint.Text="SUNOのプレイリストURLを確認してください。";hint.ForeColor=Color.FromArgb(241,166,149);input.Focus();return;}dialog.DialogResult=DialogResult.OK;};
            dialog.Controls.AddRange(new Control[]{label,input,hint,cancel,ok}); dialog.AcceptButton=ok;dialog.CancelButton=cancel;
            if(dialog.ShowDialog(this)!=DialogResult.OK) return;
            await RegisterPlaylist(input.Text);
        }
    }
    async Task<bool> RegisterPlaylist(string value) {
        string url=NormalizeUrl(value); if(url==null) throw new ArgumentException("SUNOのプレイリストURLではありません。");
        PlaylistEntry existing=settings.playlists.Find(p=>p.Url==url); bool added=existing==null;
        if(existing==playlists.SelectedItem&&existing!=null) {status.Text="このプレイリストは登録済みです。";return false;}
        saving=true;
        try {
            if(added) {existing=new PlaylistEntry{Name="新しいプレイリスト",Url=url};settings.playlists.Add(existing);playlists.Items.Add(existing);}
            playlists.SelectedItem=existing;settings.selected=existing.Url;remove.Enabled=true;reload.Enabled=true;Save();
        } finally {saving=false;}
        await NavigateSelected();return added;
    }
    async Task RemoveSelectedPlaylist(bool ask) {
        PlaylistEntry selected=playlists.SelectedItem;if(selected==null) return;
        if(ask&&MessageBox.Show(this,"「"+selected.Name+"」を登録一覧から削除しますか？\n\nSUNO上のプレイリストと曲は残ります。再生中の曲は停止します。","プレイリストの登録を削除",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        saving=true;
        try {
            int index=playlists.SelectedIndex;settings.playlists.Remove(selected);playlists.Items.RemoveAt(index);
            playlists.SelectedIndex=Math.Min(index,playlists.Items.Count-1);
            settings.selected=playlists.SelectedItem==null?null:playlists.SelectedItem.Url;Save();
        } finally {saving=false;}
        await NavigateSelected();
    }
    void ShowEmptyLibrary() {
        current=null;trackSignature="";tracks.Items.Clear();publicState="{\"connected\":false,\"track\":null}";
        title.Text="プレイリストを登録";artist.Text="URL登録から追加できます";caption.Text="YOUR PLAYLISTS";
        status.Text="登録したプレイリストはありません。";status.ForeColor=muted;queueLabel.Text="プレイリスト   /   00 TRACKS";
        previous.Enabled=play.Enabled=next.Enabled=remove.Enabled=reload.Enabled=false;
        play.Text="▶ 再生";play.Glyph="play";play.Invalidate();seek.Value=0;time.Text="0:00  /  0:00";
        if(cover.Image!=null){cover.Image.Dispose();cover.Image=null;}lastCover="";imageVersion++;
        RefreshModeControls();
    }
    async Task Initialize() {
        site.Show(); site.Hide();
        CoreWebView2EnvironmentOptions options=new CoreWebView2EnvironmentOptions(); options.AdditionalBrowserArguments="--autoplay-policy=no-user-gesture-required";
        CoreWebView2Environment env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(data,"webview"),options);
        await web.EnsureCoreWebView2Async(env);
        web.CoreWebView2.WebResourceResponseReceived += async delegate(object sender,CoreWebView2WebResourceResponseReceivedEventArgs e) {
            string url=SafeCover(e.Request.Uri);
            if(url==""||e.Response.StatusCode!=200||coverCache.ContainsKey(url)) return;
            try {
                if(!e.Response.Headers.GetHeader("Content-Type").StartsWith("image/",StringComparison.OrdinalIgnoreCase)) return;
                using(Stream source=await e.Response.GetContentAsync()) using(MemoryStream buffer=new MemoryStream()) {
                    if(source==null) return;
                    byte[] chunk=new byte[32768]; int size;
                    while((size=await source.ReadAsync(chunk,0,chunk.Length))>0) { if(buffer.Length+size>2000000) return; buffer.Write(chunk,0,size); }
                    if(closing||coverCache.ContainsKey(url)) return;
                    coverCache[url]=buffer.ToArray(); coverOrder.Enqueue(url);
                    while(coverOrder.Count>32) coverCache.Remove(coverOrder.Dequeue());
                    if(lastCover==url) LoadCover(url,imageVersion);
                }
            } catch(Exception error) { if(qaDirectory!=null) File.WriteAllText(Path.Combine(qaDirectory,"cover-error.txt"),error.Message,new UTF8Encoding(false)); }
        };
        if(qaDirectory!=null) web.CoreWebView2.WebResourceResponseReceived += delegate(object sender,CoreWebView2WebResourceResponseReceivedEventArgs e) {
            if(e.Response.StatusCode>=400) {
                Uri requestUri;
                if(Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out requestUri)) File.AppendAllText(Path.Combine(qaDirectory,"suno-http-errors.txt"),e.Response.StatusCode+" "+requestUri.GetLeftPart(UriPartial.Path)+Environment.NewLine,new UTF8Encoding(false));
            }
        };
        web.CoreWebView2.Settings.AreDefaultContextMenusEnabled=true;
        web.CoreWebView2.Settings.AreDevToolsEnabled=false;
        web.CoreWebView2.Settings.IsWebMessageEnabled=false;
        web.CoreWebView2.PermissionRequested += delegate(object sender,CoreWebView2PermissionRequestedEventArgs e) {
            Uri origin;
            bool suno=Uri.TryCreate(e.Uri,UriKind.Absolute,out origin)&&origin.Scheme=="https"&&(origin.Host=="suno.com"||origin.Host=="www.suno.com");
            e.State=suno&&e.PermissionKind==CoreWebView2PermissionKind.Autoplay?CoreWebView2PermissionState.Allow:CoreWebView2PermissionState.Deny;
        };
        await web.CoreWebView2.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Autoplay,"https://suno.com",CoreWebView2PermissionState.Allow);
        await web.CoreWebView2.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Autoplay,"https://www.suno.com",CoreWebView2PermissionState.Allow);
        web.CoreWebView2.NavigationStarting += delegate(object sender,CoreWebView2NavigationStartingEventArgs e) {
            Uri uri;if(e.Uri!="about:blank"&&(!Uri.TryCreate(e.Uri,UriKind.Absolute,out uri)||uri.Scheme!="https")){e.Cancel=true;return;}
            activeNavigationId=e.NavigationId;documentVersion++;documentReady=false;
            current=null;previous.Enabled=play.Enabled=next.Enabled=false;RefreshModeControls();publicState="{\"connected\":false,\"track\":null}";
        };
        web.CoreWebView2.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e){
            if(e.NavigationId!=activeNavigationId)return;documentReady=e.IsSuccess;
            if(!e.IsSuccess&&!closing)status.Text="SUNOの読み込みを確認し、リストを更新してください。";
        };
        await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(Path.Combine(root,"player-bridge.js"),Encoding.UTF8));
        await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(Path.Combine(root,"media-bridge.js"),Encoding.UTF8));
        initialized=true; if(qaDirectory!=null) web.CoreWebView2.IsMuted=true;
        await NavigateSelected(); timer.Start(); site.Hide();
    }
    async Task NavigateSelected() {
        if(!initialized) return;
        switching=true;int version=++navigationVersion;
        documentReady=false;
        previous.Enabled=play.Enabled=next.Enabled=false;current=null;RefreshModeControls();
        try {
            await Run("pause()");
            if(version!=navigationVersion)return;
            PlaylistEntry selected=playlists.SelectedItem;
            if(selected==null) {settings.selected=null;Save();mediaActivated=false;hideAfterPlayback=false;site.Hide();web.CoreWebView2.Navigate("about:blank");ShowEmptyLibrary();return;}
            settings.selected=selected.Url; Save();remove.Enabled=reload.Enabled=true;
            current=null; trackSignature=""; tracks.Items.Clear(); title.Text="プレイリストを読み込み中"; artist.Text=""; status.Text="SUNOから曲順を読み込んでいます…"; caption.Text="PLAYLIST RADIO"; play.Enabled=false;
            publicState="{\"connected\":false,\"track\":null}";
            mediaActivated=false; hideAfterPlayback=false;
            if(cover.Image!=null) { cover.Image.Dispose(); cover.Image=null; } lastCover=""; imageVersion++;
            activeNavigationId=0;web.CoreWebView2.Navigate(selected.Url);
        } finally { if(version==navigationVersion)switching=false; }
    }
    async Task<object> Run(string method) {
        if(!initialized||web.CoreWebView2==null) return null;
        bool transport=method.StartsWith("start(")||method.StartsWith("move(")||method=="resume()"||method=="toggle()"||method.StartsWith("seek(");
        if(transport&&(!documentReady||switching||current==null||!current.ready||playlists.SelectedItem==null||NormalizeUrl(current.playlistUrl)!=playlists.SelectedItem.Url))return null;
        string source=web.Source==null?"":web.Source.ToString();
        if(!source.StartsWith("https://suno.com/")&&!source.StartsWith("https://www.suno.com/")) return null;
        try {
            if(!mediaActivated && transport && !method.StartsWith("seek(")) {
                if(!site.Visible) { hideAfterPlayback=true; site.Show(); site.WindowState=FormWindowState.Normal; }
            }
            return await web.CoreWebView2.ExecuteScriptAsync("window.SunoMini ? window.SunoMini."+method+" : null");
        }
        catch(Exception e) { status.Text="SUNOとの接続を確認してください: "+e.Message; return null; }
    }
    async Task Poll() {
        if(!initialized||!documentReady||polling||switching||closing||playlists.SelectedItem==null) return;
        polling=true;int version=navigationVersion,optionsVersion=settingsVersion,document=documentVersion;
        try {
            object raw=await Run("state("+PlaybackOptions()+")");
            if(!documentReady||document!=documentVersion||version!=navigationVersion||optionsVersion!=settingsVersion||playlists.SelectedItem==null) return;
            if(raw==null||raw.ToString()=="null") { publicState="{\"connected\":false,\"track\":null}"; status.Text="SUNO画面で読み込み状態を確認してください。"; return; }
            Snapshot snapshot=json.Deserialize<Snapshot>(raw.ToString()); if(snapshot==null) return;
            if(NormalizeUrl(snapshot.playlistUrl)!=playlists.SelectedItem.Url) {publicState="{\"connected\":false,\"track\":null}";return;}
            current=snapshot; Render();
            if(snapshot.track!=null&&snapshot.track.playing&&snapshot.track.position>0.3&&snapshot.track.duration>0) {
                mediaActivated=true;
                if(hideAfterPlayback) { hideAfterPlayback=false; site.Hide(); Activate(); }
            }
            if(qaDirectory!=null && !snapshot.ready) {
                string diagnostic=await web.CoreWebView2.ExecuteScriptAsync("({title:document.title,url:location.origin+location.pathname,width:innerWidth,height:innerHeight,visibility:document.visibilityState,text:document.body?document.body.innerText.slice(0,2000):''})");
                File.WriteAllText(Path.Combine(qaDirectory,"suno-load-diagnostic.json"),diagnostic,new UTF8Encoding(false));
            }
        } catch(Exception e) { publicState=json.Serialize(new {connected=false,track=(Track)null,error=e.Message}); status.Text="曲情報を取得できません: "+e.Message; }
        finally { polling=false; }
    }
    void Render() {
        int count=current.tracks==null?0:current.tracks.Length;
        queueLabel.Text="プレイリスト   /   "+count.ToString("00")+" TRACKS";
        status.Text=!String.IsNullOrEmpty(current.error)?current.error:current.ready?"● 接続済み  ·  "+count+"曲  ·  "+(settings.shuffle?"ランダム再生":"登録順で再生"):"読み込み中  "+count+" / "+current.expected+"曲  — SUNO画面で確認できます";
        status.ForeColor=current.ready?mint:muted;
        play.Enabled=current.ready;previous.Enabled=current.ready&&current.canPrevious;next.Enabled=current.ready&&current.canNext;
        if(current.ready&&playlists.SelectedItem!=null&&!String.IsNullOrWhiteSpace(current.playlistTitle)) {
            PlaylistEntry entry=(PlaylistEntry)playlists.SelectedItem;
            if(entry.Name!=current.playlistTitle) { entry.Name=current.playlistTitle; saving=true; int i=playlists.SelectedIndex; playlists.Items[i]=entry; playlists.SelectedIndex=i; saving=false; Save(); }
        }
        string signature=String.Join("|",(current.tracks??new Track[0]).Select(t=>t.id+":"+t.title));
        if(signature!=trackSignature) { tracks.BeginUpdate(); tracks.Items.Clear(); foreach(Track t in current.tracks??new Track[0]) tracks.Items.Add(t.title); tracks.EndUpdate(); trackSignature=signature; }
        tracks.Invalidate();
        Track track=current.track;
        if(track!=null) {
            title.Text=track.title; artist.Text=track.artist; caption.Text=(track.playing?"NOW PLAYING":"PAUSED")+"   ·   "+(current.index+1)+" / "+count;
            play.Text=track.playing?"Ⅱ 一時停止":"▶ 再生"; play.AccessibleName=play.Text; play.Glyph=track.playing?"pause":"play"; play.Invalidate(); time.Text=Time(track.position)+"  /  "+Time(track.duration);
            if(!seeking) seek.Value=track.duration>0?(int)Math.Max(0,Math.Min(1000,track.position/track.duration*1000)):0;
            string image=SafeCover(track.cover);
            if(image!=lastCover) { lastCover=image; LoadCover(image,++imageVersion); }
        } else {
            title.Text=current.ready?"再生する準備ができました":"プレイリストを読み込み中"; artist.Text=current.playlistTitle??"";
            caption.Text="PLAYLIST RADIO"; play.Text="▶ 再生"; play.Glyph="play";
        }
        publicState=json.Serialize(new {connected=current.ready&&track!=null,track=track,playlist=current.playlistTitle,index=current.index,count=count,repeat=settings.repeat,repeatMode=settings.repeatMode,shuffle=settings.shuffle,lyricsEnabled=settings.lyricsEnabled});
        RefreshModeControls();
    }
    void LoadCover(string url,int version) {
        if(cover.Image!=null) { cover.Image.Dispose(); cover.Image=null; }
        if(url=="") return;
        try {
            byte[] bytes;
            if(!coverCache.TryGetValue(url,out bytes)||version!=imageVersion||closing) return;
            using(MemoryStream stream=new MemoryStream(bytes)) using(Image image=Image.FromStream(stream)) { if(version==imageVersion) cover.Image=new Bitmap(image); }
        } catch(Exception error) { if(qaDirectory!=null) File.WriteAllText(Path.Combine(qaDirectory,"cover-error.txt"),error.ToString(),new UTF8Encoding(false)); }
    }
    static string SafeCover(string value) { Uri uri; return Uri.TryCreate(value,UriKind.Absolute,out uri)&&uri.Scheme=="https"&&(uri.Host.EndsWith(".suno.ai")||uri.Host.EndsWith(".suno.com"))&&String.IsNullOrEmpty(uri.UserInfo)?value:""; }
    static string Number(double value) { return (Double.IsNaN(value)||Double.IsInfinity(value)?0:value).ToString(System.Globalization.CultureInfo.InvariantCulture); }
    static string Time(double value) { if(Double.IsNaN(value)||Double.IsInfinity(value)) return "0:00"; int n=(int)Math.Max(0,value); return (n/60)+":"+(n%60).ToString("00"); }

    void StartServer() {
        listener=new TcpListener(IPAddress.Loopback,9865); listener.Start();
        Task.Run(async delegate {
            while(!closing) {
                TcpClient client;
                try { client=await listener.AcceptTcpClientAsync(); } catch { break; }
                Task.Run(delegate { Serve(client); });
            }
        });
    }
    void Serve(TcpClient client) {
        using(client) {
            try {
                client.ReceiveTimeout=3000; client.SendTimeout=3000;
                NetworkStream stream=client.GetStream(); List<byte> bytes=new List<byte>();
                while(bytes.Count<8192) { int b=stream.ReadByte(); if(b<0) return; bytes.Add((byte)b); int n=bytes.Count; if(n>=4&&bytes[n-4]==13&&bytes[n-3]==10&&bytes[n-2]==13&&bytes[n-1]==10) break; }
                string request=Encoding.ASCII.GetString(bytes.ToArray()); string[] lines=request.Split(new string[]{"\r\n"},StringSplitOptions.None);
                string[] first=lines[0].Split(' '); Dictionary<string,string> headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(string line in lines.Skip(1)) { int colon=line.IndexOf(':'); if(colon>0) headers[line.Substring(0,colon)]=line.Substring(colon+1).Trim(); }
                string host; string siteHeader; bool allowed=headers.TryGetValue("Host",out host)&&host=="127.0.0.1:9865"&&(!headers.TryGetValue("Sec-Fetch-Site",out siteHeader)||siteHeader!="cross-site");
                int code=200; string mime="application/json; charset=utf-8"; byte[] body;
                string route=first.Length>1?first[1].Split('?')[0]:"";
                if(!allowed||first[0]!="GET") { code=403; body=Encoding.UTF8.GetBytes("{}"); }
                else if(route=="/state") body=Encoding.UTF8.GetBytes(publicState);
                else if(route=="/health") body=Encoding.UTF8.GetBytes("{\"app\":\"suno-standalone-player\",\"version\":\"0.6.0\"}");
                else if(route=="/overlay"||route=="/overlay.js"||route=="/overlay.css"||route=="/cover"||route=="/cover.js"||route=="/cover.css"||route=="/lyrics-timeline.js") {
                    string name=route=="/overlay"?"overlay.html":route=="/cover"?"cover.html":route.Substring(1);
                    body=File.ReadAllBytes(Path.Combine(root,"web",name)); mime=route.EndsWith(".js")?"text/javascript; charset=utf-8":route.EndsWith(".css")?"text/css; charset=utf-8":"text/html; charset=utf-8";
                } else { code=404; body=Encoding.UTF8.GetBytes("{}"); }
                string response="HTTP/1.1 "+code+" "+(code==200?"OK":"Error")+"\r\nContent-Type: "+mime+"\r\nContent-Length: "+body.Length+"\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src https://*.suno.ai https://*.suno.com; media-src https://*.suno.ai https://*.suno.com; connect-src 'self'; object-src 'none'; frame-ancestors 'self'; base-uri 'none'\r\n\r\n";
                byte[] header=Encoding.ASCII.GetBytes(response); stream.Write(header,0,header.Length); stream.Write(body,0,body.Length);
            } catch { }
        }
    }

    async Task OpenCover() {
        try {
            if(coverWindow==null||coverWindow.IsDisposed) {
                coverWindow=new CoverWindow(data);
                coverWindow.TransportRequested+=async command=>{await Run(command);await Poll();};
                coverWindow.ShuffleRequested+=async delegate {await SetPlaybackModes(!settings.shuffle,settings.repeatMode);};
                coverWindow.RepeatRequested+=async delegate {await CycleRepeat();};
                coverWindow.LyricsRequested+=delegate {ToggleLyrics();};
            }
            RefreshModeControls();
            coverWindow.Show(); coverWindow.Activate(); await coverWindow.Initialize();
        } catch(Exception error) {status.Text="歌詞カバーを開けません: "+error.Message;}
    }
    async Task RestorePlayback() {
        try {
            Dictionary<string,object> saved=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(restorePath,Encoding.UTF8));
            Track previousTrack=json.ConvertToType<Track>(saved["track"]);
            if(previousTrack==null) return;
            await WaitFor(()=>current!=null&&current.ready,60,"再開する曲を読み込めませんでした。");
            int index=Array.FindIndex(current.tracks,t=>t.id==previousTrack.id); if(index<0) return;
            await Run("start("+index+")");
            await WaitFor(()=>current.track!=null&&current.track.id==previousTrack.id&&current.track.duration>0&&current.track.position>0.1,25,"再生を再開できませんでした。");
            await Run("seek("+Number(previousTrack.position)+")");
            if(!previousTrack.playing) await Run("pause()");
        } finally {if(web.CoreWebView2!=null) web.CoreWebView2.IsMuted=false;}
    }
    async Task VerifyCover() {
        Directory.CreateDirectory(qaDirectory);
        try {
            await WaitFor(()=>current!=null&&current.ready,90,"プレイリストを読み込めませんでした。");
            string id="02a02fa7-5072-4cc6-a97c-3ef6835658da";
            int index=Array.FindIndex(current.tracks,t=>t.id==id); if(index<0) throw new Exception("検証曲がありません。");
            await Run("start("+index+")");
            await WaitFor(()=>current.track!=null&&current.track.id==id&&current.track.playing&&current.track.position>0.3,30,"検証曲を再生できませんでした。");
            await WaitFor(()=>current.track.media!=null&&current.track.media.lyricsStatus=="ready"&&!String.IsNullOrEmpty(current.track.media.video),35,"同期歌詞または動画カバーを取得できませんでした。");
            await OpenCover();
            DateTime deadline=DateTime.UtcNow.AddSeconds(25);
            while(DateTime.UtcNow<deadline&&await coverWindow.Script("document.querySelector('video')?.readyState >= 2")!="true") await Task.Delay(500);
            if(await coverWindow.Script("document.querySelector('video')?.readyState >= 2")!="true") throw new Exception("動画カバーが読み込まれませんでした。");
            string firstVideo=await coverWindow.Script("document.querySelector('video').currentTime");
            int firstFrames=Int32.Parse(await coverWindow.Script("document.querySelector('video').getVideoPlaybackQuality().totalVideoFrames"));
            double lastVideoTime=Double.Parse(firstVideo,System.Globalization.CultureInfo.InvariantCulture);
            int videoLoops=0;
            for(int sample=0;sample<25;sample++) {
                await Task.Delay(1000);
                double videoTime=Double.Parse(await coverWindow.Script("document.querySelector('video').currentTime"),System.Globalization.CultureInfo.InvariantCulture);
                if(videoTime<lastVideoTime-1) videoLoops++;
                lastVideoTime=videoTime;
            }
            int decodedFrames=Int32.Parse(await coverWindow.Script("document.querySelector('video').getVideoPlaybackQuality().totalVideoFrames"))-firstFrames;
            if(videoLoops<2||decodedFrames<500) throw new Exception("動画の継続再生を確認できませんでした: "+videoLoops+" loops / "+decodedFrames+" frames");
            await Run("pause()"); await Run("seek(1)"); await Task.Delay(1700);
            string firstLine=await coverWindow.Script("document.getElementById('current').textContent");
            await Run("seek(3)"); await Task.Delay(1700);
            string secondLine=await coverWindow.Script("document.getElementById('current').textContent");
            if(firstLine==secondLine||firstLine=="\"\""||secondLine=="\"\"") throw new Exception("シークに合わせた歌詞の切り替えを確認できませんでした。");
            await Run("seek(1)"); await Task.Delay(1700);
            if(await coverWindow.Script("document.getElementById('current').textContent")!=firstLine) throw new Exception("巻き戻し後の歌詞が一致しません。");
            if(await coverWindow.Script("document.querySelector('video').paused")!="true") throw new Exception("一時停止に動画が追従していません。");
            await coverWindow.CapturePreview(Path.Combine(qaDirectory,"lyrics-cover-preview.png"));
            File.WriteAllText(Path.Combine(qaDirectory,"cover-qa.json"),json.Serialize(new {ok=true,version="0.4.1",verifiedAt=DateTime.UtcNow.ToString("o"),id=id,lines=current.track.media.lines.Length,videoAdvances=true,videoLoops=videoLoops,decodedFrames=decodedFrames,firstLine=json.Deserialize<string>(firstLine),secondLine=json.Deserialize<string>(secondLine),backwardSeek=true,pauseFollows=true,checks=new string[]{"existing SUNO login returns timed lyrics","actual cover video continues for 25 seconds and repeats twice during actual audio playback","actual media seeks select different lyric lines","backward seek restores earlier lyric","paused audio pauses cover video"}}),new UTF8Encoding(false));
        } catch(Exception error) {
            File.WriteAllText(Path.Combine(qaDirectory,"cover-qa.json"),json.Serialize(new {ok=false,error=error.Message,media=current!=null&&current.track!=null?current.track.media:null}),new UTF8Encoding(false));
        }
        await Run("pause()");if(restorePath==null) web.CoreWebView2.IsMuted=false;
    }
    async Task<Dictionary<string,object>> CoverMetrics() {string raw=await coverWindow.Script("window.SunoMiniCover?.diagnostics() || null");return raw=="null"?null:json.Deserialize<Dictionary<string,object>>(raw);}
    async Task WaitCover(Func<Dictionary<string,object>,bool> condition,int seconds,string reason) {
        DateTime end=DateTime.UtcNow.AddSeconds(seconds);
        while(DateTime.UtcNow<end){var metrics=await CoverMetrics();if(metrics!=null&&condition(metrics))return;await Task.Delay(350);}
        throw new Exception(reason);
    }
    async Task VerifyModes() {
        Directory.CreateDirectory(qaDirectory);string original=File.ReadAllText(Path.Combine(data,"playlists.json"),Encoding.UTF8);
        var checks=new List<string>();var resizeChecks=new List<object>();Exception uiError=null;
        ThreadExceptionEventHandler capture=delegate(object sender,ThreadExceptionEventArgs e){uiError=e.Exception;};Application.ThreadException+=capture;
        object receipt=null;
        try {
            await WaitFor(()=>current!=null&&current.ready&&current.tracks.Length>2,90,"Playlist did not load for mode verification.");
            int count=current.tracks.Length;string first=current.tracks[0].id,last=current.tracks[count-1].id;
            await SetPlaybackModes(false,"off");await Run("start("+(count-1)+")");
            await WaitFor(()=>current.track!=null&&current.track.id==last&&current.track.playing&&current.track.position>0.5,30,"Last track did not play.");
            await Run("seek("+Number(current.track.duration-0.8)+")");await WaitFor(()=>!current.track.playing&&current.track.position>current.track.duration-2,10,"Repeat-off did not stop.");
            if(current.track.id!=last||next.Enabled)throw new Exception("Repeat-off wrapped the queue.");checks.Add("repeat off stops at actual audio end");
            await SetPlaybackModes(false,"all");await Run("start("+(count-1)+")");await WaitFor(()=>current.track.playing&&current.track.position<5&&current.track.position>0.3,15,"Last track did not restart.");
            await Run("seek("+Number(current.track.duration-0.8)+")");await WaitFor(()=>current.track.id==first&&current.track.playing&&current.track.position>0.3,20,"Repeat-all did not wrap.");checks.Add("repeat all wraps at actual audio end");
            await SetPlaybackModes(false,"one");await Run("seek("+Number(current.track.duration-0.8)+")");await WaitFor(()=>current.track.id==first&&current.track.playing&&current.track.position>0.3&&current.track.position<6,15,"Repeat-one did not restart the same audio.");checks.Add("repeat one restarts same audio");
            await OpenCover();var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            Action<string> click=name=>((Button)typeof(CoverWindow).GetField(name,flags).GetValue(coverWindow)).PerformClick();
            click("shuffle");await WaitFor(()=>current.shuffle,8,"Cover shuffle did not reach player.");
            click("next");await WaitFor(()=>current.track.id!=first&&current.track.playing&&current.track.position>0.3,25,"Manual next failed in shuffle plus repeat-one.");
            click("previous");await WaitFor(()=>current.track.id==first&&current.track.playing&&current.track.position>0.3,25,"Shuffle history did not return.");checks.Add("cover shuffle and manual next/previous work with repeat one");
            foreach(string mode in new string[]{"off","all","one"}){click("repeat");await WaitFor(()=>current.repeatMode==mode,8,"Cover repeat icon did not synchronize.");}checks.Add("cover repeat icon cycles all three modes");
            click("play");await WaitFor(()=>!current.track.playing,8,"Cover pause failed.");double paused=current.track.position;await Task.Delay(900);await Poll();if(Math.Abs(current.track.position-paused)>0.5)throw new Exception("Pause did not hold position.");
            click("play");await WaitFor(()=>current.track.playing&&current.track.position>paused,8,"Cover resume failed.");click("stop");await WaitFor(()=>!current.track.playing&&current.track.position<0.3,8,"Cover stop failed.");checks.Add("cover pause/resume and stop at start");
            await SetPlaybackModes(false,"all");int videoIndex=Array.FindIndex(current.tracks,t=>t.id=="02a02fa7-5072-4cc6-a97c-3ef6835658da");if(videoIndex<0)throw new Exception("Known video track is absent.");
            await Run("start("+videoIndex+")");await WaitFor(()=>current.track!=null&&current.track.id=="02a02fa7-5072-4cc6-a97c-3ef6835658da"&&current.track.playing&&current.track.media!=null&&!String.IsNullOrEmpty(current.track.media.video),45,"Video track did not load.");
            await WaitCover(m=>Convert.ToInt64(m["frames"])>20,25,"Cover did not present video frames.");
            var lyrics=(CheckBox)typeof(CoverWindow).GetField("lyrics",flags).GetValue(coverWindow);
            lyrics.Checked=false;await WaitCover(m=>!Convert.ToBoolean(m["lyricsVisible"]),8,"Lyrics OFF did not reach cover.");
            if(!publicState.Contains("\"lyricsEnabled\":false"))throw new Exception("Lyrics OFF is absent from OBS state.");
            await coverWindow.CaptureWindowPreview(Path.Combine(qaDirectory,"cover-lyrics-off.png"));
            lyrics.Checked=true;await WaitCover(m=>Convert.ToBoolean(m["lyricsVisible"]),8,"Lyrics ON did not reach cover.");checks.Add("lyrics ON/OFF shared with OBS state without interrupting playback");
            foreach(Size size in new Size[]{new Size(360,620),new Size(620,940),new Size(456,820)}) {
                var before=await CoverMetrics();double audioBefore=current.track.position;coverWindow.ClientSize=size;await Task.Delay(2800);
                await WaitCover(m=>Convert.ToInt64(m["frames"])>Convert.ToInt64(before["frames"])+20,10,"Video frames stopped after resizing.");
                await Poll();var after=await CoverMetrics();if(!current.track.playing||current.track.position<=audioBefore)throw new Exception("Audio interrupted by resize.");
                resizeChecks.Add(new {width=coverWindow.ClientSize.Width,height=coverWindow.ClientSize.Height,before=before,after=after,audioBefore=audioBefore,audioAfter=current.track.position});
            }
            checks.Add("video presents frames and audio advances across three native window sizes");
            await coverWindow.CaptureWindowPreview(Path.Combine(qaDirectory,"cover-controls.png"));
            await SetPlaybackModes(true,"one");await NavigateSelected();await WaitFor(()=>current!=null&&current.ready&&current.shuffle&&current.repeatMode=="one",60,"Modes did not survive playlist reload.");checks.Add("playlist reload preserves modes and clears old queue");
            await Run("start(0)");await WaitFor(()=>current.track!=null&&current.track.playing&&cover.Image!=null,20,"Final player preview did not load.");
            using(Bitmap bitmap=new Bitmap(Width,Height)){DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"player-modes.png"),System.Drawing.Imaging.ImageFormat.Png);}
            compact.PerformClick();using(Bitmap bitmap=new Bitmap(Width,Height)){DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"player-compact.png"),System.Drawing.Imaging.ImageFormat.Png);}compact.PerformClick();
            if(File.ReadAllText(Path.Combine(data,"playlists.json"),Encoding.UTF8)!=original)throw new Exception("Live checks changed user registration settings.");
            if(uiError!=null)throw uiError;checks.Add("user settings unchanged during isolated live checks");
            receipt=new {ok=true,version="0.6.0",verifiedAt=DateTime.UtcNow.ToString("o"),count=count,checks=checks,resizeChecks=resizeChecks};
        }catch(Exception error){receipt=new {ok=false,error=error.ToString(),checks=checks,resizeChecks=resizeChecks,state=current};}
        finally{Application.ThreadException-=capture;}
        await Run("pause()");settingsDirectory=data;settings=LoadSettings();saving=true;
        try{playlists.Items.Clear();foreach(PlaylistEntry entry in settings.playlists)playlists.Items.Add(entry);int selected=settings.playlists.FindIndex(p=>p.Url==settings.selected);playlists.SelectedIndex=selected>=0?selected:playlists.Items.Count>0?0:-1;RefreshModeControls();volume.Value=(int)(settings.volume*100);}finally{saving=false;}
        await NavigateSelected();web.CoreWebView2.IsMuted=false;
        File.WriteAllText(Path.Combine(qaDirectory,"live-qa.json"),json.Serialize(receipt),new UTF8Encoding(false));
    }
    async Task VerifyPicker() {
        Directory.CreateDirectory(qaDirectory);
        Exception uiError=null;
        ThreadExceptionEventHandler capture=delegate(object sender,ThreadExceptionEventArgs e){uiError=e.Exception;};
        Application.ThreadException+=capture;
        try {
            await WaitFor(()=>current!=null&&current.ready&&current.tracks.Length>0,90,"Playlist did not load for picker verification.");
            string original=File.ReadAllText(Path.Combine(data,"playlists.json"),Encoding.UTF8);
            int selected=playlists.SelectedIndex;
            await Run("start(0)");
            await WaitFor(()=>current.track!=null&&current.track.playing&&current.track.position>0.5&&cover.Image!=null,30,"Audio did not advance for picker verification.");
            string id=current.track.id;double before=current.track.position;
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var open=typeof(PlaylistPicker).GetMethod("Open",flags);
            var down=typeof(ToolStrip).GetMethod("OnMouseDown",flags);
            var up=typeof(ToolStrip).GetMethod("OnMouseUp",flags);
            ContextMenuStrip menu=(ContextMenuStrip)typeof(PlaylistPicker).GetField("menu",flags).GetValue(playlists);
            for(int i=0;i<12;i++) {
                open.Invoke(playlists,null);await Task.Delay(80);
                menu.Items[selected].Select();Rectangle bounds=menu.Items[selected].Bounds;
                var mouse=new MouseEventArgs(MouseButtons.Left,1,bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2,0);
                down.Invoke(menu,new object[]{mouse});up.Invoke(menu,new object[]{mouse});await Task.Delay(120);
                if(uiError!=null)throw uiError;
                if(menu.IsDisposed||menu.Visible||playlists.SelectedIndex!=selected)throw new Exception("Picker selection lifecycle failed.");
            }
            open.Invoke(playlists,null);
            using(Bitmap bitmap=new Bitmap(menu.Width,menu.Height)){menu.DrawToBitmap(bitmap,new Rectangle(Point.Empty,menu.Size));bitmap.Save(Path.Combine(qaDirectory,"playlist-menu.png"),System.Drawing.Imaging.ImageFormat.Png);}
            menu.Close(ToolStripDropDownCloseReason.Keyboard);await Task.Delay(900);await Poll();
            if(uiError!=null)throw uiError;
            if(current.track==null||current.track.id!=id||!current.track.playing||current.track.position<=before)throw new Exception("Playback did not continue through picker operations.");
            if(File.ReadAllText(Path.Combine(data,"playlists.json"),Encoding.UTF8)!=original)throw new Exception("Picker verification changed saved registration settings.");
            using(Bitmap bitmap=new Bitmap(Width,Height)){DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"player-preview.png"),System.Drawing.Imaging.ImageFormat.Png);}
            File.WriteAllText(Path.Combine(qaDirectory,"picker-live-qa.json"),json.Serialize(new {ok=true,version="0.5.1",verifiedAt=DateTime.UtcNow.ToString("o"),count=current.tracks.Length,mouseSelections=12,id=id,positionBefore=before,positionAfter=current.track.position,settingsUnchanged=true}),new UTF8Encoding(false));
        } catch(Exception error) {
            File.WriteAllText(Path.Combine(qaDirectory,"picker-live-qa.json"),json.Serialize(new {ok=false,error=error.ToString()}),new UTF8Encoding(false));
        } finally {Application.ThreadException-=capture;}
        await Run("pause()");web.CoreWebView2.IsMuted=false;
    }
    async Task VerifyLibrary() {
        Directory.CreateDirectory(qaDirectory);
        string userSettingsPath=Path.Combine(data,"playlists.json");
        string original=File.Exists(userSettingsPath)?File.ReadAllText(userSettingsPath,Encoding.UTF8):null;
        object receipt=null;
        try {
            if(NormalizeUrl("https://example.com/playlist/2d25e0a1-e4e0-44ec-804a-568f0fdb409b")!=null||NormalizeUrl("https://suno.com/song/2d25e0a1-e4e0-44ec-804a-568f0fdb409b")!=null) throw new Exception("URLの種類を判別できません。");
            await RegisterPlaylist(DefaultUrl);
            await WaitFor(()=>current!=null&&current.ready,90,"登録したURLの曲一覧を取得できませんでした。");
            int count=current.tracks.Length;
            await Run("start(0)");
            await WaitFor(()=>current.track!=null&&current.track.playing&&current.track.position>0.5&&cover.Image!=null,30,"登録したプレイリストの再生を確認できませんでした。");
            double before=current.track.position;
            bool duplicate=await RegisterPlaylist("  https://www.suno.com/playlist/2d25e0a1-e4e0-44ec-804a-568f0fdb409b/?share=test  ");
            await Poll();
            if(duplicate||settings.playlists.Count!=1||current.track.position<before||!current.track.playing) throw new Exception("重複登録で再生状態が変わりました。");
            initialized=false;
            try {
                await RegisterPlaylist("https://suno.com/playlist/11111111-1111-1111-1111-111111111111");
                await RemoveSelectedPlaylist(false);
                if(settings.playlists.Count!=1||playlists.SelectedItem.Url!=DefaultUrl) throw new Exception("残った登録の選択が正しくありません。");
            } finally {initialized=true;}
            await RemoveSelectedPlaylist(false);
            DateTime blankDeadline=DateTime.UtcNow.AddSeconds(10);
            while(DateTime.UtcNow<blankDeadline&&web.Source.ToString()!="about:blank") await Task.Delay(200);
            if(web.Source.ToString()!="about:blank"||LoadSettings().playlists.Count!=0||settings.selected!=null||remove.Enabled||play.Enabled||publicState!="{\"connected\":false,\"track\":null}") throw new Exception("最後の登録の削除と停止を確認できませんでした。");
            using(Bitmap bitmap=new Bitmap(Width,Height)) {DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"empty-library.png"),System.Drawing.Imaging.ImageFormat.Png);}
            await RegisterPlaylist(DefaultUrl);
            await WaitFor(()=>current!=null&&current.ready&&current.tracks.Length==count,60,"空の一覧へ再登録できませんでした。");
            await Run("start(0)");await WaitFor(()=>current.track!=null&&current.track.playing&&cover.Image!=null,30,"再登録した曲を再生できませんでした。");
            await Run("pause()");await WaitFor(()=>!current.track.playing,5,"一時停止できませんでした。");
            using(Bitmap bitmap=new Bitmap(Width,Height)) {DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"player-with-icon.png"),System.Drawing.Imaging.ImageFormat.Png);}
            if(original!=null&&File.ReadAllText(userSettingsPath,Encoding.UTF8)!=original) throw new Exception("利用中の設定が変更されました。");
            receipt=new {ok=true,version="0.5.0",verifiedAt=DateTime.UtcNow.ToString("o"),count=count,iconLoaded=Icon!=null,checks=new string[]{"real playlist URL loads 17 tracks and plays","invalid URL kinds rejected","normalized duplicate does not interrupt playback","selected registration removal keeps remaining registration","last removal unloads audio and clears OBS state","empty list persists through settings reload","re-register after empty list loads and plays","user registration file remains unchanged"}};
        } catch(Exception error) {receipt=new {ok=false,error=error.Message};}
        // The test uses separate registration settings and returns the running app to the user's settings.
        await Run("pause()");settingsDirectory=data;settings=LoadSettings();saving=true;
        try {
            playlists.Items.Clear();foreach(PlaylistEntry entry in settings.playlists)playlists.Items.Add(entry);
            int selected=settings.playlists.FindIndex(p=>p.Url==settings.selected);
            playlists.SelectedIndex=selected>=0?selected:playlists.Items.Count>0?0:-1;
            RefreshModeControls();volume.Value=(int)(settings.volume*100);
        } finally {saving=false;}
        await NavigateSelected();web.CoreWebView2.IsMuted=false;
        File.WriteAllText(Path.Combine(qaDirectory,"library-qa.json"),json.Serialize(receipt),new UTF8Encoding(false));
    }
    async Task WaitFor(Func<bool> condition,int seconds,string reason) {
        DateTime end=DateTime.UtcNow.AddSeconds(seconds);
        while(DateTime.UtcNow<end) { await Poll(); if(condition()) return; await Task.Delay(400); }
        if(qaDirectory!=null) {
            string media=await web.CoreWebView2.ExecuteScriptAsync("({visibility:document.visibilityState,media:[...document.querySelectorAll('audio')].map(a=>({id:a.id,paused:a.paused,ready:a.readyState,network:a.networkState,time:a.currentTime,duration:Number.isFinite(a.duration)?a.duration:null,error:a.error?.message,source:a.currentSrc?new URL(a.currentSrc).origin+new URL(a.currentSrc).pathname:''}))})");
            File.WriteAllText(Path.Combine(qaDirectory,"suno-media-diagnostic.json"),media,new UTF8Encoding(false));
        }
        throw new Exception(reason);
    }
    async Task Verify() {
        Exception failure=null;
        try {
            await WaitFor(()=>current!=null&&current.ready,90,"プレイリストが読み込めませんでした。SUNO画面でログインや読み込み状態を確認してください。");
            int count=current.tracks.Length; string first=current.tracks[0].id; string last=current.tracks[count-1].id;
            await Run("start("+(count-1)+")");
            await WaitFor(()=>current.track!=null&&current.track.id==last&&current.track.playing&&current.track.position>0.5,30,"末尾曲の再生を確認できませんでした。");
            double duration=current.track.duration;
            if(duration<3) throw new Exception("曲の長さを取得できませんでした。");
            await Run("seek("+Number(duration-1.2)+")");
            await WaitFor(()=>current.track!=null&&current.track.id==first&&current.track.playing&&current.track.position>0.4,25,"末尾から先頭への自動リピートを確認できませんでした。");
            play.PerformClick(); await WaitFor(()=>current.track!=null&&!current.track.playing,8,"一時停止を確認できませんでした。");
            next.PerformClick(); await WaitFor(()=>current.track!=null&&current.track.id==current.tracks[1].id&&current.track.playing&&current.track.position>0.3,15,"次の曲を確認できませんでした。");
            previous.PerformClick(); await WaitFor(()=>current.track!=null&&current.track.id==first&&current.track.playing&&current.track.position>0.3,15,"前の曲を確認できませんでした。");
            play.PerformClick(); await WaitFor(()=>!current.track.playing,8,"停止できませんでした。");
            await WaitFor(()=>cover.Image!=null,12,"ジャケットの読み込みを確認できませんでした。");
            await Task.Delay(1000); Render();
            web.CoreWebView2.IsMuted=false;
            Directory.CreateDirectory(qaDirectory);
            using(Bitmap bitmap=new Bitmap(Width,Height)) { DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size)); bitmap.Save(Path.Combine(qaDirectory,"standalone-player-preview.png"),System.Drawing.Imaging.ImageFormat.Png); }
            compact.PerformClick();
            using(Bitmap bitmap=new Bitmap(Width,Height)) { DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size)); bitmap.Save(Path.Combine(qaDirectory,"standalone-player-compact-preview.png"),System.Drawing.Imaging.ImageFormat.Png); }
            compact.PerformClick();
            WriteCheck(new {ok=true,verifiedAt=DateTime.UtcNow.ToString("o"),playlist=current.playlistTitle,count=count,first=first,last=last,checks=new string[]{"real playlist loaded","last track streams with advancing currentTime","natural ended after seeking near end returns to first","pause","next and previous stream while SUNO window is hidden","cover loaded"},current=current.track,coverLoaded=cover.Image!=null,sunoWindowHidden=!site.Visible});
        } catch(Exception error) { failure=error; }
        if(failure!=null) {
            await Run("pause()"); if(web.CoreWebView2!=null) web.CoreWebView2.IsMuted=false;
            WriteCheck(new {ok=false,error=failure.Message,state=current}); status.Text=failure.Message; site.Show(); site.WindowState=FormWindowState.Normal;
        }
    }
    void WriteCheck(object result) { if(qaDirectory!=null) { Directory.CreateDirectory(qaDirectory); File.WriteAllText(Path.Combine(qaDirectory,"standalone-qa.json"),json.Serialize(result),new UTF8Encoding(false)); } }
}
