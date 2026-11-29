using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public static class OfficialMcpLyricsTransportTests {
    const string Id="0a1937ef-ed8c-469b-977c-32fd425e6732";
    const string OtherId="10a1937e-ed8c-469b-977c-32fd425e6732";
    const string DummyBearer="mock-token.with_symbols~=";
    const string Version="2025-06-18";
    const string Session="mock-stream-session-1";
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();

    static void Check(bool ok,string assertion) {
        if(!ok)throw new InvalidOperationException(assertion);
    }

    static string Envelope(int id,object result) {
        return Json.Serialize(new {jsonrpc="2.0",id=id,result=result});
    }

    static HttpResponseMessage Response(string body,string type="application/json") {
        return new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(body,Encoding.UTF8,type)};
    }

    static HttpResponseMessage Init(bool session=true) {
        var response=Response(Envelope(1,new {protocolVersion=Version,capabilities=new {tools=new object()}}));
        if(session)response.Headers.Add("MCP-Session-Id",Session);
        return response;
    }

    static HttpResponseMessage Initialized() {
        return new HttpResponseMessage(HttpStatusCode.Accepted);
    }

    static object Payload(string id,string status,object words) {
        return new {audio_id=id,status=status,words=words};
    }

    static object[] ValidWords() {
        return new object[] {
            new {word="Measured ",start_s=1.5,end_s=1.7,success=true,p_align=0.99},
            new {word="word",start_s=1.7,end_s=2.4,success=true,p_align=0.98},
            new {word="\nSecond line",start_s=3.0,end_s=4.0,success=true,p_align=0.97}
        };
    }

    static object TextToolResult(object payload,bool isError=false) {
        return new {isError=isError,content=new[]{new {type="text",text=Json.Serialize(payload)}}};
    }

    sealed class Handler : HttpMessageHandler {
        readonly Func<HttpRequestMessage,Dictionary<string,object>,int,CancellationToken,Task<HttpResponseMessage>> respond;
        internal int Calls { get; private set; }

        internal Handler(Func<HttpRequestMessage,Dictionary<string,object>,int,CancellationToken,Task<HttpResponseMessage>> respond) {
            this.respond=respond;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation) {
            int number=++Calls;
            Check(request.Method==HttpMethod.Post&&request.RequestUri.AbsoluteUri=="https://api.suno.com/mcp","Pinned MCP destination");
            Check(request.Headers.Authorization.Scheme=="Bearer"&&request.Headers.Authorization.Parameter==DummyBearer,"Bearer header");
            Check(request.Headers.Accept.Select(media=>media.MediaType).SequenceEqual(new[]{"application/json","text/event-stream"}),"MCP accepted types");
            Check(request.Content.Headers.ContentType.MediaType=="application/json","Request JSON content type");
            var body=Json.Deserialize<Dictionary<string,object>>(await request.Content.ReadAsStringAsync());
            Check((string)body["jsonrpc"]=="2.0","Request RPC version");
            Check(!Json.Serialize(body).Contains(DummyBearer),"Bearer remains out of request body");
            return await respond(request,body,number,cancellation);
        }
    }

    static Handler Scripted(params HttpResponseMessage[] replies) {
        return new Handler((request,body,number,token)=>{
            Check(number<=replies.Length,"Unexpected follow-up");
            return Task.FromResult(replies[number-1]);
        });
    }

    static McpLyricFetch Fetch(Handler handler,string id=Id,string bearer=DummyBearer,CancellationToken cancellation=default(CancellationToken)) {
        using(var http=new HttpClient(handler))
            return new OfficialMcpLyricsClient(http).FetchAsync(id,bearer,cancellation).GetAwaiter().GetResult();
    }

    static void State(McpLyricFetch result,string status,string scenario) {
        Check(result.Status==status,scenario+" status");
        Check((result.Json!=null)==(status=="complete"),scenario+" has result JSON only for complete");
    }

    static void HandshakeAndText() {
        var handler=new Handler((request,body,n,token)=>{
            if(n==1) {
                Check((string)body["method"]=="initialize"&&(int)body["id"]==1,"Handshake method");
                var parameters=(Dictionary<string,object>)body["params"];
                Check((string)parameters["protocolVersion"]=="2025-11-25","Requested protocol");
                Check(!request.Headers.Contains("MCP-Protocol-Version")&&!request.Headers.Contains("MCP-Session-Id"),"Initial request has no negotiated state");
                return Task.FromResult(Init());
            }
            Check(request.Headers.GetValues("MCP-Protocol-Version").Single()==Version,"Negotiated protocol echoed");
            Check(request.Headers.GetValues("MCP-Session-Id").Single()==Session,"Server session echoed");
            if(n==2) {
                Check((string)body["method"]=="notifications/initialized"&&!body.ContainsKey("id"),"Initialized notification");
                return Task.FromResult(Initialized());
            }
            Check(n==3&&(int)body["id"]==2&&(string)body["method"]=="tools/call","Tool request");
            var call=(Dictionary<string,object>)body["params"];
            var arguments=(Dictionary<string,object>)call["arguments"];
            Check((string)call["name"]=="audio_lyrics_alignment"&&arguments.Count==1&&(string)arguments["id"]==Id,"Exact alignment tool and clip argument");
            return Task.FromResult(Response(Envelope(2,TextToolResult(Payload(Id,"complete",ValidWords())))));
        });
        var result=Fetch(handler,Id.ToUpperInvariant());
        State(result,"complete","Typed content text");
        var lines=LyricsResponse.LocalPayload(result.Json,Id);
        Check(lines.Length==2&&lines[0].text=="Measured word"&&lines[1].start==3.0,"Raw JSON safely round trips into player data");
        Check(result.Json.Contains("\"p_align\":0.99"),"Official word parameters preserved");
        Check(handler.Calls==3,"Single initialization and exact tool call");
    }

    // Tiny reads split UTF-8 code points and SSE metadata. The stream stays open after
    // its matching response to verify the reader stops at that event.
    sealed class StreamFixture : Stream {
        readonly byte[] data;
        readonly int repeatingLength;
        int at;
        internal int BytesRead { get { return at; } }

        internal StreamFixture(byte[] data,int repeatingLength=0) {
            this.data=data;
            this.repeatingLength=repeatingLength;
        }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }

        public override int Read(byte[] buffer,int offset,int count) {
            if(repeatingLength==0) {
                Check(at<data.Length,"SSE response reader waited for the server to close the stream");
                int size=Math.Min(7,Math.Min(count,data.Length-at));
                Buffer.BlockCopy(data,at,buffer,offset,size);
                at+=size;
                return size;
            }
            if(at>=repeatingLength)return 0;
            int amount=Math.Min(count,repeatingLength-at);
            for(int index=0;index<amount;index++)buffer[offset+index]=(byte)' ';
            at+=amount;
            return amount;
        }

        public override void Flush() { throw new NotSupportedException(); }
        public override long Seek(long offset,SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long length) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer,int offset,int count) { throw new NotSupportedException(); }
    }

    static HttpResponseMessage StreamResponse(Stream stream,string type) {
        var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(stream)};
        response.Content.Headers.ContentType=new MediaTypeHeaderValue(type);
        return response;
    }

    static void StreamingAndStructured() {
        string alternate=Envelope(21,TextToolResult(Payload(OtherId,"complete",ValidWords())));
        string notification=Json.Serialize(new {jsonrpc="2.0",method="notifications/message",@params=new {message="progress"}});
        string match=Envelope(2,new {structuredContent=Payload(Id,"complete",new[]{new {word="\u6b4c",start_s=6,end_s=7,success=true}})});
        int comma=match.IndexOf(',');
        var contents=Encoding.UTF8.GetBytes("\uFEFF: primed\r\n\r\ndata: "+alternate+"\r\n\r\n"+
            "data: "+notification+"\n\n"+"event: message\r"+"data: "+match.Substring(0,comma+1)+"\r"+
            "data: "+match.Substring(comma+1)+"\r\r");
        var stream=new StreamFixture(contents);
        var accepts=Scripted(Init(false),Initialized(),StreamResponse(stream,"text/event-stream"));
        var result=Fetch(accepts);
        State(result,"complete","SSE structured content");
        Check(LyricsResponse.LocalPayload(result.Json,Id).Single().text=="\u6b4c","UTF-8 payload across partial reads");
        Check(accepts.Calls==3,"Stateless server handshake and call");
    }

    static void StatusAndTrust() {
        Func<object,McpLyricFetch> tool=result=>Fetch(Scripted(Init(),Initialized(),Response(Envelope(2,result))));
        State(tool(TextToolResult(Payload(Id,"processing",null))),"processing","Processing result");
        State(tool(TextToolResult(Payload(Id,"unavailable",null))),"unavailable","Permanent unavailability");
        var instrumental=tool(TextToolResult(Payload(Id,"complete",new object[0])));
        State(instrumental,"complete","Empty instrumental");
        Check(instrumental.Json.Contains("\"words\":[]"),"Instrumental retains the explicit empty array");
        State(tool(TextToolResult(Payload(Id,"complete",null))),"error","Required word array");
        State(tool(TextToolResult(Payload(Id,"complete",new[]{new {word="failed",start_s=1,end_s=2,success=false}}))),"error","No paid-off measured lyric");
        State(tool(TextToolResult(Payload(OtherId,"complete",ValidWords()))),"error","Wrong audio ID");
        State(tool(TextToolResult(Payload(OtherId,"processing",null))),"error","Wrong audio ID with processing status");
        State(tool(TextToolResult(Payload(Id,"complete",ValidWords()),true)),"error","Tool flagged as error, even with plausible words");
        State(tool(TextToolResult(new {code="insufficient_scope"},true)),"unauthorized","Dispatched tool authorization error");
        State(tool(TextToolResult(new {code="rate_limited"},true)),"transient","Dispatched tool transient error");
        State(tool(new {isError="false",structuredContent=Payload(Id,"complete",ValidWords())}),"error","Malformed isError flag");
        var ambiguous=new {content=new[]{
            new {type="text",text=Json.Serialize(Payload(Id,"complete",ValidWords()))},
            new {type="text",text=Json.Serialize(Payload(OtherId,"complete",ValidWords()))}
        }};
        State(tool(ambiguous),"error","Multiple conflicting content blocks");

        string injected=Json.Serialize(new {jsonrpc="2.0",id=2,result=TextToolResult(Payload(Id,"complete",ValidWords())),
            error=new {code=-32603}});
        State(Fetch(Scripted(Init(),Initialized(),Response(injected))),"error","Envelope cannot combine error and result");
        string dispatched=Json.Serialize(new {jsonrpc="2.0",id=2,error=new {code=-32603,data=new {code="unauthorized"}}});
        State(Fetch(Scripted(Init(),Initialized(),Response(dispatched))),"unauthorized","RPC-dispatched authorization error");
        State(Fetch(Scripted(Init(),Initialized(),Response(Envelope(1,TextToolResult(Payload(Id,"complete",ValidWords())))))),"error","Wrong response request ID");

        State(Fetch(Scripted(new HttpResponseMessage(HttpStatusCode.Unauthorized))),"unauthorized","HTTP 401");
        State(Fetch(Scripted(new HttpResponseMessage(HttpStatusCode.Forbidden))),"unauthorized","HTTP 403");
        State(Fetch(Scripted(new HttpResponseMessage((HttpStatusCode)429))),"transient","HTTP 429");
        State(Fetch(Scripted(Init(),Initialized(),new HttpResponseMessage(HttpStatusCode.NotFound))),"transient","Expired issued session");
        var redirect=new HttpResponseMessage(HttpStatusCode.Found);
        redirect.Headers.Location=new Uri("https://untrusted.invalid/other");
        var noRedirect=Scripted(redirect);
        State(Fetch(noRedirect),"error","External redirects fail closed");
        Check(noRedirect.Calls==1,"No inferred redirected request");

        var badHeader=Init(false);
        badHeader.Headers.TryAddWithoutValidation("MCP-Session-Id",new[]{"other","second"});
        State(Fetch(Scripted(badHeader)),"error","Ambiguous session header");
        var never=Scripted();
        State(Fetch(never,"bad/id"),"error","Invalid clip ID");
        State(Fetch(never,Id,"Bearer\r\nAuthorization: x"),"unauthorized","Invalid authorization format");
        Check(never.Calls==0,"Invalid input does not trigger network");
    }

    static void SizeAndCancellation() {
        var stream=new StreamFixture(null,4*1024*1024);
        State(Fetch(Scripted(StreamResponse(stream,"application/json"))),"error","Stream without Content-Length hits response size cap");
        Check(stream.BytesRead<3*1024*1024,"Exceeded limit stopped further reads");
        var tooLarge=Response(String.Empty);
        tooLarge.Content.Headers.ContentLength=4*1024*1024;
        State(Fetch(Scripted(tooLarge)),"error","Oversized declared content length");
        State(Fetch(Scripted(Response("not JSON"))),"error","Malformed JSON");
        State(Fetch(Scripted(Response(Envelope(1,new {protocolVersion=Version}),"text/html"))),"error","Unexpected MIME type");

        using(var canceled=new CancellationTokenSource()) {
            var pending=new Handler(async (request,body,n,token)=>{
                canceled.Cancel();
                await Task.Delay(2000,token);
                return Init();
            });
            bool observed=false;
            try {Fetch(pending,Id,DummyBearer,canceled.Token);}
            catch(OperationCanceledException) {observed=true;}
            Check(observed&&pending.Calls==1,"Caller cancellation propagates and prevents further requests");
        }
    }

    public static int Main() {
        HandshakeAndText();
        StreamingAndStructured();
        StatusAndTrust();
        SizeAndCancellation();
        Console.WriteLine("PASS official MCP transport");
        return 0;
    }
}
