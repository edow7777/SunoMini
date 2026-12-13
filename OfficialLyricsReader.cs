using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

public sealed class OfficialLyricsReader : IDisposable {
    internal enum Prompt { None, Cookies, GuestWelcome }
    const string PublicProfileName="SunoMiniPublicLyrics";

    readonly CoreWebView2Environment environment;
    readonly Func<string,CoreWebView2WebResourceResponseReceivedEventArgs,Task> onLyricsResponse;
    readonly Func<bool> mayDismissGuestWelcome;
    readonly Form page = new Form {
        Text = "Suno",
        ClientSize = new Size(900,680),
        StartPosition = FormStartPosition.CenterParent,
        ShowInTaskbar = false
    };
    readonly FlowLayoutPanel loadError = new FlowLayoutPanel {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        Padding = new Padding(24),
        Visible = false
    };
    readonly HashSet<CoreWebView2WebResourceResponseReceivedEventArgs> delivering =
        new HashSet<CoreWebView2WebResourceResponseReceivedEventArgs>();
    WebView2 view,publicView;
    string target,publicLyrics;
    int publicLyricsGeneration;
    Task publicLyricsRead;
    Task<string> dismissingWelcome;
    bool disposed,loadInBackground,loadFailed,publicLoadFailed,documentReady,separatePublicProfile,showPublicPage;
    bool attemptedWelcomeDismissal;
    Prompt pendingPrompt;

    WebView2 PublicSource {get {return separatePublicProfile?publicView:view;}}
    bool PublicPageShown {get {return page.Visible&&showPublicPage&&separatePublicProfile;}}

    internal const string PublicLyricsScript=@"((id, dismissWelcome) => {
    if (location.origin !== 'https://suno.com' || location.pathname !== '/song/' + id ||
        document.querySelector('link[rel=canonical]')?.href !== location.origin + location.pathname) return null;

    function visible(node, forPrompt = false) {
        for (; node; node = node.parentElement) {
            const style = getComputedStyle(node);
            if (node.hidden || !forPrompt && (node.hasAttribute('inert') || node.getAttribute('aria-hidden') === 'true') ||
                style.display === 'none' || style.opacity === '0' ||
                ['hidden', 'collapse'].includes(style.visibility)) return false;
        }
        return true;
    }
    // Independent modal systems can hide one another from accessibility without hiding them visually.
    // Rendered modal detection does not grant permission to read covered text.
    const dialogs = [...document.querySelectorAll('[role=dialog]')].filter(dialog => visible(dialog, true));
    const cookies = dialogs.find(dialog => dialog.getAttribute('aria-modal') === 'true' &&
        (dialog.id === 'cmp-first-layer' && dialog.getAttribute('aria-labelledby') === 'cmp-first-layer-title' &&
         dialog.querySelector('#cmp-first-layer-btn-customize') && dialog.querySelector('#cmp-first-layer-btn-deny-all') ||
         dialog.id === 'cmp-second-layer' && dialog.getAttribute('aria-labelledby') === 'cmp-second-layer-message' &&
         dialog.querySelector('#cmp-second-layer-btn-save') && dialog.querySelector('#cmp-second-layer-btn-deny-all')));

    // Public song pages may show a dismissible invitation before exposing the guest page.
    const welcome = dialogs.find(dialog => {
        const heading = document.getElementById(dialog.getAttribute('aria-labelledby'));
        return heading && dialog.contains(heading) && /^Join .{1,100} on Suno$/i.test(heading.textContent.trim()) &&
            dialog.innerText.includes('Like what you hear? Make your own music.') &&
            [...dialog.querySelectorAll('button[aria-label=Close]')].some(button => visible(button, true));
    });
    if (cookies && (!welcome || visible(cookies) || !visible(welcome))) return 0;
    if (welcome) {
        if (dismissWelcome && !cookies && dialogs.length === 1 && visible(welcome)) {
            const close = [...welcome.querySelectorAll('button[aria-label=Close]')]
                .filter(button => visible(button) && !button.disabled && button.getAttribute('aria-disabled') !== 'true' && !button.form);
            if (close.length === 1 && welcome.querySelectorAll('button[aria-label=Close]').length === 1) {
                close[0].click();
                return 3;
            }
        }
        return 1;
    }

    // A shared WebView may be signed in. Only accept explicitly guest-visible text.
    const guest = [...document.querySelectorAll('button')].some(button =>
        /^(?:log in|sign in|ログイン|サインイン)$/i.test(button.textContent.trim()) && visible(button));
    // Account-only text is never read from this document.
    if (!guest) return 2;

