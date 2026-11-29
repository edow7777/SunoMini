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
        Console.WriteLine("PASS track changes, revocation, terminal negative cache and backoff");
    }
}
