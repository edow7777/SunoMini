using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

[assembly: System.Reflection.AssemblyVersion(Program.BinaryVersion)]
[assembly: System.Reflection.AssemblyFileVersion(Program.BinaryVersion)]
[assembly: System.Reflection.AssemblyInformationalVersion(Program.ReleaseVersion)]
[assembly: System.Reflection.AssemblyProduct("SunoMini")]

public class PlaylistEntry {
    public string Name { get; set; }
    public string Url { get; set; }
    public override string ToString() { return Name; }
}
public class Track {
    public bool enabled { get; set; }
    public Track() { enabled = true; }
    public string id { get; set; }
    public string title { get; set; }
    public string artist { get; set; }
    public string cover { get; set; }
    public bool playing { get; set; }
    public double position { get; set; }
    public long positionObservedAt { get; set; }
    public double positionRate { get; set; }
    public double duration { get; set; }
    public TrackMedia media { get; set; }
    internal Track WithMedia(TrackMedia value) { var copy=(Track)MemberwiseClone();copy.media=value;return copy; }
}
public class LyricWord { public string text {get;set;} public double start {get;set;} public double end {get;set;} }
public class LyricLine { public string text {get;set;} public double start {get;set;} public double? end {get;set;} public LyricWord[] words {get;set;} }
public class TrackMedia {
    public string id {get;set;} public string video {get;set;} public string image {get;set;}
    public string coverStatus {get;set;} public string lyricsStatus {get;set;} public int lyricsHttpStatus {get;set;} public LyricLine[] lines {get;set;}
    public string lyricsSource {get;set;}
    public int lyricsRevision {get;set;}
    public string publicLyrics {get;set;}
    internal TrackMedia WithTrackId(string trackId) {
        var copy=(TrackMedia)MemberwiseClone();
        copy.id=trackId;
        return copy;
    }
    internal TrackMedia WithLocalLyrics(string trackId,LyricLine[] value,string source) {
        var copy=WithTrackId(trackId);
        copy.lines=value;copy.lyricsStatus="ready";copy.lyricsSource=source;copy.lyricsHttpStatus=0;
        return copy;
    }
    internal TrackMedia WithConnectionStatus(string trackId,string status) {
        var copy=WithTrackId(trackId);
        copy.lyricsStatus="mcp-"+status;
        return copy;
    }
}
public enum LyricsObserverStage { AwaitingResponse, ResponseReceived, UnsupportedRoute, HttpFailure, BridgeUnavailable, ReadingContent, EmptyContent, OversizedContent, UnsupportedPayload, ContentReadFailed, DocumentChanged, BridgeRejected, Accepted, BridgeCallFailed }
public sealed class LyricsObserverMetrics {
    public int responses {get;set;} public int lastHttpStatus {get;set;}
    public bool knownRoute {get;set;} public bool bridgeAvailable {get;set;}
    public int alignedLyricRows {get;set;} public int alignedWordRows {get;set;}
    internal LyricsObserverStage Stage=LyricsObserverStage.AwaitingResponse;
    public string stage {get{return Stage.ToString();}}
}
// Response metadata only: no URLs, IDs, headers, body, or exception text leave this ledger.
public sealed class LyricsObservationLog {
    sealed class UnknownRoute {
        public string host,pathTemplate;public int httpStatus,count;public string[] lastIds;
    }
    readonly object gate=new object();
    readonly Dictionary<string,LyricsObserverMetrics> songs=new Dictionary<string,LyricsObserverMetrics>();
    readonly Queue<string> order=new Queue<string>();
    readonly Dictionary<string,UnknownRoute> unknownRoutes=new Dictionary<string,UnknownRoute>();
    readonly Queue<string> unknownOrder=new Queue<string>();
    int webResponses,apiResponses,otherLyrics,documents;
    public int CachedSongCount {get{lock(gate)return songs.Count;}}
    static string SafeHost(string host) {
        if(host=="suno.com")return host;
        // Only fixed environment labels survive; arbitrary subdomain text is never exported.
        return System.Text.RegularExpressions.Regex.IsMatch(host,@"^studio-api(?:[-.](?:prod|production|dev|staging|test))*\.suno\.com$")?host:"studio-api-{host}.suno.com";
    }
    static string PathTemplate(Uri uri) {
        var literals=new HashSet<string>{"a","api","gen","song","songs","clip","clips","lyrics","lyric","aligned_lyrics","aligned_words","timing","timings","timestamps","alignment","status","sync"};
        var parts=new List<string>();int count=0;
        foreach(string part in uri.AbsolutePath.Split('/')) {
            if(part.Length==0)continue;
            if(count++==16){parts.Add("{rest}");break;}
            Guid id;
            parts.Add(Guid.TryParse(part,out id)?"{id}":literals.Contains(part)||System.Text.RegularExpressions.Regex.IsMatch(part,@"^v\d{1,2}$")?part:"{segment}");
        }
        return "/"+String.Join("/",parts)+"/";
    }
    static Uri ApiUri(string value) {
        Uri uri;
        return Uri.TryCreate(value,UriKind.Absolute,out uri)&&uri.Scheme=="https"&&uri.IsDefaultPort&&uri.UserInfo==""&&
            ((uri.Host=="suno.com"&&uri.AbsolutePath.StartsWith("/a/api/",StringComparison.Ordinal))||
            (uri.Host.StartsWith("studio-api",StringComparison.OrdinalIgnoreCase)&&uri.Host.EndsWith(".suno.com",StringComparison.OrdinalIgnoreCase)))?uri:null;
    }
    public LyricsObserverMetrics Observe(string url,int code) {
      lock(gate) {
        webResponses=Math.Min(999999,webResponses+1);
        Uri uri=ApiUri(url);if(uri==null)return null;
        apiResponses=Math.Min(999999,apiResponses+1);
        string id=LyricsResponse.SongId(url);bool known=id!=null;
        if(!known) {
            if(uri.AbsolutePath.IndexOf("lyric",StringComparison.OrdinalIgnoreCase)<0)return null;
            otherLyrics=Math.Min(999999,otherLyrics+1);
            var ids=new List<string>();
            foreach(string part in uri.AbsolutePath.Split('/')) {Guid value;if(part.Length==36&&Guid.TryParse(part,out value)&&ids.Count<8)ids.Add(value.ToString());}
            string host=SafeHost(uri.Host),template=PathTemplate(uri);int http=code>=0&&code<=599?code:0;
            string key=host+template+" "+http;UnknownRoute route;
            if(!unknownRoutes.TryGetValue(key,out route)) {
                route=new UnknownRoute{host=host,pathTemplate=template,httpStatus=http};unknownRoutes[key]=route;unknownOrder.Enqueue(key);
                while(unknownOrder.Count>16)unknownRoutes.Remove(unknownOrder.Dequeue());
            }
            route.count=Math.Min(999999,route.count+1);route.lastIds=ids.ToArray();
            if(ids.Count>0)id=ids[0];
            if(id==null)return null;
        }
        LyricsObserverMetrics previous;
        bool exists=songs.TryGetValue(id,out previous);
        LyricsObserverMetrics record=new LyricsObserverMetrics();
        if(!exists) {
            order.Enqueue(id);
            songs[id]=record;
            while(order.Count>24)songs.Remove(order.Dequeue());
        }
        else songs[id]=record;
        record.responses=Math.Min(999999,(exists?previous.responses:0)+1);record.lastHttpStatus=code>=0&&code<=599?code:0;
        record.knownRoute=known;record.Stage=known?LyricsObserverStage.ResponseReceived:LyricsObserverStage.UnsupportedRoute;
        return record;
      }
    }
    public object Snapshot(string id) {return Snapshot(id,"current");}
    public object Snapshot(string id,string context) {
      lock(gate) {
        LyricsObserverMetrics record;Guid value;
        bool valid=Guid.TryParse(id,out value);
        if(!valid||!songs.TryGetValue(value.ToString(),out record))record=new LyricsObserverMetrics();
        string normalized=valid?value.ToString():null;
        var routes=unknownOrder.Select(key=>unknownRoutes[key]).Select(route=>new {
            host=route.host,pathTemplate=route.pathTemplate,httpStatus=route.httpStatus,count=route.count,
            matchesCurrentSong=valid&&route.lastIds.Length>0?(bool?)route.lastIds.Contains(normalized):null
        }).ToArray();
        return new {webResponseCount=webResponses,apiResponseCount=apiResponses,otherLyricRouteCount=otherLyrics,documentCount=documents,
            songContext=!valid?"none":context=="last-observed"?"last-observed":"current",unknownRoutes=routes,
            currentSong=new {responses=record.responses,lastHttpStatus=record.lastHttpStatus,knownRoute=record.knownRoute,bridgeAvailable=record.bridgeAvailable,
                alignedLyricRows=record.alignedLyricRows,alignedWordRows=record.alignedWordRows,stage=record.stage}};
      }
    }
    public void BeginDocument(){lock(gate){songs.Clear();order.Clear();documents=Math.Min(999999,documents+1);}}
    public void Reset(){lock(gate){songs.Clear();order.Clear();unknownRoutes.Clear();unknownOrder.Clear();webResponses=apiResponses=otherLyrics=documents=0;}}
}
// A response-only compatibility bridge. Never inspect request headers or export
// the raw response: only measured lyric text/times cross into the SUNO document.
public static class LyricsResponse {
    public static string SongId(string value) {
        Uri uri; Guid id;
        if(!Uri.TryCreate(value,UriKind.Absolute,out uri)||uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo!="")return null;
        string path=uri.AbsolutePath;
        if(uri.Host=="suno.com"&&path.StartsWith("/a/api/",StringComparison.Ordinal))path=path.Substring(2);
        else if(uri.Host!="studio-api-prod.suno.com")return null;
        string[] p=path.TrimEnd('/').Split('/');
        if((p.Length!=5&&p.Length!=6)||p[1]!="api"||p[2]!="gen"||p[4]!="aligned_lyrics"||(p.Length==6&&p[5]!="v2")||p[3].Length!=36||!Guid.TryParse(p[3],out id))return null;
        return id.ToString();
    }
    static object[] Rows(object value) {return value as object[]??new object[0];}
    static Dictionary<string,object> Row(object value) {return value as Dictionary<string,object>;}
    static object Value(Dictionary<string,object> row,string key) {object result;return row!=null&&row.TryGetValue(key,out result)?result:null;}
    static string Text(object value,int limit) {string s=value as string;return s==null?null:s.Substring(0,Math.Min(s.Length,limit));}
    static bool Number(object value,out double result) {
        result=0;if(!(value is double||value is int||value is long||value is decimal))return false;
        result=Convert.ToDouble(value);return !Double.IsNaN(result)&&!Double.IsInfinity(result);
    }
    static Dictionary<string,object> Timed(object value,string textKey,int limit) {
        var row=Row(value);double start,end;string text=Text(Value(row,textKey),limit);
        if(text==null||!Number(Value(row,"start_s"),out start)||!Number(Value(row,"end_s"),out end)||start<0||end<=start||end>86400)return null;
        return new Dictionary<string,object>{{textKey,text},{"start_s",start},{"end_s",end}};
    }
    static Dictionary<string,object> TimedSectionLine(List<object> words) {
        var text=new StringBuilder();
        double? start=null;
        double end=0;
        foreach(Dictionary<string,object> word in words) {
            string token=(string)word["text"];
            text.Append(token);
            if(String.IsNullOrWhiteSpace(token))continue;
            if(!start.HasValue)start=(double)word["start_s"];
            end=(double)word["end_s"];
        }
        if(!start.HasValue||end<=start.Value)return null;
        string line=text.ToString().Trim();
        if(line.Length>500)return null;
        return new Dictionary<string,object>{{"text",line},{"start_s",start.Value},{"end_s",end}};
    }
    public static Dictionary<string,object> Payload(string body,string id) {
        if(body==null||body.Length>2000000)return null;
        Dictionary<string,object> data;
        try {data=Row(new JavaScriptSerializer{MaxJsonLength=2000000}.DeserializeObject(body));}catch{return null;}
        if(data==null)return null;
        foreach(string key in new[]{"clip_id","song_id"}) {
            object value=Value(data,key);
            if(value!=null&&!String.Equals(value as string,id,StringComparison.OrdinalIgnoreCase))return null;
        }
        var safe=new Dictionary<string,object>();
        if(Value(data,"aligned_lyrics") is object[]) {
            var lines=new List<object>();
            foreach(object value in Rows(Value(data,"aligned_lyrics")).Take(2000)) {
                var row=Row(value);if(row==null)continue;
                var line=Timed(row,"text",500);
                var tokens=Rows(Value(row,"words"));
                // The current v2 response times the words instead of the line.
                if(line==null&&(!row.ContainsKey("section")||row.ContainsKey("start_s")||row.ContainsKey("end_s")||tokens.Length>300))continue;
                var words=new List<object>();
                foreach(object word in tokens.Take(300)) {
                    var wordRow=Row(word);
                    var timed=Timed(wordRow,"text",200);
                    if(timed!=null&&(line!=null||((string)Value(wordRow,"text")).Length<=200))words.Add(timed);
                }
                if(line==null&&words.Count==tokens.Length)line=TimedSectionLine(words);
                if(line==null)continue;
                line["words"]=words;lines.Add(line);
            }
            safe["aligned_lyrics"]=lines;
        }
        if(Value(data,"aligned_words") is object[]) {
            var words=new List<object>();
            foreach(object value in Rows(Value(data,"aligned_words")).Take(10000)) {
                var word=Timed(value,"word",200);if(word==null)continue;
                if(Object.Equals(Value(Row(value),"success"),false))word["success"]=false;
                words.Add(word);
            }
            safe["aligned_words"]=words;
        }
        return safe.Count==0?null:safe;
    }

    internal const int LocalPayloadLimit=1024*1024;
    static readonly System.Text.RegularExpressions.Regex SectionLine=new System.Text.RegularExpressions.Regex(@"^\[[^\[\]]*\](?:\s*\[[^\[\]]*\])*$");

    static bool SungText(string text) {return text.Any(c=>!Char.IsWhiteSpace(c)&&!Char.IsPunctuation(c)&&!Char.IsControl(c));}

    static void FinishLine(List<LyricLine> lines,StringBuilder text,List<LyricWord> words) {
        string display=text.ToString();
        if(words.Count>0&&!SectionLine.IsMatch(display.Trim()))
            lines.Add(new LyricLine{text=display,start=words.Min(w=>w.start),end=words.Max(w=>w.end),words=words.ToArray()});
        text.Clear();words.Clear();
    }

    internal static LyricLine[] LocalPayload(string body,string id) {
        if(body.Length>LocalPayloadLimit)return null;
        var data=Row(new JavaScriptSerializer{MaxJsonLength=LocalPayloadLimit,RecursionLimit=12}.DeserializeObject(body));
        if(!String.Equals(Value(data,"audio_id") as string,id,StringComparison.OrdinalIgnoreCase)||!Object.Equals(Value(data,"status"),"complete"))return null;
        var rows=Rows(Value(data,"words"));
        if(rows.Length>10000)return null;
        var lines=new List<LyricLine>();
        var text=new StringBuilder();var words=new List<LyricWord>();
        int chars=0;
        foreach(object value in rows) {
            var row=Row(value);
            var token=Value(row,"word") as string;
            if(token==null)continue;
            chars+=token.Length;
            if(token.Length>500||chars>50000)return null;
            string[] parts=token.Replace("\r\n","\n").Replace('\r','\n').Split('\n');
            double start=0,end=0;
            // A token spanning several sung lines has no individual measurement for each part.
            bool measured=Object.Equals(Value(row,"success"),true)&&parts.Count(SungText)==1&&
                Number(Value(row,"start_s"),out start)&&Number(Value(row,"end_s"),out end)&&start>=0&&end>start&&end<=86400;
            for(int i=0;i<parts.Length;i++) {
                if(i>0)FinishLine(lines,text,words);
                string part=parts[i];
                text.Append(part);
                if(measured&&SungText(part))words.Add(new LyricWord{text=part,start=start,end=end});
                if(text.Length>500||words.Count>300||lines.Count>2000)return null;
            }
        }
        FinishLine(lines,text,words);
        return lines.Count==0||lines.Count>2000?null:lines.OrderBy(line=>line.start).ToArray();
    }
}

// Polling stays on the UI thread. File I/O and parsing use at most one worker,
// and a result for an old track or consent is discarded before publication.
sealed class LocalLyricsStore {
    internal const string LrcSource="local-lrc";
    internal const string McpSource="suno-mcp";
    internal const string SharedLrcSource="shared-lrc";
    const int LrcLimit=256*1024, LastMillisecond=86400000;
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    static readonly System.Text.RegularExpressions.Regex Stamp=new System.Text.RegularExpressions.Regex(
        @"\G\[([0-9]{1,4}):([0-5][0-9])(?:[.:]([0-9]{1,3}))?\]");
    static readonly System.Text.RegularExpressions.Regex Metadata=new System.Text.RegularExpressions.Regex(
        @"^\[([a-zA-Z][a-zA-Z0-9_-]{0,15}):([^\[\]]*)\]$");
    static readonly LyricWord[] NoMeasuredWords=new LyricWord[0];

    internal sealed class Timeline {
        internal readonly string Source;
        internal readonly LyricLine[] Lines;
        internal readonly DateTime WrittenAt;
        internal readonly long Length;
        internal Timeline(string source,LyricLine[] lines,DateTime writtenAt,long length) {
            Source=source;Lines=lines;WrittenAt=writtenAt;Length=length;
        }
    }

    readonly string directory,sharedDirectory;
    readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
    Task<Timeline> pending;
    string songId,pendingId;
    long retryAt;
    bool checkedCurrent;
    Timeline timeline;

    public LocalLyricsStore(string data,string root) {
        directory=Path.Combine(data,"suno-lyrics");
        sharedDirectory=Path.Combine(root,"shared-lyrics");
    }

    public bool HasChecked(string id) {return id!=null&&id==songId&&checkedCurrent;}
    public Timeline Find(string id) {
        if(id!=songId) {Clear();songId=id;}
        if(pending!=null&&pending.IsCompleted) {
            if(id!=null&&id==pendingId) {
                checkedCurrent=true;
                if(pending.Status==TaskStatus.RanToCompletion)timeline=pending.Result;
            }
            pending=null;pendingId=null;
        }
        if(id!=null&&pending==null&&clock.ElapsedMilliseconds>=retryAt) {
            retryAt=clock.ElapsedMilliseconds+5000;
            pendingId=id;
            var cached=timeline;
            pending=Task.Run(()=>Load(id,cached));
        }
        return timeline;
    }

    public void Clear() {songId=null;pendingId=null;retryAt=0;timeline=null;checkedCurrent=false;}

    Timeline Load(string id,Timeline cached) {
        return ReadFile(Path.Combine(directory,id+".lrc"),LrcSource,LrcLimit,cached,ParseLrc) ??
            ReadFile(Path.Combine(directory,id+".json"),McpSource,LyricsResponse.LocalPayloadLimit,cached,
                body=>LyricsResponse.LocalPayload(body,id)) ??
            ReadFile(Path.Combine(sharedDirectory,id+".lrc"),SharedLrcSource,LrcLimit,cached,ParseLrc);
    }