    const tabs = [...document.querySelectorAll('button[role=tab][aria-selected=true]')]
        .filter(tab => ['Lyrics', '歌詞'].includes(tab.textContent.trim()) && visible(tab));
    let fields = [];
    if (tabs.length === 1) {
        const panel = tabs[0].closest('[role=tablist]')?.nextElementSibling?.firstElementChild;
        if (!panel || !visible(panel)) return null;
        fields = [...panel.querySelectorAll('section p.whitespace-pre-wrap')];
    } else if (tabs.length === 0) {
        // The responsive card uses an H3 in a header DIV and a sibling P directly under SECTION.
        const cards = [...document.querySelectorAll('section')].filter(section => visible(section) &&
            [...section.children].some(header => header.tagName === 'DIV' &&
                [...header.children].some(h => h.tagName === 'H3' && ['Lyrics', '歌詞'].includes(h.textContent.trim()) && visible(h))));
        if (cards.length !== 1) return null;
        fields = [...cards[0].children].filter(node => node.matches('p.whitespace-pre-wrap'));
    } else return null;
    fields = fields.filter(node => visible(node) && !node.closest('[contenteditable]:not([contenteditable=false])'));
    if (fields.length !== 1) return null;
    // Do not consume hidden descendants or editable controls embedded inside a visible field.
    if (fields[0].querySelector('[contenteditable]:not([contenteditable=false])') ||
        [...fields[0].querySelectorAll('*')].some(node => !visible(node) && (node.textContent || '').trim())) return null;

