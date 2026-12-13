using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class McpLyricFetch {
    internal string Status { get; private set; }
    internal string Json { get; private set; }

    internal McpLyricFetch(string status,string json=null) {
        Status=status;
        Json=json;
    }
}

internal sealed class OfficialMcpLyricsClient {
    static readonly Uri Endpoint=new Uri("https://api.suno.com/mcp");
    static readonly HttpClient DefaultHttp=new HttpClient(new HttpClientHandler {
        AllowAutoRedirect=false,
        UseCookies=false,
        AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
    });
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    static readonly Regex AuthParameter=new Regex(
        @"\G[ \t]*(?<name>[A-Za-z_][A-Za-z0-9_-]*)[ \t]*=[ \t]*(?:""(?<value>(?:[^""\\]|\\.)*)""|(?<value>[^,\s""]+))[ \t]*(?:,|\z)");
    const string RequestedVersion="2025-11-25";
    const int ResponseLimit=2*LyricsResponse.LocalPayloadLimit+4096;
    readonly HttpClient http;
    volatile string alignmentTool;

    internal OfficialMcpLyricsClient() : this(DefaultHttp) {}

    internal OfficialMcpLyricsClient(HttpClient http) {
        if(http==null)throw new ArgumentNullException("http");
        this.http=http;
    }

