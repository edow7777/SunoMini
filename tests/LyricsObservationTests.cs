using System;
using System.Web.Script.Serialization;
static class LyricsObservationTests {
    static int count;
    static void Check(bool pass,string name){if(!pass)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
    static int Main(){try{
        const string id="11111111-2222-3333-4444-555555555555";
        string url="https://studio-api-prod.suno.com/api/gen/"+id+"/aligned_lyrics/v2/";
        var log=new LyricsObservationLog();var json=new JavaScriptSerializer();
        Check(json.Serialize(log.Snapshot(id)).Contains("AwaitingResponse"),"no event is distinct from a response-processing failure");
        var entry=log.Observe(url,200);Check(entry!=null&&entry.knownRoute&&entry.responses==1&&entry.lastHttpStatus==200,"matching native response arrival is recorded");
        Check(entry.stage=="ResponseReceived","response arrival is separate from accepted lyrics");
        var next=log.Observe(url,404);Check(next.responses==2&&next.lastHttpStatus==404,"native HTTP result is retained without body");
        Check(!Object.ReferenceEquals(next,entry),"overlapping requests have separate response observation records");
        entry.alignedLyricRows=99;Check(!json.Serialize(log.Snapshot(id)).Contains("99"),"late processing of an old response cannot replace latest diagnostic metadata");
        string metadata=json.Serialize(log.Snapshot(id));Check(!metadata.Contains(id)&&!metadata.Contains("http"),"diagnostic snapshot contains no song IDs or URLs");
        log.Observe(url+"?token=synthetic-private&cookie=synthetic-private",200);Check(!json.Serialize(log.Snapshot(id)).Contains("synthetic-private"),"query authentication material is neither inspected nor exported");
        Check(log.Observe(url.Replace("studio-api-prod.suno.com","evil.example"),200)==null,"unrelated host ignored");
        // Four Observe calls above: three accepted API-host responses and one excluded host.
        // An excluded host must increment the WebView total exactly once, without incrementing the API total.
        var totals=(System.Collections.Generic.Dictionary<string,object>)json.DeserializeObject(json.Serialize(log.Snapshot(id)));
        Check(Convert.ToInt32(totals["webResponseCount"])==4&&Convert.ToInt32(totals["apiResponseCount"])==3,"WebView callback arrival counts each response once, including excluded hosts, without changing the API count");
        Check(log.Observe(url.Replace("https:","http:"),200)==null,"non-TLS traffic ignored");
        Check(log.Observe(url.Replace("studio-api-prod.suno.com","user@studio-api-prod.suno.com"),200)==null,"userinfo URI ignored");
        var unknown=log.Observe(url.Replace("/v2/","/v3/"),200);Check(unknown!=null&&!unknown.knownRoute&&unknown.stage=="UnsupportedRoute","different native lyric route is diagnosed without fetching or parsing it");
        Check(json.Serialize(log.Snapshot("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")).Contains("AwaitingResponse"),"previous song events do not appear as current song events");
        log.Reset();Check(log.CachedSongCount==0&&json.Serialize(log.Snapshot(id)).Contains("\"apiResponseCount\":0"),"navigation reset clears prior document observations");
        for(int i=0;i<40;i++)log.Observe("https://studio-api-prod.suno.com/api/gen/00000000-0000-4000-8000-"+i.ToString("D12")+"/aligned_lyrics/v2/",200);
        Check(log.CachedSongCount==24,"diagnostic cache is bounded to 24 songs");
        log.Reset();log.Observe(url,200);
        log.Observe(url.Replace("/v2/","/v3/")+"?token=synthetic-private&cookie=synthetic-private",404);
        metadata=json.Serialize(log.Snapshot(id));
        Check(metadata.Contains("/api/gen/{id}/aligned_lyrics/v3/")&&metadata.Contains("\"httpStatus\":404"),"unsupported version retains only the safe route template and HTTP outcome");
        Check(metadata.Contains("\"matchesCurrentSong\":true")&&!metadata.Contains(id)&&!metadata.Contains("synthetic-private"),"unknown route relates to the song without exposing IDs or query secrets");
        Check(json.Serialize(log.Snapshot("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")).Contains("\"matchesCurrentSong\":false"),"a different song is distinct from the observed route");
        log.BeginDocument();metadata=json.Serialize(log.Snapshot(id,"last-observed"));
        Check(metadata.Contains("\"webResponseCount\":2")&&metadata.Contains("\"apiResponseCount\":2")&&metadata.Contains("\"otherLyricRouteCount\":1"),"navigation preserves session cumulative counters");
        Check(log.CachedSongCount==0&&metadata.Contains("AwaitingResponse")&&metadata.Contains("last-observed")&&metadata.Contains("aligned_lyrics/v3"),"new document clears processing state while retaining route evidence and explicit song context");
        log.Observe(url.Replace("studio-api-prod.suno.com","studio-api.prod.suno.com"),200);
        Check(json.Serialize(log.Snapshot(id)).Contains("studio-api.prod.suno.com"),"observed alternative SUNO API host is visible without sending a request");
        log.Observe("https://studio-api-prod.suno.com/api/lyrics/synthetic-private/?secret=synthetic-private",403);
        metadata=json.Serialize(log.Snapshot(null));
        Check(metadata.Contains("/api/lyrics/{segment}/")&&metadata.Contains("\"matchesCurrentSong\":null")&&!metadata.Contains("synthetic-private"),"unknown path values are masked and missing song association stays unknown");
        log.Observe(url.Replace("studio-api-prod.suno.com","studio-api-synthetic-private.suno.com").Replace("/v2/","/v3/"),200);
        Check(!json.Serialize(log.Snapshot(id)).Contains("synthetic-private"),"arbitrary subdomain values are masked");
        for(int i=0;i<20;i++)log.Observe(url.Replace("/v2/","/v3/"),200+i);
        var bounded=(System.Collections.Generic.Dictionary<string,object>)json.DeserializeObject(json.Serialize(log.Snapshot(id)));
        Check(((object[])bounded["unknownRoutes"]).Length==16,"safe unknown-route evidence is bounded to 16 classifications");
        log.Reset();System.Threading.Tasks.Parallel.For(0,100,i=>{log.Observe(url,200);new JavaScriptSerializer().Serialize(log.Snapshot(id));});
        Check(json.Serialize(log.Snapshot(id)).Contains("\"webResponseCount\":100"),"HTTP reads and response callbacks safely share the synchronized ledger");
        var proxyLog=new LyricsObservationLog();
        string proxy="https://suno.com/a/api/gen/"+id+"/aligned_lyrics/v2/";
        var proxyEntry=proxyLog.Observe(proxy,200);
        Check(proxyEntry!=null&&proxyEntry.knownRoute,"same-origin proxy response is counted as a known lyric route");
        proxyLog.Observe(proxy.Replace("/v2/","/v3/")+"?token=synthetic-private",404);
        string proxyMetadata=json.Serialize(proxyLog.Snapshot(id));
        Check(proxyMetadata.Contains("suno.com")&&proxyMetadata.Contains("/a/api/gen/{id}/aligned_lyrics/v3/"),"proxy diagnostics retain the approved host and masked path");
        Check(!proxyMetadata.Contains(id)&&!proxyMetadata.Contains("synthetic-private"),"proxy diagnostic metadata excludes IDs and query values");
        Check(proxyLog.Observe(proxy.Replace("/a/api/","/api/"),200)==null&&proxyLog.Observe(proxy.Replace("suno.com","www.suno.com"),200)==null,"same-origin paths and aliases outside the approved proxy are excluded");
        Console.WriteLine("Lyrics observations: "+count+" PASS");return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
