using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

public sealed class VolumePreset {
    public string name { get; set; }
    public double volume { get; set; }
    public bool configured { get; set; }
}

// Both windows edit the same application setting. No second audio output is created.
public sealed class VolumeControls : UserControl {
    public const int LayoutHeight=62;
    readonly ModernSlider slider=new ModernSlider();
    readonly NumericUpDown number=new NumericUpDown();
    readonly Label caption=new Label(),unit=new Label();
    readonly ModernButton edit=new ModernButton();
    readonly ModernButton[] presets={new ModernButton(),new ModernButton(),new ModernButton()};
    readonly ToolTip tips=new ToolTip();
    bool updating;
    public event Action<double> VolumeRequested;
    public event Action<int> PresetRequested;
    public event Action EditRequested;
    public VolumeControls() {
        BackColor=Skin.Background;ForeColor=Skin.Ink;MinimumSize=new Size(280,LayoutHeight);Height=LayoutHeight;
        caption.Text="音量";caption.ForeColor=Skin.Muted;caption.TextAlign=ContentAlignment.MiddleLeft;
        slider.Minimum=0;slider.Maximum=1000;slider.SmallChange=1;slider.AccessibleName="音量（左右キーで0.1％）";
        number.Minimum=0;number.Maximum=100;number.DecimalPlaces=1;number.Increment=0.1m;
        number.BackColor=Skin.Surface;number.ForeColor=Skin.Ink;number.TextAlign=HorizontalAlignment.Right;number.AccessibleName="音量％（上下キーで0.1刻み）";
        unit.Text="%";unit.ForeColor=Skin.Muted;unit.TextAlign=ContentAlignment.MiddleLeft;
        edit.Text="設定";edit.AccessibleName="音量プリセットの名前と値を設定";
        edit.BackColor=Skin.Surface;edit.ForeColor=Skin.Ink;
        tips.SetToolTip(edit,edit.AccessibleName);tips.SetToolTip(number,number.AccessibleName);
        Controls.AddRange(new Control[]{caption,slider,number,unit});
        slider.Scroll+=delegate{Request(slider.Value/1000.0);};
        number.ValueChanged+=delegate{if(!updating)Request((double)number.Value/100.0);};
        edit.Click+=delegate{if(EditRequested!=null)EditRequested();};
        for(int i=0;i<3;i++) {
            int index=i;ModernButton button=presets[i];button.BackColor=Skin.Surface;button.ForeColor=Skin.Ink;
            button.Font=new Font("Yu Gothic UI",8.5F);Controls.Add(button);
            button.Click+=delegate{if(PresetRequested!=null)PresetRequested(index);};
        }
        Controls.Add(edit);
        Resize+=delegate{Arrange();};FontChanged+=delegate{Arrange();};Arrange();
    }
    public static double Normalize(double value) {
        if(Double.IsNaN(value)||Double.IsInfinity(value))return 0;
        return Math.Round(Math.Max(0,Math.Min(1,value))*1000,MidpointRounding.AwayFromZero)/1000.0;
    }
    void Request(double value) {
        if(updating)return;
        value=Normalize(value);SetValue(value);
        if(VolumeRequested!=null)VolumeRequested(value);
    }
    void SetValue(double value) {
        updating=true;
        try {value=Normalize(value);slider.Value=(int)Math.Round(value*1000);number.Value=(decimal)Math.Round(value*100,1);}
        finally {updating=false;}
    }
    public void UpdateState(double value,List<VolumePreset> saved) {
        SetValue(value);
        for(int i=0;i<3;i++) {
            VolumePreset preset=saved!=null&&i<saved.Count?saved[i]:null;
            bool ready=preset!=null&&preset.configured;
            string name=preset==null?"プリセット "+(i+1):preset.name;
            presets[i].Text=ready?(preset.volume*100).ToString("0.0")+"%  "+name:(i+1)+"  未設定";
            presets[i].Enabled=ready;
            presets[i].Active=ready&&Math.Abs(Normalize(value)-preset.volume)<0.00001;
            presets[i].AccessibleName=name+" / "+(ready?(preset.volume*100).ToString("0.0")+"％を呼び出す":"未設定");
            tips.SetToolTip(presets[i],presets[i].AccessibleName);presets[i].Invalidate();
        }
    }
    void Arrange() {
        const int rowHeight=28,gap=5,editWidth=49,numberWidth=72,unitWidth=19;
        int width=ClientSize.Width,numberLeft=width-unitWidth-numberWidth;
        caption.SetBounds(0,0,36,rowHeight);
        slider.SetBounds(caption.Right,0,Math.Max(1,numberLeft-caption.Right-gap),rowHeight);
        number.SetBounds(numberLeft,Math.Max(0,(rowHeight-number.PreferredHeight)/2),numberWidth,number.PreferredHeight);
        unit.SetBounds(number.Right+3,0,unitWidth-3,rowHeight);
        int presetSpan=width-editWidth-3*gap;
        for(int i=0;i<presets.Length;i++) {
            int start=i*presetSpan/presets.Length,end=(i+1)*presetSpan/presets.Length;
            presets[i].SetBounds(start+i*gap,31,end-start,30);
        }
        edit.SetBounds(width-editWidth,31,editWidth,30);
    }
    protected override void Dispose(bool disposing){if(disposing)tips.Dispose();base.Dispose(disposing);}
}

