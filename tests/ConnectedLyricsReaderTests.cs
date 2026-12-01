using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

static class ConnectedLyricsReaderTests {
    static void Check(bool condition,string note) {if(!condition)throw new Exception(note);}

    static string Words(string id) {
        return "{\"audio_id\":\""+id+"\",\"status\":\"complete\",\"words\":[{\"word\":\"line\",\"success\":true,\"start_s\":1,\"end_s\":2}]}";
    }

    public static void Main() {
        string first=Guid.NewGuid().ToString(),second=Guid.NewGuid().ToString();
        var requests=new List<TaskCompletionSource<McpLyricFetch>>();
        var tokens=new List<CancellationToken>();
        var reader=new ConnectedLyricsReader((id,token)=>{
            var work=new TaskCompletionSource<McpLyricFetch>();requests.Add(work);tokens.Add(token);return work.Task;
        });
        Check(reader.Find(first)==null&&requests.Count==1,"first read");
        reader.Find(first);
        Check(requests.Count==1,"one request per song");
        reader.Find(second);
        Check(tokens[0].IsCancellationRequested&&requests.Count==2,"track switch cancels interest");
        requests[0].SetResult(new McpLyricFetch("complete",Words(first)));
        Check(reader.Find(second)==null&&requests.Count==2,"late previous response ignored");
        requests[1].SetResult(new McpLyricFetch("complete",Words(second)));
        Check(reader.Find(second)[0].start==1,"measured data delivered");
        reader.Find(first);
        reader.Clear();
        Check(tokens[2].IsCancellationRequested,"revocation cancels current request");
        requests[2].SetResult(new McpLyricFetch("complete",Words(first)));
        Check(reader.Find(first)==null&&requests.Count==4,"revoked reply discarded");
        requests[3].SetResult(new McpLyricFetch("unavailable"));
        reader.Find(second);reader.Find(first);
        Check(requests.Count==5&&reader.Status=="unavailable","terminal unavailable survives track changes");
        reader.Clear();
        reader.Find(first);requests[5].SetResult(new McpLyricFetch("processing"));
        Check(reader.Find(first)==null&&requests.Count==6,"processing backs off");
        reader.Clear();
        const string baseline="line",latest="updated";
        reader.Find(first);
        requests[6].SetResult(new McpLyricFetch("complete",Words(first)));
        int revision=reader.RevisionFor(first);
        reader.Retry(first);
        Check(requests.Count==8&&reader.Find(first)[0].text==baseline&&reader.Status=="processing",
            "retry starts fresh without removing the current track's accepted lines");
        requests[7].SetResult(new McpLyricFetch("unavailable"));
        Check(reader.Find(first)[0].text==baseline&&reader.RevisionFor(first)==revision&&reader.Status=="unavailable",
            "an empty retry preserves the current timing and reports the miss");
        reader.Retry(first);
        requests[8].SetResult(new McpLyricFetch("complete",Words(first).Replace(baseline,latest)));
        Check(reader.Find(first)[0].text==latest&&reader.RevisionFor(first)>revision&&reader.Status=="complete",
            "fresh same-song timing replaces the old result");
        reader.Retry(first);
        reader.Find(second);
        requests[9].SetResult(new McpLyricFetch("complete",Words(first).Replace(baseline,"late")));
        Check(tokens[9].IsCancellationRequested&&reader.Find(first)[0].text==latest,
            "a late same-song retry cannot overwrite that track after a song change");
        Console.WriteLine("PASS track changes, revocation, terminal negative cache, backoff and same-song retry retention");
    }
}