    static Timeline ReadFile(string path,string source,int limit,Timeline cached,Func<string,LyricLine[]> parse) {
        try {
            var info=new FileInfo(path);
            if(!info.Exists)return null;
            long length=info.Length;
            DateTime modified=info.LastWriteTimeUtc;
            if(length<1||length>limit)return null;
            if(cached!=null&&cached.Source==source&&cached.Length==length&&cached.WrittenAt==modified)return cached;
            var bytes=new byte[(int)length];
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) {
                if(file.Length!=length)return null;
                int offset=0;
                while(offset<bytes.Length) {
                    int count=file.Read(bytes,offset,bytes.Length-offset);
                    if(count==0)return null;
                    offset+=count;
                }
                if(file.ReadByte()!=-1)return null;
            }
            if(File.GetLastWriteTimeUtc(path)!=modified)return null;
            var lines=parse(Utf8.GetString(bytes).TrimStart('\uFEFF'));
            return lines==null?null:new Timeline(source,lines,modified,length);
        } catch(IOException) {return null;}
          catch(UnauthorizedAccessException) {return null;}
          catch(ArgumentException) {return null;}
          catch(InvalidOperationException) {return null;}
    }

    static LyricLine[] ParseLrc(string body) {
        var rows=new SortedDictionary<int,string>();
        bool offsetSeen=false,hasText=false;
        int offset=0;
        using(var reader=new StringReader(body)) {
            string raw;
            while((raw=reader.ReadLine())!=null) {
                string line=raw.Trim();
                if(line.Length==0)continue;
                var metadata=Metadata.Match(line);
                if(metadata.Success) {
                    if(String.Equals(metadata.Groups[1].Value,"offset",StringComparison.OrdinalIgnoreCase)) {
                        if(offsetSeen||!Int32.TryParse(metadata.Groups[2].Value,System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture,out offset)||offset < -LastMillisecond||offset > LastMillisecond)
                            return null;
                        offsetSeen=true;
                    }
                    continue;
                }
                var stamps=new List<int>();
                int next=0;
                var token=Stamp.Match(line);
                while(token.Success) {
                    int minutes=Int32.Parse(token.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
                    int seconds=Int32.Parse(token.Groups[2].Value,System.Globalization.CultureInfo.InvariantCulture);
                    string fraction=token.Groups[3].Value.PadRight(3,'0');
                    int tick=(minutes*60+seconds)*1000+
                        Int32.Parse(fraction,System.Globalization.CultureInfo.InvariantCulture);
                    if(tick>LastMillisecond||stamps.Count>=2000)return null;
                    stamps.Add(tick);next+=token.Length;token=token.NextMatch();
                }
                if(stamps.Count==0)return null;
                string text=line.Substring(next).Trim();
                if(text.Length>500||text.Any(Char.IsControl)||
                    // A second malformed timing tag or enhanced LRC word tag is unsupported.
                    System.Text.RegularExpressions.Regex.IsMatch(text,@"^\[\d+:|<\d+:\d+"))return null;
                hasText|=text.Length>0;
                foreach(int tick in stamps) {
                    string existing;
                    if(rows.TryGetValue(tick,out existing)&&existing!=text)return null;
                    rows[tick]=text;
                    if(rows.Count>2000)return null;
                }
            }
        }
        if(!hasText)return null;
        var shifted=new SortedDictionary<int,LyricLine>();
        foreach(var row in rows) {
            // Conventional positive offset moves the lyrics ahead of their tagged times.
            int time=Math.Max(0,row.Key-offset);
            if(time>LastMillisecond)return null;
            shifted[time]=new LyricLine {text=row.Value,start=time/1000.0,words=NoMeasuredWords};
        }
        return shifted.Values.Any(line=>line.text.Length>0)?shifted.Values.ToArray():null;
    }
}
public class PlaybackDiagnostics {
    public bool audioPresent {get;set;} public bool audioPaused {get;set;}
    public bool audioHasSource {get;set;} public bool currentIdPresent {get;set;}
    public bool requestedTriggerAvailable {get;set;} public bool requestedPending {get;set;}
    public bool lastStartTriggerFound {get;set;}
    public int audioReadyState {get;set;} public int audioNetworkState {get;set;}
    public int audioErrorCode {get;set;} public int expected {get;set;} public int queueCount {get;set;}
}
public class Snapshot {
    public bool obsAudioMutedOrProtected { get; set; }
    public string deferredPlaylistTrackId {get;set;}
    public bool canResumeRetained {get;set;}
    public string queueToken { get; set; }
    public string sunoLoginState { get; set; }
    public string playlistUrl {get;set;}
    public string playlistTitle { get; set; }
    public int expected { get; set; }
    public int playableCount { get; set; }
    public Track[] tracks { get; set; }
    public bool ready { get; set; }
    public string error { get; set; }
    public int index { get; set; }
    public string repeatMode { get; set; }
    public bool shuffle { get; set; }
    public bool canPrevious { get; set; }
    public bool canNext { get; set; }
    public bool managed { get; set; }
    public Track track { get; set; }
    public PlaybackDiagnostics playbackDiagnostics { get; set; }
}
public class SavedSettings {
    public List<PlaylistEntry> playlists { get; set; }
    public string selected { get; set; }
    public double volume { get; set; }
    public bool repeat { get; set; }
    public string repeatMode { get; set; }
    public bool shuffle { get; set; }
    public bool lyricsEnabled { get; set; }
    public bool? officialLyricsConsent { get; set; }
    public List<VolumePreset> volumePresets {get;set;}
    public bool coverDocked {get;set;}
    public bool coverControlsCollapsed {get;set;}
    public bool lightTheme {get;set;}
    public bool compactPlayer {get;set;}
    public void NormalizeVolume() {
        volume=VolumeControls.Normalize(volume);
        if(volumePresets==null)volumePresets=new List<VolumePreset>();
        while(volumePresets.Count<3)volumePresets.Add(new VolumePreset{name="プリセット "+(volumePresets.Count+1),volume=volume,configured=false});
        if(volumePresets.Count>3)volumePresets=volumePresets.Take(3).ToList();
        for(int i=0;i<3;i++) {
            if(volumePresets[i]==null)volumePresets[i]=new VolumePreset{name="プリセット "+(i+1),volume=volume};
            VolumePreset preset=volumePresets[i];preset.volume=VolumeControls.Normalize(preset.volume);
            preset.name=String.IsNullOrWhiteSpace(preset.name)?"プリセット "+(i+1):preset.name.Trim();
            if(preset.name.Length>24)preset.name=preset.name.Substring(0,24);
        }
    }
    public SavedSettings() { playlists = new List<PlaylistEntry>(); volume = 0.5; repeat = true; lyricsEnabled = true; }
    public void NormalizeModes() { if(repeatMode!="off"&&repeatMode!="all"&&repeatMode!="one") repeatMode=repeat?"all":"off";repeat=repeatMode!="off"; }
}

// Local PCM for the actual WebView2 audio process, enabled only by a live reader.
internal sealed class ObsAudioRelay : IDisposable {
    const int FramesPerBlock=4096, Channels=2, MaxBlocks=12;
    const int BlockBytes=FramesPerBlock*Channels*2;
    sealed class Block {internal int Index;internal byte[] Data;}
    readonly object gate=new object();
    readonly Queue<Block> blocks=new Queue<Block>();
    readonly WebViewProcessLoopback capture;
    string token, trackId, status="idle";
    byte[] pending=new byte[BlockBytes];
    int index, filled, peak;
    long generation, lastReader, lastPlayer, lastPacket;
    long previousTime;
    double previousPosition, previousRate, appVolume;
    static long Clock {get{return System.Diagnostics.Stopwatch.GetTimestamp();}}
    static long OneSecond {get{return System.Diagnostics.Stopwatch.Frequency;}}

    internal ObsAudioRelay(Func<int> browserPid) {capture=new WebViewProcessLoopback(browserPid,Append);}
    bool HasReader {get{return Clock-Interlocked.Read(ref lastReader)<OneSecond*3;}}
    bool PlayerFresh {get{return Clock-lastPlayer<OneSecond*2;}}
    bool PacketFresh {get{return Clock-lastPacket<OneSecond;}}

    internal void Update(Snapshot snapshot,double volume) {
        Track track=snapshot==null?null:snapshot.track;
        bool eligible=HasReader&&track!=null&&snapshot.ready&&!String.IsNullOrEmpty(track.id)&&track.enabled&&
            track.playing&&track.positionRate>0&&volume>0&&!snapshot.obsAudioMutedOrProtected&&
            (snapshot.playbackDiagnostics==null||!snapshot.playbackDiagnostics.requestedPending);
        bool stop=false;
        long start=0;
        lock(gate) {
            bool stale=!PlayerFresh;
            lastPlayer=Clock;
            if(!eligible) {
                stop=token!=null;
                if(stop)Clear("idle");
            } else {
                double expected=previousPosition+(track.positionObservedAt-previousTime)/1000.0*previousRate;
                if(token==null||stale||trackId!=track.id||Math.Abs(track.position-expected)>0.65) {
                    Clear("starting");
                    token=Guid.NewGuid().ToString("N");
                    trackId=track.id;
                    start=++generation;
                }
                previousTime=track.positionObservedAt;
                previousPosition=track.position;
                previousRate=track.positionRate;
                appVolume=volume;
            }
        }
        if(stop)capture.Stop();
        if(start!=0)capture.Start(start);
    }

    internal void Reset() {
        bool stop;
        lock(gate) {
            stop=token!=null;
            Clear("idle");
        }
        if(stop)capture.Stop();
    }

    void Clear(string reason) {
        token=null;trackId=null;status=reason;
        blocks.Clear();index=0;filled=0;peak=0;lastPacket=0;
        Monitor.PulseAll(gate);
    }

    void Append(long captureGeneration,byte[] bytes,int count) {
        if(count<=0||count>bytes.Length||count%4!=0)return;
        lock(gate) {
            if(token==null||captureGeneration!=generation||!PlayerFresh||!HasReader)return;
            for(int offset=0;offset<count;) {
                int size=Math.Min(count-offset,BlockBytes-filled);
                Buffer.BlockCopy(bytes,offset,pending,filled,size);
                offset+=size;filled+=size;
                if(filled!=BlockBytes)continue;
                peak=Normalize(pending,appVolume);
                blocks.Enqueue(new Block{Index=++index,Data=pending});
                if(blocks.Count>MaxBlocks)blocks.Dequeue();
                pending=new byte[BlockBytes];filled=0;lastPacket=Clock;status="live";
                Monitor.PulseAll(gate);
            }
        }
    }

    // The HTML volume is already present in this Windows PCM. Don't amplify
    // digital silence or the one/two-LSB noise seen with a silent audio client.
    internal static int Normalize(byte[] pcm,double volume) {
        int rawPeak=0;
        for(int i=0;i<pcm.Length;i+=2)rawPeak=Math.Max(rawPeak,Math.Abs((int)(short)(pcm[i]|pcm[i+1]<<8)));
        if(rawPeak<=2||volume<=0){Array.Clear(pcm,0,pcm.Length);return 0;}
        int maximum=0;
        for(int i=0;i<pcm.Length;i+=2) {
            int sample=(int)Math.Max(Int16.MinValue,Math.Min(Int16.MaxValue,Math.Round((short)(pcm[i]|pcm[i+1]<<8)/volume)));
            pcm[i]=(byte)sample;pcm[i+1]=(byte)(sample>>8);
            maximum=Math.Max(maximum,Math.Abs(sample));
        }
        return maximum;
    }

    internal object State(bool subscribe) {
        if(subscribe)Interlocked.Exchange(ref lastReader,Clock);
        lock(gate) {
            bool readerPresent=HasReader;
            if(token==null||!PlayerFresh||!PacketFresh||blocks.Count==0)return new {playing=false,readerPresent,sourceStatus=status};
            return new {playing=true,readerPresent,token,sequence=index,peak,sourceStatus=status};
        }
    }

    internal bool SendAudio(Stream client,string path) {
        string grant;
        int cursor;
        lock(gate) {
            grant=token;
            if(grant==null||!PlayerFresh||!PacketFresh||!HasReader||path!="/obs-audio-stream?token="+grant||blocks.Count==0)return false;
            cursor=index-1;
        }
        byte[] header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\n"+
            "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n\r\n");
        client.Write(header,0,header.Length);
        while(true) {
            Block block;
            lock(gate) {
                if(token!=grant||!PlayerFresh||!PacketFresh||!HasReader)break;
                block=blocks.FirstOrDefault(item=>item.Index>cursor);
                if(block==null){Monitor.Wait(gate,200);continue;}
            }
            client.Write(block.Data,0,block.Data.Length);
            cursor=block.Index;
        }
        return true;
    }

    public void Dispose() {Reset();capture.Dispose();}
}

static class Program {
    internal const string ReleaseVersion = "8.00";
    internal const string BinaryVersion = "8.0.0.0";

    [STAThread]
    static void Main(string[] args) {
        bool created;
        using (Mutex mutex = new Mutex(true, "Local\\SunoStandaloneMiniPlayer", out created)) {
            if (!created) { MessageBox.Show("SUNO Miniはすでに起動しています。", "SUNO Mini"); return; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try { Application.Run(new PlayerForm(args)); }
            catch (Exception error) { MessageBox.Show(error.Message, "SUNO Mini - 起動エラー"); }
        }
    }
}

public partial class PlayerForm : Form {
    const string VerificationPlaylistUrl = "https://suno.com/playlist/2d25e0a1-e4e0-44ec-804a-568f0fdb409b";
    const string ObsUrl = "http://127.0.0.1:9865/overlay";
    public const string CoverObsUrl = "http://127.0.0.1:9865/cover";
    static readonly byte[] ObsAudioReadyPng=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNgYAAAAAMAASsJTYQAAAAASUVORK5CYII=");
    const int SideInset=16, TrackRowHeight=32;
    static readonly Size ExpandedMinimum=new Size(440,560), CompactMinimum=new Size(440,384),
        DockedMinimum=new Size(800,560), BrowserMinimum=new Size(560,520);
    readonly string root = AppDomain.CurrentDomain.BaseDirectory;
    readonly string data;
    readonly int obsPort;
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 2000000 };
    readonly LyricsObservationLog lyricsObservation=new LyricsObservationLog();
    readonly LocalLyricsStore localLyrics;
    readonly SunoLyricsAuthorization lyricsAuthorization;
    readonly OfficialMcpLyricsClient lyricsClient=new OfficialMcpLyricsClient();
    readonly ConnectedLyricsReader connectedLyrics;
    readonly CancellationTokenSource windowLifetime=new CancellationTokenSource();
    readonly ObsAudioRelay obsAudio;
    int obsAudioTransportVersion, obsAudioBrowserPid;
    Color background {get{return Skin.Background;}}
    Color panel {get{return Skin.Surface;}}
    Color muted {get{return Skin.Muted;}}
    Color mint {get{return Skin.Accent;}}
    readonly PlaylistPicker playlists = new PlaylistPicker();
    readonly ModernButton libraryActions = new ModernButton();
    readonly ToolStripMenuItem reload = new ToolStripMenuItem("曲一覧を更新"), remove = new ToolStripMenuItem("選択中の登録を削除");
    readonly ModernButton previous = new ModernButton(), play = new ModernButton(), next = new ModernButton(), compact = new ModernButton(), stop = new ModernButton();
    readonly ModernButton minimize = new ModernButton(), close = new ModernButton();
    readonly ModernButton theme = new ModernButton();
    readonly Label status = new Label(), title = new Label(), artist = new Label(), time = new Label();
    readonly Label lyricsTrackStatus = new Label(), listRefreshStatus = new Label();
    readonly ModernButton lyricsTrackAction = new ModernButton(), listRefreshAction = new ModernButton();
    CancellationTokenSource listRefreshRequest;
    string[] displayedTrackIds = new string[0];
    readonly ModernButton sunoLoginAction = new ModernButton();
    readonly ModernCover cover = new ModernCover();
    readonly ModernSlider seek = new ModernSlider();
    readonly VolumeControls volumeControls=new VolumeControls();
    readonly ModernButton coverActions=new ModernButton();
    readonly ToolStripMenuItem openCoverItem=new ToolStripMenuItem("別ウィンドウで開く"),dockCoverItem=new ToolStripMenuItem("本体に合体");
    readonly Panel coverHost=new Panel();
    readonly System.Windows.Forms.Timer volumeSaveTimer=new System.Windows.Forms.Timer{Interval=300};
    bool coverDocked,dockChanging,compactBeforeDock;
    Size expandedPlayerSize=new Size(480,644),compactPlayerSize=new Size(460,384),playerSizeBeforeDock;
    Rectangle? playerBoundsBeforeBrowser;
    Rectangle trackCard;
    double dockPlayerFraction;
    int PlayerWidth {get {return coverDocked?Math.Max(ExpandedMinimum.Width,Math.Min(ClientSize.Width-316,(int)Math.Round((ClientSize.Width-24)*dockPlayerFraction))):ClientSize.Width;}}
    readonly ModernButton repeat = new ModernButton(), shuffle = new ModernButton();
    readonly ModernToggle onTop = new ModernToggle();
    readonly ModernTrackList tracks = new ModernTrackList();
    int PlayableCount {get{return current==null||current.tracks==null?0:current.tracks.Count(t=>t.enabled);}}
    readonly ModernButton copyObs = new ModernButton();
    readonly ToolTip tips = new ToolTip();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Panel site = new Panel();
    readonly ModernButton playerTab = new ModernButton(), sunoTab = new ModernButton(), lyricsSettings = new ModernButton();
    readonly List<Control> playerPageControls = new List<Control>();
    bool sunoTabSelected;
    readonly WebView2 web = new WebView2();
    CoreWebView2Environment playbackEnvironment;
    OfficialLyricsReader lyricsReader;
    int lyricsConsentVersion;
    readonly ModernButton lyricsCardButton = new ModernButton();
    LyricsCardWindow lyricsCardWindow;
    bool lyricsSettingsOpen;
    volatile bool lyricsOutputAllowed;
    SavedSettings settings;
    Snapshot current;
    bool initialized, polling, switching, saving, seeking, compactMode, closing;
    int navigationVersion;
    int documentVersion;
    ulong activeNavigationId;
    bool documentReady,lastNavigationFailed;
    int settingsVersion;
    int imageVersion;
    readonly Dictionary<string,byte[]> coverCache=new Dictionary<string,byte[]>();
    readonly Queue<string> coverOrder=new Queue<string>();
    string lastCover = "", trackSignature = "";
    DateTime statusFeedbackUntil;
    volatile string publicState = "{\"connected\":false,\"track\":null}";
    volatile string lastObservedSongId;
    TcpListener listener;
    string qaDirectory;
    bool verifyCover;
    bool verifyCoverFade;
    bool verifyWindow;
    bool verifyLibrary;
    bool verifyPicker;
    bool verifyModes;
    string settingsDirectory;
    string restorePath;
    bool restoringPlayback;
    int confirmedPlaybackPoll;
    CoverWindow coverWindow;

