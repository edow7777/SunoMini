using System;
using System.Collections.Generic;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class WindowsSmokeTests {
    static int checks;
    static void Check(bool condition,string name) {if(!condition)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    [STAThread] static int Main() {
        try {
            Application.EnableVisualStyles();
            var serializer=new JavaScriptSerializer();
            var saved=serializer.Deserialize<SavedSettings>("{\"volume\":0.137,\"repeat\":true,\"playlists\":[]}");
            saved.NormalizeModes();saved.NormalizeVolume();
            Check(saved.volume==0.137,"existing volume preserved");
            Check(saved.volumePresets.Count==3,"three preset slots added to old settings");
            Check(!saved.volumePresets[0].configured,"new slots do not assign arbitrary loudness");
            Check(VolumeControls.Normalize(0.013)==0.013,"1.3 percent preserved");
            Check(VolumeControls.Normalize(0.0005)==0.001,"round to 0.1 percent");
            Check(VolumeControls.Normalize(-1)==0&&VolumeControls.Normalize(2)==1,"volume bounds");
            Check(VolumeControls.Normalize(Double.NaN)==0&&VolumeControls.Normalize(Double.PositiveInfinity)==0,"nonfinite values rejected");
            saved.volumePresets[0]=new VolumePreset{name="配信BGM",volume=0.013,configured=true};
            var roundTrip=serializer.Deserialize<SavedSettings>(serializer.Serialize(saved));roundTrip.NormalizeVolume();
            Check(roundTrip.volumePresets[0].name=="配信BGM"&&roundTrip.volumePresets[0].volume==0.013&&roundTrip.volumePresets[0].configured,"preset serialization preserves name and value");
            using(var control=new VolumeControls()) {
                int events=0;double requested=-1;
                control.VolumeRequested+=delegate(double value){events++;requested=value;};
                control.UpdateState(saved.volume,saved.volumePresets);
                Check(events==0,"display refresh does not change volume");
                var number=(NumericUpDown)typeof(VolumeControls).GetField("number",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(control);
                number.Value=8.4m;
                Check(Math.Abs(requested-0.084)<0.0000001,"numeric input uses fractional volume");
                Check(saved.volumePresets[0].volume==0.013,"manual volume changes do not overwrite presets");
                var slider=(Control)typeof(VolumeControls).GetField("slider",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(control);
                slider.GetType().GetProperty("Value").SetValue(slider,42,null);
                slider.GetType().GetMethod("OnKeyDown",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(slider,new object[]{new KeyEventArgs(Keys.Right)});
                Check(Math.Abs(requested-0.043)<0.0000001,"slider arrow key changes 0.1 percent");
            }
            saved.volumePresets=new List<VolumePreset>{null,new VolumePreset{name="",volume=2},new VolumePreset{name=new string('x',40),volume=-1},new VolumePreset()};saved.NormalizeVolume();
            Check(saved.volumePresets.Count==3&&saved.volumePresets[0]!=null,"malformed slot list repaired");
            Check(saved.volumePresets[1].volume==1&&saved.volumePresets[2].volume==0&&saved.volumePresets[2].name.Length==24,"preset values and names bounded");
            Console.WriteLine("Windows smoke tests: "+checks+" PASS");return 0;
        } catch(Exception error) {Console.Error.WriteLine(error);return 1;}
    }
}
