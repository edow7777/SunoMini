using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
sealed class SampleTestPlayer:PlayerForm {public SampleTestPlayer():base(new string[0]){}protected override void OnShown(EventArgs e){}}
static class SampleLibraryTests {
    static readonly BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic;
    const string Album="https://suno.com/album/ca996aaf-d397-4a36-b7f3-3b333ef51fc0";
    const string Playlist="https://suno.com/playlist/2d25e0a1-e4e0-44ec-804a-568f0fdb409b";
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static readonly List<string> Checks=new List<string>();
    static object Get(PlayerForm form,string name){return typeof(PlayerForm).GetField(name,F).GetValue(form);}
    static void Set(PlayerForm form,string name,object value){typeof(PlayerForm).GetField(name,F).SetValue(form,value);}
    static object Call(PlayerForm form,string name,params object[] args){return typeof(PlayerForm).GetMethod(name,F).Invoke(form,args);}
    static void Check(bool pass,string name){if(!pass)throw new Exception(name);Checks.Add(name);Console.WriteLine("PASS "+name);}
    static string Fixture(string name){string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"sample-settings-tests",name);Directory.CreateDirectory(path);return path;}
    static SavedSettings Load(PlayerForm form,string directory){Set(form,"settingsDirectory",directory);return (SavedSettings)Call(form,"LoadSettings");}
    static void Select(PlayerForm form,SavedSettings settings,int index){Set(form,"settings",settings);var list=Get(form,"playlists");var items=(List<PlaylistEntry>)list.GetType().GetField("Items").GetValue(list);items.Clear();foreach(var entry in settings.playlists)items.Add(entry);list.GetType().GetProperty("SelectedIndex").SetValue(list,index,null);}
    static async Task Run(){
        string root=AppDomain.CurrentDomain.BaseDirectory;
        var resource=Json.Deserialize<List<PlaylistEntry>>(File.ReadAllText(Path.Combine(root,"initial-library.json"),Encoding.UTF8));
        Check(resource.Count==2&&resource[0].Url==Album&&resource[1].Url==Playlist,"distribution resource contains exactly the two requested public URLs");
        Check(PlayerForm.NormalizeUrl(resource[0].Url)==Album&&PlayerForm.NormalizeUrl(resource[1].Url)==Playlist,"sample URLs use the existing normal URL validator");
        Check(resource[0].Name=="Sample Album"&&resource[1].Name=="Sample Playlist","sample labels distinguish Album and Playlist without inventing titles");
        using(var form=new SampleTestPlayer()) {
            string fresh=Fixture("fresh");var initial=Load(form,fresh);
            Check(initial.playlists.Count==2&&initial.playlists[0].Url==Album&&initial.playlists[1].Url==Playlist&&!initial.compactPlayer,"missing user settings receive samples and regular player layout");
            var management=(Button)Get(form,"libraryActions");
            var options=management.ContextMenuStrip.Items;
            Check(management.Text=="リスト管理"&&options.Count==3&&options[0].Text=="URLから登録"&&options[1].Text=="曲一覧を更新"&&options[2].Text=="選択中の登録を削除","one adjacent menu surfaces all library actions");
            Check(!File.Exists(Path.Combine(fresh,"playlists.json")),"loading samples does not overwrite or copy a user settings file");
            Select(form,initial,0);Call(form,"Save");var reloaded=Load(form,fresh);
            Check(reloaded.playlists.Count==2,"first save and subsequent load do not duplicate samples");
            Select(form,reloaded,0);await (Task)Call(form,"RemoveSelectedPlaylist",false);
            var one=Load(form,fresh);Check(one.playlists.Count==1&&one.playlists[0].Url==Playlist,"ordinary registration removal keeps only the remaining Playlist");
            Select(form,one,0);await (Task)Call(form,"RemoveSelectedPlaylist",false);
            var empty=Load(form,fresh);Check(empty.playlists.Count==0&&empty.selected==null,"ordinary removal of the last sample saves an empty library");
            Check(options[0].Enabled&&!options[1].Enabled&&!options[2].Enabled,"empty library menu retains registration and disables actions needing a selection");
            for(int i=0;i<3;i++){Select(form,Load(form,fresh),-1);await (Task)Call(form,"NavigateSelected");}
            Check(Load(form,fresh).playlists.Count==0,"list refresh and repeated loads never restore deleted registrations");
        }
        using(var restarted=new SampleTestPlayer()) {
            Check(Load(restarted,Fixture("fresh")).playlists.Count==0,"a new player instance respects the saved empty library");
            string existing=Fixture("existing");string path=Path.Combine(existing,"playlists.json");
            const string custom="https://suno.com/playlist/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
            var user=new SavedSettings{selected=custom,volume=.27,shuffle=true,repeatMode="one",lyricsEnabled=false,lightTheme=true,compactPlayer=true};
            user.playlists.Add(new PlaylistEntry{Name="Existing test registration",Url=custom});
            File.WriteAllText(path,Json.Serialize(user),new UTF8Encoding(false));byte[] original=File.ReadAllBytes(path);
            var loaded=Load(restarted,existing);
            Check(loaded.playlists.Count==1&&loaded.playlists[0].Url==custom&&loaded.selected==custom,"existing registrations and selection receive no sample merge");
            Check(loaded.volume==.27&&loaded.shuffle&&loaded.repeatMode=="one"&&!loaded.lyricsEnabled&&loaded.lightTheme&&loaded.compactPlayer,"existing user playback and display preferences survive");
            Check(Convert.ToBase64String(original)==Convert.ToBase64String(File.ReadAllBytes(path)),"loading existing settings leaves the file bytes untouched");
            string disabled=Fixture("disabled");File.WriteAllText(Path.Combine(disabled,"playlists.json"),"{\"playlists\":[],\"selected\":null}",new UTF8Encoding(false));
            Check(Load(restarted,disabled).playlists.Count==0,"an already empty user library is respected");
            string malformed=Fixture("malformed");string broken=Path.Combine(malformed,"playlists.json");File.WriteAllText(broken,"invalid synthetic settings",new UTF8Encoding(false));
            Check(Load(restarted,malformed).playlists.Count==0&&File.ReadAllText(broken)=="invalid synthetic settings","an existing malformed file is not treated as first run or overwritten by seed loading");
            string legacy=Fixture("legacy");File.WriteAllText(Path.Combine(legacy,"playlists.json"),"{\"repeat\":false}",new UTF8Encoding(false));
            Check(Load(restarted,legacy).playlists.Count==0&&Load(restarted,legacy).repeatMode=="off","legacy settings without a library are not reseeded");
        }
        File.WriteAllText(Path.Combine(root,"sample-library-qa.json"),Json.Serialize(new {ok=true,offlineOnly=true,checks=Checks}),new UTF8Encoding(false));
    }
    [STAThread]static int Main(){try{Application.EnableVisualStyles();Run().GetAwaiter().GetResult();Console.WriteLine("Sample library: "+Checks.Count+" PASS");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
