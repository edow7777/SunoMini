using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
class UiCheck {
    static readonly BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
    static object Field(object target,string name){return target.GetType().GetField(name,flags).GetValue(target);}
    static void Click(object target,string name){typeof(Control).GetMethod("OnClick",flags).Invoke(Field(target,name),new object[]{EventArgs.Empty});}
    static void Require(bool value,string name){if(!value)throw new Exception(name);}
    static void CheckVolumeControls(VolumeControls controls) {
        int requests=0,preset=-1,edits=0;double volume=-1;
        controls.VolumeRequested+=delegate(double value){requests++;volume=value;};
        controls.PresetRequested+=delegate(int index){preset=index;};
        controls.EditRequested+=delegate{edits++;};
        var saved=new List<VolumePreset>{new VolumePreset{name="配信用BGM",volume=0.013,configured=true}};
        controls.UpdateState(0.084,saved);
        var spinner=(NumericUpDown)Field(controls,"number");
        Require(requests==0&&spinner.Value==8.4m&&spinner.DecimalPlaces==1&&spinner.Increment==0.1m,"Volume render preserves the precise setting");
        spinner.UpButton();Require(requests==1&&volume==0.085,"Numeric spinner steps up immediately");
        spinner.DownButton();Require(requests==2&&volume==0.084,"Numeric spinner steps down immediately");
        var presets=(Button[])Field(controls,"presets");
        Require(presets[0].Enabled&&presets[0].AccessibleName.Contains(saved[0].name)&&!presets[1].Enabled&&saved[0].volume==0.013,
            "Configured preset retains its value and accessible name; empty slots are inactive");
        typeof(Control).GetMethod("OnClick",flags).Invoke(presets[0],new object[]{EventArgs.Empty});
        Click(controls,"edit");
        Require(preset==0&&edits==1&&requests==2,"Preset and edit buttons keep independent actions");
    }
    [STAThread]static void Main(string[] args){
        Application.EnableVisualStyles();var json=new JavaScriptSerializer();
        try{
            var oldOn=json.Deserialize<SavedSettings>("{\"repeat\":true}");oldOn.NormalizeModes();Require(oldOn.repeatMode=="all"&&oldOn.lyricsEnabled,"Legacy ON migration");
            var oldOff=json.Deserialize<SavedSettings>("{\"repeat\":false}");oldOff.NormalizeModes();Require(oldOff.repeatMode=="off","Legacy OFF migration");
            var one=json.Deserialize<SavedSettings>("{\"repeat\":false,\"repeatMode\":\"one\",\"shuffle\":true,\"lyricsEnabled\":false}");one.NormalizeModes();Require(one.repeat&&one.repeatMode=="one"&&one.shuffle&&!one.lyricsEnabled,"New settings take precedence");
            using(var form=new PlayerForm(new string[0])){
                var settings=(SavedSettings)Field(form,"settings");int count=settings.playlists.Count;string selected=settings.selected;
                foreach(string mode in new string[]{"one","off","all"}){Click(form,"repeat");Require(settings.repeatMode==mode,"Repeat icon cycle");}
                Click(form,"shuffle");Require(settings.shuffle,"Shuffle icon ON");Click(form,"shuffle");Require(!settings.shuffle,"Shuffle icon OFF");
                var loaded=json.Deserialize<SavedSettings>(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data/playlists.json")));
                Require(loaded.repeatMode=="all"&&!loaded.shuffle&&loaded.playlists.Count==count&&loaded.selected==selected,"Modes persist without changing registration");
                using(var cover=new CoverWindow(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data"))){
                    int transport=0,lyrics=0,random=0,repeat=0;
                    cover.TransportRequested+=delegate{transport++;};cover.LyricsRequested+=delegate{lyrics++;};cover.ShuffleRequested+=delegate{random++;};cover.RepeatRequested+=delegate{repeat++;};
                    cover.UpdateControls(true,true,true,true,"one",true,true);
                    Require(lyrics==0,"Rendering must not toggle lyrics");
                    foreach(string control in new string[]{"previous","play","stop","next"})Click(cover,control);
                    Click(cover,"shuffle");Click(cover,"repeat");((CheckBox)Field(cover,"lyrics")).Checked=false;
                    Require(transport==4&&lyrics==1&&random==1&&repeat==1,"Cover controls dispatch exactly once");
                    cover.UpdateControls(false,false,false,false,"off",false,false);
                    Require(!((Control)Field(cover,"play")).Enabled&&!((Control)Field(cover,"previous")).Enabled,"Empty cover disables transport");
                    CheckVolumeControls(cover.VolumePanel);
                }
            }
            File.WriteAllText(args[0],"{\"ok\":true,\"checks\":[\"legacy repeat migration\",\"new settings round trip\",\"native repeat cycle\",\"native shuffle toggle\",\"registration preserved\",\"cover transport routes\",\"cover render avoids toggle loop\",\"empty cover disables transport\",\"fractional spinner steps\",\"preset and edit dispatch\"]}",new UTF8Encoding(false));
        }catch(Exception error){File.WriteAllText(args[0],error.ToString());Environment.ExitCode=1;}
    }
}
