using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

public partial class PlayerForm {
    sealed class PlaylistRefreshResult {
        public string Status {get; private set;}
        public int Added {get; private set;}
        public int Removed {get; private set;}
        public int Count {get; private set;}
        public bool WasReordered {get; private set;}

        public PlaylistRefreshResult(string status, int added=0, int removed=0, int count=0, bool reordered=false) {
            Status=status;
            Added=added;
            Removed=removed;
            Count=count;
            WasReordered=reordered;
        }
    }

    sealed class PlaylistRead {
        public string url {get; set;}
        public string title {get; set;}
        public Track[] tracks {get; set;}
    }

    sealed class PlaylistCommit {
        public string status {get; set;}
        public int added {get; set;}
        public int removed {get; set;}
        public int count {get; set;}
        public bool reordered {get; set;}
    }

    sealed class DeferredPlaylistTrack {
        public readonly string Payload;
        public readonly string Url;
        public readonly int Navigation;

        public DeferredPlaylistTrack(string payload, string url, int navigation) {
            Payload=payload;
            Url=url;
            Navigation=navigation;
        }
    }

    DeferredPlaylistTrack deferredPlaylistTrack;

    bool SelectedPlaylistMatches(string url, int navigation) {
        return !closing&&navigationVersion==navigation&&playlists.SelectedItem!=null&&playlists.SelectedItem.Url==url;
    }