    public PlayerForm(string[] args) : this(args,9865) {}

    protected PlayerForm(string[] args,int obsPort) {
        this.obsPort=obsPort;
        obsAudio=new ObsAudioRelay(()=>Volatile.Read(ref obsAudioBrowserPid));
        data = Path.Combine(root, "data");
        int profile=Array.IndexOf(args,"--profile");
        if(profile>=0) {
            if(profile+1>=args.Length||!Path.IsPathRooted(args[profile+1]))
                throw new ArgumentException("使用するSunoMiniのdataフォルダーを指定してください。");
            data=Path.GetFullPath(args[profile+1]);
            if(!File.Exists(Path.Combine(data,"playlists.json")))
                throw new DirectoryNotFoundException("指定したフォルダーにSunoMiniの設定が見つかりません。");
        }
        Directory.CreateDirectory(data);
        localLyrics=new LocalLyricsStore(data,root);
        lyricsAuthorization=new SunoLyricsAuthorization(data);
        connectedLyrics=new ConnectedLyricsReader(FetchConnectedLyrics);
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--verify") qaDirectory = args[i + 1];
        for (int i = 0; i < args.Length - 1; i++) {
            if (args[i] == "--verify-cover") {qaDirectory=args[i+1];verifyCover=true;}
            if (args[i] == "--verify-cover-fade") {qaDirectory=args[i+1];verifyCoverFade=true;}
            if (args[i] == "--verify-window") {qaDirectory=args[i+1];verifyWindow=true;}
            if (args[i] == "--verify-library") {qaDirectory=args[i+1];verifyLibrary=true;}
            if (args[i] == "--verify-picker") {qaDirectory=args[i+1];verifyPicker=true;}
            if (args[i] == "--verify-modes") {qaDirectory=args[i+1];verifyModes=true;}
            if (args[i] == "--restore-playback") restorePath=args[i+1];
        }
        restoringPlayback=restorePath!=null;
        settingsDirectory=verifyLibrary?Path.Combine(qaDirectory,"library-settings"):verifyModes?Path.Combine(qaDirectory,"mode-settings"):data;
        Directory.CreateDirectory(settingsDirectory);
        Text = "SUNO Mini v" + Program.ReleaseVersion + " — Playlist / Album Player";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle=FormBorderStyle.None;
        SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Yu Gothic UI", 9F);
        BackColor = background; ForeColor = Skin.Ink;
        settings = LoadSettings();
        compactMode=settings.compactPlayer;
        MinimumSize=compactMode?CompactMinimum:ExpandedMinimum;
        ClientSize=compactMode?compactPlayerSize:expandedPlayerSize;
        lyricsOutputAllowed=settings.officialLyricsConsent==true;
        Skin.SetTheme(settings.lightTheme);
        SetupButton(compact, "小さくする", 0,0,32,30);
        compact.Click += delegate { SetCompactMode(!compactMode);settings.compactPlayer=compactMode;Save(); };
        SetupButton(coverActions,"歌詞カバー",0,0,108,28);coverActions.ShowsMenu=true;
        var coverMenu=Skin.CreateMenu();
        coverMenu.Items.AddRange(new ToolStripItem[]{openCoverItem,dockCoverItem});
        coverActions.ContextMenuStrip=coverMenu;
        coverActions.Click+=delegate{coverMenu.Show(coverActions,new Point(0,coverActions.Height));};
        openCoverItem.Click+=async delegate{await OpenCover();};
        dockCoverItem.Click+=async delegate{await ToggleCoverDock();};
        coverHost.BackColor=background;coverHost.Visible=false;Controls.Add(coverHost);
        SetupButton(minimize,"最小化",0,0,32,30); minimize.Glyph="minimize"; minimize.Click+=delegate{WindowState=FormWindowState.Minimized;};
        SetupButton(close,"終了",0,0,32,30); close.Glyph="close"; close.Click+=delegate{Close();};
        SetupButton(theme,"白ベースに切り替え",0,0,32,30);theme.Click+=delegate{ToggleTheme();};
        playlists.BackColor=panel; playlists.ForeColor=ForeColor;
        playlists.AccessibleName="登録済みのプレイリスト・アルバム";
        foreach (PlaylistEntry entry in settings.playlists) playlists.Items.Add(entry);
        Controls.Add(playlists);
        SetupButton(libraryActions,"リスト管理",0,0,112,32);libraryActions.ShowsMenu=true;
        var add=new ToolStripMenuItem("URLから登録");
        add.Click+=async delegate {await AddPlaylist();};
        reload.Click+=async delegate {await RefreshPlaylistFromUi();};
        remove.Click+=async delegate {await RemoveSelectedPlaylist(true);};
        var libraryMenu=Skin.CreateMenu();
        libraryMenu.Items.AddRange(new ToolStripItem[]{add,reload,remove});
        libraryActions.ContextMenuStrip=libraryMenu;
        libraryActions.Click+=delegate{libraryMenu.Show(libraryActions,new Point(0,libraryActions.Height));};
        SetupLabel(status,"準備中…",muted,9);
        status.AutoEllipsis=true;status.TextChanged+=delegate{tips.SetToolTip(status,status.Text);};
        SetupButton(sunoLoginAction,"",0,0,400,24);
        sunoLoginAction.Click+=delegate { ShowSunoPage(); };
        cover.SizeMode=PictureBoxSizeMode.Zoom; cover.BackColor=panel; Controls.Add(cover);
        cover.Cursor=Cursors.Hand; cover.AccessibleName="歌詞カバーを開く"; tips.SetToolTip(cover,"クリックして動くカバーと同期歌詞を開く");
        cover.Click+=async delegate {await OpenCover();};
        SetupLabel(title,"プレイリストを読み込み中",ForeColor,14); title.Font=new Font("Yu Gothic UI",14,FontStyle.Bold); title.AutoEllipsis=true;title.TextAlign=ContentAlignment.MiddleLeft;
        SetupLabel(artist,"",muted,9);artist.AutoEllipsis=true;
        SetupLabel(lyricsTrackStatus,"",muted,9);
        lyricsTrackStatus.AutoEllipsis=true;
        lyricsTrackStatus.TextAlign=ContentAlignment.MiddleLeft;
        lyricsTrackStatus.TextChanged+=delegate{tips.SetToolTip(lyricsTrackStatus,lyricsTrackStatus.Text);};
        SetupButton(lyricsTrackAction,"",0,0,145,26);
        lyricsTrackAction.Click+=delegate{RetryCurrentLyrics();};
        SetupLabel(listRefreshStatus,"曲一覧",muted,9);
        listRefreshStatus.AutoEllipsis=true;listRefreshStatus.TextAlign=ContentAlignment.MiddleLeft;
        listRefreshStatus.TextChanged+=delegate{tips.SetToolTip(listRefreshStatus,listRefreshStatus.Text);};
        SetupButton(listRefreshAction,"曲一覧を更新",0,0,112,28);
        listRefreshAction.Click+=async delegate{await RefreshPlaylistFromUi();};
        tips.SetToolTip(listRefreshAction,"選択中のプレイリスト・アルバムの最新の曲一覧を取得します");
        SetupLabel(time,"0:00  /  0:00",muted,9);
        time.TextAlign=ContentAlignment.MiddleRight;
        seek.Maximum=1000; seek.BackColor=background; seek.AccessibleName="再生位置"; Controls.Add(seek);
        seek.MouseDown += delegate { seeking=true; };
        seek.ValueCommitted += async delegate { seeking=false; if(current != null && current.track != null) await Run("seek(" + Number(current.track.duration * seek.Value / 1000.0) + ")"); };
        SetupButton(previous,"前の曲",0,0,40,34); SetupButton(play,"再生",0,0,52,38); SetupButton(next,"次の曲",0,0,40,34);
        play.BackColor=mint; play.ForeColor=Color.FromArgb(23,53,37); play.Font=new Font("Yu Gothic UI",11,FontStyle.Bold);
        play.Primary=true; play.Glyph="play"; previous.Glyph="previous"; next.Glyph="next";
        tips.SetToolTip(play,"再生 / 一時停止"); tips.SetToolTip(previous,"前の曲"); tips.SetToolTip(next,"次の曲");
        previous.Click += async delegate { await Run("move(-1)"); };
        next.Click += async delegate { await Run("move(1)"); };
        play.Click += async delegate { await Run("toggle()"); };
        SetupButton(stop,"停止して曲の先頭へ",0,0,42,42);stop.Glyph="stop";stop.Visible=false;stop.Enabled=false;
        stop.Click+=async delegate{await Run("stop()");await Poll();};
        SetupButton(shuffle,"ランダム",0,0,40,42);shuffle.Glyph="shuffle";
        SetupButton(repeat,"リピート",0,0,40,42);
        shuffle.Click+=async delegate {await SetPlaybackModes(!settings.shuffle,settings.repeatMode);};
        repeat.Click+=async delegate {await CycleRepeat();};
        onTop.Text="最前面"; onTop.BackColor=background; onTop.ForeColor=muted; Controls.Add(onTop); onTop.CheckedChanged += delegate { TopMost=onTop.Checked; };
        Controls.Add(volumeControls);BindVolumeControls(volumeControls);
        volumeSaveTimer.Tick+=delegate{volumeSaveTimer.Stop();Save();};
        RefreshVolumeControls();
        tracks.BackColor=background; tracks.ForeColor=ForeColor; tracks.ItemHeight=TrackRowHeight; tracks.AccessibleName="Playlist / Albumの曲一覧"; tracks.AccessibleDescription="目マークまたはSpaceで選択曲の一時ON/OFF。EnterでON曲を再生。"; tips.SetToolTip(tracks,"目マーク: このキューだけ一時ON/OFF · Spaceでも切替 · Enterで再生"); Controls.Add(tracks);
        tracks.DrawItem += DrawTrack;
        tracks.VisibilityRequested += async index => { await ToggleTrack(index); };
        tracks.DoubleClick += async delegate { await PlaySelectedTrack(); };
        tracks.KeyDown += async (sender,eventArgs) => { if(eventArgs.KeyCode==Keys.Space && tracks.SelectedIndex>=0) {eventArgs.Handled=true;eventArgs.SuppressKeyPress=true;await ToggleTrack(tracks.SelectedIndex);return;} if(eventArgs.KeyCode==Keys.Enter && tracks.SelectedIndex>=0) { eventArgs.Handled=true; eventArgs.SuppressKeyPress=true; await PlaySelectedTrack(); } };
        SetupButton(copyObs,"OBS出力",0,0,98,28);copyObs.ShowsMenu=true;
        ContextMenuStrip obsOutputs=Skin.CreateMenu();
        ToolStripMenuItem squareOutput=new ToolStripMenuItem("正方形 Cover＋歌詞（640 × 640）") {Tag=CoverObsUrl};
        ToolStripMenuItem wideOutput=new ToolStripMenuItem("横長 Overlay（640 × 160）") {Tag=ObsUrl};
        squareOutput.ToolTipText=CoverObsUrl;wideOutput.ToolTipText=ObsUrl;
        squareOutput.Click+=delegate {CopyObsOutput(squareOutput,"正方形（640 × 640）のURLをコピーしました");};
        wideOutput.Click+=delegate {CopyObsOutput(wideOutput,"横長（640 × 160）のURLをコピーしました");};
        obsOutputs.Items.Add(squareOutput);obsOutputs.Items.Add(wideOutput);copyObs.ContextMenuStrip=obsOutputs;
        copyObs.Click+=delegate {obsOutputs.Show(copyObs,new Point(0,copyObs.Height));};
        copyObs.AccessibleDescription="正方形Cover＋歌詞と横長Overlayを選んでOBS URLをコピー";
        tips.SetToolTip(copyObs,"Cover＋歌詞は正方形640×640。曲名だけの横長Overlayは640×160。選んでURLをコピーします。");
        playlists.SelectedIndexChanged += async delegate { if(!saving && initialized) await NavigateSelected(); };
        int selected=settings.playlists.FindIndex(p=>p.Url==settings.selected); playlists.SelectedIndex=selected<0?(playlists.Items.Count>0?0:-1):selected;
        if(playlists.Items.Count==0) ShowEmptyLibrary();
        // Embed the playback WebView once. Tab changes only toggle page visibility.
        foreach(Control control in Controls) {
            if(control!=onTop&&control!=theme&&control!=minimize&&control!=close)playerPageControls.Add(control);
        }
        site.AccessibleName="SUNO画面";site.BackColor=background;Controls.Add(site);
        site.Controls.Add(web); web.Dock=DockStyle.Fill;
        SetupButton(playerTab,"プレイヤー",0,0,130,32);playerTab.Click+=delegate{SetMainTabVisible(false);};
        SetupButton(sunoTab,"SUNO画面",0,0,130,32);sunoTab.Click+=delegate{SetMainTabVisible(true);};
        SetupButton(lyricsSettings,"",0,0,94,32);lyricsSettings.Click+=async delegate{await EditLyricsConsent();};
        SetupButton(lyricsCardButton,"歌詞カード",0,0,86,28);
        lyricsCardButton.Click+=delegate{OpenLyricsCard();};
        tips.SetToolTip(lyricsCardButton,"歌詞の全文を別ウィンドウで開く");
        // Follow the visual order when navigating with Tab.
        Control[] focusOrder={onTop,theme,minimize,close,playerTab,sunoTab,lyricsSettings,lyricsCardButton,compact,playlists,libraryActions,sunoLoginAction,lyricsTrackAction,seek,shuffle,previous,play,stop,next,repeat,volumeControls,coverActions,copyObs,listRefreshAction,tracks};
        for(int i=0;i<focusOrder.Length;i++)focusOrder[i].TabIndex=i;
        site.TabIndex=focusOrder.Length;
        timer.Interval=700; timer.Tick += async delegate { await Poll(); };
        Resize += delegate { LayoutControls(); };
        Shown += async delegate {
            try { FitToWorkArea(); StartServer(); await Initialize(); if(verifyWindow) await VerifyWindow(); else if(verifyModes) await VerifyModes(); else if(verifyPicker) await VerifyPicker(); else if(verifyLibrary) await VerifyLibrary(); else if(verifyCover) await VerifyCover(); else if(qaDirectory!=null&&!verifyCoverFade) await Verify(); if(restorePath!=null) await RestorePlayback(); if(settings.coverDocked&&!coverDocked) await ToggleCoverDock(); if(verifyCoverFade) await VerifyCoverFade(); }
            catch(Exception error) { status.Text="起動できません: "+error.Message; WriteCheck(new {ok=false,version=Program.ReleaseVersion,error=error.Message}); }
        };
        FormClosing += delegate { closing=true; if(lyricsCardWindow!=null)lyricsCardWindow.Dispose();obsAudio.Dispose();windowLifetime.Cancel();connectedLyrics.Clear();timer.Stop(); volumeSaveTimer.Stop();volumeSaveTimer.Dispose();Save(); if(listener!=null) listener.Stop(); if(coverWindow!=null) coverWindow.Dispose(); CloseLyricsReader(); web.Dispose(); site.Dispose(); };
        Disposed+=delegate{if(lyricsCardWindow!=null)lyricsCardWindow.Dispose();libraryMenu.Dispose();coverMenu.Dispose();obsOutputs.Dispose();};
        UpdateCompactButton();LayoutControls();ApplyTheme();
    }

    void OpenLyricsCard() {
        if(closing)return;
        if(lyricsCardWindow==null||lyricsCardWindow.IsDisposed) {
            var card=new LyricsCardWindow { Icon=Icon };
            lyricsCardWindow=card;
            card.StartPosition=FormStartPosition.Manual;
            Rectangle area=Screen.FromControl(this).WorkingArea;
            int x=Right+10;
            if(x+card.Width>area.Right)x=Left-card.Width-10;
            card.Location=new Point(Math.Max(area.Left,Math.Min(area.Right-card.Width,x)),
                Math.Max(area.Top,Math.Min(area.Bottom-card.Height,Top)));
            card.FormClosed+=delegate {
                if(lyricsCardWindow!=card)return;
                lyricsCardWindow=null;
                lyricsCardButton.Active=false;
                lyricsCardButton.Invalidate();
            };
            UpdateLyricsCard();
            card.Show();
            lyricsCardButton.Active=true;
            lyricsCardButton.Invalidate();
        }
        if(lyricsCardWindow.WindowState==FormWindowState.Minimized)lyricsCardWindow.WindowState=FormWindowState.Normal;
        lyricsCardWindow.Activate();
    }

    void UpdateLyricsCard() {
        if(closing||lyricsCardWindow==null||lyricsCardWindow.IsDisposed)return;
        bool enabled=settings.officialLyricsConsent==true&&settings.lyricsEnabled;
        Track track=current!=null&&current.ready&&CurrentLyricsSongId()!=null?current.track:null;
        if(track!=null)track=track.WithMedia(enabled&&lyricsContextSong==CurrentLyricsSongId()?currentLyricsMedia:null);
        string message=settings.officialLyricsConsent!=true?"本体の「歌詞同期」で歌詞の利用を設定してください":
            !settings.lyricsEnabled?"歌詞表示はオフです。本体で「歌詞を表示」を選んでください":lyricsTrackStatus.Text;
        lyricsCardWindow.UpdateTrack(track,enabled,message);
    }