    internal async Task<McpLyricFetch> FetchAsync(string songId,string accessToken,CancellationToken cancellation) {
        cancellation.ThrowIfCancellationRequested();
        Guid id;
        if(songId==null||!Guid.TryParseExact(songId,"D",out id)||id==Guid.Empty)return new McpLyricFetch("error");
        if(String.IsNullOrEmpty(accessToken)||accessToken.Length>16384||
            !Regex.IsMatch(accessToken,@"\A[A-Za-z0-9._~+/-]+=*\z"))return new McpLyricFetch("unauthorized");

        var json=new JavaScriptSerializer { MaxJsonLength=ResponseLimit,RecursionLimit=16 };
        using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation)) {
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var token=timeout.Token;
            try {
                var initialize=await Send(json,accessToken,"initialize",1,new {
                    protocolVersion=RequestedVersion,
                    capabilities=new object(),
                    clientInfo=new {name="SunoMini",version=Program.ReleaseVersion}
                },null,null,token).ConfigureAwait(false);
                if(initialize.Problem!=null)return new McpLyricFetch(initialize.Problem);
                var response=initialize.Message;
                if(response==null)return new McpLyricFetch("error");
                if(response.ContainsKey("error"))return new McpLyricFetch(DispatchError(Row(Value(response,"error"))));
                string version=Value(Row(Value(response,"result")),"protocolVersion") as string;
                if(version!=RequestedVersion&&version!="2025-06-18"&&version!="2025-03-26")
                    return new McpLyricFetch("error");

                var initialized=await Send(json,accessToken,"notifications/initialized",null,null,version,initialize.Session,token)
                    .ConfigureAwait(false);
                if(initialized.Problem!=null)return new McpLyricFetch(initialized.Problem);
                string tool=alignmentTool;
                if(tool==null) {
                    var discovery=await DiscoverAlignmentTool(accessToken,version,initialize.Session,token).ConfigureAwait(false);
                    if(discovery.Problem!=null)return new McpLyricFetch(discovery.Problem);
                    token.ThrowIfCancellationRequested();
                    alignmentTool=tool=discovery.Name;
                }
                var reply=await Send(json,accessToken,"tools/call",100,new {
                    name=tool,
                    arguments=new {id=id.ToString()}
                },version,initialize.Session,token).ConfigureAwait(false);
                if(IsMissingTool(reply.Message))alignmentTool=null;
                token.ThrowIfCancellationRequested();
                return reply.Problem==null?ReadToolResult(reply.Message,id.ToString(),json):new McpLyricFetch(reply.Problem);
            }
            catch(OperationCanceledException) {cancellation.ThrowIfCancellationRequested();return new McpLyricFetch("transient");}
            catch(HttpRequestException) {cancellation.ThrowIfCancellationRequested();return new McpLyricFetch("transient");}
            catch(IOException) {cancellation.ThrowIfCancellationRequested();return new McpLyricFetch("transient");}
            catch(ObjectDisposedException) {cancellation.ThrowIfCancellationRequested();return new McpLyricFetch("transient");}
            catch(ArgumentException) {cancellation.ThrowIfCancellationRequested();return new McpLyricFetch("error");}
            catch(InvalidOperationException) {cancellation.ThrowIfCancellationRequested();return new McpLyricFetch("error");}
        }
    }

    sealed class Reply {
        internal string Problem,Session;
        internal Dictionary<string,object> Message;
    }

    sealed class ToolDiscovery {
        internal string Name,Problem;
    }

    async Task<ToolDiscovery> DiscoverAlignmentTool(string accessToken,
        string version,string session,CancellationToken cancellation) {
        // The full tool catalog includes other tools with deeply nested JSON schemas.
        var json=new JavaScriptSerializer { MaxJsonLength=ResponseLimit,RecursionLimit=32 };
        string cursor=null,found=null;
        var visited=new HashSet<string>(StringComparer.Ordinal);
        for(int page=0;page<8;page++) {
            var reply=await Send(json,accessToken,"tools/list",2+page,cursor==null?null:new {cursor=cursor},version,session,cancellation)
                .ConfigureAwait(false);
            if(reply.Problem!=null)return new ToolDiscovery{Problem=reply.Problem};
            var message=reply.Message;
            if(message==null)return new ToolDiscovery{Problem="error"};
            if(message.ContainsKey("error"))return new ToolDiscovery{Problem=DispatchError(Row(Value(message,"error")))};
            var result=Row(Value(message,"result"));
            var tools=Value(result,"tools") as object[];
            if(tools==null)return new ToolDiscovery{Problem="error"};
            foreach(object entry in tools) {
                var tool=Row(entry);
                string name=Value(tool,"name") as string;
                if(!IsAlignmentTool(name)||!AcceptsClipId(Row(Value(tool,"inputSchema"))))continue;
                if(found!=null)return new ToolDiscovery{Problem="error"};
                found=name;
            }
            object next=Value(result,"nextCursor");
            if(next==null||Object.Equals(next,""))return new ToolDiscovery{Name=found,Problem=found==null?"error":null};
            cursor=next as string;
            if(cursor==null||cursor.Length>2048||!visited.Add(cursor))
                return new ToolDiscovery{Problem="error"};
        }
        return new ToolDiscovery{Problem="error"};
    }

    static bool IsAlignmentTool(string name) {
        return name=="audio-lyrics-alignment"||name=="audio_lyrics_alignment"||
            name=="audioLyricsAlignment"||name=="getAudioLyricsAlignment";
    }

    static bool AcceptsClipId(Dictionary<string,object> schema) {
        var properties=Row(Value(schema,"properties"));
        var id=Row(Value(properties,"id"));
        object type=Value(schema,"type");
        if((type!=null&&!Object.Equals(type,"object"))||!Object.Equals(Value(id,"type"),"string"))return false;
        object requirement=Value(schema,"required");
        if(requirement==null)return true;
        var required=requirement as object[];
        return required!=null&&(required.Length==0||(required.Length==1&&Object.Equals(required[0],"id")));
    }

    static bool IsMissingTool(Dictionary<string,object> message) {
        var error=Row(Value(message,"error"));
        var data=Row(Value(error,"data"));
        object code=Value(data,"code");
        if(Object.Equals(code,"tool_not_found")||Object.Equals(code,"unknown_tool"))return true;
        string text=Value(error,"message") as string;
        return Object.Equals(Value(error,"code"),-32602)&&text!=null&&
            text.StartsWith("Unknown tool:",StringComparison.OrdinalIgnoreCase);
    }
    async Task<Reply> Send(JavaScriptSerializer json,string accessToken,string method,int? id,object parameters,
        string version,string session,CancellationToken cancellation) {
        using(var request=new HttpRequestMessage(HttpMethod.Post,Endpoint)) {
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",accessToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            if(version!=null)request.Headers.Add("MCP-Protocol-Version",version);
            if(session!=null)request.Headers.Add("MCP-Session-Id",session);
            var body=new Dictionary<string,object>{{"jsonrpc","2.0"},{"method",method}};
            if(id.HasValue)body.Add("id",id.Value);
            if(parameters!=null)body.Add("params",parameters);
            request.Content=new StringContent(json.Serialize(body),Utf8,"application/json");
            using(var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false)) {
                int status=(int)response.StatusCode;
                if(status==403&&HasInsufficientScopeChallenge(response.Headers.WwwAuthenticate))
                    return new Reply {Problem="insufficient-scope"};
                if(status==401||status==403)return new Reply {Problem="unauthorized"};
                if(status==408||status==429||status>=500||(status==404&&session!=null))return new Reply {Problem="transient"};
                if(!response.IsSuccessStatusCode)return new Reply {Problem="error"};
                if(!id.HasValue)return new Reply();

                string assigned=null;
                IEnumerable<string> identifiers;
                if(version==null&&response.Headers.TryGetValues("MCP-Session-Id",out identifiers)) {
                    var available=identifiers.Take(2).ToArray();
                    if(available.Length!=1||available[0].Length==0||available[0].Length>512||
                        available[0].Any(c=>c<'!'||c>'~'))return new Reply {Problem="error"};
                    assigned=available[0];
                }
                var message=await ReadEnvelope(response,id.Value,json,cancellation).ConfigureAwait(false);
                return new Reply {Message=message,Session=assigned};
            }
        }
    }

    static async Task<Dictionary<string,object>> ReadEnvelope(HttpResponseMessage response,int id,
        JavaScriptSerializer json,CancellationToken cancellation) {
        HttpContent content=response.Content;
        if(content==null||content.Headers.ContentLength>ResponseLimit||content.Headers.ContentType==null)return null;
        string mediaType=content.Headers.ContentType.MediaType;
        bool streaming=String.Equals(mediaType,"text/event-stream",StringComparison.OrdinalIgnoreCase);
        if(!streaming&&!String.Equals(mediaType,"application/json",StringComparison.OrdinalIgnoreCase))return null;

        var buffer=new byte[8192];
        using(cancellation.Register(response.Dispose))
        using(var stream=await content.ReadAsStreamAsync().ConfigureAwait(false))
        using(var body=new MemoryStream()) {
            var eventData=streaming?new StringBuilder():null;
            int size,total=0;
            bool afterCr=false;
            while((size=await stream.ReadAsync(buffer,0,buffer.Length,cancellation).ConfigureAwait(false))>0) {
                total+=size;
                if(total>ResponseLimit)return null;
                if(!streaming) {
                    body.Write(buffer,0,size);
                    continue;
                }
                for(int index=0;index<size;index++) {
                    byte value=buffer[index];
                    if(value==10&&afterCr) {afterCr=false;continue;}
                    afterCr=value==13;
                    if(value!=10&&value!=13) {
                        body.WriteByte(value);
                        continue;
                    }
                    string line=Utf8.GetString(body.GetBuffer(),0,(int)body.Length).TrimStart('\uFEFF');
                    body.SetLength(0);
                    if(line.Length==0&&eventData.Length>0) {
                        var message=MatchingMessage(eventData.ToString(),id,json);
                        if(message!=null)return message;
                        eventData.Clear();
                    } else if(line.StartsWith("data:",StringComparison.Ordinal)) {
                        int start=line.Length>5&&line[5]==' '?6:5;
                        if(eventData.Length>0)eventData.Append('\n');
                        eventData.Append(line,start,line.Length-start);
                    }
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if(streaming)return null;
            return MatchingMessage(Utf8.GetString(body.GetBuffer(),0,(int)body.Length).TrimStart('\uFEFF'),id,json);
        }
    }

    static Dictionary<string,object> MatchingMessage(string text,int id,JavaScriptSerializer json) {
        var message=Row(json.DeserializeObject(text));
        return Object.Equals(Value(message,"id"),id)&&Object.Equals(Value(message,"jsonrpc"),"2.0")&&
            message.ContainsKey("result")!=message.ContainsKey("error")?message:null;
    }

    static McpLyricFetch ReadToolResult(Dictionary<string,object> reply,string id,JavaScriptSerializer json) {
        if(reply==null)return new McpLyricFetch("error");
        if(reply.ContainsKey("error"))return new McpLyricFetch(DispatchError(Row(Value(reply,"error")),alignmentCall:true));
        var result=Row(Value(reply,"result"));
        if(result==null)return new McpLyricFetch("error");
        Dictionary<string,object> data=ToolObject(result,json);
        if(result.ContainsKey("isError")&&!Object.Equals(Value(result,"isError"),false)) {
            if(!Object.Equals(Value(result,"isError"),true))return new McpLyricFetch("error");
            return new McpLyricFetch(DispatchError(data,alignmentCall:true));
        }
        if(!String.Equals(Value(data,"audio_id") as string,id,StringComparison.OrdinalIgnoreCase))
            return new McpLyricFetch("error");

        string status=Value(data,"status") as string;
        if(status=="processing"||status=="unavailable")return new McpLyricFetch(status);
        var words=Value(data,"words") as object[];
        if(status!="complete"||words==null)return new McpLyricFetch("error");
        string raw=json.Serialize(data);
        if(Utf8.GetByteCount(raw)>LyricsResponse.LocalPayloadLimit||
            (words.Length>0&&LyricsResponse.LocalPayload(raw,id)==null))return new McpLyricFetch("error");
        return new McpLyricFetch("complete",raw);
    }

    static Dictionary<string,object> ToolObject(Dictionary<string,object> result,JavaScriptSerializer json) {
        if(result.ContainsKey("structuredContent"))return Row(Value(result,"structuredContent"));
        var blocks=Value(result,"content") as object[];
        if(blocks==null)return null;
        Dictionary<string,object> found=null;
        foreach(object block in blocks) {
            var item=Row(block);
            if(!Object.Equals(Value(item,"type"),"text"))continue;
            string text=Value(item,"text") as string;
            if(text==null||!text.TrimStart().StartsWith("{",StringComparison.Ordinal))continue;
            var candidate=Row(json.DeserializeObject(text));
            if(candidate==null||found!=null)return null;
            found=candidate;
        }
        return found;
    }

    static bool HasInsufficientScopeChallenge(IEnumerable<AuthenticationHeaderValue> challenges) {
        foreach(var challenge in challenges) {
            if(!String.Equals(challenge.Scheme,"Bearer",StringComparison.OrdinalIgnoreCase)||
                String.IsNullOrEmpty(challenge.Parameter))continue;
            foreach(Match parameter in AuthParameter.Matches(challenge.Parameter)) {
                if(String.Equals(parameter.Groups["name"].Value,"error",StringComparison.OrdinalIgnoreCase)&&
                    parameter.Groups["value"].Value=="insufficient_scope")return true;
            }
        }
        return false;
    }
    static string DispatchError(Dictionary<string,object> error,bool alignmentCall=false) {
        var data=Row(Value(error,"data"))??Row(Value(error,"error"))??error;
        object code=Value(data,"code");
        if(alignmentCall&&Object.Equals(code,"not_found"))return "not-found";
        if(Object.Equals(code,"insufficient_scope"))return "insufficient-scope";
        if(Object.Equals(code,401)||Object.Equals(code,403)||Object.Equals(code,"unauthorized")||
            Object.Equals(code,"forbidden"))return "unauthorized";
        if(Object.Equals(code,408)||Object.Equals(code,429)||Object.Equals(code,"rate_limited")||
            Object.Equals(code,"temporarily_unavailable"))return "transient";
        return "error";
    }

    static Dictionary<string,object> Row(object value) {return value as Dictionary<string,object>;}
    static object Value(Dictionary<string,object> row,string key) {
        object value;
        return row!=null&&row.TryGetValue(key,out value)?value:null;
    }
}
