using System;
using System.Reflection;
using System.Windows.Forms;
sealed class ObsTestPlayer:PlayerForm {public ObsTestPlayer():base(new string[0]){}protected override void OnShown(EventArgs e){}}
static class ObsOutputTests {
    static int count;
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
    [STAThread]static int Main(){try{
        Application.EnableVisualStyles();var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        using(var form=new ObsTestPlayer()) {
            var button=(Button)typeof(PlayerForm).GetField("copyObs",flags).GetValue(form);
            Check(button.Text=="OBS出力"&&button.AccessibleDescription.Contains("選んでOBS URLをコピー")&&
                (bool)button.GetType().GetField("ShowsMenu").GetValue(button),"main button identifies OBS output and indicates a choice");
            Check(button.ContextMenuStrip!=null&&button.ContextMenuStrip.Items.Count==2,"two output formats remain available");
            var square=button.ContextMenuStrip.Items[0];var wide=button.ContextMenuStrip.Items[1];
            Check((string)square.Tag=="http://127.0.0.1:9865/cover","square choice routes to lyrics cover");
            Check(square.Text.Contains("640 × 640")&&square.Text.Contains("歌詞"),"square dimensions and lyrics explained");
            Check((string)wide.Tag=="http://127.0.0.1:9865/overlay","existing wide output preserved");
            Check(wide.Text.Contains("640 × 160"),"wide dimensions explained");
        }
        using(var cover=new CoverWindow("unused-offline-test")) {
            var button=(Button)typeof(CoverWindow).GetField("copy",flags).GetValue(cover);
            var tips=(ToolTip)typeof(CoverWindow).GetField("tips",flags).GetValue(cover);
            Check(button.Text=="正方形OBS URL"&&button.AccessibleName.Contains("640×640"),"cover copy button identifies square OBS output");
            Check(tips.GetToolTip(button).Contains("幅640・高さ640"),"cover tooltip supplies browser-source dimensions");
            Check(cover.FormBorderStyle==FormBorderStyle.Sizable&&cover.ClientSize.Width>=400&&cover.ClientSize.Height<=620,
                "detached cover starts compact and stays independently resizable");
        }
        Console.WriteLine("OBS output: "+count+" PASS");return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