public sealed class VolumePresetDialog : Form {
    readonly TextBox[] names=new TextBox[3];
    readonly NumericUpDown[] values=new NumericUpDown[3];
    readonly CheckBox[] enabled=new CheckBox[3];
    public List<VolumePreset> Result {get;private set;}
    public VolumePresetDialog(List<VolumePreset> saved,double current) {
        Text="音量プリセット（3枠）";ClientSize=new Size(550,312);FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=MinimizeBox=false;StartPosition=FormStartPosition.CenterParent;BackColor=Skin.Background;ForeColor=Skin.Ink;Font=new Font("Yu Gothic UI",9);
        Controls.Add(new Label{Text="名前と音量を設定し、「保存」で確定します。呼び出し操作では上書きしません。",Bounds=new Rectangle(16,16,520,40)});
        for(int i=0;i<3;i++) {
            int row=i,y=66+i*56;VolumePreset preset=saved[i];
            enabled[i]=new CheckBox{Text=(i+1).ToString(),Checked=preset.configured,Bounds=new Rectangle(18,y,44,27)};
            names[i]=new TextBox{Text=preset.name,MaxLength=24,Bounds=new Rectangle(66,y,200,27),BackColor=Skin.Surface,ForeColor=Skin.Ink};
            values[i]=new NumericUpDown{Minimum=0,Maximum=100,DecimalPlaces=1,Increment=0.1m,Value=(decimal)(preset.volume*100),Bounds=new Rectangle(276,y,84,27),BackColor=Skin.Surface,ForeColor=Skin.Ink};
            Button use=new Button{Text="現在の音量を入れる",Bounds=new Rectangle(390,y-1,140,30)};
            use.Click+=delegate{values[row].Value=(decimal)Math.Round(current*100,1);enabled[row].Checked=true;};
            values[i].ValueChanged+=delegate{enabled[row].Checked=true;};
            names[i].TextChanged+=delegate{enabled[row].Checked=true;};
            Controls.AddRange(new Control[]{enabled[i],names[i],values[i],new Label{Text="%",Bounds=new Rectangle(367,y+4,20,24)},use});
        }
        Button save=new Button{Text="保存",Bounds=new Rectangle(428,260,102,32)};
        Button cancel=new Button{Text="キャンセル",DialogResult=DialogResult.Cancel,Bounds=new Rectangle(308,260,110,32)};
        save.Click+=delegate{
            var result=new List<VolumePreset>();
            for(int i=0;i<3;i++)result.Add(new VolumePreset{name=String.IsNullOrWhiteSpace(names[i].Text)?"プリセット "+(i+1):names[i].Text.Trim(),volume=VolumeControls.Normalize((double)values[i].Value/100),configured=enabled[i].Checked});
            Result=result;DialogResult=DialogResult.OK;
        };
        Controls.Add(save);Controls.Add(cancel);AcceptButton=save;CancelButton=cancel;
    }
}
