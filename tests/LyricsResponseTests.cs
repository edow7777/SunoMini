using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
static class LyricsResponseTests {
    static int count;
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
    static int Main(){try{
        string id="11111111-2222-3333-4444-555555555555",url="https://studio-api-prod.suno.com/api/gen/"+id+"/aligned_lyrics";
        Check(LyricsResponse.SongId(url+"/v2/")==id,"current official aligned-lyrics endpoint");
        Check(LyricsResponse.SongId(url)==id&&LyricsResponse.SongId(url+"/")==id,"older endpoint and optional trailing slash");
        string proxy="https://suno.com/a/api/gen/"+id+"/aligned_lyrics/v2/";
        Check(LyricsResponse.SongId(proxy)==id,"current exact same-origin API proxy is recognized");
        foreach(string invalid in new[]{proxy.Replace("/a/api/","/api/"),proxy.Replace("suno.com","www.suno.com"),proxy.Replace("suno.com","suno.com.evil.example"),proxy.Replace("/a/api/","/other/api/"),proxy.Replace("https:","http:"),proxy.Replace("suno.com","user@suno.com"),proxy.Replace("suno.com","suno.com:8080")})Check(LyricsResponse.SongId(invalid)==null,"reject proxy lookalikes and unsupported origins");
        foreach(string invalid in new[]{url.Replace("https:","http:"),url.Replace("studio-api-prod.suno.com","evil.example"),url.Replace("studio-api-prod.suno.com","user@studio-api-prod.suno.com"),url+"/v3/",url.Replace(id,"not-a-uuid"),url.Replace("studio-api-prod.suno.com","studio-api-prod.suno.com:8080")})Check(LyricsResponse.SongId(invalid)==null,"reject unsupported URI");
        string body="{\"aligned_lyrics\":[{\"text\":\"safe lyric\",\"start_s\":0,\"end_s\":3,\"words\":[],\"private\":\"synthetic-private\"}],\"authorization\":\"synthetic-private\",\"cookie\":\"synthetic-private\"}";
        var safe=LyricsResponse.Payload(body,id);string output=new JavaScriptSerializer().Serialize(safe);
        Check(safe!=null&&output.Contains("safe lyric")&&!output.Contains("synthetic-private"),"only lyric text and measured timing survive");
        Check(LyricsResponse.Payload(body.Substring(0,body.Length-1)+",\"clip_id\":\"aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee\"}",id)==null,"mismatched clip rejected");
        Check(LyricsResponse.Payload("{\"aligned_lyrics\":[]}",id)!=null,"empty lyrics preserved");
        Check(LyricsResponse.Payload("<html>not JSON</html>",id)==null,"invalid response ignored");
        Check(LyricsResponse.Payload("{\"token\":\"synthetic-private\"}",id)==null,"unrelated response ignored");
        string bad="{\"aligned_lyrics\":[{\"text\":\"bad\",\"start_s\":-1,\"end_s\":3},{\"text\":\"bad\",\"start_s\":\"1\",\"end_s\":3}]}";
        safe=LyricsResponse.Payload(bad,id);Check(((List<object>)safe["aligned_lyrics"]).Count==0,"invalid times rejected");
        Check(LyricsResponse.Payload(new string('x',2000001),id)==null,"oversized response rejected");
        string longText=new string('x',800);safe=LyricsResponse.Payload(body.Replace("safe lyric",longText),id);
        Check(((string)((Dictionary<string,object>)((List<object>)safe["aligned_lyrics"])[0])["text"]).Length==500,"line text bound");
        Console.WriteLine("Lyrics response: "+count+" PASS");return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