    async Task<PlaylistRefreshResult> RefreshSelectedPlaylistInPlaceAsync(CancellationToken cancellation) {
        if(closing||switching||!documentReady||playbackEnvironment==null||current==null||playlists.SelectedItem==null)
            return new PlaylistRefreshResult("unavailable");
        string url=playlists.SelectedItem.Url;
        string token=current.queueToken;
        int navigation=navigationVersion, document=documentVersion;
        Func<bool> isCurrent=()=>SelectedPlaylistMatches(url,navigation)&&!switching&&documentReady&&documentVersion==document;
        using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation,windowLifetime.Token)) {
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            try {
                string candidate=await ReadFreshPlaylistAsync(url,isCurrent,deadline.Token);
                if(!isCurrent()||cancellation.IsCancellationRequested)return new PlaylistRefreshResult("cancelled");
                if(candidate==null)return new PlaylistRefreshResult("unavailable");
                string result=await web.CoreWebView2.ExecuteScriptAsync("window.SunoMini?.applyPlaylistRefresh("+candidate+","+json.Serialize(token)+")");
                if(!isCurrent())return new PlaylistRefreshResult("cancelled");
                var commit=result=="null"?null:json.Deserialize<PlaylistCommit>(result);
                if(commit==null)return new PlaylistRefreshResult("unavailable");
                return new PlaylistRefreshResult(commit.status,commit.added,commit.removed,commit.count,commit.reordered);
            } catch(OperationCanceledException) {
                return new PlaylistRefreshResult(!isCurrent()||cancellation.IsCancellationRequested?"cancelled":"unavailable");
            } catch(Exception ex) {
                if(!(ex is InvalidOperationException||ex is IOException||ex is COMException||ex is ArgumentException))throw;
                return new PlaylistRefreshResult(isCurrent()?"unavailable":"cancelled");
            }
        }
    }

    async Task<string> ReadFreshPlaylistAsync(string url, Func<bool> isCurrent, CancellationToken cancellation) {
        using(var host=new Form {ClientSize=new Size(1100,760), ShowInTaskbar=false})
        using(var reader=new WebView2 {Dock=DockStyle.Fill}) {
            host.Controls.Add(reader);
            IntPtr handle=reader.Handle;
            await AwaitPlaylistReadAsync(reader.EnsureCoreWebView2Async(playbackEnvironment),cancellation);
            if(!isCurrent())return null;
            var core=reader.CoreWebView2;
            core.IsMuted=true;
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.AreDefaultScriptDialogsEnabled=false;
            core.Settings.IsWebMessageEnabled=false;
            core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.Media);
            core.WebResourceRequested+=delegate(object sender,CoreWebView2WebResourceRequestedEventArgs e) {
                e.Response=playbackEnvironment.CreateWebResourceResponse(null,403,"Forbidden","Content-Length: 0");
            };
            core.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e) {e.State=CoreWebView2PermissionState.Deny;};
            core.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e) {e.Handled=true;};
            core.DownloadStarting+=delegate(object sender,CoreWebView2DownloadStartingEventArgs e) {e.Cancel=true; e.Handled=true;};
            core.FrameNavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e) {e.Cancel=true;};
            ulong? navigation=null;
            var loaded=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e) {
                if(NormalizeUrl(e.Uri)!=url) {
                    e.Cancel=true;
                    loaded.TrySetResult(false);
                } else navigation=e.NavigationId;
            };
            core.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e) {
                if(navigation==e.NavigationId)loaded.TrySetResult(e.IsSuccess&&e.HttpStatusCode<400);
            };
            string script=File.ReadAllText(Path.Combine(root,"player-bridge.js"),System.Text.Encoding.UTF8);
            await AwaitPlaylistReadAsync(core.AddScriptToExecuteOnDocumentCreatedAsync("window.SunoMiniPlaylistProbeOnly = true;\n"+script),cancellation);
            NavigatePlaylistFresh(core,url);
            await AwaitPlaylistReadAsync(loaded.Task,cancellation);
            if(!loaded.Task.Result)return null;

            string previous=null;
            while(isCurrent()) {
                var read=core.ExecuteScriptAsync("window.SunoMiniPlaylistProbe?.() ?? null");
                await AwaitPlaylistReadAsync(read,cancellation);
                string value=read.Result;
                if(value!="null"&&value==previous&&IsCompletePlaylistRead(value,url))return value;
                previous=value;
                await Task.Delay(350,cancellation);
            }
            return null;
        }
    }

    static async Task AwaitPlaylistReadAsync(Task operation, CancellationToken cancellation) {
        var cancelled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using(cancellation.Register(()=>cancelled.TrySetResult(true))) {
            if(await Task.WhenAny(operation,cancelled.Task)!=operation) {
                ObservePlaylistOperationFault(operation);
                cancellation.ThrowIfCancellationRequested();
            }
            await operation;
        }
    }

    static void ObservePlaylistOperationFault(Task operation) {
        operation.ContinueWith(task=>System.Diagnostics.Trace.WriteLine(task.Exception),TaskContinuationOptions.OnlyOnFaulted);
    }

    bool IsCompletePlaylistRead(string payload, string url) {
        var read=json.Deserialize<PlaylistRead>(payload);
        if(read==null||NormalizeUrl(read.url)!=url||String.IsNullOrWhiteSpace(read.title)||read.tracks==null)return false;
        var unique=new HashSet<Guid>();
        foreach(var track in read.tracks) {
            Guid id;
            if(track==null||String.IsNullOrWhiteSpace(track.title)||!Guid.TryParseExact(track.id,"D",out id)||id==Guid.Empty||!unique.Add(id))return false;
        }
        return true;
    }

    void NavigatePlaylistFresh(CoreWebView2 core, string url) {
        var request=playbackEnvironment.CreateWebResourceRequest(url,"GET",null,"Cache-Control: no-cache\r\nPragma: no-cache");
        core.NavigateWithWebResourceRequest(request);
    }

    async Task ApplyDeferredPlaylistTransitionAsync(Snapshot snapshot) {
        if(closing||switching||!documentReady||playlists.SelectedItem==null) return;
        string url=playlists.SelectedItem.Url;
        int navigation=navigationVersion, document=documentVersion;
        if(deferredPlaylistTrack!=null) {
            var pending=deferredPlaylistTrack;
            if(!SelectedPlaylistMatches(pending.Url,pending.Navigation))deferredPlaylistTrack=null;
            else if(snapshot.track!=null&&snapshot.track.playing)deferredPlaylistTrack=null;
            else {
                string result=await web.CoreWebView2.ExecuteScriptAsync("window.SunoMini?.resumeDeferredPlaylistTrack("+pending.Payload+") ?? 'waiting'");
                if(!SelectedPlaylistMatches(url,navigation)||documentVersion!=document||deferredPlaylistTrack!=pending)return;
                if(result=="\"waiting\"")return;
                if(result=="\"started\"")deferredPlaylistTrack=null;
                else await FinishDeferredPlaylistFailureAsync(pending);
                return;
            }
        }
        if(String.IsNullOrEmpty(snapshot.deferredPlaylistTrackId))return;
        string payload=await web.CoreWebView2.ExecuteScriptAsync("window.SunoMini?.exportDeferredPlaylistTrack("+
            json.Serialize(snapshot.deferredPlaylistTrackId)+","+json.Serialize(snapshot.queueToken)+")");
        if(payload=="null"||!SelectedPlaylistMatches(url,navigation)||documentVersion!=document)return;
        deferredPlaylistTrack=new DeferredPlaylistTrack(payload,url,navigation+1);
        ObservePlaylistOperationFault(WatchDeferredPlaylistTransitionAsync(deferredPlaylistTrack));
        await NavigateSelectedCore(true);
    }

    async Task WatchDeferredPlaylistTransitionAsync(DeferredPlaylistTrack pending) {
        try {
            await Task.Delay(TimeSpan.FromSeconds(22),windowLifetime.Token);
            await FinishDeferredPlaylistFailureAsync(pending);
        } catch(OperationCanceledException) {}
    }

    async Task FinishDeferredPlaylistFailureAsync(DeferredPlaylistTrack pending) {
        if(deferredPlaylistTrack!=pending)return;
        deferredPlaylistTrack=null;
        if(!SelectedPlaylistMatches(pending.Url,pending.Navigation))return;
        if(documentReady) {
            try {await web.CoreWebView2.ExecuteScriptAsync("window.SunoMini?.restoreDeferredPlaylistQueue("+pending.Payload+")");}
            catch(Exception ex) {
                if(!(ex is InvalidOperationException||ex is COMException))throw;
            }
        }
        if(SelectedPlaylistMatches(pending.Url,pending.Navigation))
            ShowStatusFeedback("更新後の曲を読み込めませんでした。再生をやり直すか、曲一覧を更新してください。",muted);
    }
}
