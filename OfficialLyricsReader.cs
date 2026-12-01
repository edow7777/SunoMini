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

    readonly CoreWebView2Environment environment;
    readonly Func<string,CoreWebView2WebResourceResponseReceivedEventArgs,Task> onLyricsResponse;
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
    WebView2 view;
    string target,publicLyrics;
    int publicLyricsGeneration;
    Task publicLyricsRead;
    bool disposed,loadInBackground,loadFailed,documentReady;
    Prompt pendingPrompt;

    internal const string PublicLyricsScript=@"((id) => {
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
    // Use rendered dialogs only for the operator's page-opening action, never for reading text.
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
    if (welcome) return 1;

    // A shared WebView may be signed in. Only accept explicitly guest-visible text.
    const guest = [...document.querySelectorAll('button')].some(button =>
        /^(?:log in|sign in|ログイン|サインイン)$/i.test(button.textContent.trim()) && visible(button));
    if (!guest) return null;

    const tabs = [...document.querySelectorAll('button[role=tab][aria-selected=true]')]
        .filter(tab => ['Lyrics', '歌詞'].includes(tab.textContent.trim()) && visible(tab));
    if (tabs.length !== 1) return null;
    const panel = tabs[0].closest('[role=tablist]')?.nextElementSibling?.firstElementChild;
    if (!panel || !visible(panel)) return null;
    const fields = [...panel.querySelectorAll('section p.whitespace-pre-wrap')].filter(node =>
        visible(node) && !node.closest('[contenteditable]:not([contenteditable=false])'));
    if (fields.length !== 1) return null;
    const lyrics = fields[0].innerText.replace(/\r\n?/g, '\n').trim();
    if (!lyrics || lyrics.length > 20000 || !lyrics.split('\n').some(line =>
        line.replace(/^\s*(?:\[[^\]\n]+\]\s*)+/, '').trim())) return '';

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
    return flags.every(Boolean) ? lyrics : '';
})";

    public OfficialLyricsReader(CoreWebView2Environment environment,Func<string,CoreWebView2WebResourceResponseReceivedEventArgs,Task> onLyricsResponse) {
        if(environment==null)throw new ArgumentNullException("environment");
        if(onLyricsResponse==null)throw new ArgumentNullException("onLyricsResponse");
        this.environment=environment;
        this.onLyricsResponse=onLyricsResponse;
        loadError.Controls.Add(new Label{Text="Sunoの曲ページを開けませんでした。",AutoSize=true});
        var retry=new Button{Text="再読み込み",AutoSize=true};
        retry.Click+=delegate {if(!disposed&&target!=null&&view==null)OpenView(target);};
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
        if(target!=null&&(loadInBackground||page.Visible)) {
            if(view==null&&!loadFailed)OpenView(target);
            else TryReadPublicLyrics(checkPromptOnClose);
        } else if(view!=null||loadFailed)ResetView();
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
        return !disposed&&target==canonicalSongId&&loadInBackground&&!loadFailed&&
            (!documentReady||publicLyricsRead==null||!publicLyricsRead.IsCompleted);
    }

    public bool LoadFailedFor(string canonicalSongId) {
        return !disposed&&target==canonicalSongId&&loadFailed;
    }

    void ClearPublicLyrics() {
        publicLyricsGeneration++;
        publicLyricsRead=null;
        publicLyrics=null;
        pendingPrompt=Prompt.None;
    }

    void TryReadPublicLyrics(bool checkPromptOnClose=false) {
        if(!loadInBackground||!documentReady||view==null)return;
        if(publicLyricsRead!=null&&(!publicLyricsRead.IsCompleted||pendingPrompt==Prompt.None||!page.Visible&&!checkPromptOnClose))return;
        publicLyricsRead=ReadPublicLyrics(view,target,publicLyricsGeneration);
    }

    async Task ReadPublicLyrics(WebView2 owner,string id,int generation) {
        var serializer=new JavaScriptSerializer();
        string script=PublicLyricsScript+"("+serializer.Serialize(id)+")";
        Func<bool> isCurrent=()=>!disposed&&loadInBackground&&owner==view&&documentReady&&id==target&&generation==publicLyricsGeneration;
        try {
            // Give the site's account controls time to settle before accepting guest text.
            await Task.Delay(1000);
            for(int attempt=0;attempt<24&&isCurrent();attempt++) {
                string result=await owner.CoreWebView2.ExecuteScriptAsync(script);
                if(!isCurrent())return;
                pendingPrompt=result=="0"?Prompt.Cookies:result=="1"?Prompt.GuestWelcome:Prompt.None;
                if(pendingPrompt!=Prompt.None)return;
                if(result!="null") {
                    string words=serializer.Deserialize<string>(result);
                    if(!String.IsNullOrWhiteSpace(words)&&words.Length<=20000)publicLyrics=words;
                    return;
                }
                await Task.Delay(750);
            }
        } catch(Exception) {System.Diagnostics.Trace.WriteLine("Suno could not read the public Lyrics panel.");}
    }

    void ResetView() {
        CloseView();
        loadFailed=false;
        loadError.Hide();
    }

    void CloseView() {
        documentReady=false;
        ClearPublicLyrics();
        delivering.Clear();
        WebView2 old=view;
        view=null;
        if(old!=null)old.Dispose();
    }

    async void OpenView(string id) {
        // Each target gets its own control so earlier visits to the same song cannot
        // contribute responses after a track change. The browser environment is shared.
        var reader=new WebView2{Dock=DockStyle.Fill};
        view=reader;
        try {
            loadFailed=false;
            loadError.Hide();
            page.Controls.Add(reader);
            // Create a native host handle without showing or activating the reader window.
            IntPtr host=reader.Handle;
            await reader.EnsureCoreWebView2Async(environment);
            if(disposed||view!=reader)return;
            var core=reader.CoreWebView2;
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
                    documentReady=false;
                    ClearPublicLyrics();
                }
            };
            core.DOMContentLoaded+=delegate(object sender,CoreWebView2DOMContentLoadedEventArgs e) {
                if(songNavigation!=e.NavigationId||disposed||view!=reader||!String.Equals(core.Source,url,StringComparison.Ordinal))return;
                documentReady=true;
                TryReadPublicLyrics();
            };
            core.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e) {
                ulong failedNavigation=e.NavigationId;
                if(songNavigation!=failedNavigation||disposed||view!=reader)return;
                if(e.IsSuccess&&e.HttpStatusCode<400) {
                    documentReady=true;
                    TryReadPublicLyrics();
                    return;
                }
                page.BeginInvoke(new Action(delegate {
                    if(songNavigation==failedNavigation)ShowLoadError(reader);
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
            core.WebResourceResponseReceived+=async delegate(object sender,CoreWebView2WebResourceResponseReceivedEventArgs e) {
                if(disposed||view!=reader||reader.IsDisposed||!String.Equals(core.Source,url,StringComparison.Ordinal)||LyricsResponse.SongId(e.Request.Uri)!=id)return;
                delivering.Add(e);
                try {await onLyricsResponse(id,e);}
                catch(Exception) {System.Diagnostics.Trace.WriteLine("Suno lyric response could not be delivered.");}
                finally {delivering.Remove(e);}
            };
            core.Navigate(url);
        } catch(Exception) {
            ShowLoadError(reader);
        }
    }

    void ShowLoadError(WebView2 reader) {
        if(view!=reader||disposed)return;
        CloseView();
        loadFailed=true;
        loadError.Show();
        System.Diagnostics.Trace.WriteLine("Suno lyric reader could not open the song page.");
    }

    public bool IsCurrent(string canonicalSongId,CoreWebView2WebResourceResponseReceivedEventArgs response) {
        return !disposed&&target==canonicalSongId&&delivering.Contains(response)&&view!=null&&!view.IsDisposed&&
            view.CoreWebView2!=null&&String.Equals(view.CoreWebView2.Source,SongPage(target),StringComparison.Ordinal);
    }

    public void ShowPage(string canonicalSongId,IWin32Window owner) {
        if(disposed||canonicalSongId==null)return;
        if(!page.Visible) {
            page.Show(owner);
            if(publicLyricsRead!=null&&publicLyricsRead.IsCompleted&&publicLyrics==null&&pendingPrompt==Prompt.None)
                publicLyricsRead=null;
        }
        Follow(canonicalSongId,loadInBackground&&canonicalSongId==target);
        if(page.WindowState==FormWindowState.Minimized)page.WindowState=FormWindowState.Normal;
        page.Activate();
    }

    public void Dispose() {
        if(disposed)return;
        disposed=true;
        target=null;
        CloseView();
        page.Dispose();
    }
}
