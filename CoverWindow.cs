using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

public sealed class CoverWindow : Form {
    const string Url="http://127.0.0.1:9865/cover";
    readonly WebView2 visual=new WebView2();
    readonly string data;
    Task initialization;
    readonly ModernButton previous=new ModernButton(),play=new ModernButton(),stop=new ModernButton(),next=new ModernButton(),shuffle=new ModernButton(),repeat=new ModernButton();
    readonly ModernToggle lyrics=new ModernToggle();
    readonly ToolTip tips=new ToolTip();
    readonly System.Windows.Forms.Timer resizeTimer=new System.Windows.Forms.Timer{Interval=350};
    bool updating;
    public event Action<string> TransportRequested;
    public event Action ShuffleRequested,RepeatRequested,LyricsRequested;
    public CoverWindow(string dataDirectory) {
        data=dataDirectory; Text="歌詞カバー — SUNO Mini"; ClientSize=new Size(456,820); MinimumSize=new Size(360,590);
        Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition=FormStartPosition.CenterScreen; BackColor=Skin.Background; ForeColor=Skin.Ink;
        Font=new Font("Yu Gothic UI",9);
        Panel toolbar=new Panel {Dock=DockStyle.Top,Height=44,BackColor=Skin.Background};
        ModernButton copy=new ModernButton {Text="OBS URLをコピー",AccessibleName="歌詞カバーのOBS URLをコピー",Bounds=new Rectangle(12,7,164,30),BackColor=Skin.Surface,ForeColor=Skin.Ink};
        copy.Click+=delegate {Clipboard.SetText(Url);copy.Text="コピー済み  480 × 720";};
        ModernToggle top=new ModernToggle {Text="最前面",Bounds=new Rectangle(194,9,105,26),BackColor=Skin.Background,ForeColor=Skin.Muted};
        top.CheckedChanged+=delegate {TopMost=top.Checked;};
        toolbar.Controls.Add(copy);toolbar.Controls.Add(top);
        visual.Dock=DockStyle.Fill;visual.DefaultBackgroundColor=Skin.Background;
        Panel transport=new Panel{Dock=DockStyle.Bottom,Height=96,BackColor=Skin.Background};
        ModernButton[] buttons={shuffle,previous,play,stop,next,repeat};
        string[] glyphs={"shuffle","previous","play","stop","next","repeat"};
        string[] names={"ランダム再生","前の曲","再生 / 一時停止","停止して曲の先頭へ","次の曲","リピート"};
        for(int i=0;i<buttons.Length;i++){buttons[i].Glyph=glyphs[i];buttons[i].AccessibleName=names[i];buttons[i].BackColor=Skin.Surface;buttons[i].ForeColor=Skin.Ink;tips.SetToolTip(buttons[i],names[i]);transport.Controls.Add(buttons[i]);}
        play.Primary=true;
        previous.Click+=delegate {Request("move(-1)");};play.Click+=delegate {Request("toggle()");};stop.Click+=delegate {Request("stop()");};next.Click+=delegate {Request("move(1)");};
        shuffle.Click+=delegate {if(ShuffleRequested!=null)ShuffleRequested();};repeat.Click+=delegate {if(RepeatRequested!=null)RepeatRequested();};
        lyrics.Text="歌詞を表示";lyrics.AccessibleName="歌詞の表示をオン・オフ";lyrics.BackColor=Skin.Background;lyrics.ForeColor=Skin.Ink;transport.Controls.Add(lyrics);
        lyrics.CheckedChanged+=delegate {if(!updating&&LyricsRequested!=null)LyricsRequested();};
        Action layout=delegate {int left=(transport.Width-306)/2;for(int i=0;i<buttons.Length;i++)buttons[i].SetBounds(left+i*52,8,46,42);lyrics.SetBounds((transport.Width-140)/2,60,140,26);};
        transport.Resize+=delegate {layout();};layout();
        Controls.Add(visual);Controls.Add(toolbar);Controls.Add(transport);
        resizeTimer.Tick+=async delegate {resizeTimer.Stop();if(visual.CoreWebView2!=null&&!IsDisposed)try{await Script("window.SunoMiniCover?.layoutChanged()");}catch(Exception error){System.Diagnostics.Trace.WriteLine("Cover layout check: "+error.Message);}};
        Resize+=delegate {resizeTimer.Stop();if(WindowState!=FormWindowState.Minimized)resizeTimer.Start();};
        FormClosed+=delegate {resizeTimer.Dispose();tips.Dispose();visual.Dispose();};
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
    public Task Initialize() {return initialization??(initialization=InitializeCore());}
    async Task InitializeCore() {
        var options=new CoreWebView2EnvironmentOptions();options.AdditionalBrowserArguments="--autoplay-policy=no-user-gesture-required";
        var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(data,"cover-webview"),options);
        await visual.EnsureCoreWebView2Async(env);
        visual.CoreWebView2.IsMuted=true;
        visual.CoreWebView2.Settings.IsWebMessageEnabled=false;
        visual.CoreWebView2.Settings.AreDevToolsEnabled=false;
        visual.CoreWebView2.Settings.AreDefaultContextMenusEnabled=false;
        visual.CoreWebView2.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e) {if(e.Uri!=Url) e.Cancel=true;};
        visual.CoreWebView2.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e) {e.Handled=true;};
        visual.CoreWebView2.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e) {
            Uri origin;
            bool ownPage=Uri.TryCreate(e.Uri,UriKind.Absolute,out origin)&&origin.Scheme=="http"&&origin.Host=="127.0.0.1"&&origin.Port==9865;
            e.State=ownPage&&e.PermissionKind==CoreWebView2PermissionKind.Autoplay?CoreWebView2PermissionState.Allow:CoreWebView2PermissionState.Deny;
        };
        await visual.CoreWebView2.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Autoplay,"http://127.0.0.1:9865",CoreWebView2PermissionState.Allow);
        visual.CoreWebView2.Navigate(Url);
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
