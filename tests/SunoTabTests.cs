using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// Native layout and lifecycle checks only: no WebView environment, network or login.
sealed class TabTestPlayer:PlayerForm {
    public TabTestPlayer():base(new string[0]){}
    protected override void OnShown(EventArgs e){}
}
static class SunoTabTests {
    static int checks;
    static readonly BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic;
    static FieldInfo Field(object target,string name) {
        for(Type type=target.GetType();type!=null;type=type.BaseType){var field=type.GetField(name,F);if(field!=null)return field;}
        throw new Exception("Missing field: "+name);
    }
    static T Get<T>(object target,string name){return (T)Field(target,name).GetValue(target);}
    static object Call(PlayerForm form,string name,params object[] args){return typeof(PlayerForm).GetMethod(name,F).Invoke(form,args);}
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    static void Flush(){Application.DoEvents();}
    static void Tab(PlayerForm form,bool suno){Call(form,"SelectMainTab",suno);Flush();}
    static void Dock(PlayerForm form){((Task)Call(form,"ToggleCoverDock")).GetAwaiter().GetResult();Flush();}
    static void Capture(PlayerForm form,string path){using(var bitmap=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,form.Size));bitmap.Save(path);}}
    static void LoginNoticeFits(PlayerForm form,string layout) {
        var notice=Get<Label>(form,"sunoLoginNotice");var action=Get<Button>(form,"sunoLoginAction");
        var measured=TextRenderer.MeasureText(notice.Text,notice.Font,Size.Empty,TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
        Check(notice.Visible&&action.Visible&&measured.Width<=notice.Width&&measured.Height<=notice.Height&&
            Get<Control>(form,"status").Bottom<notice.Top&&notice.Right<action.Left&&action.Bottom<Get<Control>(form,"cover").Top&&
            form.ClientRectangle.Contains(notice.Bounds)&&form.ClientRectangle.Contains(action.Bounds),layout+" notice text and action fit between status and cover");
    }
    static void HeaderFits(PlayerForm form) {
        Control[] common={Get<Control>(form,"onTop"),Get<Control>(form,"theme"),Get<Control>(form,"minimize"),Get<Control>(form,"close"),Get<Control>(form,"playerTab"),Get<Control>(form,"sunoTab")};
        for(int i=0;i<common.Length;i++) {
            Check(common[i].Visible&&common[i].Left>=0&&common[i].Right<=form.ClientSize.Width,"common header/tab control fits");
            for(int j=0;j<i;j++)Check(!common[i].Bounds.IntersectsWith(common[j].Bounds),"common controls do not overlap");
        }
    }
    [STAThread]static int Main() {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        try {
            using(var form=new TabTestPlayer()) {
                form.Show();Flush();
                var settings=Get<SavedSettings>(form,"settings");
                settings.lightTheme=false;Call(form,"ApplyTheme");
                settings.shuffle=true;settings.repeatMode="one";settings.volume=.025;settings.lyricsEnabled=true;
                string registrationBefore=new JavaScriptSerializer().Serialize(settings.playlists),selectedBefore=settings.selected;
                var state=new Snapshot{ready=true,tracks=new[]{new Track{id="11111111-2222-3333-4444-555555555555",title="Tab playback QA",artist="Synthetic artist",playing=true,position=17,duration=120,enabled=true}},index=0};
                state.track=state.tracks[0];Field(form,"current").SetValue(form,state);Call(form,"Render");
                Control web=Get<Control>(form,"web"),site=Get<Control>(form,"site");
                IntPtr handle=web.Handle;Control parent=web.Parent;int documents=Get<int>(form,"documentVersion"),navigations=Get<int>(form,"navigationVersion");
                Check(site is Panel&&site.Parent==form&&web.Parent==site,"playback browser is embedded once in a main-form panel");
                Check(web.FindForm()==form&&!(site is Form),"SUNO page cannot create a second top-level window");
                Check(!site.Visible&&!Get<bool>(form,"sunoTabSelected"),"startup keeps player selected");
                Check(web.GetType().GetProperty("CoreWebView2").GetValue(web,null)==null,"native tests have no initialized browser environment");
                Rectangle originalTracks=Get<Control>(form,"tracks").Bounds;Size originalSize=form.ClientSize;
                Capture(form,"suno-tabs-player.png");
                var notice=Get<Label>(form,"sunoLoginNotice");var loginAction=Get<Button>(form,"sunoLoginAction");
                var picker=Get<Control>(form,"playlists");
                state.playlistUrl=((PlaylistEntry)picker.GetType().GetProperty("SelectedItem").GetValue(picker,null)).Url;
                var loginState=new Snapshot{playlistUrl=state.playlistUrl,sunoLoginState="signed-out"};
                bool? previousConsent=settings.officialLyricsConsent;settings.officialLyricsConsent=false;
                Check(!notice.Visible&&!loginAction.Visible,"unknown login state leaves both controls hidden");
                Check((bool)Call(form,"ApplyPlaybackSnapshot",loginState)&&notice.Text.Contains("未ログイン")&&!site.Visible,"guest warning appears before playback and without lyrics consent");
                loginState.ready=true;loginState.tracks=state.tracks;
                Call(form,"ApplyPlaybackSnapshot",loginState);
                Check(Get<Label>(form,"status").Text.Contains("曲一覧を取得済み")&&notice.Visible&&notice.Text.Contains("未ログイン"),"ready playlist reports track list availability alongside the guest warning");
                LoginNoticeFits(form,"expanded guest");
                Check(loginAction.TabStop&&loginAction.AccessibleName=="SUNO画面でログイン"&&loginAction.AccessibleDescription==notice.Text,"warning provides a keyboard-accessible SUNO login action");
                Check(!Get<string>(form,"publicState").Contains("sunoLoginState"),"guest status is absent from OBS output");
                loginAction.PerformClick();Flush();
                Check(site.Visible&&!notice.Visible&&!loginAction.Visible&&web.Parent==parent&&web.Handle==handle,"login action shows the same official SUNO tab");
                Tab(form,false);Check(notice.Visible&&loginAction.Visible,"returning to player preserves the fresh guest warning");
                loginState.sunoLoginState="playback-limited";
                Call(form,"ApplyPlaybackSnapshot",loginState);
                Check(notice.Text.Contains("再生を続ける")&&!site.Visible,"playback gate changes warning without selecting a different tab");
                LoginNoticeFits(form,"expanded playback gate");
                Capture(form,"suno-tabs-login-notice.png");
                loginState.playlistUrl="https://suno.com/sign-in";
                Check(!(bool)Call(form,"ApplyPlaybackSnapshot",loginState)&&Get<Snapshot>(form,"current")==null&&notice.Visible,"official page can report login status without becoming the selected playable queue");
                Call(form,"ApplyPlaybackSnapshot",(object)null);
                Check(!notice.Visible&&!loginAction.Visible,"missing playback poll clears the old warning");
                loginState.playlistUrl=state.playlistUrl;Call(form,"ApplyPlaybackSnapshot",loginState);
                Call(form,"ApplyPlaybackSnapshot",state);
                Check(!notice.Visible&&!loginAction.Visible,"recovered snapshot clears the old warning");
                settings.officialLyricsConsent=previousConsent;
                for(int cycle=0;cycle<4;cycle++) {
                    Tab(form,true);Check(site.Visible&&!Get<Control>(form,"tracks").Visible&&!Get<Control>(form,"play").Visible,"SUNO page hides player controls");
                    Check(Get<Control>(form,"sunoTab").Bottom<site.Top&&site.Bottom<=form.ClientSize.Height,"SUNO page fills content below tabs");
                    Check(ReferenceEquals(web,Get<Control>(form,"web"))&&web.Parent==parent&&web.Handle==handle,"tab switch preserves exact browser reference parent and HWND");
                    Call(form,"Render");((Task)Call(form,"Run","toggle()")).GetAwaiter().GetResult();Flush();
                    Check(Get<bool>(form,"sunoTabSelected")&&site.Visible,"player refresh/bootstrap attempt preserves manually selected SUNO tab");
                    Tab(form,false);Check(Get<Control>(form,"tracks").Visible&&Get<Control>(form,"play").Visible&&!site.Visible,"player controls return after SUNO tab");
                    Check(Get<Control>(form,"tracks").Bounds==originalTracks&&form.ClientSize==originalSize,"tab round trip restores exact player layout and size");
                    Check(web.Parent==parent&&web.Handle==handle,"return keeps playback browser attached and alive");
                }
                Check(typeof(CoverWindow).GetEvent("RetryLyricsRequested")==null&&typeof(PlayerForm).GetMethod("RetryLyrics",F)==null,"app exposes no manual lyrics fetch");
                Call(form,"ShowSunoPage");Check(Get<bool>(form,"sunoTabSelected")&&site.Visible,"SUNO action selects the existing embedded SUNO page");
                HeaderFits(form);form.ClientSize=form.MinimumSize;Flush();HeaderFits(form);Capture(form,"suno-tabs-minimum.png");
                Check(site.Width==form.ClientSize.Width-48&&site.Height>=600,"minimum expanded SUNO page remains usable");
                Tab(form,false);Get<Button>(form,"compact").PerformClick();Flush();Check(Get<bool>(form,"compactMode"),"compact mode remains selectable");
                Size compactSize=form.ClientSize;Rectangle compactVolume=Get<Control>(form,"volumeControls").Bounds;
                Tab(form,true);HeaderFits(form);Check(site.Height>=450,"compact SUNO page remains usable");Tab(form,false);
                Check(Get<bool>(form,"compactMode")&&form.ClientSize==compactSize&&!Get<Control>(form,"tracks").Visible&&Get<Control>(form,"volumeControls").Bounds==compactVolume,"compact layout returns exactly without expanding queue");
                Call(form,"ApplyPlaybackSnapshot",loginState);LoginNoticeFits(form,"compact playback gate");
                Call(form,"EnsureCoverWindow");var cover=Get<CoverWindow>(form,"coverWindow");Field(cover,"initialization").SetValue(cover,Task.FromResult(0));cover.Show();Flush();Dock(form);
                Size dockedSize=form.ClientSize;Control coverHost=Get<Control>(form,"coverHost");Control coverContent=Get<Control>(cover,"content");Control coverParent=coverContent.Parent;
                LoginNoticeFits(form,"docked playback gate");
                Call(form,"ApplyPlaybackSnapshot",state);
                Check(Get<bool>(form,"coverDocked")&&coverHost.Visible,"docked cover visible on player tab");Capture(form,"suno-tabs-docked-player.png");
                Tab(form,true);Check(!coverHost.Visible&&site.Width>Get<Control>(form,"tracks").Width,"SUNO page spans the hidden docked-cover area");HeaderFits(form);Capture(form,"suno-tabs-docked-browser.png");
                Get<Button>(form,"theme").PerformClick();Flush();Check(settings.lightTheme&&form.BackColor.GetBrightness()>.9f,"common theme control works in SUNO tab");
                Tab(form,false);Check(Get<bool>(form,"coverDocked")&&coverHost.Visible&&form.ClientSize==dockedSize&&coverContent.Parent==coverParent,"return restores docked cover without reparenting its contents");
                Check(ReferenceEquals(web,Get<Control>(form,"web"))&&web.Parent==parent&&web.Handle==handle,"cover docking/theme/tab changes keep same playback browser HWND");
                Dock(form);Check(Get<bool>(form,"compactMode")&&form.ClientSize==compactSize,"detach restores compact state saved before docking");
                Check(Get<int>(form,"documentVersion")==documents&&Get<int>(form,"navigationVersion")==navigations&&ReferenceEquals(Get<Snapshot>(form,"current"),state),"tabs never navigate or replace current playback snapshot");
                Check(settings.shuffle&&settings.repeatMode=="one"&&settings.volume==.025&&settings.lyricsEnabled,"tabs preserve playback modes volume and lyrics selection");
                Check(new JavaScriptSerializer().Serialize(settings.playlists)==registrationBefore&&settings.selected==selectedBefore,"tabs preserve registrations and selected list");
                Tab(form,false);Call(form,"ResetPlaybackBootstrap");state.track.position=0;
                Call(form,"BeginPlaybackBootstrap");Check(site.Visible&&Get<bool>(form,"bootstrapOwnsTab"),"first transport reveals the same embedded SUNO page for rendering");
                Call(form,"ObservePlaybackActivation",state);Check(site.Visible&&!Get<bool>(form,"mediaActivated"),"unloaded zero-position audio does not finish bootstrap");
                state.track.position=.2;Call(form,"ObservePlaybackActivation",state);Check(site.Visible,"sub-threshold position keeps bootstrap visible");
                state.track.position=1;state.track.playing=false;Call(form,"ObservePlaybackActivation",state);Check(site.Visible,"paused media does not finish bootstrap");
                state.track.playing=true;Call(form,"ObservePlaybackActivation",state);Check(!site.Visible&&Get<bool>(form,"mediaActivated")&&!Get<bool>(form,"bootstrapOwnsTab"),"advancing playback restores the automatically borrowed player tab");
                Call(form,"BeginPlaybackBootstrap");Check(!site.Visible,"activated background playback does not reopen SUNO tab");
                Call(form,"ResetPlaybackBootstrap");Call(form,"BeginPlaybackBootstrap");Tab(form,true);Call(form,"ObservePlaybackActivation",state);
                Check(site.Visible&&!Get<bool>(form,"bootstrapOwnsTab"),"explicit SUNO click cancels automatic return even when SUNO is already visible");
                Tab(form,false);Call(form,"ResetPlaybackBootstrap");Call(form,"BeginPlaybackBootstrap");Tab(form,false);Call(form,"ObservePlaybackActivation",state);
                Check(!site.Visible,"explicit player click remains selected when bootstrap completes");
                Tab(form,true);Call(form,"ResetPlaybackBootstrap");Call(form,"BeginPlaybackBootstrap");Check(!Get<bool>(form,"bootstrapOwnsTab"),"already selected SUNO page is not borrowed by bootstrap");
                Call(form,"ObservePlaybackActivation",state);Check(site.Visible,"manual SUNO selection is preserved after playback activation");
                Tab(form,false);Call(form,"ResetPlaybackBootstrap");Call(form,"BeginPlaybackBootstrap");Field(form,"documentVersion").SetValue(form,documents+1);Call(form,"ObservePlaybackActivation",state);
                Check(site.Visible&&!Get<bool>(form,"bootstrapOwnsTab")&&!Get<bool>(form,"mediaActivated"),"stale document activation cannot return from a newer SUNO page");
                Tab(form,false);Call(form,"ResetPlaybackBootstrap");Call(form,"BeginPlaybackBootstrap");Field(form,"navigationVersion").SetValue(form,navigations+1);Call(form,"ObservePlaybackActivation",state);
                Check(site.Visible&&!Get<bool>(form,"bootstrapOwnsTab")&&!Get<bool>(form,"mediaActivated"),"stale selected-list navigation cannot take back the tab");
                Call(form,"ResetPlaybackBootstrap");Check(!Get<bool>(form,"bootstrapOwnsTab")&&!Get<bool>(form,"mediaActivated"),"navigation reset discards old bootstrap ownership");
                Check(web.Parent==parent&&web.Handle==handle,"bootstrap visibility never reparents or recreates playback WebView");
                Check(web.GetType().GetProperty("CoreWebView2").GetValue(web,null)==null,"all lifecycle tests remain isolated from real browser/login");
                settings.lightTheme=false;Call(form,"ApplyTheme");cover.Dispose();form.Close();
            }
            Console.WriteLine("SUNO tab tests: "+checks+" PASS");return 0;
        }catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
