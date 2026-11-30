using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

public sealed class CoverWindow : Form {
    const string LocalUrl=PlayerForm.CoverObsUrl+"#player";
    const int ToolbarHeight=34,PlaybackHeight=38,ActionsHeight=34;
    const int ExpandedControlsHeight=PlaybackHeight+VolumeControls.LayoutHeight+ActionsHeight;
    static readonly Size ExpandedMinimum=new Size(360,500),FoldedMinimum=new Size(300,360);
    readonly WebView2 visual=new WebView2();
    readonly string data;
    Task initialization;
    readonly ModernButton previous=new ModernButton(),play=new ModernButton(),stop=new ModernButton(),next=new ModernButton(),shuffle=new ModernButton(),repeat=new ModernButton();
    readonly ModernToggle lyrics=new ModernToggle();
    readonly ToolTip tips=new ToolTip();
    readonly System.Windows.Forms.Timer resizeTimer=new System.Windows.Forms.Timer{Interval=350};
    bool updating,embedded,disposingContent,arranging,controlsCollapsed;
    readonly Panel content=new Panel{Dock=DockStyle.Fill};
    readonly Panel toolbar=new Panel{Dock=DockStyle.Top,Height=ToolbarHeight,BackColor=Skin.Background,TabIndex=0};
    readonly Panel transport=new Panel{Dock=DockStyle.Bottom,Height=ExpandedControlsHeight,BackColor=Skin.Background,TabIndex=2};
    readonly ModernButton copy=new ModernButton(),suno=new ModernButton();
    readonly ModernButton docking=new ModernButton();
    readonly ModernButton fold=new ModernButton();
    readonly ModernButton theme=new ModernButton();
    readonly ModernToggle top=new ModernToggle();
    Rectangle detachedBounds;
    public VolumeControls VolumePanel {get;private set;}
    public bool ControlsCollapsed {
        get {return controlsCollapsed;}
        set {
            if(controlsCollapsed==value)return;
            controlsCollapsed=value;
            if(!embedded) {
                Size previous=Size;
                MinimumSize=controlsCollapsed?FoldedMinimum:ExpandedMinimum;
                Rectangle work=Screen.FromControl(this).WorkingArea;
                if(WindowState==FormWindowState.Normal) {
                    int change=ExpandedControlsHeight-ActionsHeight;
                    Size=new Size(Math.Max(MinimumSize.Width,previous.Width),Math.Max(MinimumSize.Height,Math.Min(work.Height,previous.Height+(controlsCollapsed?-change:change))));
                    Location=new Point(Math.Max(work.Left,Math.Min(Left,work.Right-Width)),Math.Max(work.Top,Math.Min(Top,work.Bottom-Height)));
                }
            }
            ArrangeControls();
            if(ControlsCollapsedChanged!=null)ControlsCollapsedChanged();
        }
    }
    public event Action ControlsCollapsedChanged;
    public event Action ThemeRequested;
    public event Action DockRequested,SunoRequested;
    public event Action<string> TransportRequested;
    public event Action ShuffleRequested,RepeatRequested,LyricsRequested;
    public CoverWindow(string dataDirectory) {
        const int initialArtworkWidth=448;
        data=dataDirectory; Text="歌詞カバー — SUNO Mini";
        ClientSize=new Size(initialArtworkWidth,initialArtworkWidth+ToolbarHeight+ExpandedControlsHeight);MinimumSize=ExpandedMinimum;
        Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition=FormStartPosition.CenterScreen; BackColor=Skin.Background; ForeColor=Skin.Ink;
        Font=new Font("Yu Gothic UI",9);
        copy.Text="正方形OBS URL";copy.AccessibleName="正方形Cover＋歌詞のOBS URLをコピー・640×640";copy.BackColor=Skin.Surface;copy.ForeColor=Skin.Ink;
        copy.Click+=delegate {Clipboard.SetText(PlayerForm.CoverObsUrl);copy.Text="コピー済み";};
        tips.SetToolTip(copy,"正方形Cover＋歌詞用。OBSブラウザーソースは幅640・高さ640に設定してください。");
        top.Text="最前面";top.BackColor=Skin.Background;top.ForeColor=Skin.Muted;top.TabIndex=0;
        top.CheckedChanged+=delegate {if(!embedded)TopMost=top.Checked;};
        toolbar.Controls.Add(copy);toolbar.Controls.Add(top);
        theme.BackColor=Skin.Surface;theme.ForeColor=Skin.Ink;theme.TabIndex=1;toolbar.Controls.Add(theme);
        copy.TabIndex=2;
        theme.Click+=delegate{if(ThemeRequested!=null)ThemeRequested();};
        docking.Text="本体と合体";docking.BackColor=Skin.Surface;docking.ForeColor=Skin.Ink;
        docking.AccessibleName="本体と合体 / 分離";docking.TabIndex=3;toolbar.Controls.Add(docking);
        docking.Click+=delegate{if(DockRequested!=null)DockRequested();};
        suno.Text="公式の歌詞を開く";suno.AccessibleName=suno.Text;suno.BackColor=Skin.Surface;suno.ForeColor=Skin.Ink;
        suno.Click+=delegate{if(SunoRequested!=null)SunoRequested();};
        tips.SetToolTip(suno,"再生中の曲をSUNO公式ページで開きます。許可は本体の「歌詞設定」で変更できます。");
        transport.Controls.Add(suno);
        toolbar.Resize+=delegate{ArrangeControls();};
        visual.Dock=DockStyle.Fill;visual.DefaultBackgroundColor=Skin.Background;visual.TabIndex=1;
        ModernButton[] buttons={shuffle,previous,play,stop,next,repeat};
        string[] glyphs={"shuffle","previous","play","stop","next","repeat"};
        string[] names={"ランダム再生","前の曲","再生 / 一時停止","停止して曲の先頭へ","次の曲","リピート"};
        for(int i=0;i<buttons.Length;i++){buttons[i].Glyph=glyphs[i];buttons[i].AccessibleName=names[i];buttons[i].BackColor=Skin.Surface;buttons[i].ForeColor=Skin.Ink;buttons[i].TabIndex=i;tips.SetToolTip(buttons[i],names[i]);transport.Controls.Add(buttons[i]);}
        play.Primary=true;
        previous.Click+=delegate {Request("move(-1)");};play.Click+=delegate {Request("toggle()");};stop.Click+=delegate {Request("stop()");};next.Click+=delegate {Request("move(1)");};
        shuffle.Click+=delegate {if(ShuffleRequested!=null)ShuffleRequested();};repeat.Click+=delegate {if(RepeatRequested!=null)RepeatRequested();};
        lyrics.Text="歌詞を表示";lyrics.AccessibleName="歌詞の表示をオン・オフ";lyrics.BackColor=Skin.Background;lyrics.ForeColor=Skin.Ink;transport.Controls.Add(lyrics);
        lyrics.CheckedChanged+=delegate {if(!updating&&LyricsRequested!=null)LyricsRequested();};
        VolumePanel=new VolumeControls{TabIndex=6};transport.Controls.Add(VolumePanel);
        fold.BackColor=Skin.Surface;fold.ForeColor=Skin.Ink;fold.Font=new Font("Yu Gothic UI",8F);
        fold.Click+=delegate {ControlsCollapsed=!ControlsCollapsed;};fold.TabIndex=9;transport.Controls.Add(fold);
        transport.Resize+=delegate {ArrangeControls();};
        content.Controls.Add(visual);content.Controls.Add(toolbar);content.Controls.Add(transport);Controls.Add(content);
        ArrangeControls();ApplyTheme();
        resizeTimer.Tick+=async delegate {resizeTimer.Stop();if(visual.CoreWebView2!=null&&!IsDisposed)try{await Script("window.SunoMiniCover?.layoutChanged()");}catch(Exception error){System.Diagnostics.Trace.WriteLine("Cover layout check: "+error.Message);}};
        content.Resize+=delegate {if(disposingContent)return;resizeTimer.Stop();if(embedded||WindowState!=FormWindowState.Minimized)resizeTimer.Start();};
        FormClosing+=delegate(object sender,FormClosingEventArgs e){if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();}};
    }
    void ArrangeControls() {
        if(VolumePanel==null||arranging||disposingContent)return;
        arranging=true;
        toolbar.SuspendLayout();transport.SuspendLayout();
        try {
            bool collapsed=!embedded&&controlsCollapsed,showPlayback=!embedded&&!collapsed;
            Panel actions=embedded?toolbar:transport;
            if(lyrics.Parent!=actions)lyrics.Parent=actions;
            if(suno.Parent!=actions)suno.Parent=actions;
            lyrics.TabIndex=embedded?0:7;suno.TabIndex=embedded?1:8;
            top.Visible=docking.Visible=theme.Visible=!embedded;
            copy.Visible=showPlayback;
            suno.Visible=!collapsed;
            transport.Visible=!embedded;
            transport.Height=embedded?0:collapsed?ActionsHeight:ExpandedControlsHeight;
            ModernButton[] buttons={shuffle,previous,play,stop,next,repeat};
            int left=(transport.Width-280)/2;
            for(int i=0;i<buttons.Length;i++){buttons[i].Visible=showPlayback;buttons[i].SetBounds(left+i*47,3,45,32);}
            VolumePanel.Visible=showPlayback;
            fold.Visible=!embedded;fold.Text=collapsed?"操作を表示":"操作を収納";
            fold.AccessibleName=collapsed?"再生操作と音量を表示":"再生操作と音量を収納";
            tips.SetToolTip(fold,fold.AccessibleName);
            top.SetBounds(8,3,84,28);theme.SetBounds(96,3,29,28);
            copy.SetBounds(130,3,113,28);docking.SetBounds(toolbar.Width-94,3,86,28);
            int actionsTop=embedded?0:transport.Height-ActionsHeight;
            lyrics.SetBounds(8,actionsTop+3,94,28);
            suno.SetBounds(embedded?toolbar.Width-138:106,actionsTop+3,130,28);
            fold.SetBounds(transport.Width-102,actionsTop+3,94,28);
            VolumePanel.SetBounds(10,PlaybackHeight,transport.Width-20,VolumeControls.LayoutHeight);
        } finally {transport.ResumeLayout();toolbar.ResumeLayout();arranging=false;}
    }
    public void ApplyTheme() {
        Skin.ApplyTheme(this);Skin.ApplyTheme(content);visual.DefaultBackgroundColor=Skin.Background;
        theme.Glyph=Skin.IsLight?"moon":"sun";
        theme.AccessibleName=Skin.IsLight?"ナイトモードに切り替え":"白ベースに切り替え";
        tips.SetToolTip(theme,theme.AccessibleName);
    }
    protected override void Dispose(bool disposing) {
        if(disposing&&!disposingContent){disposingContent=true;resizeTimer.Stop();resizeTimer.Dispose();tips.Dispose();if(!content.IsDisposed)content.Dispose();}
        base.Dispose(disposing);
    }
    public void AttachTo(Control host) {
        if(embedded)return;
        detachedBounds=WindowState==FormWindowState.Normal?Bounds:RestoreBounds;
        Hide();embedded=true;TopMost=false;top.Enabled=false;
        docking.Text="本体から分離";host.Controls.Add(content);content.Dock=DockStyle.Fill;ArrangeControls();content.Show();
    }
    public void Detach() {
        if(!embedded)return;
        embedded=false;MinimumSize=controlsCollapsed?FoldedMinimum:ExpandedMinimum;
        Controls.Add(content);content.Dock=DockStyle.Fill;content.Show();top.Enabled=true;TopMost=top.Checked;
        docking.Text="本体と合体";ArrangeControls();
        if(detachedBounds.Width>=MinimumSize.Width&&detachedBounds.Height>=MinimumSize.Height)Bounds=detachedBounds;
        WindowState=FormWindowState.Normal;Show();Activate();
    }
    void Request(string command){if(TransportRequested!=null)TransportRequested(command);}
    public void UpdateControls(bool ready,bool playing,bool canPrevious,bool canNext,string mode,bool random,bool showLyrics) {
        play.Enabled=stop.Enabled=ready;previous.Enabled=ready&&canPrevious;next.Enabled=ready&&canNext;
        play.Glyph=playing?"pause":"play";play.AccessibleName=playing?"一時停止":"再生";play.Invalidate();
        shuffle.Active=random;shuffle.ForeColor=random?Skin.Accent:Skin.Muted;shuffle.AccessibleName="ランダム: "+(random?"オン":"オフ");tips.SetToolTip(shuffle,shuffle.AccessibleName);shuffle.Invalidate();
        repeat.Active=mode!="off";repeat.ForeColor=repeat.Active?Skin.Accent:Skin.Muted;repeat.Glyph=mode=="one"?"repeat-one":"repeat";
        repeat.AccessibleName=mode=="one"?"1曲リピート":mode=="all"?"全曲リピート":"リピートオフ";tips.SetToolTip(repeat,repeat.AccessibleName+"（クリック: オフ → 全曲 → 1曲）");repeat.Invalidate();
        updating=true;try{lyrics.Checked=showLyrics;lyrics.Text=showLyrics?"歌詞 ON":"歌詞 OFF";}finally{updating=false;}
    }
    public void UpdateLyricsAvailability(bool? allowed,bool hasCurrentSong) {
        lyrics.Enabled=allowed!=false;
        suno.Enabled=allowed==true&&hasCurrentSong;
        string lyricsHint=allowed==false?"本体の「歌詞設定」で歌詞の利用を許可できます":"歌詞の表示をオン・オフ";
        if(lyrics.AccessibleName!=lyricsHint) {
            lyrics.AccessibleName=lyricsHint;
            tips.SetToolTip(lyrics,lyricsHint);
        }
    }
    public Task Initialize() {if(initialization==null||initialization.IsFaulted||initialization.IsCanceled)initialization=InitializeCore();return initialization;}
    async Task InitializeCore() {
        var options=new CoreWebView2EnvironmentOptions();options.AdditionalBrowserArguments="--autoplay-policy=no-user-gesture-required";
        var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(data,"cover-webview"),options);
        await visual.EnsureCoreWebView2Async(env);
        visual.CoreWebView2.IsMuted=true;
        visual.CoreWebView2.Settings.IsWebMessageEnabled=false;
        visual.CoreWebView2.Settings.AreDevToolsEnabled=false;
        visual.CoreWebView2.Settings.AreDefaultContextMenusEnabled=false;
        visual.CoreWebView2.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e) {if(e.Uri!=LocalUrl) e.Cancel=true;};
        visual.CoreWebView2.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e) {e.Handled=true;};
        visual.CoreWebView2.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e) {
            Uri origin;
            bool ownPage=Uri.TryCreate(e.Uri,UriKind.Absolute,out origin)&&origin.Scheme=="http"&&origin.Host=="127.0.0.1"&&origin.Port==9865;
            e.State=ownPage&&e.PermissionKind==CoreWebView2PermissionKind.Autoplay?CoreWebView2PermissionState.Allow:CoreWebView2PermissionState.Deny;
        };
        await visual.CoreWebView2.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Autoplay,"http://127.0.0.1:9865",CoreWebView2PermissionState.Allow);
        visual.CoreWebView2.Navigate(LocalUrl);
    }
    public Task<string> Script(string script) {return visual.CoreWebView2.ExecuteScriptAsync(script);}
    public async Task CapturePreview(string path) {using(var file=File.Create(path)) await visual.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,file);}
    public async Task CaptureWindowPreview(string path) {
        using(var stream=new MemoryStream()) {
            await visual.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);stream.Position=0;
            using(var bitmap=new Bitmap(Width,Height))using(var content=Image.FromStream(stream)) {
                DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));
                using(Graphics graphics=Graphics.FromImage(bitmap)){Point position=visual.PointToScreen(Point.Empty);graphics.DrawImage(content,new Rectangle(position.X-Left,position.Y-Top,visual.Width,visual.Height));}
                bitmap.Save(path,System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
}
