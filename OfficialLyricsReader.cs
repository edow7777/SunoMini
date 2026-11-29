using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

public sealed class OfficialLyricsReader : IDisposable {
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
    string target;
    bool disposed,loadInBackground,loadFailed;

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
                e.Cancel=true;page.Hide();UpdateView();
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
        loadInBackground=background;
        UpdateView();
    }

    void UpdateView() {
        if(target!=null&&(loadInBackground||page.Visible)) {
            if(view==null&&!loadFailed)OpenView(target);
        } else if(view!=null||loadFailed)ResetView();
    }

    void ResetView() {
        CloseView();
        loadFailed=false;
        loadError.Hide();
    }

    void CloseView() {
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
                else songNavigation=e.NavigationId;
            };
            core.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e) {
                ulong failedNavigation=e.NavigationId;
                if(songNavigation!=failedNavigation||(e.IsSuccess&&e.HttpStatusCode<400)||disposed||view!=reader)return;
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
        if(!page.Visible)page.Show(owner);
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
