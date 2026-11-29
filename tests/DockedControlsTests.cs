using System;
using System.Drawing;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

// Show the real controls without running the SUNO startup handler or a browser session.
sealed class DockTestForm : PlayerForm {
    public DockTestForm() : base(new string[0]) {}
    protected override void OnShown(EventArgs e) {}
}
static class DockedControlsTests {
    static int passed;
    static readonly BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
    static FieldInfo Field(object target,string name) {
        for(Type type=target.GetType();type!=null;type=type.BaseType) {
            FieldInfo field=type.GetField(name,Flags);if(field!=null)return field;
        }
        throw new Exception("Field not found: "+name);
    }
    static T Get<T>(object target,string name){return (T)Field(target,name).GetValue(target);}
    static object Call(PlayerForm form,string name){return typeof(PlayerForm).GetMethod(name,Flags).Invoke(form,null);}
    static void Check(bool condition,string name){if(!condition)throw new Exception(name);Console.WriteLine("PASS "+name);passed++;}
    static void Dock(PlayerForm form){((Task)Call(form,"ToggleCoverDock")).GetAwaiter().GetResult();Application.DoEvents();}
    [STAThread]static int Main() {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        try {
            using(var form=new DockTestForm()) {
                form.Show();Call(form,"EnsureCoverWindow");
                CoverWindow cover=Get<CoverWindow>(form,"coverWindow");
                Field(cover,"initialization").SetValue(cover,Task.FromResult(0));
                cover.Show();Application.DoEvents();
                CheckBox mainTop=Get<CheckBox>(form,"onTop"),coverTop=Get<CheckBox>(cover,"top");
                mainTop.Checked=false;coverTop.Checked=true;
                Check(!form.TopMost&&cover.TopMost,"detached windows have independent topmost settings");
                Check(coverTop.Visible&&Get<Control>(cover,"play").Visible&&cover.VolumePanel.Visible,"detached cover has its own controls");
                object visual=Get<object>(cover,"visual");
                double volume=Get<SavedSettings>(form,"settings").volume;
                for(int cycle=0;cycle<3;cycle++) {
                    Dock(form);
                    Check(Get<bool>(form,"coverDocked")&&!cover.Visible,"cover content is embedded and separate window hidden");
                    foreach(string name in new[]{"top","docking","previous","play","stop","next","shuffle","repeat"})
                        Check(!Get<Control>(cover,name).Visible,"docked hides cover "+name);
                    Check(!cover.VolumePanel.Visible&&Get<Control>(form,"volumeControls").Visible,"one visible volume and preset panel");
                    Check(Get<Control>(cover,"lyrics").Visible&&Get<Control>(cover,"copy").Visible&&Get<Control>(cover,"suno").Visible,"cover-specific lyrics toggle, official page and OBS action remain");
                    Check(Get<Control>(form,"stop").Visible&&!Get<Control>(form,"compact").Visible&&!Get<Control>(form,"showCover").Visible,"main stop replaces duplicate transport; inactive open/compact controls hidden");
                    Check(Get<Control>(cover,"transport").Height==44&&Get<Control>(cover,"toolbar").Height==44,"docked controls release vertical space");
                    mainTop.Checked=true;Check(form.TopMost&&!cover.TopMost,"single docked topmost toggle targets main window");
                    mainTop.Checked=false;Check(!form.TopMost,"single docked topmost toggle turns off");
                    form.ClientSize=form.MinimumSize;Application.DoEvents();
                    Control copy=Get<Control>(cover,"copy"),suno=Get<Control>(cover,"suno");
                    Check(!suno.Bounds.IntersectsWith(copy.Bounds)&&suno.Right<=suno.Parent.ClientSize.Width,"OBS and official page actions fit minimum docked width");
                    Check(ReferenceEquals(visual,Get<object>(cover,"visual")),"docking preserves the same WebView control");
                    Check(Get<SavedSettings>(form,"settings").volume==volume,"docking does not change volume");
                    Dock(form);
                    Check(cover.Visible&&coverTop.Visible&&cover.TopMost,"detaching restores cover topmost preference");
                    Check(Get<Control>(cover,"play").Visible&&cover.VolumePanel.Visible&&Get<Control>(cover,"suno").Visible&&Get<Control>(cover,"docking").Visible,"detaching restores full cover controls");
                    Check(!Get<Control>(form,"stop").Visible&&Get<Control>(form,"compact").Visible&&Get<Control>(form,"showCover").Visible,"detaching restores main layout");
                }
                Get<Button>(form,"compact").PerformClick();Application.DoEvents();
                Check(Get<bool>(form,"compactMode"),"compact before docking");Dock(form);Dock(form);
                Check(Get<bool>(form,"compactMode"),"compact mode restored after dock round trip");
                cover.Dispose();form.Close();
            }
            Console.WriteLine("Docked controls: "+passed+" PASS");return 0;
        }catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
