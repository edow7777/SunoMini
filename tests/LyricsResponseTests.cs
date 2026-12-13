using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
static class LyricsResponseTests {
    static int count;
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
    static Dictionary<string,object> At(Dictionary<string,object> parent,string key,int index) {
        return (Dictionary<string,object>)((List<object>)parent[key])[index];
    }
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
        string section="{\"section\":\"Verse 1\",\"words\":[{\"text\":\"  \",\"start_s\":0,\"end_s\":0.5},{\"text\":\"Hello\",\"start_s\":1,\"end_s\":1.4},{\"text\":\" world!\",\"start_s\":1.5,\"end_s\":2.1},{\"text\":\" \",\"start_s\":2.2,\"end_s\":2.5}]}";
        string japanese="{\"section\":\"Verse 1\",\"words\":[{\"text\":\"\u671d\u306e\",\"start_s\":3,\"end_s\":3.4},{\"text\":\"\u7a93\u8fba\",\"start_s\":3.5,\"end_s\":4}]}";
        string sectionBody="{\"clip_id\":\""+id+"\",\"aligned_lyrics\":["+section+","+japanese+"],\"aligned_words\":[]}";
        safe=LyricsResponse.Payload(sectionBody,id);
        var englishLine=At(safe,"aligned_lyrics",0);
        var japaneseLine=At(safe,"aligned_lyrics",1);
        Check((string)englishLine["text"]=="Hello world!"&&!englishLine.ContainsKey("section")&&
            Convert.ToDouble(englishLine["start_s"])==1&&Convert.ToDouble(englishLine["end_s"])==2.1,
            "current v2 row uses the first and last displayed word times and keeps source spaces");
        Check((string)japaneseLine["text"]=="\u671d\u306e\u7a93\u8fba"&&Convert.ToDouble(japaneseLine["start_s"])==3&&
            Convert.ToDouble(japaneseLine["end_s"])==4&&((List<object>)safe["aligned_words"]).Count==0,
            "current v2 preserves Japanese without inserting spaces even when aligned_words is empty");
        var word=At(englishLine,"words",2);
        Check((string)word["text"]==" world!"&&Convert.ToDouble(word["start_s"])==1.5&&Convert.ToDouble(word["end_s"])==2.1,
            "current v2 forwards the measured word without changing its text or timing");
        foreach(string unsupported in new[]{
            section.Replace("\"section\":","\"start_s\":null,\"section\":"),
            section.Replace("\"section\":","\"end_s\":3,\"section\":"),
            section.Replace("\"section\":","\"text\":\"Hello world!\",\"start_s\":2,\"end_s\":1,\"section\":"),
            section.Replace("\"start_s\":1.5,",""),
            section.Replace("\"section\":\"Verse 1\",",""),
            "{\"section\":\"Verse 1\",\"words\":[]}"}){
            safe=LyricsResponse.Payload("{\"aligned_lyrics\":["+unsupported+"]}",id);
            Check(((List<object>)safe["aligned_lyrics"]).Count==0,"current v2 ignores incomplete or invalid timing rows");
        }
        safe=LyricsResponse.Payload("{\"aligned_words\":[{\"word\":\"legacy\",\"start_s\":1,\"end_s\":2,\"success\":true}]}",id);
        Check((string)At(safe,"aligned_words",0)["word"]=="legacy","older word-only response preserved");
        Check(LyricsResponse.Payload(new string('x',2000001),id)==null,"oversized response rejected");
        string longText=new string('x',800);safe=LyricsResponse.Payload(body.Replace("safe lyric",longText),id);
        Check(((string)((Dictionary<string,object>)((List<object>)safe["aligned_lyrics"])[0])["text"]).Length==500,"line text bound");
        Console.WriteLine("Lyrics response: "+count+" PASS");return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