    // Read the publication flag only. The lyric text always comes from the visible panel.
    const flags = [];
    function findClip(value, depth = 0) {
        if (!value || typeof value !== 'object' || depth > 30) return;
        if (value.id === id && value.metadata && typeof value.is_public === 'boolean') {
            flags.push(value.is_public && value.metadata.make_instrumental !== true);
        }
        for (const child of Object.values(value)) findClip(child, depth + 1);
    }
    let frames = '';
    for (const element of document.scripts) {
        const match = element.textContent.match(/^self\.__next_f\.push\((\[.*\])\);?$/s);
        if (!match) continue;
        try {
            const frame = JSON.parse(match[1]);
            if (frame[0] === 1 && typeof frame[1] === 'string') frames += frame[1];
        } catch {}
        if (frames.length > 10000000) return '';
    }
    for (const line of frames.split('\n')) {
        if (!line.includes(id) || !line.includes('is_public')) continue;
        try { findClip(JSON.parse(line.slice(line.indexOf(':') + 1))); } catch {}
    }
    if (!flags.length) return null;
    if (!flags.every(Boolean)) return '';
    const buttons = [...fields[0].querySelectorAll('button')].filter(button => visible(button));
    if (buttons.length > 1) return null;
    if (buttons.length === 1 && /^\.{3}\s*More$/i.test(buttons[0].innerText.trim())) {
        buttons[0].click();
        return null; // Wait for the public card to expand before reading it.
    }
    let lyrics = fields[0].innerText.replace(/\r\n?/g, '\n').trim();
    if (buttons.length === 1) {
        const label = buttons[0].innerText.trim();
        if (!/^(?:\.{3}\s*)?Less$/i.test(label) || !lyrics.endsWith(label)) return null;
        lyrics = lyrics.slice(0, -label.length).trimEnd();
    }
    if (!lyrics || lyrics.length > 20000 || !lyrics.split('\n').some(line =>
        line.replace(/^\s*(?:\[[^\]\n]+\]\s*)+/, '').trim())) return '';
    return lyrics;
})";

    public OfficialLyricsReader(CoreWebView2Environment environment,Func<string,CoreWebView2WebResourceResponseReceivedEventArgs,Task> onLyricsResponse)
        : this(environment,onLyricsResponse,null) {}

    internal OfficialLyricsReader(CoreWebView2Environment environment,Func<string,CoreWebView2WebResourceResponseReceivedEventArgs,Task> onLyricsResponse,
        Func<bool> mayDismissGuestWelcome) {
        if(environment==null)throw new ArgumentNullException("environment");
        if(onLyricsResponse==null)throw new ArgumentNullException("onLyricsResponse");
        this.environment=environment;
        this.onLyricsResponse=onLyricsResponse;
        this.mayDismissGuestWelcome=mayDismissGuestWelcome;
        loadError.Controls.Add(new Label{Text="Sunoの曲ページを開けませんでした。",AutoSize=true});
        var retry=new Button{Text="再読み込み",AutoSize=true};
        retry.Click+=delegate {
            bool isolated=PublicPageShown;
            if(!disposed&&target!=null&&ViewFor(isolated)==null)OpenView(target,isolated);
        };
        loadError.Controls.Add(retry);
        page.Controls.Add(loadError);
        page.FormClosing+=delegate(object sender,FormClosingEventArgs e) {
            if(!disposed&&e.CloseReason==CloseReason.UserClosing) {
                e.Cancel=true;page.Hide();UpdateView(true);
            }
        };
    }

    static string SongPage(string id) {return "https://suno.com/song/"+id;}

    public void Follow(string canonicalSongId,bool background) {
        if(disposed)return;
        Guid song;
        string id=Guid.TryParseExact(canonicalSongId,"D",out song)?song.ToString("D"):null;
        if(id!=target) {
            target=id;
            ResetView();
        }
        if(loadInBackground&&!background)ClearPublicLyrics();
        loadInBackground=background;
        UpdateView();
    }

    void UpdateView(bool checkPromptOnClose=false) {
        UpdateBrowser(false,target!=null&&(loadInBackground||page.Visible&&!PublicPageShown));
        UpdateBrowser(true,target!=null&&separatePublicProfile&&(loadInBackground||PublicPageShown));
        PresentView();
        TryReadPublicLyrics(checkPromptOnClose);
    }

    WebView2 ViewFor(bool isolated) {
        return isolated?publicView:view;
    }

    void UpdateBrowser(bool isolated,bool needed) {
        bool failed=isolated?publicLoadFailed:loadFailed;
        if(needed) {
            if(ViewFor(isolated)==null&&!failed)OpenView(target,isolated);
        } else if(ViewFor(isolated)!=null||failed) {
            CloseView(isolated);
            if(isolated)publicLoadFailed=false;
            else loadFailed=false;
        }
    }

    void PresentView() {
        bool isolated=PublicPageShown;
        if(view!=null)view.Visible=!isolated;
        if(publicView!=null)publicView.Visible=!page.Visible||isolated;
        loadError.Visible=isolated?publicLoadFailed:loadFailed;
        if(loadError.Visible)loadError.BringToFront();
        else {
            var shown=ViewFor(isolated);
            if(shown!=null)shown.BringToFront();
        }
    }

    public string PublicLyricsFor(string canonicalSongId) {
        return !disposed&&loadInBackground&&canonicalSongId!=null&&target==canonicalSongId?publicLyrics:null;
    }

    internal Prompt PromptFor(string canonicalSongId) {
        return !disposed&&loadInBackground&&target==canonicalSongId?pendingPrompt:Prompt.None;
    }

    public void RetryBackground(string canonicalSongId) {
        if(disposed||canonicalSongId==null)return;
        if(target!=canonicalSongId) {
            Follow(canonicalSongId,true);
            return;
        }
        ResetView();
        loadInBackground=true;
        UpdateView();
    }

    public bool IsReadingFor(string canonicalSongId) {
        return !disposed&&target==canonicalSongId&&loadInBackground&&!(separatePublicProfile?publicLoadFailed:loadFailed)&&
            (!documentReady||publicLyricsRead==null||!publicLyricsRead.IsCompleted);
    }

    public bool LoadFailedFor(string canonicalSongId) {
        return !disposed&&target==canonicalSongId&&loadFailed&&(!separatePublicProfile||publicLoadFailed);
    }

    void ClearPublicLyrics() {
        publicLyricsGeneration++;
        publicLyricsRead=null;
        publicLyrics=null;
        pendingPrompt=Prompt.None;
    }

    void TryReadPublicLyrics(bool checkPromptOnClose=false) {
        var source=PublicSource;
        if(!loadInBackground||!documentReady||source==null)return;
        bool sourceShown=page.Visible&&source==ViewFor(PublicPageShown);
        if(publicLyricsRead!=null&&(!publicLyricsRead.IsCompleted||pendingPrompt==Prompt.None||!sourceShown&&!checkPromptOnClose))return;
        publicLyricsRead=ReadPublicLyrics(source,target,publicLyricsGeneration);
    }

    async Task ReadPublicLyrics(WebView2 owner,string id,int generation) {
        var serializer=new JavaScriptSerializer();
        string arguments=PublicLyricsScript+"("+serializer.Serialize(id);
        string script=arguments+",false)";
        DateTime waitForWelcome=DateTime.MinValue;
        Func<bool> isCurrent=()=>!disposed&&loadInBackground&&owner==PublicSource&&documentReady&&id==target&&generation==publicLyricsGeneration;
        try {
            // Give the site's account controls time to settle before accepting guest text.
            await Task.Delay(1000);
            for(int attempt=0;attempt<24&&isCurrent();attempt++) {
                string result=await owner.CoreWebView2.ExecuteScriptAsync(script);
                if(!isCurrent())return;
                if(result=="1"&&attempt<23&&!page.Visible&&mayDismissGuestWelcome!=null&&mayDismissGuestWelcome()) {
                    if(!separatePublicProfile) {
                        UsePublicProfile();
                        return;
                    }
                    if(!attemptedWelcomeDismissal) {
                        attemptedWelcomeDismissal=true;
                        var dismissal=owner.CoreWebView2.ExecuteScriptAsync(arguments+",true)");
                        dismissingWelcome=dismissal;
                        try {result=await dismissal;}
                        catch(Exception) {result="1";}
                        finally {if(dismissingWelcome==dismissal)dismissingWelcome=null;}
                        if(!isCurrent())return;
                        if(result=="3") {
                            waitForWelcome=DateTime.UtcNow.AddSeconds(3);
                            await Task.Delay(750);
                            continue;
                        }
                        if(result=="null") {
                            await Task.Delay(750);
                            continue;
                        }
                    }
                    if(result=="1"&&DateTime.UtcNow<waitForWelcome) {
                        await Task.Delay(750);
                        continue;
                    }
                }
                pendingPrompt=result=="0"?Prompt.Cookies:result=="1"?Prompt.GuestWelcome:Prompt.None;
                if(pendingPrompt!=Prompt.None)return;
                if(result=="2") {
                    if(attempt>0&&!separatePublicProfile) {
                        UsePublicProfile();
                        return;
                    }
                } else if(result!="null") {
                    string words=serializer.Deserialize<string>(result);
                    if(!String.IsNullOrWhiteSpace(words)&&words.Length<=20000)publicLyrics=words;
                    return;
                } else if(attempt>=7&&!separatePublicProfile) {
                    // The shared page can remain a shell or omit public-page markers.
                    UsePublicProfile();
                    return;
                }
                await Task.Delay(750);
            }
        } catch(Exception) {System.Diagnostics.Trace.WriteLine("Suno could not read the public Lyrics panel.");}
    }

    void ResetView() {
        CloseView(false);
        CloseView(true);
        loadFailed=publicLoadFailed=false;
        loadError.Hide();
    }

    void UsePublicProfile() {
        separatePublicProfile=true;
        documentReady=false;
        ClearPublicLyrics();
        UpdateView();
    }

    void CloseView(bool isolated) {
        if(isolated==separatePublicProfile) {
            documentReady=false;
            attemptedWelcomeDismissal=false;
            ClearPublicLyrics();
        }
        WebView2 old=ViewFor(isolated);
        if(isolated)publicView=null;
        else {
            view=null;
            delivering.Clear();
        }
        if(old!=null)old.Dispose();
    }

    async void OpenView(string id,bool isolated) {
        // Each target gets its own control so earlier visits to the same song cannot
        // contribute responses after a track change. The browser environment is shared.
        var reader=new WebView2{Dock=DockStyle.Fill};
        if(isolated)publicView=reader;
        else view=reader;
        try {
            if(isolated)publicLoadFailed=false;
            else loadFailed=false;
            page.Controls.Add(reader);
            PresentView();
            // Create a native host handle without showing or activating the reader window.
            IntPtr host=reader.Handle;
            if(isolated) {
                var options=environment.CreateCoreWebView2ControllerOptions();
                options.ProfileName=PublicProfileName;
                await reader.EnsureCoreWebView2Async(environment,options);
            } else await reader.EnsureCoreWebView2Async(environment);
            if(disposed||ViewFor(isolated)!=reader)return;
            var core=reader.CoreWebView2;
            if(isolated&&!String.Equals(core.Profile.ProfileName,PublicProfileName,StringComparison.OrdinalIgnoreCase)) {
                ShowLoadError(reader,true);
                return;
            }
            string url=SongPage(id);
            core.IsMuted=true;
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.AreDefaultScriptDialogsEnabled=false;
            core.Settings.IsWebMessageEnabled=false;
            ulong? songNavigation=null;
            core.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e) {
                if(!String.Equals(e.Uri,url,StringComparison.Ordinal))e.Cancel=true;
                else {
                    songNavigation=e.NavigationId;
                    if(!isolated)delivering.Clear();
                    if(reader==PublicSource) {
                        documentReady=false;
                        attemptedWelcomeDismissal=false;
                        ClearPublicLyrics();
                    }
                }
            };
            core.DOMContentLoaded+=delegate(object sender,CoreWebView2DOMContentLoadedEventArgs e) {
                if(songNavigation!=e.NavigationId||disposed||reader!=PublicSource||!String.Equals(core.Source,url,StringComparison.Ordinal))return;
                documentReady=true;
                TryReadPublicLyrics();
            };
            core.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e) {
                ulong failedNavigation=e.NavigationId;
                if(songNavigation!=failedNavigation||disposed||ViewFor(isolated)!=reader)return;
                if(e.IsSuccess&&e.HttpStatusCode<400) {
                    if(reader==PublicSource) {
                        documentReady=true;
                        TryReadPublicLyrics();
                    }
                    return;
                }
                page.BeginInvoke(new Action(delegate {
                    if(songNavigation==failedNavigation)ShowLoadError(reader,isolated);
                }));
            };
            core.FrameNavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e) {
                if(!String.Equals(e.Uri,url,StringComparison.Ordinal)&&e.Uri!="about:blank")e.Cancel=true;
            };
            core.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e) {e.Handled=true;};
            core.DownloadStarting+=delegate(object sender,CoreWebView2DownloadStartingEventArgs e) {e.Cancel=true;e.Handled=true;};
            core.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e) {
                e.SavesInProfile=false;
                e.State=CoreWebView2PermissionState.Deny;
                e.Handled=true;
            };
            if(!isolated)core.WebResourceResponseReceived+=async delegate(object sender,CoreWebView2WebResourceResponseReceivedEventArgs e) {
                if(disposed||view!=reader||reader.IsDisposed||!String.Equals(core.Source,url,StringComparison.Ordinal)||LyricsResponse.SongId(e.Request.Uri)!=id)return;
                delivering.Add(e);
                try {await onLyricsResponse(id,e);}
                catch(Exception) {System.Diagnostics.Trace.WriteLine("Suno lyric response could not be delivered.");}
                finally {delivering.Remove(e);}
            };
            core.Navigate(url);
        } catch(Exception) {
            ShowLoadError(reader,isolated);
        }
    }

    void ShowLoadError(WebView2 reader,bool isolated) {
        if(ViewFor(isolated)!=reader||disposed)return;
        CloseView(isolated);
        if(isolated)publicLoadFailed=true;
        else loadFailed=true;
        if(!isolated&&!separatePublicProfile&&loadInBackground)UsePublicProfile();
        else PresentView();
        System.Diagnostics.Trace.WriteLine("Suno lyric reader could not open the song page.");
    }

    public bool IsCurrent(string canonicalSongId,CoreWebView2WebResourceResponseReceivedEventArgs response) {
        return !disposed&&target==canonicalSongId&&delivering.Contains(response)&&view!=null&&!view.IsDisposed&&
            view.CoreWebView2!=null&&String.Equals(view.CoreWebView2.Source,SongPage(target),StringComparison.Ordinal);
    }

    public void ShowPage(string canonicalSongId,IWin32Window owner) {
        ShowPage(canonicalSongId,owner,false);
    }

    internal void ShowPublicPage(string canonicalSongId,IWin32Window owner) {
        ShowPage(canonicalSongId,owner,true);
    }

    async void ShowPage(string canonicalSongId,IWin32Window owner,bool publicPage) {
        var dismissal=dismissingWelcome;
        if(dismissal!=null) {
            string targetWhenRequested=target;
            try {await dismissal;}
            catch(Exception) {}
            if(target!=targetWhenRequested)return;
        }
        if(disposed||canonicalSongId==null)return;
        showPublicPage=publicPage;
        if(!page.Visible)page.Show(owner);
        if(PublicSource==ViewFor(PublicPageShown)&&publicLyricsRead!=null&&publicLyricsRead.IsCompleted&&
            publicLyrics==null&&pendingPrompt==Prompt.None)publicLyricsRead=null;
        Follow(canonicalSongId,loadInBackground&&canonicalSongId==target);
        if(page.WindowState==FormWindowState.Minimized)page.WindowState=FormWindowState.Normal;
        page.Activate();
    }

    public void Dispose() {
        if(disposed)return;
        disposed=true;
        target=null;
        CloseView(false);
        CloseView(true);
        page.Dispose();
    }
}
