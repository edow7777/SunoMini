using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
sealed class QueueTestPlayer : PlayerForm {public QueueTestPlayer():base(new string[0]){} protected override void OnShown(EventArgs e){}}
static class QueueUiTests {
    static int checks;
    static readonly BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic;
    static object Get(PlayerForm form,string name){return typeof(PlayerForm).GetField(name,F).GetValue(form);}
    static void Check(bool ok,string name){if(!ok)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    static object Call(object value,string method,params object[] args){return value.GetType().GetMethod(method,F).Invoke(value,args);}
    static void Render(PlayerForm form){typeof(PlayerForm).GetMethod("Render",F).Invoke(form,null);}
    [STAThread]static int Main(){try{
        Application.EnableVisualStyles();
        string id="00000000-0000-4000-8000-000000000001";
        Check(PlayerForm.NormalizeUrl("https://www.suno.com/album/"+id+"?share=1#x")=="https://suno.com/album/"+id,"album normalization");
        Check(PlayerForm.NormalizeUrl("https://suno.com/playlist/"+id)=="https://suno.com/playlist/"+id,"playlist remains accepted");
        foreach(string url in new string[]{"http://suno.com/album/"+id,"https://evil.com/album/"+id,"https://suno.com.evil.com/album/"+id,"https://u:p@suno.com/album/"+id,"https://suno.com:4000/album/"+id,"https://suno.com/album/not-a-uuid","https://suno.com/song/"+id,"https://suno.com/album/"+id+"/extra"})Check(PlayerForm.NormalizeUrl(url)==null,"reject invalid URL");
        using(var form=new QueueTestPlayer()){
            var state=new Snapshot{ready=true,playlistUrl="https://suno.com/album/"+id,playlistTitle="Album QA",tracks=new Track[]{new Track{id=id,title="ON Song · 元の順番",duration=181},new Track{id="off",title="OFF Song · Spaceで復帰",duration=209,enabled=false},new Track{id="third",title="ON Song · 3曲目",duration=246}},index=-1};
            typeof(PlayerForm).GetField("current",F).SetValue(form,state);Render(form);
            var list=(Control)Get(form,"tracks");var type=list.GetType();type.GetProperty("SelectedIndex").SetValue(list,1,null);
            Check(((Button)Get(form,"play")).Enabled,"some ON allows play");Check(((Label)Get(form,"queueLabel")).Text=="ALBUM   /   2 ON · 1 OFF","album ON/OFF count");
            int toggles=0,last=-1,doubles=0;Action<int> handler=delegate(int i){toggles++;last=i;};type.GetEvent("VisibilityRequested").AddEventHandler(list,handler);list.DoubleClick+=delegate{doubles++;};
            Call(list,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,20,60,0));Call(list,"OnMouseClick",new MouseEventArgs(MouseButtons.Left,1,20,60,0));
            Check(toggles==1&&last==1,"OFF eye remains clickable at correct row");Call(list,"OnDoubleClick",EventArgs.Empty);Check(doubles==0,"eye double click cannot start song");
            Call(list,"OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,100,60,0));Call(list,"OnDoubleClick",EventArgs.Empty);Check(doubles==1,"row double click remains available");
            Check(((Label)Get(form,"status")).Text.Contains("一時OFF"),"OFF row double click gives restore hint");
            var space=new KeyEventArgs(Keys.Space);Call(list,"OnKeyDown",space);Check(space.Handled&&space.SuppressKeyPress,"Space handled without character input");
            var enter=new KeyEventArgs(Keys.Enter);Call(list,"OnKeyDown",enter);Check(enter.Handled&&enter.SuppressKeyPress,"Enter preserved");
            var down=new KeyEventArgs(Keys.Down);Call(list,"OnKeyDown",down);Check((int)type.GetProperty("SelectedIndex").GetValue(list,null)==2,"arrow selection preserved");
            type.GetProperty("SelectedIndex").SetValue(list,1,null);state.tracks[1].enabled=true;Render(form);Check((int)type.GetProperty("SelectedIndex").GetValue(list,null)==1,"ON update retains selection");
            state.tracks[1].enabled=false;Render(form);
            Check(list.AccessibilityObject.GetChildCount()==3,"accessible track count");var child=list.AccessibilityObject.GetChild(1);
            Check(child.Name.EndsWith(" / OFF")&&child.Role==AccessibleRole.CheckButton,"OFF accessible label and role");child.DoDefaultAction();Check(toggles==2&&last==1,"OFF accessibility restore action remains available");
            form.Show();Application.DoEvents();Render(form);
            using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,form.ClientRectangle);image.Save("queue-night.png");}
            typeof(PlayerForm).GetMethod("ToggleTheme",F).Invoke(form,null);Render(form);
            using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,form.ClientRectangle);image.Save("queue-light.png");}
            foreach(Track track in state.tracks)track.enabled=false;Render(form);Check(!((Button)Get(form,"play")).Enabled,"all OFF disables main play");
            Check(((Label)Get(form,"status")).Text.Contains("全曲OFF"),"all OFF restore instruction");
            typeof(PlayerForm).GetMethod("EnsureCoverWindow",F).Invoke(form,null);typeof(PlayerForm).GetMethod("RefreshModeControls",F).Invoke(form,null);
            var cover=(CoverWindow)Get(form,"coverWindow");var coverPlay=(Control)typeof(CoverWindow).GetField("play",F).GetValue(cover);Check(!coverPlay.Enabled,"all OFF disables cover play");
        }
        Console.WriteLine("Queue UI tests: "+checks+" PASS");return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
