using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

// Called on the form's UI thread. One track owns the active request. A late
// reply cannot publish after a seek to another song, disconnect, or opt-out.
internal sealed class ConnectedLyricsReader {
    sealed class Result {
        internal readonly LyricLine[] Lines;
        internal readonly int Revision;
        internal Result(LyricLine[] lines,int revision) {Lines=lines;Revision=revision;}
    }

    readonly Func<string,CancellationToken,Task<McpLyricFetch>> fetch;
    readonly Dictionary<string,Result> finished=new Dictionary<string,Result>();
    readonly Queue<string> order=new Queue<string>();
    readonly Stopwatch clock=Stopwatch.StartNew();
    CancellationTokenSource request;
    string songId;
    long retryAt;
    int retries,revision;
    internal string Status { get; private set; }

    internal ConnectedLyricsReader(Func<string,CancellationToken,Task<McpLyricFetch>> fetch) { this.fetch=fetch; }

    internal LyricLine[] Find(string id) {
        if(id!=songId) {
            CancelRequest();
            songId=id;retryAt=0;retries=0;Status=null;
            Result cached;
            if(id!=null&&finished.TryGetValue(id,out cached))
                Status=cached.Lines==null?"unavailable":"complete";
        }
        if(id==null)return null;
        Result result;
        if(!finished.TryGetValue(id,out result)&&request==null&&clock.ElapsedMilliseconds>=retryAt) {
            Start(id);
            finished.TryGetValue(id,out result);
        }
        return result==null?null:result.Lines;
    }

    internal int RevisionFor(string id) {
        Result result;
        return id!=null&&finished.TryGetValue(id,out result)?result.Revision:0;
    }

    internal void Retry(string id) {
        if(id==null)return;
        CancelRequest();
        songId=id;retryAt=0;retries=0;
        Start(id);
    }

    void Start(string id) {
        request=new CancellationTokenSource();
        Read(id,request);
    }

    async void Read(string id,CancellationTokenSource owner) {
        Status="processing";
        try {
            var result=await fetch(id,owner.Token);
            if(owner!=request||owner.IsCancellationRequested)return;
            Status=result.Status;
            if(Status=="complete"||Status=="unavailable") {
                var lines=Status=="complete"?LyricsResponse.LocalPayload(result.Json,id):null;
                if(Status=="complete"&&lines==null) {
                    // Official transport validates a truly empty instrumental.
                    // Treat it as having no timed lines for this session.
                    Status="unavailable";
                }
                Result previous;
                if(!finished.TryGetValue(id,out previous)) {
                    if(order.Count>=64)finished.Remove(order.Dequeue());
                    order.Enqueue(id);
                }
                if(lines!=null)finished[id]=new Result(lines,++revision);
                else if(previous==null)finished[id]=new Result(null,0);
            } else if(Status=="unauthorized"||Status=="insufficient-scope"||Status=="not-found"||Status=="error")retryAt=long.MaxValue;
            else ScheduleRetry();
        } catch(OperationCanceledException) {
            if(owner==request) {Status="transient";ScheduleRetry();}
        } catch(Exception) {
            if(owner==request) {Status="transient";ScheduleRetry();}
        } finally {
            if(owner==request)request=null;
            owner.Dispose();
        }
    }

    void ScheduleRetry() {
        retries=Math.Min(retries+1,4);
        retryAt=clock.ElapsedMilliseconds+(15000L<<(retries-1));
    }

    void CancelRequest() {
        var active=request;request=null;
        if(active!=null)active.Cancel();
    }

    internal void Clear() {
        CancelRequest();songId=null;Status=null;retryAt=0;retries=0;order.Clear();finished.Clear();
    }
}