    void SetMainTabVisible(bool showSuno) {
        sunoTabSelected=showSuno;
        if(showSuno&&compactMode&&!playerBoundsBeforeBrowser.HasValue) {
            playerBoundsBeforeBrowser=Bounds;
            MinimumSize=BrowserMinimum;
            ClientSize=new Size(Math.Max(620,ClientSize.Width),Math.Max(560,ClientSize.Height));
            FitToWorkArea();
        } else if(!showSuno&&playerBoundsBeforeBrowser.HasValue) {
            MinimumSize=CompactMinimum;
            Bounds=playerBoundsBeforeBrowser.Value;
            playerBoundsBeforeBrowser=null;
        }
        LayoutControls();
        if(showSuno&&Visible)web.Focus();
    }
    void SetCompactMode(bool enabled) {
        if(coverDocked||enabled==compactMode)return;
        if(compactMode)compactPlayerSize=ClientSize;else expandedPlayerSize=ClientSize;
        compactMode=enabled;UpdateCompactButton();
        MinimumSize=compactMode?CompactMinimum:ExpandedMinimum;
        ClientSize=compactMode?compactPlayerSize:expandedPlayerSize;FitToWorkArea();LayoutControls();
    }
    void ToggleTheme(){settings.lightTheme=!settings.lightTheme;ApplyTheme();Save();}
    void ApplyTheme() {
        Skin.SetTheme(settings.lightTheme);Skin.ApplyTheme(this);
        sunoLoginAction.ForeColor=Skin.IsLight?Color.FromArgb(122,50,0):Color.FromArgb(255,196,132);
        sunoLoginAction.BackColor=Skin.IsLight?Color.FromArgb(255,242,222):Color.FromArgb(59,41,29);
        theme.Glyph=Skin.IsLight?"moon":"sun";
        theme.AccessibleName=Skin.IsLight?"ナイトモードに切り替え":"白ベースに切り替え";
        tips.SetToolTip(theme,theme.AccessibleName);
        if(coverWindow!=null&&!coverWindow.IsDisposed)coverWindow.ApplyTheme();
        web.DefaultBackgroundColor=background;
        RefreshModeControls();RefreshVolumeControls();
    }
    void SetupButton(Button button,string text,int x,int y,int width,int height) { button.Text=text; button.AccessibleName=text; button.Bounds=new Rectangle(x,y,width,height); button.FlatStyle=FlatStyle.Flat; button.FlatAppearance.BorderSize=0; button.BackColor=panel; button.ForeColor=ForeColor; button.Cursor=Cursors.Hand; tips.SetToolTip(button,text); Controls.Add(button); }
    void SetupLabel(Label label,string text,Color color,float size) { label.Text=text; label.ForeColor=color; label.BackColor=Color.Transparent; label.Font=new Font("Yu Gothic UI",size); Controls.Add(label); }
    void UpdateSunoLoginNotice(string state) {
        string message=state=="playback-limited"?"再生を続けるには SUNOでログイン ›":
            state=="signed-out"?"SUNOに未ログインです  ·  ログイン ›":"";
        if(sunoLoginAction.Text==message)return;
        sunoLoginAction.Text=message;
        sunoLoginAction.AccessibleName=message.TrimEnd('›',' ');
        tips.SetToolTip(sunoLoginAction,message.Length>0?"SUNO画面を開いてログインします":null);
        LayoutControls();
    }
    void CopyObsOutput(ToolStripMenuItem output,string feedback) {
        try {Clipboard.SetText((string)output.Tag);ShowStatusFeedback(feedback,mint);}
        catch(System.Runtime.InteropServices.ExternalException){ShowStatusFeedback("URLをコピーできませんでした。もう一度お試しください。",muted);}
    }
    void ShowStatusFeedback(string message,Color color) {
        status.Text=message;status.ForeColor=color;
        statusFeedbackUntil=DateTime.UtcNow.AddSeconds(4);
    }
    void SetPlayAppearance(bool playing) {
        play.Text=play.AccessibleName=playing?"一時停止":"再生";
        play.Glyph=playing?"pause":"play";
        play.Invalidate();
    }
    void ResetTrackAppearance() {
        SetPlayAppearance(false);seeking=false;seek.Value=0;time.Text="0:00  /  0:00";
        if(lastCover.Length>0||cover.Image!=null){cover.ReplaceImage(null);lastCover="";imageVersion++;}
    }
    string PlaybackOptions() {return json.Serialize(new {repeatMode=settings.repeatMode,shuffle=settings.shuffle,volume=settings.volume});}
    async Task SetPlaybackModes(bool random,string mode) {
        settings.shuffle=random;settings.repeatMode=mode;settings.NormalizeModes();settingsVersion++;
        RefreshModeControls();if(!saving)Save();
        await Run("configure("+PlaybackOptions()+")");await Poll();
    }
    Task CycleRepeat() {return SetPlaybackModes(settings.shuffle,settings.repeatMode=="off"?"all":settings.repeatMode=="all"?"one":"off");}
    void ToggleLyrics() {settings.lyricsEnabled=!settings.lyricsEnabled;settingsVersion++;Save();if(current!=null)Render();else RefreshModeControls();}
    void RefreshModeControls() {
        RefreshCurrentLyricsControls();
        RefreshLyricsSettingsButton();
        UpdateLyricsCard();
        reload.Enabled=listRefreshAction.Enabled=initialized&&playlists.SelectedItem!=null&&listRefreshRequest==null;
        stop.Enabled=current!=null&&current.ready;
        string mode=settings.repeatMode=="one"?"1曲リピート":settings.repeatMode=="all"?"全曲リピート":"リピートオフ";
        shuffle.Active=settings.shuffle;shuffle.ForeColor=settings.shuffle?mint:muted;
        shuffle.AccessibleName="ランダム再生: "+(settings.shuffle?"オン":"オフ");tips.SetToolTip(shuffle,shuffle.AccessibleName+"（クリックで切り替え）");shuffle.Invalidate();
        repeat.Active=settings.repeatMode!="off";repeat.Glyph=settings.repeatMode=="one"?"repeat-one":"repeat";repeat.ForeColor=repeat.Active?mint:muted;
        repeat.AccessibleName=mode;tips.SetToolTip(repeat,mode+"（クリック: オフ → 全曲 → 1曲）");repeat.Invalidate();
        if(coverWindow!=null&&!coverWindow.IsDisposed) {
            coverWindow.UpdateControls(current!=null&&current.ready&&(PlayableCount>0||current.canResumeRetained),current!=null&&current.track!=null&&current.track.playing,current!=null&&current.canPrevious,current!=null&&current.canNext,settings.repeatMode,settings.shuffle,settings.lyricsEnabled&&settings.officialLyricsConsent==true);
            coverWindow.UpdateLyricsAvailability(settings.officialLyricsConsent,CurrentLyricsSongId()!=null);
        }
    }
    void LayoutControls() {
        // Minimizing produces a 0 x 0 client area; preserve the restored layout and region.
        if(WindowState==FormWindowState.Minimized||ClientSize.Width<=0||ClientSize.Height<=0)return;
        int width=PlayerWidth;
        int contentWidth=width-2*SideInset, headerRight=ClientSize.Width-SideInset;
        onTop.SetBounds(headerRight-188,9,84,28);theme.SetBounds(headerRight-96,8,30,30);
        minimize.SetBounds(headerRight-63,8,30,30);close.SetBounds(headerRight-30,8,30,30);
        // Preserve the full five labels at the compact minimum. Grow gaps only within the header.
        int strip=Math.Min(contentWidth,488), gap=4, cell=(strip-4*gap)/5;
        int left=SideInset;
        playerTab.SetBounds(left,43,cell-3,28);left=playerTab.Right+gap;
        sunoTab.SetBounds(left,43,cell-3,28);left=sunoTab.Right+gap;
        lyricsSettings.SetBounds(left,43,cell+5,28);left=lyricsSettings.Right+gap;
        lyricsCardButton.SetBounds(left,43,cell-3,28);
        compact.SetBounds(width-SideInset-(cell+4),43,cell+4,28);
        playlists.SetBounds(SideInset,76,contentWidth-120,32);
        libraryActions.SetBounds(width-SideInset-112,76,112,32);
        status.SetBounds(SideInset+4,111,contentWidth-8,18);
        bool loginNoticeVisible=sunoLoginAction.Text.Length>0;
        sunoLoginAction.SetBounds(SideInset,130,contentWidth,24);

        int cardTop=loginNoticeVisible?156:134;
        trackCard=new Rectangle(SideInset,cardTop,contentWidth,coverDocked?44:compactMode?46:58);
        int artSize=compactMode?40:48;
        cover.SetBounds(SideInset+6,cardTop+(compactMode?3:5),artSize,artSize);
        int titleLeft=coverDocked?SideInset+12:SideInset+68;
        title.SetBounds(titleLeft,cardTop+(coverDocked||compactMode?0:4),width-SideInset-titleLeft-9,coverDocked?44:29);
        artist.SetBounds(titleLeft+2,cardTop+(compactMode?27:34),title.Width-2,compactMode?18:20);
        lyricsTrackAction.SetBounds(width-SideInset-145,trackCard.Bottom+(compactMode?1:3),145,compactMode?23:26);
        lyricsTrackStatus.SetBounds(SideInset+4,lyricsTrackAction.Top,contentWidth-154,lyricsTrackAction.Height);
        seek.SetBounds(SideInset+2,lyricsTrackAction.Bottom+2,contentWidth-106,20);
        time.SetBounds(seek.Right+7,seek.Top,97,20);

        int transportTop=seek.Bottom+1;
        Control[] transport=coverDocked?new Control[]{shuffle,previous,play,stop,next,repeat}:new Control[]{shuffle,previous,play,next,repeat};
        int transportWidth=52+(transport.Length-1)*40+(transport.Length-1)*12;
        int transportLeft=(width-transportWidth)/2;
        foreach(Control button in transport) {
            bool isPlay=button==play;
            button.SetBounds(transportLeft,transportTop+(isPlay?0:2),isPlay?52:40,compactMode?(isPlay?32:28):(isPlay?38:34));
            transportLeft+=button.Width+12;
        }
        volumeControls.SetBounds(SideInset,transportTop+(compactMode?34:41),contentWidth,VolumeControls.LayoutHeight);
        int actionsTop=volumeControls.Bottom+(compactMode?4:8);
        if(compactMode)actionsTop=Math.Max(actionsTop,ClientSize.Height-48);
        coverActions.SetBounds(SideInset,actionsTop,108,28);
        copyObs.SetBounds(width-SideInset-98,actionsTop,98,28);
        int listHeaderTop=actionsTop+38;
        listRefreshAction.SetBounds(width-SideInset-112,listHeaderTop,112,28);
        listRefreshStatus.SetBounds(SideInset+4,listHeaderTop,contentWidth-124,28);
        int queueTop=listRefreshAction.Bottom+7;
        tracks.SetBounds(SideInset,queueTop,contentWidth,Math.Max(1,ClientSize.Height-queueTop-12));
        if(coverDocked)coverHost.SetBounds(width+8,42,ClientSize.Width-width-24,ClientSize.Height-56);

        foreach(Control control in playerPageControls)control.Visible=IsPlayerControlVisible(control,loginNoticeVisible);
        playerTab.Active=!sunoTabSelected;sunoTab.Active=sunoTabSelected;
        playerTab.Invalidate();sunoTab.Invalidate();
        // Keep WebView2 active on the player tab. The parent clips the browser completely
        // outside its client area, and the clipped control cannot take keyboard focus.
        int browserLeft=sunoTabSelected?SideInset:ClientSize.Width;
        int browserWidth=Math.Max(sunoTabSelected?1:588,ClientSize.Width-2*SideInset);
        int browserHeight=Math.Max(sunoTabSelected?1:472,ClientSize.Height-88);
        site.SetBounds(browserLeft,76,browserWidth,browserHeight);
        site.Enabled=sunoTabSelected;
        if(sunoTabSelected)site.BringToFront();
        using(GraphicsPath path=Skin.Round(new RectangleF(0,0,ClientSize.Width,ClientSize.Height),18)) { Region old=Region; Region=new Region(path); if(old!=null)old.Dispose(); }
        Invalidate();
    }
    bool IsPlayerControlVisible(Control control,bool loginNoticeVisible) {
        if(sunoTabSelected)return false;
        if(control==coverHost||control==stop)return coverDocked;
        if(control==compact||control==cover||control==artist)return !coverDocked;
        if(control==tracks||control==listRefreshStatus||control==listRefreshAction)return !compactMode;
        if(control==lyricsTrackAction)return ShowLyricsTrackAction;
        if(control==sunoLoginAction)return loginNoticeVisible;
        return true;
    }
    protected override void OnPaint(PaintEventArgs e) {
        if(WindowState==FormWindowState.Minimized||ClientSize.Width<=1||ClientSize.Height<=1)return;
        base.OnPaint(e); Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
        Skin.Line(g,new RectangleF(.5f,.5f,ClientSize.Width-1,ClientSize.Height-1),18,Skin.Edge);
        if(!sunoTabSelected) {
            Skin.Fill(g,trackCard,10,panel);
            if(!compactMode)using(Pen line=new Pen(Skin.Edge))g.DrawLine(line,SideInset,tracks.Top-5,PlayerWidth-SideInset,tracks.Top-5);
        }
        Skin.Glyph(g,"brand",new Rectangle(SideInset,9,25,28),mint);
        const string caption="SUNO MINI v"+Program.ReleaseVersion;
        var header=new Rectangle(48,8,Math.Max(1,onTop.Left-48-8),30);
        const TextFormatFlags flags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix;
        using(var brand=new Font("Segoe UI",11,FontStyle.Bold)) {
            Size size=TextRenderer.MeasureText(g,caption,brand,Size.Empty,flags);
            float scale=Math.Min((float)header.Width/size.Width,(float)header.Height/size.Height);
            if(scale>=1)TextRenderer.DrawText(g,caption,brand,header,ForeColor,flags);
            else using(var fitted=new Font(brand.FontFamily,brand.Size*scale,brand.Style))
                TextRenderer.DrawText(g,caption,fitted,header,ForeColor,flags);
        }
    }
    protected override void WndProc(ref Message m) {
        base.WndProc(ref m);
        if(m.Msg==0x84&&(int)m.Result==1) {
            Point p=PointToClient(new Point(unchecked((short)((long)m.LParam&0xffff)),unchecked((short)(((long)m.LParam>>16)&0xffff))));
            bool left=p.X<6,right=p.X>ClientSize.Width-7,top=p.Y<6,bottom=p.Y>ClientSize.Height-7;
            int hit=top?(left?13:right?14:12):bottom?(left?16:right?17:15):left?10:right?11:p.Y<42?2:1;
            m.Result=(IntPtr)hit;
        }
    }
    async Task PlaySelectedTrack() {
        int index=tracks.SelectedIndex;
        if(current==null||current.tracks==null||index<0||index>=current.tracks.Length)return;
        if(!current.tracks[index].enabled){ShowStatusFeedback("この曲は一時OFFです。目マークまたはSpaceでONに戻せます。",muted);return;}
        await Run("startTrack("+json.Serialize(current.tracks[index].id)+","+json.Serialize(current.queueToken)+")");
    }
    async Task ToggleTrack(int index) {
        if(!documentReady||switching||current==null||current.tracks==null||index<0||index>=current.tracks.Length||playlists.SelectedItem==null||NormalizeUrl(current.playlistUrl)!=playlists.SelectedItem.Url)return;
        Track track=current.tracks[index];
        settingsVersion++;
        await Run("toggleTrackEnabled("+json.Serialize(track.id)+","+json.Serialize(current.queueToken)+")");
        await Poll();
    }
    void DrawTrack(object sender,DrawItemEventArgs e) {
        if(e.Index<0 || current==null || current.tracks==null || e.Index>=current.tracks.Length) return;
        Track track=current.tracks[e.Index]; bool active=current.index==e.Index && track.enabled;
        Rectangle row=new Rectangle(e.Bounds.X,e.Bounds.Y+2,e.Bounds.Width,e.Bounds.Height-4);
        if(active||(e.State&DrawItemState.Selected)!=0) Skin.Fill(e.Graphics,row,10,active?Skin.ActiveSurface:panel);
        Color ink=track.enabled?(active?mint:ForeColor):muted;
        Skin.Glyph(e.Graphics,track.enabled?"eye":"eye-off",new Rectangle(e.Bounds.X+8,e.Bounds.Y,30,e.Bounds.Height),muted);
        const TextFormatFlags rowFlags=TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(e.Graphics,(e.Index+1).ToString("00"),Font,new Rectangle(e.Bounds.X+42,e.Bounds.Y,28,e.Bounds.Height),muted,rowFlags);
        TextRenderer.DrawText(e.Graphics,track.title+(track.enabled?"":"  · OFF"),Font,new Rectangle(e.Bounds.X+69,e.Bounds.Y,e.Bounds.Width-125,e.Bounds.Height),ink,rowFlags|TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics,Time(track.duration),Font,new Rectangle(e.Bounds.Right-53,e.Bounds.Y,45,e.Bounds.Height),muted,rowFlags|TextFormatFlags.Right);
    }
    SavedSettings LoadSettings() {
        string settingsPath=Path.Combine(settingsDirectory,"playlists.json");
        bool firstRun=!File.Exists(settingsPath);
        SavedSettings result=null;
        try { result=json.Deserialize<SavedSettings>(File.ReadAllText(settingsPath,Encoding.UTF8)); } catch { }
        if(result==null) {
            result=new SavedSettings();
            // A distribution seed is used only when no user settings file exists.
            // Deleting registrations saves an empty file, so the seeds stay deleted.
            if(firstRun) try {
                List<PlaylistEntry> samples=json.Deserialize<List<PlaylistEntry>>(File.ReadAllText(Path.Combine(root,"initial-library.json"),Encoding.UTF8));
                if(samples!=null) result.playlists=samples;
            } catch { }
        }
        if(result.playlists==null) result.playlists=new List<PlaylistEntry>();
        result.NormalizeModes();result.NormalizeVolume();
        result.playlists=result.playlists.Where(p=>p!=null&&NormalizeUrl(p.Url)!=null).GroupBy(p=>NormalizeUrl(p.Url)).Select(g=>{PlaylistEntry p=g.First();p.Url=NormalizeUrl(p.Url);return p;}).ToList();
        return result;
    }
    void Save() {
        try { string path=Path.Combine(settingsDirectory,"playlists.json"); File.WriteAllText(path+".tmp",json.Serialize(settings),new UTF8Encoding(false)); if(File.Exists(path)) File.Replace(path+".tmp",path,null); else File.Move(path+".tmp",path); } catch(Exception e) { status.Text="設定の保存に失敗しました: "+e.Message; }
    }
    public static string NormalizeUrl(string value) {
        Uri uri; if(!Uri.TryCreate((value??"").Trim(),UriKind.Absolute,out uri)||uri.Scheme!="https"||(uri.Host!="suno.com"&&uri.Host!="www.suno.com")||!uri.IsDefaultPort||!String.IsNullOrEmpty(uri.UserInfo)) return null;
        string[] parts=uri.AbsolutePath.Trim('/').Split('/'); Guid id;
        if(parts.Length!=2||(parts[0]!="playlist"&&parts[0]!="album")||!Guid.TryParse(parts[1],out id)) return null;
        return "https://suno.com/"+parts[0]+"/"+id.ToString();
    }
    async Task AddPlaylist() {
        using(Form dialog=new Form()) {
            dialog.Text="URLからPlaylist / Albumを登録"; dialog.Icon=Icon; dialog.ClientSize=new Size(570,208); dialog.StartPosition=FormStartPosition.CenterParent; dialog.BackColor=background; dialog.ForeColor=ForeColor; dialog.Font=Font; dialog.FormBorderStyle=FormBorderStyle.FixedDialog; dialog.MaximizeBox=false; dialog.MinimizeBox=false;
            Label label=new Label{Text="SUNOのPlaylist / Album URL",Bounds=new Rectangle(18,18,530,22)};
            TextBox input=new TextBox{Name="PlaylistUrl",AccessibleName="SUNO Playlist / Album URL",Bounds=new Rectangle(18,49,530,29),BackColor=panel,ForeColor=ForeColor};
            Label hint=new Label{Text="https://suno.com/playlist/… または /album/… を貼り付けてください。",Bounds=new Rectangle(18,89,530,40),ForeColor=muted};
            Button ok=new Button{Text="登録",Bounds=new Rectangle(444,153,103,31)};
            Button cancel=new Button{Text="キャンセル",DialogResult=DialogResult.Cancel,Bounds=new Rectangle(328,153,103,31)};
            ok.Click+=delegate {if(NormalizeUrl(input.Text)==null){hint.Text="SUNOのPlaylist / Album URLを確認してください。";hint.ForeColor=Color.FromArgb(241,166,149);input.Focus();return;}dialog.DialogResult=DialogResult.OK;};
            dialog.Controls.AddRange(new Control[]{label,input,hint,cancel,ok}); dialog.AcceptButton=ok;dialog.CancelButton=cancel;
            if(dialog.ShowDialog(this)!=DialogResult.OK) return;
            await RegisterPlaylist(input.Text);
        }
    }
    async Task<bool> RegisterPlaylist(string value) {
        string url=NormalizeUrl(value); if(url==null) throw new ArgumentException("SUNOのPlaylist / Album URLではありません。");
        PlaylistEntry existing=settings.playlists.Find(p=>p.Url==url); bool added=existing==null;
        if(existing==playlists.SelectedItem&&existing!=null) {ShowStatusFeedback("このリストは登録済みです。",muted);return false;}
        saving=true;
        try {
            if(added) {existing=new PlaylistEntry{Name=url.Contains("/album/")?"新しいAlbum":"新しいPlaylist",Url=url};settings.playlists.Add(existing);playlists.Items.Add(existing);}
            playlists.SelectedItem=existing;settings.selected=existing.Url;remove.Enabled=true;reload.Enabled=true;Save();
        } finally {saving=false;}
        await NavigateSelected();return added;
    }
    async Task RemoveSelectedPlaylist(bool ask) {
        PlaylistEntry selected=playlists.SelectedItem;if(selected==null) return;
        if(ask&&MessageBox.Show(this,"「"+selected.Name+"」を登録一覧から削除しますか？\n\nSUNO上のPlaylist / Albumと曲は残ります。再生中の曲は停止します。","プレイリストの登録を削除",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        saving=true;
        try {
            int index=playlists.SelectedIndex;settings.playlists.Remove(selected);playlists.Items.RemoveAt(index);
            playlists.SelectedIndex=Math.Min(index,playlists.Items.Count-1);
            settings.selected=playlists.SelectedItem==null?null:playlists.SelectedItem.Url;Save();
        } finally {saving=false;}
        if(!initialized&&playlists.SelectedItem==null)ShowEmptyLibrary();
        await NavigateSelected();
    }
    void ShowEmptyLibrary() {
        UpdateSunoLoginNotice(null);
        current=null;trackSignature="";displayedTrackIds=new string[0];tracks.Items.Clear();publicState="{\"connected\":false,\"track\":null}";
        title.Text="リスト管理からURLを登録";artist.Text="";
        status.Text="登録したPlaylist / Albumはありません";status.ForeColor=muted;
        previous.Enabled=play.Enabled=next.Enabled=remove.Enabled=reload.Enabled=false;
        ResetTrackAppearance();
        RefreshModeControls();
    }
    async Task Initialize() {
        // Create the same embedded control's handle even while its page is hidden.
        IntPtr playbackHandle=web.Handle;
        CoreWebView2EnvironmentOptions options=new CoreWebView2EnvironmentOptions(); options.AdditionalBrowserArguments="--autoplay-policy=no-user-gesture-required";
        playbackEnvironment=await CoreWebView2Environment.CreateAsync(null,Path.Combine(data,"webview"),options);
        await web.EnsureCoreWebView2Async(playbackEnvironment);
        SetPlaybackMuted(qaDirectory!=null);
        web.CoreWebView2.WebResourceResponseReceived += ObserveLyricsResponse;
        web.CoreWebView2.WebResourceResponseReceived += async delegate(object sender,CoreWebView2WebResourceResponseReceivedEventArgs e) {
            string url=SafeCover(e.Request.Uri);
            if(url==""||e.Response.StatusCode!=200||coverCache.ContainsKey(url)) return;
            try {
                if(!e.Response.Headers.GetHeader("Content-Type").StartsWith("image/",StringComparison.OrdinalIgnoreCase)) return;
                using(Stream source=await e.Response.GetContentAsync()) using(MemoryStream buffer=new MemoryStream()) {
                    if(source==null) return;
                    byte[] chunk=new byte[32768]; int size;
                    while((size=await source.ReadAsync(chunk,0,chunk.Length))>0) { if(buffer.Length+size>2000000) return; buffer.Write(chunk,0,size); }
                    if(closing||coverCache.ContainsKey(url)) return;
                    coverCache[url]=buffer.ToArray(); coverOrder.Enqueue(url);
                    while(coverOrder.Count>32) coverCache.Remove(coverOrder.Dequeue());
                    if(lastCover==url) LoadCover(url,imageVersion);
                }
            } catch(Exception error) { if(qaDirectory!=null) File.WriteAllText(Path.Combine(qaDirectory,"cover-error.txt"),error.Message,new UTF8Encoding(false)); }
        };
        if(qaDirectory!=null) web.CoreWebView2.WebResourceResponseReceived += delegate(object sender,CoreWebView2WebResourceResponseReceivedEventArgs e) {
            if(e.Response.StatusCode>=400) {
                Uri requestUri;
                if(Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out requestUri)) File.AppendAllText(Path.Combine(qaDirectory,"suno-http-errors.txt"),e.Response.StatusCode+" "+requestUri.GetLeftPart(UriPartial.Path)+Environment.NewLine,new UTF8Encoding(false));
            }
        };
        web.CoreWebView2.Settings.AreDefaultContextMenusEnabled=true;
        web.CoreWebView2.Settings.AreDevToolsEnabled=false;
        web.CoreWebView2.Settings.IsWebMessageEnabled=false;
        web.CoreWebView2.PermissionRequested += delegate(object sender,CoreWebView2PermissionRequestedEventArgs e) {
            Uri origin;
            bool suno=Uri.TryCreate(e.Uri,UriKind.Absolute,out origin)&&origin.Scheme=="https"&&(origin.Host=="suno.com"||origin.Host=="www.suno.com");
            e.State=suno&&e.PermissionKind==CoreWebView2PermissionKind.Autoplay?CoreWebView2PermissionState.Allow:CoreWebView2PermissionState.Deny;
        };
        await web.CoreWebView2.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Autoplay,"https://suno.com",CoreWebView2PermissionState.Allow);
        await web.CoreWebView2.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Autoplay,"https://www.suno.com",CoreWebView2PermissionState.Allow);
        web.CoreWebView2.NavigationStarting += delegate(object sender,CoreWebView2NavigationStartingEventArgs e) {
            Uri uri;if(e.Uri!="about:blank"&&(!Uri.TryCreate(e.Uri,UriKind.Absolute,out uri)||uri.Scheme!="https")){e.Cancel=true;return;}
            activeNavigationId=e.NavigationId;documentVersion++;documentReady=false;lastNavigationFailed=false;obsAudio.Reset();if(lyricsOutputAllowed)lyricsObservation.BeginDocument();
            UpdateSunoLoginNotice(null);
            ResetCurrentLyrics();
            FollowLyrics(null);
            current=null;previous.Enabled=play.Enabled=next.Enabled=false;RefreshModeControls();publicState="{\"connected\":false,\"track\":null}";
        };
        web.CoreWebView2.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e){
            if(e.NavigationId!=activeNavigationId)return;documentReady=e.IsSuccess;lastNavigationFailed=!e.IsSuccess;
            if(!e.IsSuccess&&!closing) {status.Text="SUNOの読み込みに失敗しました。「曲一覧を更新」で再試行できます。";listRefreshStatus.Text="曲一覧を読み込めませんでした";}
        };
        await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(Path.Combine(root,"player-bridge.js"),Encoding.UTF8));
        await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(File.ReadAllText(Path.Combine(root,"media-bridge.js"),Encoding.UTF8));
        initialized=true;
        await NavigateSelected(); timer.Start();
    }
    async void ObserveLyricsResponse(object sender,CoreWebView2WebResourceResponseReceivedEventArgs e) {
        await ReadLyricsResponse(e,null,null);
    }
    async Task ReadLyricsResponse(CoreWebView2WebResourceResponseReceivedEventArgs e,OfficialLyricsReader reader,string readerSongId) {
        if(closing||settings.officialLyricsConsent!=true||!settings.lyricsEnabled||reader!=null&&!reader.IsCurrent(readerSongId,e))return;
        string url=e.Request.Uri;
        int code=e.Response.StatusCode;
        LyricsObserverMetrics observation=lyricsObservation.Observe(url,code);
        if(observation==null||!observation.knownRoute)return;
        string id=LyricsResponse.SongId(url);
        int document=documentVersion,navigation=navigationVersion,consent=lyricsConsentVersion;
        Uri origin=web.Source;
        Func<bool> isCurrent=()=>!closing&&settings.officialLyricsConsent==true&&settings.lyricsEnabled&&lyricsConsentVersion==consent&&
            document==documentVersion&&navigation==navigationVersion&&origin.Equals(web.Source)&&documentReady&&!switching&&
            playlists.SelectedItem!=null&&NormalizeUrl(origin.AbsoluteUri)==playlists.SelectedItem.Url&&
            (reader==null||reader==lyricsReader&&reader.IsCurrent(id,e)&&CurrentLyricsSongId()==id);
        if(!IsSunoDocument(origin)||!isCurrent()){observation.Stage=LyricsObserverStage.DocumentChanged;return;}
        bool success=code>=200&&code<300&&code!=202;
        if(!success&&code!=202&&code!=401&&code!=403&&code!=404&&code!=429&&!(code>=500&&code<=599)) {
            observation.Stage=LyricsObserverStage.HttpFailure;return;
        }
        try {
            // Start the content read while WebView2 is still dispatching its response event.
            // Sample the bridge generation before either asynchronous operation completes.
            var payloadTask=success?ReadLyricsPayload(e.Response,id,observation,isCurrent):null;
            // The Suno playbar can switch to the new song before the next native poll.
            // Check the live song for primary-browser responses and cache by its exact ID.
            string liveCheck=reader==null?"window.SunoMini?.expectsLyrics("+json.Serialize(id)+") === true && ":"";
            var tokenTask=web.CoreWebView2.ExecuteScriptAsync(liveCheck+"window.SunoMiniMedia?.observationToken()");
            var payload=payloadTask==null?null:await payloadTask;
            string token=await tokenTask;
            int generation;if(!Int32.TryParse(token,out generation)){observation.Stage=LyricsObserverStage.BridgeUnavailable;return;}
            observation.bridgeAvailable=true;
            if(!isCurrent()){observation.Stage=LyricsObserverStage.DocumentChanged;return;}
            if(success) {
                if(payload==null)return;
                object rows;if(payload.TryGetValue("aligned_lyrics",out rows))observation.alignedLyricRows=((List<object>)rows).Count;
                if(payload.TryGetValue("aligned_words",out rows))observation.alignedWordRows=((List<object>)rows).Count;
            }
            if(!isCurrent()){observation.Stage=LyricsObserverStage.DocumentChanged;return;}
            observation.Stage=LyricsObserverStage.BridgeCallFailed;
            string accepted=await web.CoreWebView2.ExecuteScriptAsync("window.SunoMiniMedia?.observeLyrics("+json.Serialize(id)+","+json.Serialize(payload)+","+code+","+generation+",'webview')");
            observation.Stage=accepted=="true"?LyricsObserverStage.Accepted:LyricsObserverStage.BridgeRejected;
        }catch {observation.Stage=LyricsObserverStage.BridgeCallFailed;}
    }
    static async Task<Dictionary<string,object>> ReadLyricsPayload(CoreWebView2WebResourceResponseView response,string id,LyricsObserverMetrics observation,Func<bool> isCurrent) {
        observation.Stage=LyricsObserverStage.ReadingContent;
        try {
            using(Stream body=await response.GetContentAsync())using(MemoryStream buffer=new MemoryStream()) {
                if(!isCurrent()){observation.Stage=LyricsObserverStage.DocumentChanged;return null;}
                if(body==null){observation.Stage=LyricsObserverStage.EmptyContent;return null;}
                byte[] chunk=new byte[32768];int size;
                while((size=await body.ReadAsync(chunk,0,chunk.Length))>0) {
                    if(!isCurrent()){observation.Stage=LyricsObserverStage.DocumentChanged;return null;}
                    if(buffer.Length+size>2000000){observation.Stage=LyricsObserverStage.OversizedContent;return null;}
                    buffer.Write(chunk,0,size);
                }
                var payload=LyricsResponse.Payload(new UTF8Encoding(false,true).GetString(buffer.ToArray()),id);
                if(payload==null)observation.Stage=LyricsObserverStage.UnsupportedPayload;
                return payload;
            }
        }catch {observation.Stage=LyricsObserverStage.ContentReadFailed;return null;}
    }
    static bool IsSunoDocument(Uri source) {
        return source!=null&&source.IsAbsoluteUri&&source.Scheme=="https"&&source.IsDefaultPort&&source.UserInfo==""&&
            (source.Host=="suno.com"||source.Host=="www.suno.com");
    }
    void CancelListRefresh() {
        var request=listRefreshRequest;
        listRefreshRequest=null;
        if(request!=null)request.Cancel();
    }
    async Task RefreshPlaylistFromUi() {
        if(!initialized||switching||closing||playlists.SelectedItem==null||listRefreshRequest!=null)return;
        if(current==null) {
            // A failed initial navigation has no playing document to keep.
            if(lastNavigationFailed||documentReady)await NavigateSelected();
            else listRefreshStatus.Text="一覧を読み込み中です";
            return;
        }
        var request=CancellationTokenSource.CreateLinkedTokenSource(windowLifetime.Token);
        listRefreshRequest=request;
        listRefreshStatus.Text="曲一覧を更新中…";
        RefreshModeControls();
        try {
            var result=await RefreshSelectedPlaylistInPlaceAsync(request.Token);
            if(request!=listRefreshRequest||closing)return;
            if(result.Status=="updated"||result.Status=="unchanged") {
                var changes=new List<string>();
                if(result.Added>0)changes.Add(result.Added+"曲追加");
                if(result.Removed>0)changes.Add(result.Removed+"曲削除");
                if(result.WasReordered)changes.Add("曲順変更");
                if(result.Status=="unchanged")changes.Add("変更なし");
                string detail=changes.Count==0?"":"（"+String.Join("・",changes)+"）";
                listRefreshStatus.Text=String.Format("全{0}曲 · {1:HH:mm} 更新{2}",result.Count,DateTime.Now,detail);
                await Poll();
            } else if(result.Status=="unavailable") {
                listRefreshStatus.Text="更新できませんでした · もう一度お試しください";
            } else listRefreshStatus.Text="更新を中断しました";
        } catch(OperationCanceledException) {
            if(request==listRefreshRequest&&!closing)listRefreshStatus.Text="更新を中断しました";
        } catch(Exception) {
            if(request==listRefreshRequest&&!closing)listRefreshStatus.Text="更新できませんでした · もう一度お試しください";
        } finally {
            if(request==listRefreshRequest)listRefreshRequest=null;
            request.Dispose();
            if(!closing)RefreshModeControls();
        }
    }
    Task NavigateSelected() {return NavigateSelectedCore(false);}
    async Task NavigateSelectedCore(bool forceFresh) {
        if(!initialized) return;
        CancelListRefresh();
        listRefreshStatus.Text="曲一覧";
        ResetCurrentLyrics();
        switching=true;int version=++navigationVersion;
        UpdateSunoLoginNotice(null);
        documentReady=false;
        FollowLyrics(null);
        previous.Enabled=play.Enabled=next.Enabled=false;current=null;trackSignature="";displayedTrackIds=new string[0];tracks.Items.Clear();
        title.Text="プレイリストを読み込み中";artist.Text="";status.Text="読み込み中…";status.ForeColor=muted;statusFeedbackUntil=DateTime.MinValue;
        ResetTrackAppearance();RefreshModeControls();
        try {
            await Run("pause()");
            if(version!=navigationVersion)return;
            PlaylistEntry selected=playlists.SelectedItem;
            if(selected==null) {settings.selected=null;Save();web.CoreWebView2.Navigate("about:blank");ShowEmptyLibrary();return;}
            settings.selected=selected.Url; Save();remove.Enabled=reload.Enabled=true;
            publicState="{\"connected\":false,\"track\":null}";
            activeNavigationId=0;
            if(forceFresh)NavigatePlaylistFresh(web.CoreWebView2,selected.Url);else web.CoreWebView2.Navigate(selected.Url);
        } finally { if(version==navigationVersion)switching=false; }
    }
    async Task<object> Run(string method) {
        if(!initialized||web.CoreWebView2==null) return null;
        bool transport=method.StartsWith("start(")||method.StartsWith("startTrack(")||method.StartsWith("move(")||method=="resume()"||method=="toggle()"||method.StartsWith("seek(");
        if(transport&&(!documentReady||switching||current==null||!current.ready||playlists.SelectedItem==null||NormalizeUrl(current.playlistUrl)!=playlists.SelectedItem.Url))return null;
        string source=web.Source==null?"":web.Source.ToString();
        if(!source.StartsWith("https://suno.com/")&&!source.StartsWith("https://www.suno.com/")) return null;
        if(transport||method=="stop()"||method=="pause()"){obsAudioTransportVersion++;obsAudio.Reset();}
        try {
            return await web.CoreWebView2.ExecuteScriptAsync("window.SunoMini ? window.SunoMini."+method+" : null");
        }
        catch(Exception e) { status.Text="SUNOとの接続を確認してください: "+e.Message; return null; }
    }
    async Task Poll() {
        if(!initialized||!documentReady||polling||switching||closing||playlists.SelectedItem==null) return;
        polling=true;int version=navigationVersion,optionsVersion=settingsVersion,document=documentVersion,audioVersion=obsAudioTransportVersion;
        Func<bool> isCurrent=()=>!closing&&documentReady&&document==documentVersion&&version==navigationVersion&&optionsVersion==settingsVersion&&playlists.SelectedItem!=null;
        try {
            object raw=await Run("state("+PlaybackOptions()+")");
            if(!isCurrent())return;
            Snapshot snapshot=raw==null||raw.ToString()=="null"?null:json.Deserialize<Snapshot>(raw.ToString());
            if(!ApplyPlaybackSnapshot(snapshot)){obsAudio.Reset();return;}
            if(audioVersion==obsAudioTransportVersion) {
                confirmedPlaybackPoll++;
                Volatile.Write(ref obsAudioBrowserPid,unchecked((int)web.CoreWebView2.BrowserProcessId));
                obsAudio.Update(snapshot,restoringPlayback||web.CoreWebView2.IsMuted?0:settings.volume);
            }
            await ApplyDeferredPlaylistTransitionAsync(snapshot);
            if(qaDirectory!=null && !snapshot.ready) {
                string diagnostic=await web.CoreWebView2.ExecuteScriptAsync("({title:document.title,url:location.origin+location.pathname,width:innerWidth,height:innerHeight,visibility:document.visibilityState,text:document.body?document.body.innerText.slice(0,2000):''})");
                File.WriteAllText(Path.Combine(qaDirectory,"suno-load-diagnostic.json"),diagnostic,new UTF8Encoding(false));
            }
        } catch(Exception e) {
            if(isCurrent()) {
                UpdateSunoLoginNotice(null);
                if(lyricsCardWindow!=null&&!lyricsCardWindow.IsDisposed)lyricsCardWindow.UpdateTrack(null,false,"曲情報を確認しています");
                publicState=json.Serialize(new {connected=false,track=(Track)null,error=e.Message}); status.Text="曲情報を取得できません: "+e.Message;
            }
        }
        finally { polling=false; }
    }
    bool ApplyPlaybackSnapshot(Snapshot snapshot) {
        // A same-site page can report the login state without being the selected playlist.
        UpdateSunoLoginNotice(snapshot==null?null:snapshot.sunoLoginState);
        if(snapshot==null||NormalizeUrl(snapshot.playlistUrl)!=playlists.SelectedItem.Url) {
            current=null;ResetCurrentLyrics();FollowLyrics(null);publicState="{\"connected\":false,\"track\":null}";
            RefreshModeControls();
            if(snapshot==null)status.Text="SUNO画面で読み込み状態を確認してください。";
            return false;
        }
        current=snapshot;Render();
        return true;
    }
    void Render() {
        int count=current.tracks==null?0:current.tracks.Length;
        int playable=PlayableCount;
        string playbackError=current.error;
        if(String.IsNullOrEmpty(playbackError)&&current.ready&&current.track!=null&&!current.track.playing&&
            current.playbackDiagnostics!=null&&current.playbackDiagnostics.audioErrorCode!=0)
            playbackError="音声を読み込めませんでした。曲一覧を更新するか、SUNO画面で確認してください。";
        if(!String.IsNullOrEmpty(playbackError)||(current.ready&&playable==0)||DateTime.UtcNow>=statusFeedbackUntil) {
            status.Text=!String.IsNullOrEmpty(playbackError)?playbackError:!current.ready?(current.expected>0?"読み込み中  "+count+" / "+current.expected+"曲":"読み込み中…"):
                count>0&&playable==0?"全曲OFFです。曲一覧の目マークまたはSpaceでONに戻せます。":
                playable==count?count+"曲":playable+"曲 ON  ·  "+(count-playable)+"曲 OFF";
            status.ForeColor=muted;
        }
        if(listRefreshStatus.Text=="一覧を読み込み中です"&&current.ready)listRefreshStatus.Text="曲一覧";
        play.Enabled=current.ready&&(playable>0||current.canResumeRetained);previous.Enabled=current.ready&&current.canPrevious;next.Enabled=current.ready&&current.canNext;
        if(current.ready&&playlists.SelectedItem!=null&&!String.IsNullOrWhiteSpace(current.playlistTitle)) {
            PlaylistEntry entry=(PlaylistEntry)playlists.SelectedItem;
            if(entry.Name!=current.playlistTitle) { entry.Name=current.playlistTitle; saving=true; int i=playlists.SelectedIndex; playlists.Items[i]=entry; playlists.SelectedIndex=i; saving=false; Save(); }
        }
        string signature=String.Join("|",(current.tracks??new Track[0]).Select(t=>t.id+":"+t.title));
        if(signature!=trackSignature) {
            int previousSelection=tracks.SelectedIndex;
            string selectedId=previousSelection>=0&&previousSelection<displayedTrackIds.Length?displayedTrackIds[previousSelection]:null;
            var rows=current.tracks??new Track[0];
            tracks.BeginUpdate();tracks.Items.Clear();
            foreach(Track row in rows)tracks.Items.Add(row.title);
            displayedTrackIds=rows.Select(row=>row.id).ToArray();
            tracks.SelectedIndex=selectedId==null?-1:Array.IndexOf(displayedTrackIds,selectedId);
            tracks.EndUpdate();trackSignature=signature;
        }
        for(int i=0;i<count;i++)tracks.Items[i]=current.tracks[i].title+" / "+(current.tracks[i].enabled?"ON":"OFF");
        tracks.Invalidate();
        Track track=current.track;
        Track publishedTrack=WithCurrentTrackLyrics(track);
        if(track!=null) {
            if(settings.officialLyricsConsent==true)lastObservedSongId=track.id;
            title.Text=track.title; artist.Text=track.artist;
            SetPlayAppearance(track.playing);time.Text=Time(track.position)+"  /  "+Time(track.duration);
            if(!seeking) seek.Value=track.duration>0?(int)Math.Max(0,Math.Min(1000,track.position/track.duration*1000)):0;
            string image=SafeCover(track.cover);
            if(image!=lastCover) { lastCover=image; LoadCover(image,++imageVersion); }
        } else {
            title.Text=current.ready?"再生待ち":"プレイリストを読み込み中";artist.Text="";
            ResetTrackAppearance();
        }
        publicState=json.Serialize(new {connected=current.ready&&track!=null,track=publishedTrack,playlist=current.playlistTitle,index=current.index,count=count,repeat=settings.repeat,repeatMode=settings.repeatMode,shuffle=settings.shuffle,lyricsEnabled=settings.lyricsEnabled&&settings.officialLyricsConsent==true,playbackDiagnostics=current.playbackDiagnostics});
        RefreshModeControls();
    }
    void LoadCover(string url,int version) {
        if(url=="") {cover.ReplaceImage(null);return;}
        try {
            byte[] bytes;
            if(!coverCache.TryGetValue(url,out bytes)||version!=imageVersion||closing) return;
            using(MemoryStream stream=new MemoryStream(bytes)) using(Image image=Image.FromStream(stream)) { if(version==imageVersion) cover.ReplaceImage(new Bitmap(image)); }
        } catch(Exception error) { if(qaDirectory!=null) File.WriteAllText(Path.Combine(qaDirectory,"cover-error.txt"),error.ToString(),new UTF8Encoding(false)); }
    }
    static string SafeCover(string value) { Uri uri; return Uri.TryCreate(value,UriKind.Absolute,out uri)&&uri.Scheme=="https"&&(uri.Host.EndsWith(".suno.ai")||uri.Host.EndsWith(".suno.com"))&&String.IsNullOrEmpty(uri.UserInfo)?value:""; }
    static string Number(double value) { return (Double.IsNaN(value)||Double.IsInfinity(value)?0:value).ToString(System.Globalization.CultureInfo.InvariantCulture); }
    static string Time(double value) { if(Double.IsNaN(value)||Double.IsInfinity(value)) return "0:00"; int n=(int)Math.Max(0,value); return (n/60)+":"+(n%60).ToString("00"); }

    void StartServer() {
        listener=new TcpListener(IPAddress.Loopback,obsPort); listener.Start();
        Task.Run(async delegate {
            while(!closing) {
                TcpClient client;
                try { client=await listener.AcceptTcpClientAsync(); } catch { break; }
                DispatchClient(client);
            }
        });
    }
    void DispatchClient(TcpClient client) {
        // Each connection must run independently of the accept loop.
        Task.Run(delegate { Serve(client); });
    }
    void Serve(TcpClient client) {
        using(client) {
            try {
                client.ReceiveTimeout=3000; client.SendTimeout=3000;
                NetworkStream stream=client.GetStream(); List<byte> bytes=new List<byte>();
                while(bytes.Count<8192) { int b=stream.ReadByte(); if(b<0) return; bytes.Add((byte)b); int n=bytes.Count; if(n>=4&&bytes[n-4]==13&&bytes[n-3]==10&&bytes[n-2]==13&&bytes[n-1]==10) break; }
                string request=Encoding.ASCII.GetString(bytes.ToArray()); string[] lines=request.Split(new string[]{"\r\n"},StringSplitOptions.None);
                string[] first=lines[0].Split(' '); Dictionary<string,string> headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(string line in lines.Skip(1)) { int colon=line.IndexOf(':'); if(colon>0) headers[line.Substring(0,colon)]=line.Substring(colon+1).Trim(); }
                int code=200; string mime="application/json; charset=utf-8"; byte[] body;
                string path=first.Length>1?first[1]:"";
                string route=path.Split('?')[0];
                string host,siteHeader,destination,mode;
                bool loopbackHost=headers.TryGetValue("Host",out host)&&host==client.Client.LocalEndPoint.ToString();
                bool crossSite=headers.TryGetValue("Sec-Fetch-Site",out siteHeader)&&siteHeader=="cross-site";
                // A local file-based OBS loader may navigate from a null origin.
                // Only its constant image and top-level document can cross origins.
                headers.TryGetValue("Sec-Fetch-Dest",out destination);
                bool bootstrap=(route=="/obs-audio-ready.png"&&destination=="image")||
                    (route=="/obs-audio"&&destination=="document"&&headers.TryGetValue("Sec-Fetch-Mode",out mode)&&mode=="navigate");
                bool allowed=loopbackHost&&(!crossSite||bootstrap);
                if(!allowed||first[0]!="GET") { code=403; body=Encoding.UTF8.GetBytes("{}"); }
                else if(route=="/state") body=Encoding.UTF8.GetBytes(StateWithLyricsDiagnostics());
                else if(route=="/obs-audio-state") body=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(obsAudio.State(path=="/obs-audio-state?listen=1")));
                else if(route=="/obs-audio-ready.png") {
                    if(File.Exists(Path.Combine(root,"web","obs-audio.html"))&&File.Exists(Path.Combine(root,"web","obs-audio.js"))) {
                        mime="image/png";body=ObsAudioReadyPng;
                    } else {code=404;body=Encoding.UTF8.GetBytes("{}");}
                }
                else if(route=="/obs-audio-stream") {
                    if(obsAudio.SendAudio(stream,path))return;
                    code=404;body=Encoding.UTF8.GetBytes("{}");
                }
                else if(route=="/health") body=Encoding.UTF8.GetBytes("{\"app\":\"suno-standalone-player\",\"version\":\""+Program.ReleaseVersion+"\"}");
                else if(route=="/overlay"||route=="/overlay.js"||route=="/overlay.css"||route=="/cover"||route=="/cover.js"||route=="/cover.css"||route=="/lyrics-timeline.js"||route=="/obs-audio"||route=="/obs-audio.js") {
                    string name=route=="/overlay"?"overlay.html":route=="/cover"?"cover.html":route=="/obs-audio"?"obs-audio.html":route.Substring(1);
                    body=File.ReadAllBytes(Path.Combine(root,"web",name)); mime=route.EndsWith(".js")?"text/javascript; charset=utf-8":route.EndsWith(".css")?"text/css; charset=utf-8":"text/html; charset=utf-8";
                } else { code=404; body=Encoding.UTF8.GetBytes("{}"); }
                string csp=route.StartsWith("/obs-audio",StringComparison.Ordinal)?
                    "default-src 'none'; script-src 'self'; style-src 'unsafe-inline'; media-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'":
                    "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src https://*.suno.ai https://*.suno.com; media-src https://*.suno.ai https://*.suno.com; connect-src 'self'; object-src 'none'; frame-ancestors 'self'; base-uri 'none'";
                string response="HTTP/1.1 "+code+" "+(code==200?"OK":"Error")+"\r\nContent-Type: "+mime+"\r\nContent-Length: "+body.Length+"\r\nConnection: close\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nContent-Security-Policy: "+csp+"\r\n\r\n";
                byte[] header=Encoding.ASCII.GetBytes(response); stream.Write(header,0,header.Length); stream.Write(body,0,body.Length);
            } catch { }
        }
    }

    string StateWithLyricsDiagnostics() {
        // The server may read this while navigation/polling has no accepted queue snapshot.
        // Use a separate serializer and the synchronized ledger; never read WebView/UI from its thread.
        var serializer=new JavaScriptSerializer();
        var state=serializer.Deserialize<Dictionary<string,object>>(publicState);
        object trackValue,idValue;string id=null;
        var track=state.TryGetValue("track",out trackValue)?trackValue as Dictionary<string,object>:null;
        if(!lyricsOutputAllowed) {
            state["lyricsEnabled"]=false;
            state["lyricsDiagnostics"]=null;
            object mediaValue;
            var media=track!=null&&track.TryGetValue("media",out mediaValue)?mediaValue as Dictionary<string,object>:null;
            if(media!=null) {
                media["lines"]=new LyricLine[0];
                media["publicLyrics"]=null;
                media["lyricsSource"]=media["lyricsStatus"]=null;
                media["lyricsHttpStatus"]=0;
            }
            return serializer.Serialize(state);
        }
        if(track!=null&&track.TryGetValue("id",out idValue))id=idValue as string;
        string context=id!=null?"current":lastObservedSongId!=null?"last-observed":"none";
        state["lyricsDiagnostics"]=lyricsObservation.Snapshot(id??lastObservedSongId,context);
        return serializer.Serialize(state);
    }
    void BindVolumeControls(VolumeControls control) {
        control.VolumeRequested+=async value=>{await SetVolume(value);};
        control.PresetRequested+=async index=>{
            if(index>=0&&index<settings.volumePresets.Count&&settings.volumePresets[index].configured)
                await SetVolume(settings.volumePresets[index].volume);
        };
        control.EditRequested+=delegate{EditVolumePresets(control.FindForm());};
    }
    async Task SetVolume(double value) {
        obsAudioTransportVersion++;obsAudio.Reset();
        settings.volume=VolumeControls.Normalize(value);settingsVersion++;
        RefreshVolumeControls();volumeSaveTimer.Stop();volumeSaveTimer.Start();
        await Run("configure("+PlaybackOptions()+")");
    }
    void RefreshVolumeControls() {
        settings.NormalizeVolume();volumeControls.UpdateState(settings.volume,settings.volumePresets);
        if(coverWindow!=null&&!coverWindow.IsDisposed)coverWindow.VolumePanel.UpdateState(settings.volume,settings.volumePresets);
    }
    void EditVolumePresets(Form owner) {
        using(var dialog=new VolumePresetDialog(settings.volumePresets,settings.volume)) {
            dialog.Icon=Icon;
            if(dialog.ShowDialog(owner??this)!=DialogResult.OK)return;
            settings.volumePresets=dialog.Result;settings.NormalizeVolume();Save();RefreshVolumeControls();
        }
    }
    void ShowSunoPage() {SetMainTabVisible(true);if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;Activate();}
    string CurrentLyricsSongId() {
        Guid song;
        return documentReady&&!switching&&current!=null&&current.ready&&current.track!=null&&playlists.SelectedItem!=null&&
            NormalizeUrl(current.playlistUrl)==playlists.SelectedItem.Url&&Guid.TryParseExact(current.track.id,"D",out song)?song.ToString("D"):null;
    }
    IWin32Window LyricsPageOwner {
        get {return coverWindow!=null&&coverWindow.Visible?(IWin32Window)coverWindow:this;}
    }
    void FollowLyrics(string songId,bool loadInBackground=false,bool showPage=false) {
        if(closing||settings.officialLyricsConsent!=true||playbackEnvironment==null)return;
        if(lyricsReader==null&&(loadInBackground||showPage)&&songId!=null) {
            OfficialLyricsReader reader=null;
            reader=new OfficialLyricsReader(playbackEnvironment,(id,e)=>ReadLyricsResponse(e,reader,id),
                ()=>!closing&&settings.officialLyricsConsent==true&&settings.lyricsEnabled);
            lyricsReader=reader;
        }
        if(lyricsReader==null)return;
        if(showPage)lyricsReader.ShowPage(songId,LyricsPageOwner);
        else lyricsReader.Follow(songId,loadInBackground);
    }
    void CloseLyricsReader() {
        var reader=lyricsReader;
        lyricsReader=null;
        if(reader!=null)reader.Dispose();
    }
    async Task<McpLyricFetch> FetchConnectedLyrics(string id,CancellationToken cancel) {
        string token=await lyricsAuthorization.GetAccessTokenAsync(cancel);
        if(String.IsNullOrEmpty(token))return MissingLyricsGrant(cancel);
        var result=await lyricsClient.FetchAsync(id,token,cancel);
        if(result.Status!="unauthorized")return result;
        cancel.ThrowIfCancellationRequested();
        lyricsAuthorization.ClearInvalidAccessToken(token);
        token=await lyricsAuthorization.GetAccessTokenAsync(cancel);
        if(String.IsNullOrEmpty(token))return MissingLyricsGrant(cancel);
        return await lyricsClient.FetchAsync(id,token,cancel);
    }
    McpLyricFetch MissingLyricsGrant(CancellationToken cancel) {
        cancel.ThrowIfCancellationRequested();
        return new McpLyricFetch(lyricsAuthorization.IsConnected?"transient":"unauthorized");
    }
    async Task EditLyricsConsent() {
        if(lyricsSettingsOpen||closing)return;
        lyricsSettingsOpen=true;
        try {await ShowLyricsConsentDialog();}
        finally {
            lyricsSettingsOpen=false;
            if(!closing)RefreshLyricsSettingsButton();
        }
    }
    async Task ApplyLyricsConsent(bool allowed) {
        if(settings.officialLyricsConsent==allowed)return;
        settings.officialLyricsConsent=allowed;
        lyricsOutputAllowed=allowed;
        lyricsConsentVersion++;
        if(!allowed) {
            ResetCurrentLyrics();
            CloseLyricsReader();
            connectedLyrics.Clear();
            localLyrics.Clear();
            lyricsObservation.Reset();
            lastObservedSongId=null;
        }
        if(current!=null)Render();
        else {
            RefreshModeControls();
            if(!allowed)publicState="{\"connected\":false,\"track\":null}";
        }
        Save();
        if(!allowed&&initialized&&IsSunoDocument(web.Source)) {
            try {await web.CoreWebView2.ExecuteScriptAsync("window.SunoMiniMedia?.clearLyrics()");}
            catch(Exception) {System.Diagnostics.Trace.WriteLine("Suno lyric cache could not be cleared in the previous document.");}
        }
    }
    void ShowOfficialLyrics() {
        if(settings.officialLyricsConsent!=true)return;
        string id=CurrentLyricsSongId();
        if(id!=null)FollowLyrics(id,showPage:true);
    }
    void EnsureCoverWindow() {
        if(coverWindow!=null&&!coverWindow.IsDisposed)return;
        coverWindow=new CoverWindow(data);
        coverWindow.ControlsCollapsed=settings.coverControlsCollapsed;
        coverWindow.ControlsCollapsedChanged+=delegate{settings.coverControlsCollapsed=coverWindow.ControlsCollapsed;Save();};
        coverWindow.ThemeRequested+=delegate{ToggleTheme();};
        coverWindow.TransportRequested+=async command=>{await Run(command);await Poll();};
        coverWindow.ShuffleRequested+=async delegate{await SetPlaybackModes(!settings.shuffle,settings.repeatMode);};
        coverWindow.RepeatRequested+=async delegate{await CycleRepeat();};
        coverWindow.LyricsRequested+=async delegate{await RequestLyricsDisplayToggle();};
        coverWindow.DockRequested+=async delegate{await ToggleCoverDock();};
        coverWindow.SunoRequested+=ShowOfficialLyrics;
        BindVolumeControls(coverWindow.VolumePanel);RefreshVolumeControls();RefreshModeControls();
    }
    async Task OpenCover() {
        try {
            EnsureCoverWindow();RefreshModeControls();
            if(!coverDocked){coverWindow.Show();coverWindow.WindowState=FormWindowState.Normal;coverWindow.Activate();}
            else {Activate();coverHost.Focus();}
            await coverWindow.Initialize();
        } catch(Exception error){status.Text="歌詞カバーを開けません: "+error.Message;}
    }
    void UpdateCompactButton() {
        compact.Enabled=!coverDocked;compact.Text=compactMode?"曲一覧を表示":"コンパクト";
        compact.AccessibleName=compact.Text;tips.SetToolTip(compact,compactMode?"プレーヤーを広げて曲一覧を表示する":"コンパクト表示にして曲一覧を閉じる");
        openCoverItem.Available=!coverDocked;
        dockCoverItem.Text=coverDocked?"本体から分離":"本体に合体";
    }
    void FitToWorkArea() {
        Rectangle work=Screen.FromControl(this).WorkingArea;
        Size size=new Size(Math.Max(MinimumSize.Width,Math.Min(Width,work.Width)),Math.Max(MinimumSize.Height,Math.Min(Height,work.Height)));
        Size=size;Location=new Point(Math.Max(work.Left,Math.Min(Left,work.Right-Width)),Math.Max(work.Top,Math.Min(Top,work.Bottom-Height)));
    }
    async Task ToggleCoverDock() {
        if(dockChanging)return;dockChanging=true;
        try {
            EnsureCoverWindow();
            if(WindowState!=FormWindowState.Normal)WindowState=FormWindowState.Normal;
            if(!coverDocked) {
                playerSizeBeforeDock=playerBoundsBeforeBrowser.HasValue?playerBoundsBeforeBrowser.Value.Size:ClientSize;
                playerBoundsBeforeBrowser=null;compactBeforeDock=compactMode;
                int requestedCoverWidth=Math.Max(340,Math.Min(500,coverWindow.ClientSize.Width));
                dockPlayerFraction=playerSizeBeforeDock.Width/(double)(playerSizeBeforeDock.Width+requestedCoverWidth);
                coverDocked=true;compactMode=false;MinimumSize=DockedMinimum;
                ClientSize=new Size(playerSizeBeforeDock.Width+requestedCoverWidth+24,Math.Max(expandedPlayerSize.Height,playerSizeBeforeDock.Height));
                coverWindow.AttachTo(coverHost);FitToWorkArea();
            } else {
                coverDocked=false;compactMode=compactBeforeDock;coverHost.Visible=false;
                MinimumSize=compactMode?CompactMinimum:ExpandedMinimum;ClientSize=playerSizeBeforeDock;FitToWorkArea();
                coverWindow.Detach();
                if(sunoTabSelected&&compactMode)SetMainTabVisible(true);
            }
            settings.coverDocked=coverDocked;Save();UpdateCompactButton();LayoutControls();RefreshModeControls();
            await coverWindow.Initialize();
        } catch(Exception error){status.Text="Coverの合体／分離を確認してください: "+error.Message;}
        finally{dockChanging=false;}
    }
    void SetPlaybackMuted(bool muted) {
        if(web.CoreWebView2!=null)web.CoreWebView2.IsMuted=muted||restoringPlayback;
    }
    bool RestorePositionConfirmed(Track saved,double position,long priorObservation) {
        Track track=current==null?null:current.track;
        if(!documentReady||switching||track==null||track.id!=saved.id||track.positionObservedAt<=priorObservation)
            return false;
        double tolerance=saved.playing?2.0:0.5;
        return track.playing==saved.playing&&Math.Abs(track.position-position)<=tolerance&&
            (saved.playing||RestorePauseConfirmed());
    }
    bool RestorePauseConfirmed() {
        return documentReady&&!switching&&current!=null&&current.playbackDiagnostics!=null&&
            current.playbackDiagnostics.audioPaused&&!current.playbackDiagnostics.requestedPending&&
            (current.track==null||!current.track.playing);
    }
    async Task RestorePlayback() {
        bool releaseMute=false;
        try {
            Dictionary<string,object> saved=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(restorePath,Encoding.UTF8));
            Track previousTrack=json.ConvertToType<Track>(saved["track"]);
            if(previousTrack==null||String.IsNullOrEmpty(previousTrack.id)||Double.IsNaN(previousTrack.position)||Double.IsInfinity(previousTrack.position))
                throw new InvalidDataException("Invalid playback snapshot.");
            await WaitFor(()=>current!=null&&current.ready&&current.tracks!=null,60,"再開する曲を読み込めませんでした。");
            Track target=Array.Find(current.tracks,t=>t.id==previousTrack.id&&t.enabled);
            if(target==null)throw new InvalidDataException("The saved track is not available.");
            await Run("startTrack("+json.Serialize(target.id)+","+json.Serialize(current.queueToken)+")");
            await WaitFor(()=>current!=null&&current.track!=null&&current.track.id==previousTrack.id&&current.track.playing&&current.track.duration>0,25,"再生を再開できませんでした。");
            if(!previousTrack.playing) {
                int beforePause=confirmedPlaybackPoll;
                await Run("pause()");
                await WaitFor(()=>confirmedPlaybackPoll!=beforePause&&RestorePauseConfirmed()&&
                    current.track!=null&&current.track.id==previousTrack.id,6,"一時停止を確認できませんでした。");
            }
            long priorObservation=current.track.positionObservedAt;
            double position=Math.Max(0,Math.Min(previousTrack.position,current.track.duration));
            await Run("seek("+Number(position)+")");
            await WaitFor(()=>RestorePositionConfirmed(previousTrack,position,priorObservation),8,"再生位置を復元できませんでした。");
            releaseMute=true;
        } catch { }
        if(!releaseMute&&!closing) {
            try {
                int beforePause=confirmedPlaybackPoll;
                await Run("pause()");
                await WaitFor(()=>confirmedPlaybackPoll!=beforePause&&RestorePauseConfirmed(),6,"一時停止を確認できませんでした。");
                releaseMute=true;
            } catch { }
            statusFeedbackUntil=DateTime.UtcNow.AddSeconds(20);
            status.Text=releaseMute?"再生位置を復元できませんでした。停止状態から曲を選べます。":
                "停止を確認できません。SunoMiniを通常起動すると再生を再開できます。";
        }
        if(releaseMute&&!closing){restoringPlayback=false;SetPlaybackMuted(false);}
    }
    async Task VerifyWindow() {
        Directory.CreateDirectory(qaDirectory);
        bool oldTheme=settings.lightTheme,oldFold=settings.coverControlsCollapsed,oldDock=settings.coverDocked;
        var checks=new List<string>();Exception uiError=null;object receipt=null;
        ThreadExceptionEventHandler capture=delegate(object sender,ThreadExceptionEventArgs e){uiError=e.Exception;};
        Application.ThreadException+=capture;
        try {
            await WaitFor(()=>current!=null&&current.ready&&current.tracks.Length>0,60,"Playlist did not load.");
            int index=Array.FindIndex(current.tracks,t=>t.id=="02a02fa7-5072-4cc6-a97c-3ef6835658da");if(index<0)index=0;
            await Run("startTrack("+json.Serialize(current.tracks[index].id)+","+json.Serialize(current.queueToken)+")");
            await WaitFor(()=>current.track!=null&&current.track.playing&&current.track.position>0.3,30,"Audio did not start.");
            await OpenCover();
            await WaitCover(m=>m.ContainsKey("frames"),20,"Cover did not initialize.");
            await Task.Delay(1500);
            if(await coverWindow.Script("!document.getElementById('card').hidden")!="true")throw new Exception("Cover did not display the current song.");
            settings.lightTheme=false;ApplyTheme();coverWindow.ControlsCollapsed=false;
            await coverWindow.CaptureWindowPreview(Path.Combine(qaDirectory,"cover-night-expanded.png"));
            using(var bitmap=new Bitmap(Width,Height)){DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"main-night.png"));}
            await ToggleCoverDock();await ToggleCoverDock();
            string trackId=current.track.id;double position=current.track.position;
            WindowState=FormWindowState.Minimized;await Task.Delay(2200);await Poll();
            if(uiError!=null)throw uiError;
            if(!coverWindow.Visible||current.track.id!=trackId||!current.track.playing||current.track.position<=position)throw new Exception("Detached cover or playback did not continue with the main window minimized.");
            checks.Add("Detached Cover remains visible and real audio advances while main is minimized");
            WindowState=FormWindowState.Normal;await Task.Delay(400);
            settings.lightTheme=true;ApplyTheme();
            await coverWindow.CaptureWindowPreview(Path.Combine(qaDirectory,"cover-light-expanded.png"));
            using(var bitmap=new Bitmap(Width,Height)){DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"main-light.png"));}
            coverWindow.ControlsCollapsed=true;coverWindow.Size=new Size(300,360);await Task.Delay(2400);
            await coverWindow.CaptureWindowPreview(Path.Combine(qaDirectory,"cover-light-collapsed.png"));
            await Poll();
            if(uiError!=null||current.track.id!=trackId||!current.track.playing)throw new Exception("Playback failed during window appearance changes.",uiError);
            checks.Add("Theme and collapsed 300 x 360 Cover display real song data without stopping audio");
            var before=await CoverMetrics();await Task.Delay(2200);var after=await CoverMetrics();
            if(current.track.media!=null&&!String.IsNullOrEmpty(current.track.media.video)) {
                if(Convert.ToInt32(after["frames"])<=Convert.ToInt32(before["frames"]))throw new Exception("Cover video did not advance after collapse.");
                checks.Add("Real cover video frames advance after collapse and resize");
            }
            receipt=new {ok=true,version=Program.ReleaseVersion,checks=checks,before=before,after=after};
        } catch(Exception error){receipt=new {ok=false,version=Program.ReleaseVersion,error=error.ToString(),checks=checks};}
        finally {
            Application.ThreadException-=capture;WindowState=FormWindowState.Normal;
            settings.lightTheme=oldTheme;ApplyTheme();
            if(coverWindow!=null)coverWindow.ControlsCollapsed=oldFold;
            settings.coverDocked=oldDock;Save();
        }
        await Run("pause()");SetPlaybackMuted(false);
        File.WriteAllText(Path.Combine(qaDirectory,"window-qa.json"),json.Serialize(receipt),new UTF8Encoding(false));
    }
    async Task VerifyCoverFade() {
        Directory.CreateDirectory(qaDirectory);
        try {
            await WaitFor(()=>current!=null&&current.track!=null&&current.track.playing&&current.track.position>.3,60,"Real playback did not start.");
            await OpenCover();
            await WaitCover(m=>!Convert.ToBoolean(m["displayError"]),20,"Cover did not initialize.");
            DateTime deadline=DateTime.UtcNow.AddSeconds(25);
            while(DateTime.UtcNow<deadline&&await coverWindow.Script("!!((!document.getElementById('motion').hidden&&document.getElementById('motion').readyState>=2)||(!document.getElementById('cover').hidden&&document.getElementById('cover').naturalWidth>0))")!="true")await Task.Delay(200);
            await Task.Delay(800);
            var before=await CoverMetrics();string oldId=current.track.id;
            await coverWindow.CapturePreview(Path.Combine(qaDirectory,"fade-before.png"));
            await Run("move(1)");
            bool captured=false;deadline=DateTime.UtcNow.AddSeconds(35);
            while(DateTime.UtcNow<deadline) {
                var sample=await CoverMetrics();
                if(Convert.ToBoolean(sample["artFading"])) {await Task.Delay(180);await coverWindow.CapturePreview(Path.Combine(qaDirectory,"fade-middle.png"));captured=true;break;}
                await Task.Delay(50);
            }
            await WaitFor(()=>current!=null&&current.track!=null&&current.track.id!=oldId&&current.track.playing&&current.track.position>.3,40,"Next track playback did not recover.");
            await WaitCover(m=>!Convert.ToBoolean(m["artFading"])&&!Convert.ToBoolean(m["artWaiting"]),12,"Cover fade did not finish.");
            var after=await CoverMetrics();
            if(!captured||Convert.ToInt32(after["artTransitions"])<=Convert.ToInt32(before["artTransitions"])||Convert.ToBoolean(after["displayError"]))throw new Exception("Real artwork transition was not observed.");
            double position=current.track.position;await Task.Delay(1000);await Poll();
            if(!current.track.playing||current.track.position<=position)throw new Exception("Audio did not continue after the fade.");
            await coverWindow.CapturePreview(Path.Combine(qaDirectory,"fade-after.png"));
            File.WriteAllText(Path.Combine(qaDirectory,"cover-fade-qa.json"),json.Serialize(new {ok=true,version=Program.ReleaseVersion,fadeMilliseconds=600,realTrackChanged=true,intermediateFrameCaptured=captured,audioContinues=true,before=before,after=after}),new UTF8Encoding(false));
        } catch(Exception error) {File.WriteAllText(Path.Combine(qaDirectory,"cover-fade-qa.json"),json.Serialize(new {ok=false,version=Program.ReleaseVersion,error=error.ToString()}),new UTF8Encoding(false));}
    }
    async Task VerifyCover() {
        Directory.CreateDirectory(qaDirectory);
        try {
            if(settings.officialLyricsConsent!=true)throw new InvalidOperationException("同期歌詞の検証には、先に通常起動の「歌詞設定」で許可してください。");
            await WaitFor(()=>current!=null&&current.ready,90,"プレイリストを読み込めませんでした。");
            string id="02a02fa7-5072-4cc6-a97c-3ef6835658da";
            int index=Array.FindIndex(current.tracks,t=>t.id==id); if(index<0) throw new Exception("検証曲がありません。");
            await Run("startTrack("+json.Serialize(current.tracks[index].id)+","+json.Serialize(current.queueToken)+")");
            await WaitFor(()=>current.track!=null&&current.track.id==id&&current.track.playing&&current.track.position>0.3,30,"検証曲を再生できませんでした。");
            await OpenCover();
            ShowOfficialLyrics();
            await WaitFor(()=>current!=null&&current.track!=null&&current.track.id==id&&current.track.media!=null&&current.track.media.id==id&&
                current.track.media.lyricsStatus=="ready"&&current.track.media.lyricsSource=="webview"&&!String.IsNullOrEmpty(current.track.media.video),
                120,"SUNO画面で検証曲の歌詞を開いた際の同期歌詞応答と動画カバーを確認できませんでした。");
            SetMainTabVisible(false);
            DateTime deadline=DateTime.UtcNow.AddSeconds(25);
            while(DateTime.UtcNow<deadline&&await coverWindow.Script("document.querySelector('video')?.readyState >= 2")!="true") await Task.Delay(500);
            if(await coverWindow.Script("document.querySelector('video')?.readyState >= 2")!="true") throw new Exception("動画カバーが読み込まれませんでした。");
            string firstVideo=await coverWindow.Script("document.querySelector('video').currentTime");
            int firstFrames=Int32.Parse(await coverWindow.Script("document.querySelector('video').getVideoPlaybackQuality().totalVideoFrames"));
            double lastVideoTime=Double.Parse(firstVideo,System.Globalization.CultureInfo.InvariantCulture);
            int videoLoops=0;
            for(int sample=0;sample<25;sample++) {
                await Task.Delay(1000);
                double videoTime=Double.Parse(await coverWindow.Script("document.querySelector('video').currentTime"),System.Globalization.CultureInfo.InvariantCulture);
                if(videoTime<lastVideoTime-1) videoLoops++;
                lastVideoTime=videoTime;
            }
            int decodedFrames=Int32.Parse(await coverWindow.Script("document.querySelector('video').getVideoPlaybackQuality().totalVideoFrames"))-firstFrames;
            if(videoLoops<2||decodedFrames<500) throw new Exception("動画の継続再生を確認できませんでした: "+videoLoops+" loops / "+decodedFrames+" frames");
            await Run("pause()"); await Run("seek(1)"); await Task.Delay(1700);
            string firstLine=await coverWindow.Script("document.getElementById('current').textContent");
            await Run("seek(3)"); await Task.Delay(1700);
            string secondLine=await coverWindow.Script("document.getElementById('current').textContent");
            if(firstLine==secondLine||firstLine=="\"\""||secondLine=="\"\"") throw new Exception("シークに合わせた歌詞の切り替えを確認できませんでした。");
            await Run("seek(1)"); await Task.Delay(1700);
            if(await coverWindow.Script("document.getElementById('current').textContent")!=firstLine) throw new Exception("巻き戻し後の歌詞が一致しません。");
            if(await coverWindow.Script("document.querySelector('video').paused")!="true") throw new Exception("一時停止に動画が追従していません。");
            await coverWindow.CapturePreview(Path.Combine(qaDirectory,"lyrics-cover-preview.png"));
            File.WriteAllText(Path.Combine(qaDirectory,"cover-qa.json"),json.Serialize(new {ok=true,version=Program.ReleaseVersion,verifiedAt=DateTime.UtcNow.ToString("o"),id=id,lines=current.track.media.lines.Length,videoAdvances=true,videoLoops=videoLoops,decodedFrames=decodedFrames,firstLine=json.Deserialize<string>(firstLine),secondLine=json.Deserialize<string>(secondLine),backwardSeek=true,pauseFollows=true,checks=new string[]{"WebView2 observed a SUNO timed lyrics response for the playing song","actual cover video continues for 25 seconds and repeats twice during actual audio playback","actual media seeks select different lyric lines","backward seek restores earlier lyric","paused audio pauses cover video"}}),new UTF8Encoding(false));
        } catch(Exception error) {
            File.WriteAllText(Path.Combine(qaDirectory,"cover-qa.json"),json.Serialize(new {ok=false,version=Program.ReleaseVersion,error=error.Message,media=current!=null&&current.track!=null?current.track.media:null}),new UTF8Encoding(false));
        }
        await Run("pause()");if(restorePath==null)SetPlaybackMuted(false);
    }
    async Task<Dictionary<string,object>> CoverMetrics() {string raw=await coverWindow.Script("window.SunoMiniCover?.diagnostics() || null");return raw=="null"?null:json.Deserialize<Dictionary<string,object>>(raw);}
    async Task WaitCover(Func<Dictionary<string,object>,bool> condition,int seconds,string reason) {
        DateTime end=DateTime.UtcNow.AddSeconds(seconds);
        while(DateTime.UtcNow<end){var metrics=await CoverMetrics();if(metrics!=null&&condition(metrics))return;await Task.Delay(350);}
        throw new Exception(reason);
    }
    async Task VerifyModes() {
        Directory.CreateDirectory(qaDirectory);string original=File.ReadAllText(Path.Combine(data,"playlists.json"),Encoding.UTF8);
        var checks=new List<string>();var resizeChecks=new List<object>();Exception uiError=null;
        ThreadExceptionEventHandler capture=delegate(object sender,ThreadExceptionEventArgs e){uiError=e.Exception;};Application.ThreadException+=capture;
        object receipt=null;
        try {
            await WaitFor(()=>current!=null&&current.ready&&current.tracks.Length>2,90,"Playlist did not load for mode verification.");
            int count=current.tracks.Length;string first=current.tracks[0].id,last=current.tracks[count-1].id;
            await SetPlaybackModes(false,"off");await Run("start("+(count-1)+")");
            await WaitFor(()=>current.track!=null&&current.track.id==last&&current.track.playing&&current.track.position>0.5,30,"Last track did not play.");
            await Run("seek("+Number(current.track.duration-0.8)+")");await WaitFor(()=>!current.track.playing&&current.track.position>current.track.duration-2,10,"Repeat-off did not stop.");
            if(current.track.id!=last||next.Enabled)throw new Exception("Repeat-off wrapped the queue.");checks.Add("repeat off stops at actual audio end");
            await SetPlaybackModes(false,"all");await Run("start("+(count-1)+")");await WaitFor(()=>current.track.playing&&current.track.position<5&&current.track.position>0.3,15,"Last track did not restart.");
            await Run("seek("+Number(current.track.duration-0.8)+")");await WaitFor(()=>current.track.id==first&&current.track.playing&&current.track.position>0.3,20,"Repeat-all did not wrap.");checks.Add("repeat all wraps at actual audio end");
            await SetPlaybackModes(false,"one");await Run("seek("+Number(current.track.duration-0.8)+")");await WaitFor(()=>current.track.id==first&&current.track.playing&&current.track.position>0.3&&current.track.position<6,15,"Repeat-one did not restart the same audio.");checks.Add("repeat one restarts same audio");
            await OpenCover();var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            Action<string> click=name=>((Button)typeof(CoverWindow).GetField(name,flags).GetValue(coverWindow)).PerformClick();
            click("shuffle");await WaitFor(()=>current.shuffle,8,"Cover shuffle did not reach player.");
            click("next");await WaitFor(()=>current.track.id!=first&&current.track.playing&&current.track.position>0.3,25,"Manual next failed in shuffle plus repeat-one.");
            click("previous");await WaitFor(()=>current.track.id==first&&current.track.playing&&current.track.position>0.3,25,"Shuffle history did not return.");checks.Add("cover shuffle and manual next/previous work with repeat one");
            foreach(string mode in new string[]{"off","all","one"}){click("repeat");await WaitFor(()=>current.repeatMode==mode,8,"Cover repeat icon did not synchronize.");}checks.Add("cover repeat icon cycles all three modes");
            click("play");await WaitFor(()=>!current.track.playing,8,"Cover pause failed.");double paused=current.track.position;await Task.Delay(900);await Poll();if(Math.Abs(current.track.position-paused)>0.5)throw new Exception("Pause did not hold position.");
            click("play");await WaitFor(()=>current.track.playing&&current.track.position>paused,8,"Cover resume failed.");click("stop");await WaitFor(()=>!current.track.playing&&current.track.position<0.3,8,"Cover stop failed.");checks.Add("cover pause/resume and stop at start");
            await SetPlaybackModes(false,"all");int videoIndex=Array.FindIndex(current.tracks,t=>t.id=="02a02fa7-5072-4cc6-a97c-3ef6835658da");if(videoIndex<0)throw new Exception("Known video track is absent.");
            await Run("start("+videoIndex+")");await WaitFor(()=>current.track!=null&&current.track.id=="02a02fa7-5072-4cc6-a97c-3ef6835658da"&&current.track.playing&&current.track.media!=null&&!String.IsNullOrEmpty(current.track.media.video),45,"Video track did not load.");
            await WaitCover(m=>Convert.ToInt64(m["frames"])>20,25,"Cover did not present video frames.");
            var lyrics=(CheckBox)typeof(CoverWindow).GetField("lyrics",flags).GetValue(coverWindow);
            if(settings.officialLyricsConsent==true)lyrics.Checked=false;
            await WaitCover(m=>!Convert.ToBoolean(m["lyricsVisible"]),8,"Lyrics OFF did not reach cover.");
            if(!publicState.Contains("\"lyricsEnabled\":false"))throw new Exception("Lyrics OFF is absent from OBS state.");
            await coverWindow.CaptureWindowPreview(Path.Combine(qaDirectory,"cover-lyrics-off.png"));
            if(settings.officialLyricsConsent==true) {
                lyrics.Checked=true;
                await WaitCover(m=>Convert.ToBoolean(m["lyricsVisible"]),8,"Lyrics ON did not reach cover.");
                checks.Add("lyrics ON/OFF shared with OBS state without interrupting playback");
            } else checks.Add("lyrics stay hidden in Cover and OBS without consent during playback");
            foreach(Size size in new Size[]{new Size(360,620),new Size(620,940),new Size(456,820)}) {
                var before=await CoverMetrics();double audioBefore=current.track.position;coverWindow.ClientSize=size;await Task.Delay(2800);
                await WaitCover(m=>Convert.ToInt64(m["frames"])>Convert.ToInt64(before["frames"])+20,10,"Video frames stopped after resizing.");
                await Poll();var after=await CoverMetrics();if(!current.track.playing||current.track.position<=audioBefore)throw new Exception("Audio interrupted by resize.");
                resizeChecks.Add(new {width=coverWindow.ClientSize.Width,height=coverWindow.ClientSize.Height,before=before,after=after,audioBefore=audioBefore,audioAfter=current.track.position});
            }
            checks.Add("video presents frames and audio advances across three native window sizes");
            await coverWindow.CaptureWindowPreview(Path.Combine(qaDirectory,"cover-controls.png"));
            await SetPlaybackModes(true,"one");await NavigateSelected();await WaitFor(()=>current!=null&&current.ready&&current.shuffle&&current.repeatMode=="one",60,"Modes did not survive playlist reload.");checks.Add("playlist reload preserves modes and clears old queue");
            await Run("start(0)");await WaitFor(()=>current.track!=null&&current.track.playing&&cover.Image!=null,20,"Final player preview did not load.");
            CapturePlayerLayouts("player-modes.png","player-compact.png");
            if(File.ReadAllText(Path.Combine(data,"playlists.json"),Encoding.UTF8)!=original)throw new Exception("Live checks changed user registration settings.");
            if(uiError!=null)throw uiError;checks.Add("user settings unchanged during isolated live checks");
            receipt=new {ok=true,version=Program.ReleaseVersion,verifiedAt=DateTime.UtcNow.ToString("o"),count=count,checks=checks,resizeChecks=resizeChecks};
        }catch(Exception error){receipt=new {ok=false,version=Program.ReleaseVersion,error=error.ToString(),checks=checks,resizeChecks=resizeChecks,state=current};}
        finally{Application.ThreadException-=capture;}
        await Run("pause()");settingsDirectory=data;settings=LoadSettings();lyricsOutputAllowed=settings.officialLyricsConsent==true;saving=true;
        try{playlists.Items.Clear();foreach(PlaylistEntry entry in settings.playlists)playlists.Items.Add(entry);int selected=settings.playlists.FindIndex(p=>p.Url==settings.selected);playlists.SelectedIndex=selected>=0?selected:playlists.Items.Count>0?0:-1;RefreshModeControls();RefreshVolumeControls();}finally{saving=false;}
        await NavigateSelected();SetPlaybackMuted(false);
        File.WriteAllText(Path.Combine(qaDirectory,"live-qa.json"),json.Serialize(receipt),new UTF8Encoding(false));
    }
    async Task VerifyPicker() {
        Directory.CreateDirectory(qaDirectory);
        Exception uiError=null;
        ThreadExceptionEventHandler capture=delegate(object sender,ThreadExceptionEventArgs e){uiError=e.Exception;};
        Application.ThreadException+=capture;
        try {
            await WaitFor(()=>current!=null&&current.ready&&current.tracks.Length>0,90,"Playlist did not load for picker verification.");
            string original=File.ReadAllText(Path.Combine(data,"playlists.json"),Encoding.UTF8);
            int selected=playlists.SelectedIndex;
            await Run("start(0)");
            await WaitFor(()=>current.track!=null&&current.track.playing&&current.track.position>0.5&&cover.Image!=null,30,"Audio did not advance for picker verification.");
            string id=current.track.id;double before=current.track.position;
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var open=typeof(PlaylistPicker).GetMethod("Open",flags);
            var down=typeof(ToolStrip).GetMethod("OnMouseDown",flags);
            var up=typeof(ToolStrip).GetMethod("OnMouseUp",flags);
            ContextMenuStrip menu=(ContextMenuStrip)typeof(PlaylistPicker).GetField("menu",flags).GetValue(playlists);
            for(int i=0;i<12;i++) {
                open.Invoke(playlists,null);await Task.Delay(80);
                menu.Items[selected].Select();Rectangle bounds=menu.Items[selected].Bounds;
                var mouse=new MouseEventArgs(MouseButtons.Left,1,bounds.X+bounds.Width/2,bounds.Y+bounds.Height/2,0);
                down.Invoke(menu,new object[]{mouse});up.Invoke(menu,new object[]{mouse});await Task.Delay(120);
                if(uiError!=null)throw uiError;
                if(menu.IsDisposed||menu.Visible||playlists.SelectedIndex!=selected)throw new Exception("Picker selection lifecycle failed.");
            }
            open.Invoke(playlists,null);
            using(Bitmap bitmap=new Bitmap(menu.Width,menu.Height)){menu.DrawToBitmap(bitmap,new Rectangle(Point.Empty,menu.Size));bitmap.Save(Path.Combine(qaDirectory,"playlist-menu.png"),System.Drawing.Imaging.ImageFormat.Png);}
            menu.Close(ToolStripDropDownCloseReason.Keyboard);await Task.Delay(900);await Poll();
            if(uiError!=null)throw uiError;
            if(current.track==null||current.track.id!=id||!current.track.playing||current.track.position<=before)throw new Exception("Playback did not continue through picker operations.");
            if(File.ReadAllText(Path.Combine(data,"playlists.json"),Encoding.UTF8)!=original)throw new Exception("Picker verification changed saved registration settings.");
            using(Bitmap bitmap=new Bitmap(Width,Height)){DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"player-preview.png"),System.Drawing.Imaging.ImageFormat.Png);}
            File.WriteAllText(Path.Combine(qaDirectory,"picker-live-qa.json"),json.Serialize(new {ok=true,version=Program.ReleaseVersion,verifiedAt=DateTime.UtcNow.ToString("o"),count=current.tracks.Length,mouseSelections=12,id=id,positionBefore=before,positionAfter=current.track.position,settingsUnchanged=true}),new UTF8Encoding(false));
        } catch(Exception error) {
            File.WriteAllText(Path.Combine(qaDirectory,"picker-live-qa.json"),json.Serialize(new {ok=false,version=Program.ReleaseVersion,error=error.ToString()}),new UTF8Encoding(false));
        } finally {Application.ThreadException-=capture;}
        await Run("pause()");SetPlaybackMuted(false);
    }
    async Task VerifyLibrary() {
        Directory.CreateDirectory(qaDirectory);
        string userSettingsPath=Path.Combine(data,"playlists.json");
        string original=File.Exists(userSettingsPath)?File.ReadAllText(userSettingsPath,Encoding.UTF8):null;
        object receipt=null;
        try {
            if(NormalizeUrl("https://example.com/playlist/2d25a0e5-320a-4ec3-ae4c-ec42fff8b54f")!=null||NormalizeUrl("https://suno.com/song/2d25a0e5-320a-4ec3-ae4c-ec42fff8b54f")!=null) throw new Exception("URLの種類を判別できません。");
            await RegisterPlaylist(VerificationPlaylistUrl);
            await WaitFor(()=>current!=null&&current.ready,90,"登録したURLの曲一覧を取得できませんでした。");
            int count=current.tracks.Length;
            await Run("start(0)");
            await WaitFor(()=>current.track!=null&&current.track.playing&&current.track.position>0.5&&cover.Image!=null,30,"登録したプレイリストの再生を確認できませんでした。");
            double before=current.track.position;
            bool duplicate=await RegisterPlaylist("  https://www.suno.com/playlist/2d25a0e5-320a-4ec3-ae4c-ec42fff8b54f/?share=test  ");
            await Poll();
            if(duplicate||settings.playlists.Count!=1||current.track.position<before||!current.track.playing) throw new Exception("重複登録で再生状態が変わりました。");
            initialized=false;
            try {
                await RegisterPlaylist("https://suno.com/playlist/11111111-1111-1111-1111-111111111111");
                await RemoveSelectedPlaylist(false);
                if(settings.playlists.Count!=1||playlists.SelectedItem.Url!=VerificationPlaylistUrl) throw new Exception("残った登録の選択が正しくありません。");
            } finally {initialized=true;}
            await RemoveSelectedPlaylist(false);
            DateTime blankDeadline=DateTime.UtcNow.AddSeconds(10);
            while(DateTime.UtcNow<blankDeadline&&web.Source.ToString()!="about:blank") await Task.Delay(200);
            if(web.Source.ToString()!="about:blank"||LoadSettings().playlists.Count!=0||settings.selected!=null||remove.Enabled||play.Enabled||publicState!="{\"connected\":false,\"track\":null}") throw new Exception("最後の登録の削除と停止を確認できませんでした。");
            using(Bitmap bitmap=new Bitmap(Width,Height)) {DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"empty-library.png"),System.Drawing.Imaging.ImageFormat.Png);}
            await RegisterPlaylist(VerificationPlaylistUrl);
            await WaitFor(()=>current!=null&&current.ready&&current.tracks.Length==count,60,"空の一覧へ再登録できませんでした。");
            await Run("start(0)");await WaitFor(()=>current.track!=null&&current.track.playing&&cover.Image!=null,30,"再登録した曲を再生できませんでした。");
            await Run("pause()");await WaitFor(()=>!current.track.playing,5,"一時停止できませんでした。");
            using(Bitmap bitmap=new Bitmap(Width,Height)) {DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));bitmap.Save(Path.Combine(qaDirectory,"player-with-icon.png"),System.Drawing.Imaging.ImageFormat.Png);}
            if(original!=null&&File.ReadAllText(userSettingsPath,Encoding.UTF8)!=original) throw new Exception("利用中の設定が変更されました。");
            receipt=new {ok=true,version=Program.ReleaseVersion,verifiedAt=DateTime.UtcNow.ToString("o"),count=count,iconLoaded=Icon!=null,checks=new string[]{"public playlist URL loads and plays","invalid URL kinds rejected","normalized duplicate does not interrupt playback","selected registration removal keeps remaining registration","last removal unloads audio and clears OBS state","empty list persists through settings reload","re-register after empty list loads and plays","user registration file remains unchanged"}};
        } catch(Exception error) {receipt=new {ok=false,version=Program.ReleaseVersion,error=error.Message};}
        // The test uses separate registration settings and returns the running app to the user's settings.
        await Run("pause()");settingsDirectory=data;settings=LoadSettings();lyricsOutputAllowed=settings.officialLyricsConsent==true;saving=true;
        try {
            playlists.Items.Clear();foreach(PlaylistEntry entry in settings.playlists)playlists.Items.Add(entry);
            int selected=settings.playlists.FindIndex(p=>p.Url==settings.selected);
            playlists.SelectedIndex=selected>=0?selected:playlists.Items.Count>0?0:-1;
            RefreshModeControls();RefreshVolumeControls();
        } finally {saving=false;}
        await NavigateSelected();SetPlaybackMuted(false);
        File.WriteAllText(Path.Combine(qaDirectory,"library-qa.json"),json.Serialize(receipt),new UTF8Encoding(false));
    }
    async Task WaitFor(Func<bool> condition,int seconds,string reason) {
        DateTime end=DateTime.UtcNow.AddSeconds(seconds);
        while(DateTime.UtcNow<end) { await Poll(); if(condition()) return; await Task.Delay(400); }
        if(qaDirectory!=null) {
            string media=await web.CoreWebView2.ExecuteScriptAsync("({visibility:document.visibilityState,media:[...document.querySelectorAll('audio')].map(a=>({id:a.id,paused:a.paused,ready:a.readyState,network:a.networkState,time:a.currentTime,duration:Number.isFinite(a.duration)?a.duration:null,error:a.error?.message,source:a.currentSrc?new URL(a.currentSrc).origin+new URL(a.currentSrc).pathname:''}))})");
            File.WriteAllText(Path.Combine(qaDirectory,"suno-media-diagnostic.json"),media,new UTF8Encoding(false));
        }
        throw new Exception(reason);
    }
    void CapturePlayerLayouts(string expandedFile,string compactFile) {
        bool previousMode=compactMode;
        try {
            SetCompactMode(false);
            using(var bitmap=new Bitmap(Width,Height)) {
                DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));
                bitmap.Save(Path.Combine(qaDirectory,expandedFile),System.Drawing.Imaging.ImageFormat.Png);
            }
            SetCompactMode(true);
            using(var bitmap=new Bitmap(Width,Height)) {
                DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));
                bitmap.Save(Path.Combine(qaDirectory,compactFile),System.Drawing.Imaging.ImageFormat.Png);
            }
        } finally {SetCompactMode(previousMode);}
    }
    async Task Verify() {
        Exception failure=null;
        try {
            await WaitFor(()=>current!=null&&current.ready,90,"プレイリストが読み込めませんでした。SUNO画面でログインや読み込み状態を確認してください。");
            int count=current.tracks.Length; string first=current.tracks[0].id; string last=current.tracks[count-1].id;
            await Run("start("+(count-1)+")");
            await WaitFor(()=>current.track!=null&&current.track.id==last&&current.track.playing&&current.track.position>0.5,30,"末尾曲の再生を確認できませんでした。");
            double duration=current.track.duration;
            if(duration<3) throw new Exception("曲の長さを取得できませんでした。");
            await Run("seek("+Number(duration-1.2)+")");
            await WaitFor(()=>current.track!=null&&current.track.id==first&&current.track.playing&&current.track.position>0.4,25,"末尾から先頭への自動リピートを確認できませんでした。");
            play.PerformClick(); await WaitFor(()=>current.track!=null&&!current.track.playing,8,"一時停止を確認できませんでした。");
            next.PerformClick(); await WaitFor(()=>current.track!=null&&current.track.id==current.tracks[1].id&&current.track.playing&&current.track.position>0.3,15,"次の曲を確認できませんでした。");
            previous.PerformClick(); await WaitFor(()=>current.track!=null&&current.track.id==first&&current.track.playing&&current.track.position>0.3,15,"前の曲を確認できませんでした。");
            play.PerformClick(); await WaitFor(()=>!current.track.playing,8,"停止できませんでした。");
            await WaitFor(()=>cover.Image!=null,12,"ジャケットの読み込みを確認できませんでした。");
            await Task.Delay(1000); Render();
            SetPlaybackMuted(false);
            Directory.CreateDirectory(qaDirectory);
            CapturePlayerLayouts("standalone-player-preview.png","standalone-player-compact-preview.png");
            WriteCheck(new {ok=true,version=Program.ReleaseVersion,verifiedAt=DateTime.UtcNow.ToString("o"),playlist=current.playlistTitle,count=count,first=first,last=last,checks=new string[]{"real playlist loaded","last track streams with advancing currentTime","natural ended after seeking near end returns to first","pause","next and previous stream while SUNO window is hidden","cover loaded"},current=current.track,coverLoaded=cover.Image!=null,sunoWindowHidden=!sunoTabSelected});
        } catch(Exception error) { failure=error; }
        if(failure!=null) {
            await Run("pause()"); SetPlaybackMuted(false);
            WriteCheck(new {ok=false,version=Program.ReleaseVersion,error=failure.Message,state=current}); status.Text=failure.Message;ShowSunoPage();
        }
    }
    void WriteCheck(object result) { if(qaDirectory!=null) { Directory.CreateDirectory(qaDirectory); File.WriteAllText(Path.Combine(qaDirectory,"standalone-qa.json"),json.Serialize(result),new UTF8Encoding(false)); } }
}
