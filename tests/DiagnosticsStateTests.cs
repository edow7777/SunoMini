using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
sealed class DiagnosticsStatePlayer:PlayerForm {public DiagnosticsStatePlayer():base(new string[0]){}protected override void OnShown(EventArgs e){}}
static class DiagnosticsStateTests {
 static int count;
 static void Check(bool pass,string name){if(!pass)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
 [STAThread]static int Main(){try{
  Application.EnableVisualStyles();var flags=BindingFlags.Instance|BindingFlags.NonPublic;var json=new JavaScriptSerializer();
  using(var form=new DiagnosticsStatePlayer()){
   var ledger=(LyricsObservationLog)typeof(PlayerForm).GetField("lyricsObservation",flags).GetValue(form);
   var stateField=typeof(PlayerForm).GetField("publicState",flags);
   var stateMethod=typeof(PlayerForm).GetMethod("StateWithLyricsDiagnostics",flags);
   var consentMethod=typeof(PlayerForm).GetMethod("ApplyLyricsConsent",flags);
   string settingsDirectory=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"lyrics-diagnostics-settings");
   Directory.CreateDirectory(settingsDirectory);
   typeof(PlayerForm).GetField("settingsDirectory",flags).SetValue(form,settingsDirectory);
   ((Task)consentMethod.Invoke(form,new object[]{true})).GetAwaiter().GetResult();
   const string id="11111111-2222-3333-4444-555555555555";
   string url="https://studio-api-prod.suno.com/api/gen/"+id+"/aligned_lyrics/v2/";
   ledger.Observe(url,200);ledger.Observe(url.Replace("/v2/","/v3/")+"?token=synthetic-private",404);
   stateField.SetValue(form,"{\"connected\":false,\"track\":null}");
   string output=(string)stateMethod.Invoke(form,null);
   var state=json.Deserialize<Dictionary<string,object>>(output);
   Check((bool)state["connected"]==false&&state["track"]==null&&state.ContainsKey("lyricsDiagnostics"),"disconnected/empty-queue state still publishes passive diagnostics without changing UI semantics");
   Check(output.Contains("\"webResponseCount\":2")&&output.Contains("aligned_lyrics/v3"),"no song or accepted page snapshot is required to expose route evidence");
   typeof(PlayerForm).GetField("lastObservedSongId",flags).SetValue(form,id);ledger.BeginDocument();
   output=(string)stateMethod.Invoke(form,null);
   Check(output.Contains("last-observed")&&output.Contains("\"matchesCurrentSong\":true")&&output.Contains("\"webResponseCount\":2"),"navigation/URL-rejected state retains counts and explicitly relates to the last observed song");
   stateField.SetValue(form,"{\"connected\":false,\"track\":null,\"count\":17,\"lyricsEnabled\":true}");
   output=(string)stateMethod.Invoke(form,null);
   Check(output.Contains("\"count\":17")&&output.Contains("\"lyricsEnabled\":true")&&output.Contains("lyricsDiagnostics"),"normal stopped queue state preserves its existing fields");
   stateField.SetValue(form,"{\"connected\":true,\"track\":{\"id\":\""+id+"\"},\"lyricsDiagnostics\":null}");
   output=(string)stateMethod.Invoke(form,null);
   Check(output.Contains("\"songContext\":\"current\"")&&output.Contains("\"connected\":true"),"accepted current-song context overrides last-observed context and stale rendered diagnostics");
   var diagnostics=(Dictionary<string,object>)json.Deserialize<Dictionary<string,object>>(output)["lyricsDiagnostics"];
   string metadata=json.Serialize(diagnostics);
   Check(!metadata.Contains(id)&&!metadata.Contains("synthetic-private")&&!metadata.Contains("token="),"public diagnostic metadata contains no actual IDs or authentication query values");
   ((Task)consentMethod.Invoke(form,new object[]{false})).GetAwaiter().GetResult();
   stateField.SetValue(form,"{\"connected\":true,\"track\":{\"id\":\""+id+"\"},\"lyricsDiagnostics\":{\"webResponseCount\":2}}");
   output=(string)stateMethod.Invoke(form,null);
   Check(json.Deserialize<Dictionary<string,object>>(output)["lyricsDiagnostics"]==null,"revocation masks stale route diagnostics in the published snapshot");
  }
  Console.WriteLine("Diagnostic state: "+count+" PASS");return 0;
 }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
