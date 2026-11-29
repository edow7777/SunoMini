using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed class LayoutTestPlayer : PlayerForm {
    public LayoutTestPlayer() : base(new string[0]) {}
    protected override void OnShown(EventArgs e) {}
}
static class WindowLayoutTests {
    static int checks;
    static Exception uiError;
    static readonly BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
    static FieldInfo Field(object target,string name) {
        for(Type type=target.GetType();type!=null;type=type.BaseType){var field=type.GetField(name,Flags);if(field!=null)return field;}
        throw new Exception("Missing field: "+name);
    }
    static T Get<T>(object target,string name){return (T)Field(target,name).GetValue(target);}
    static object Call(PlayerForm form,string name){return typeof(PlayerForm).GetMethod(name,Flags).Invoke(form,null);}
    static void Check(bool value,string name){if(!value)throw new Exception(name);checks++;Console.WriteLine("PASS "+name);}
    static void Flush(){Application.DoEvents();if(uiError!=null)throw new Exception("UI thread failed",uiError);}
    static void Dock(PlayerForm form){((Task)Call(form,"ToggleCoverDock")).GetAwaiter().GetResult();Flush();}
    static void ControlsFit(Control parent,params Control[] controls) {
        for(int i=0;i<controls.Length;i++) {
            Check(controls[i].Visible&&controls[i].Parent==parent&&parent.ClientRectangle.Contains(controls[i].Bounds),
                "control fits its parent: "+controls[i].AccessibleName);
            for(int j=0;j<i;j++)Check(!controls[i].Bounds.IntersectsWith(controls[j].Bounds),"controls do not overlap");
        }
    }
    [STAThread]static int Main() {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException+=delegate(object sender,System.Threading.ThreadExceptionEventArgs e){uiError=e.Exception;};
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        try {
            using(var form=new LayoutTestPlayer()) {
                form.Show();Call(form,"EnsureCoverWindow");
                var cover=Get<CoverWindow>(form,"coverWindow");
                Field(cover,"initialization").SetValue(cover,Task.FromResult(0));cover.Show();Flush();
                object visual=Get<object>(cover,"visual");
                var artwork=(Control)visual;
                Check(artwork.Width==artwork.Height&&artwork.Width>=400,"detached default opens with a square artwork area");
                var settings=Get<SavedSettings>(form,"settings");double volume=settings.volume;
                int registrations=settings.playlists.Count;bool shuffle=settings.shuffle;string repeat=settings.repeatMode;
                Check(!cover.ControlsCollapsed&&!settings.lightTheme,"existing settings default to expanded night mode");
                for(int cycle=0;cycle<3;cycle++) {
                    Dock(form);Dock(form);
                    Size restored=form.ClientSize;Rectangle seek=Get<Control>(form,"seek").Bounds;
                    form.WindowState=FormWindowState.Minimized;Flush();
                    Check(form.WindowState==FormWindowState.Minimized&&cover.Visible,"main minimizes after detaching while cover remains visible");
                    Check(Get<Control>(form,"seek").Bounds==seek,"minimizing preserves the restored control layout");
                    form.WindowState=FormWindowState.Normal;Flush();
                    Check(form.ClientSize==restored&&form.Region!=null,"restoring retains normal size and rounded region");
                }
                Get<Button>(cover,"fold").PerformClick();Flush();
                Check(cover.ControlsCollapsed&&settings.coverControlsCollapsed,"fold button persists the collapsed state");
                Check(!cover.VolumePanel.Visible&&!Get<Control>(cover,"play").Visible,"fold hides transport and volume");
                Check(Get<Control>(cover,"lyrics").Visible&&Get<Control>(cover,"fold").Visible,"fold preserves lyrics switch and expand button");
                Check(!Get<Control>(cover,"copy").Visible&&!Get<Control>(cover,"suno").Visible,"fold hides secondary utility row");
                cover.Size=new Size(300,360);Flush();
                Check(cover.Size==new Size(300,360)&&Get<Control>(cover,"visual").Height>=200,"collapsed cover supports a small usable window");
                ControlsFit(Get<Control>(cover,"toolbar"),Get<Control>(cover,"top"),Get<Control>(cover,"theme"),Get<Control>(cover,"docking"));
                ControlsFit(Get<Control>(cover,"transport"),Get<Control>(cover,"lyrics"),Get<Control>(cover,"fold"));
                cover.WindowState=FormWindowState.Minimized;Flush();cover.WindowState=FormWindowState.Normal;Flush();
                Dock(form);
                Check(!Get<Control>(cover,"fold").Visible&&!Get<Control>(cover,"theme").Visible,"docked mode keeps the shared main controls only");
                form.WindowState=FormWindowState.Minimized;Flush();form.WindowState=FormWindowState.Normal;Flush();
                Get<Button>(form,"theme").PerformClick();Flush();
                Check(settings.lightTheme&&form.BackColor.GetBrightness()>0.9f,"main theme button selects white background");
                Check(Get<Control>(cover,"content").BackColor==form.BackColor,"embedded cover follows the main theme");
                Dock(form);Flush();
                Check(cover.ControlsCollapsed&&cover.Size==new Size(300,360),"detach restores collapsed size and state");
                Check(cover.BackColor==form.BackColor,"detached cover follows the shared theme");
                Get<Button>(cover,"theme").PerformClick();Flush();
                Check(!settings.lightTheme&&form.BackColor.GetBrightness()<0.2f,"cover theme button switches both windows to night mode");
                Get<Button>(cover,"fold").PerformClick();Flush();
                Check(!cover.ControlsCollapsed&&cover.VolumePanel.Visible&&Get<Control>(cover,"play").Visible,"expanding restores all playback controls");
                cover.Size=cover.MinimumSize;Flush();
                var toolbar=Get<Control>(cover,"toolbar");var transport=Get<Control>(cover,"transport");var page=Get<Control>(cover,"visual");
                Check(cover.Height<=500&&page.Height>=280&&toolbar.Height+transport.Height<=170,"expanded cover reserves most of its minimum window for artwork and lyrics");
                ControlsFit(toolbar,Get<Control>(cover,"top"),Get<Control>(cover,"theme"),Get<Control>(cover,"copy"),Get<Control>(cover,"docking"));
                ControlsFit(transport,Get<Control>(cover,"shuffle"),Get<Control>(cover,"previous"),Get<Control>(cover,"play"),Get<Control>(cover,"stop"),
                    Get<Control>(cover,"next"),Get<Control>(cover,"repeat"),cover.VolumePanel,Get<Control>(cover,"lyrics"),Get<Control>(cover,"suno"),Get<Control>(cover,"fold"));
                var volumePanel=cover.VolumePanel;
                var volumeChildren=new Control[volumePanel.Controls.Count];volumePanel.Controls.CopyTo(volumeChildren,0);
                ControlsFit(volumePanel,volumeChildren);
                Check(volumePanel.Height<=64&&Get<Control>(volumePanel,"slider").Bottom<=Get<Control>(volumePanel,"edit").Top,
                    "volume adjustment and presets occupy two separate rows");
                ControlsFit(form,Get<Control>(form,"onTop"),Get<Control>(form,"theme"),Get<Control>(form,"minimize"),Get<Control>(form,"close"));
                Check(Get<Control>(form,"onTop").Top<20,"main topmost switch is in the top row");
                var top=Get<CheckBox>(form,"onTop");top.Checked=true;Check(form.TopMost,"relocated topmost switch still works");top.Checked=false;
                Check(ReferenceEquals(visual,Get<object>(cover,"visual")),"fold/theme/dock changes preserve the WebView control");
                Check(settings.volume==volume&&settings.playlists.Count==registrations&&settings.shuffle==shuffle&&settings.repeatMode==repeat,"window changes preserve playback and registration settings");
                cover.ControlsCollapsed=true;Get<Button>(form,"theme").PerformClick();Flush();
                var loaded=new JavaScriptSerializer().Deserialize<SavedSettings>(File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"data/playlists.json")));
                Check(loaded.coverControlsCollapsed&&loaded.lightTheme,"fold and theme choices survive serialization");
                cover.ControlsCollapsed=false;Get<Button>(form,"theme").PerformClick();Flush();
                using(var bitmap=new Bitmap(32,32))using(var graphics=Graphics.FromImage(bitmap)) {
                    var round=typeof(PlayerForm).Assembly.GetType("Skin").GetMethod("Round");
                    foreach(var rect in new[]{new RectangleF(0,0,0,0),new RectangleF(0,0,-1,10),new RectangleF(0,0,10,0)}) {
                        using(var path=(GraphicsPath)round.Invoke(null,new object[]{rect,18f})) {graphics.FillPath(Brushes.Black,path);Check(path.PointCount==0,"empty rounded geometry is safe");}
                    }
                }
                cover.Dispose();form.Close();
            }
            Console.WriteLine("Window layout tests: "+checks+" PASS");return 0;
        }catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
