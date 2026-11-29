using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

static class Skin {
    static readonly Color[] night={Color.FromArgb(17,20,23),Color.FromArgb(26,31,35),Color.FromArgb(45,53,58),Color.FromArgb(240,244,241),Color.FromArgb(137,153,151),Color.FromArgb(187,231,208)};
    static readonly Color[] day={Color.FromArgb(246,248,247),Color.White,Color.FromArgb(206,216,210),Color.FromArgb(28,43,37),Color.FromArgb(90,109,99),Color.FromArgb(37,113,78)};
    public static bool IsLight {get;private set;}
    static Color[] Palette {get{return IsLight?day:night;}}
    public static Color Background {get{return Palette[0];}}
    public static Color Surface {get{return Palette[1];}}
    public static Color Edge {get{return Palette[2];}}
    public static Color Ink {get{return Palette[3];}}
    public static Color Muted {get{return Palette[4];}}
    public static Color Accent {get{return Palette[5];}}
    public static Color PrimaryInk {get{return IsLight?Color.FromArgb(250,255,252):Color.FromArgb(23,48,36);}}
    public static Color ActiveSurface {get{return IsLight?Color.FromArgb(221,240,229):Color.FromArgb(40,65,53);}}
    public static Color HoverSurface {get{return IsLight?Color.FromArgb(232,239,235):Color.FromArgb(44,53,57);}}
    public static Color ToggleOff {get{return IsLight?Color.FromArgb(210,219,214):Color.FromArgb(49,58,62);}}
    sealed class MenuColors : ProfessionalColorTable {
        public override Color ToolStripDropDownBackground {get{return Surface;}}
        public override Color MenuItemSelected {get{return ActiveSurface;}}
        public override Color MenuItemBorder {get{return Accent;}}
        public override Color MenuBorder {get{return Edge;}}
        public override Color ImageMarginGradientBegin {get{return Surface;}}
        public override Color ImageMarginGradientMiddle {get{return Surface;}}
        public override Color ImageMarginGradientEnd {get{return Surface;}}
        public override Color SeparatorDark {get{return Edge;}}
        public override Color SeparatorLight {get{return Surface;}}
    }
    public static ContextMenuStrip CreateMenu(bool showChecks=false) {
        var menu=new ContextMenuStrip {
            ShowImageMargin=false,ShowCheckMargin=showChecks,
            Renderer=new ToolStripProfessionalRenderer(new MenuColors()){RoundedEdges=false}
        };
        menu.Opening+=delegate {menu.BackColor=Surface;menu.ForeColor=Ink;};
        return menu;
    }
    public static void SetTheme(bool light){IsLight=light;}
    static Color Translate(Color value) {
        for(int i=0;i<night.Length;i++)if(value.ToArgb()==night[i].ToArgb()||value.ToArgb()==day[i].ToArgb())return Palette[i];
        return value;
    }
    public static void ApplyTheme(Control control) {
        control.BackColor=Translate(control.BackColor);control.ForeColor=Translate(control.ForeColor);
        foreach(Control child in control.Controls)ApplyTheme(child);
        control.Invalidate();
    }
    public static GraphicsPath Round(RectangleF r,float radius) {
        GraphicsPath path=new GraphicsPath();
        if(r.Width<=0||r.Height<=0)return path;
        float d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        if(d<=0){path.AddRectangle(r);return path;}
        path.AddArc(r.X,r.Y,d,d,180,90); path.AddArc(r.Right-d,r.Y,d,d,270,90); path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90); path.AddArc(r.X,r.Bottom-d,d,d,90,90); path.CloseFigure(); return path;
    }
    public static void Fill(Graphics g,RectangleF r,float radius,Color color) { using(GraphicsPath p=Round(r,radius)) using(Brush b=new SolidBrush(color)) g.FillPath(b,p); }
    public static void Line(Graphics g,RectangleF r,float radius,Color color) { using(GraphicsPath p=Round(r,radius)) using(Pen pen=new Pen(color)) g.DrawPath(pen,p); }
    public static void Glyph(Graphics g,string kind,Rectangle r,Color color) {
        float x=r.X+r.Width/2f,y=r.Y+r.Height/2f; using(Pen p=new Pen(color,1.7f)) using(Brush b=new SolidBrush(color)) {
            p.StartCap=p.EndCap=LineCap.Round; p.LineJoin=LineJoin.Round;
            if(kind=="play") g.FillPolygon(b,new PointF[]{new PointF(x-4,y-8),new PointF(x-4,y+8),new PointF(x+9,y)});
            else if(kind=="pause") { Fill(g,new RectangleF(x-6,y-7,4,14),1,color); Fill(g,new RectangleF(x+2,y-7,4,14),1,color); }
            else if(kind=="stop") Fill(g,new RectangleF(x-6,y-6,12,12),2,color);
            else if(kind=="eye"||kind=="eye-off") {
                using(GraphicsPath eye=new GraphicsPath()) {eye.AddBezier(x-10,y,x-4,y-9,x+4,y-9,x+10,y);eye.AddBezier(x+10,y,x+4,y+9,x-4,y+9,x-10,y);g.DrawPath(p,eye);}
                if(kind=="eye")g.FillEllipse(b,x-3,y-3,6,6);else g.DrawLine(p,x-10,y-9,x+10,y+9);
            }
            else if(kind=="shuffle") {
                g.DrawLines(p,new PointF[]{new PointF(x-9,y-6),new PointF(x-5,y-6),new PointF(x+5,y+6),new PointF(x+9,y+6)});
                g.DrawLines(p,new PointF[]{new PointF(x-9,y+6),new PointF(x-5,y+6),new PointF(x-2,y+2)});
                g.DrawLines(p,new PointF[]{new PointF(x+2,y-2),new PointF(x+5,y-6),new PointF(x+9,y-6)});
                g.DrawLines(p,new PointF[]{new PointF(x+6,y-9),new PointF(x+9,y-6),new PointF(x+6,y-3)});
                g.DrawLines(p,new PointF[]{new PointF(x+6,y+3),new PointF(x+9,y+6),new PointF(x+6,y+9)});
            }
            else if(kind=="repeat"||kind=="repeat-one") {
                g.DrawLines(p,new PointF[]{new PointF(x-9,y-1),new PointF(x-9,y-5),new PointF(x+9,y-5),new PointF(x+5,y-9)});
                g.DrawLine(p,x+9,y-5,x+5,y-1);
                g.DrawLines(p,new PointF[]{new PointF(x+9,y+1),new PointF(x+9,y+5),new PointF(x-9,y+5),new PointF(x-5,y+9)});
                g.DrawLine(p,x-9,y+5,x-5,y+1);
                if(kind=="repeat-one") using(Font f=new Font("Segoe UI",7,FontStyle.Bold)) TextRenderer.DrawText(g,"1",f,new Rectangle((int)x-5,(int)y-6,10,12),color,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
            }
            else if(kind=="next"||kind=="previous") { float d=kind=="next"?1:-1; g.FillPolygon(b,new PointF[]{new PointF(x-5*d,y-6),new PointF(x-5*d,y+6),new PointF(x+3*d,y)}); g.DrawLine(p,x+6*d,y-6,x+6*d,y+6); }
            else if(kind=="close") { g.DrawLine(p,x-4,y-4,x+4,y+4); g.DrawLine(p,x+4,y-4,x-4,y+4); }
            else if(kind=="minimize") g.DrawLine(p,x-5,y+2,x+5,y+2);
            else if(kind=="sun") {
                g.DrawEllipse(p,x-4,y-4,8,8);
                for(int i=0;i<8;i++){double a=i*Math.PI/4;g.DrawLine(p,x+(float)Math.Cos(a)*7,y+(float)Math.Sin(a)*7,x+(float)Math.Cos(a)*10,y+(float)Math.Sin(a)*10);}
            }
            else if(kind=="moon") {
                using(GraphicsPath moon=new GraphicsPath()){moon.AddArc(x-8,y-8,16,16,60,270);moon.AddArc(x-1,y-8,10,13,260,-190);moon.CloseFigure();g.DrawPath(p,moon);}
            }
            else if(kind=="chevron") g.DrawLines(p,new PointF[]{new PointF(x-4,y-2),new PointF(x,y+2),new PointF(x+4,y-2)});
            else if(kind=="brand") { Fill(g,new RectangleF(x-9,y-3,3,10),1.5f,color); Fill(g,new RectangleF(x-3,y-9,3,19),1.5f,color); Fill(g,new RectangleF(x+3,y-6,3,13),1.5f,color); Fill(g,new RectangleF(x+9,y-1,3,7),1.5f,color); }
        }
    }
}

class ModernButton : Button {
    public string Glyph=""; public bool Primary,Active,ShowsMenu; bool hover,pressed;
    public ModernButton() { SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true); FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0; Cursor=Cursors.Hand; }
    protected override void OnMouseEnter(EventArgs e) { hover=true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover=false; pressed=false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed=true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed=false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias; g.Clear(Parent==null?Skin.Background:Parent.BackColor);
        Color fill=!Enabled?Skin.Surface:Primary?Skin.Accent:Active?Skin.ActiveSurface:hover?Skin.HoverSurface:BackColor;
        if(pressed) fill=ControlPaint.Dark(fill,.1f);
        float radius=Primary?Height/2f:10;
        var bounds=new RectangleF(1,1,Width-2,Height-2);
        Skin.Fill(g,bounds,radius,fill);
        if(!Primary||!Enabled)Skin.Line(g,bounds,radius,Enabled&&(Active||hover)?Skin.Accent:Skin.Edge);
        Color ink=!Enabled?Skin.Muted:Primary?Skin.PrimaryInk:ForeColor;
        if(Glyph!="") Skin.Glyph(g,Glyph,ClientRectangle,ink);
        else {
            TextFormatFlags flags=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix;
            if(!Text.Contains("\n"))flags|=TextFormatFlags.SingleLine;
            int arrowSpace=ShowsMenu?16:0;
            TextRenderer.DrawText(g,Text,Font,new Rectangle(4,2,Math.Max(1,Width-8-arrowSpace),Height-4),ink,flags);
            if(ShowsMenu)Skin.Glyph(g,"chevron",new Rectangle(Width-21,0,14,Height),ink);
        }
        if(Focused&&ShowFocusCues) Skin.Line(g,new RectangleF(4,4,Width-8,Height-8),Primary?Height/2f:7,ink);
        if(Active&&Glyph!="") using(Brush dot=new SolidBrush(ink)) g.FillEllipse(dot,Width/2f-1.5f,Height-6,3,3);
    }
}

class ModernToggle : CheckBox {
    public ModernToggle() { SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true); Cursor=Cursors.Hand; }
    protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
    protected override void OnPaint(PaintEventArgs e) {
        Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias; g.Clear(BackColor);
        float y=(Height-16)/2f; Skin.Fill(g,new RectangleF(0,y,28,16),8,Checked?Skin.Accent:Skin.ToggleOff);
        using(Brush b=new SolidBrush(Checked?Skin.PrimaryInk:Skin.Muted)) g.FillEllipse(b,Checked?15:3,y+3,10,10);
        TextRenderer.DrawText(g,Text,Font,new Rectangle(37,0,Width-37,Height),Checked?Skin.Ink:Skin.Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
        if(Focused&&ShowFocusCues) ControlPaint.DrawFocusRectangle(g,ClientRectangle);
    }
}

class ModernSlider : Control {
    int minimum,maximum=100,value; bool dragging,hover;
    public int Minimum {get{return minimum;}set{minimum=value;Invalidate();}}
    public int Maximum {get{return maximum;}set{maximum=value;Invalidate();}}
    public int Value {get{return value;}set{int v=Math.Max(minimum,Math.Min(maximum,value));if(this.value!=v){this.value=v;Invalidate();}}}
    public int SmallChange {get;set;}
    public event EventHandler Scroll;
    public event EventHandler ValueCommitted;
    public ModernSlider() { SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.Selectable,true); Cursor=Cursors.Hand; TabStop=true; AccessibleRole=AccessibleRole.Slider; }
    void ChangeAt(int x) { Value=minimum+(int)Math.Round(Math.Max(0,Math.Min(1,(x-6)/(double)Math.Max(1,Width-12)))*(maximum-minimum));if(Scroll!=null)Scroll(this,EventArgs.Empty); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if(e.Button==MouseButtons.Left){Focus();Capture=true;dragging=true;ChangeAt(e.X);} }
    protected override void OnMouseMove(MouseEventArgs e) { if(dragging)ChangeAt(e.X);base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { if(dragging){ChangeAt(e.X);dragging=false;Capture=false;if(ValueCommitted!=null)ValueCommitted(this,EventArgs.Empty);}base.OnMouseUp(e); }
    protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=false;Invalidate();base.OnMouseLeave(e);}
    protected override bool IsInputKey(Keys keyData){return keyData==Keys.Left||keyData==Keys.Right||keyData==Keys.Home||keyData==Keys.End||base.IsInputKey(keyData);}
    protected override void OnKeyDown(KeyEventArgs e){
        int step=SmallChange>0?SmallChange:Math.Max(1,(maximum-minimum)/100);
        if(e.KeyCode==Keys.Left)Value-=step;else if(e.KeyCode==Keys.Right)Value+=step;else if(e.KeyCode==Keys.Home)Value=minimum;else if(e.KeyCode==Keys.End)Value=maximum;else{base.OnKeyDown(e);return;}
        e.Handled=true;if(Scroll!=null)Scroll(this,EventArgs.Empty);if(ValueCommitted!=null)ValueCommitted(this,EventArgs.Empty);base.OnKeyDown(e);
    }
    protected override void OnPaint(PaintEventArgs e){
        Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(BackColor);float y=Height/2f,x=6+(Width-12)*(value-minimum)/(float)Math.Max(1,maximum-minimum);
        Skin.Fill(g,new RectangleF(6,y-1.5f,Width-12,3),1.5f,Skin.Edge);
        if(x>6)Skin.Fill(g,new RectangleF(6,y-1.5f,x-6,3),1.5f,Skin.Accent);
        if(hover||dragging||Focused||value>minimum)using(Brush b=new SolidBrush(Skin.Accent))g.FillEllipse(b,x-4,y-4,8,8);
        if(Focused&&ShowFocusCues) ControlPaint.DrawFocusRectangle(g,new Rectangle(1,1,Width-2,Height-2),Skin.Ink,BackColor);
    }
}

class ModernCover : PictureBox {
    const int FadeMilliseconds=600;
    readonly Timer fadeTimer=new Timer{Interval=16};
    readonly System.Diagnostics.Stopwatch fadeClock=new System.Diagnostics.Stopwatch();
    Image previousImage;
    public ModernCover(){
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        fadeTimer.Tick+=delegate{if(fadeClock.ElapsedMilliseconds>=FadeMilliseconds)FinishFade();Invalidate();};
    }
    float FadeAmount {
        get {float t=Math.Min(1,fadeClock.ElapsedMilliseconds/(float)FadeMilliseconds);return t*t*(3-2*t);}
    }
    void FinishFade(){fadeTimer.Stop();fadeClock.Reset();if(previousImage!=null){previousImage.Dispose();previousImage=null;}}
    // Ownership transfers to the control, including when clearing or disposing it.
    public void ReplaceImage(Image next){
        if(IsDisposed||Disposing){if(next!=null)next.Dispose();return;}
        if(Object.ReferenceEquals(Image,next))return;
        Image outgoing=Image;
        if(next==null){base.Image=null;FinishFade();if(outgoing!=null)outgoing.Dispose();Invalidate();return;}
        if(outgoing==null){FinishFade();base.Image=next;Invalidate();return;}
        Image visible=outgoing;
        if(previousImage!=null){
            // Flatten the current blend before restarting, so rapid skips do not jump
            // back to either endpoint or retain a chain of old covers.
            Bitmap composite=new Bitmap(Math.Max(1,Width),Math.Max(1,Height));
            try{using(Graphics g=Graphics.FromImage(composite)){g.Clear(BackColor);PaintImages(g);}visible=composite;}
            catch{composite.Dispose();next.Dispose();throw;}
        }
        FinishFade();
        base.Image=next;
        if(!Object.ReferenceEquals(visible,outgoing))outgoing.Dispose();
        previousImage=visible;fadeClock.Restart();fadeTimer.Start();Invalidate();
    }
    void DrawCover(Graphics g,Image image,float opacity){
        float scale=Math.Max(Width/(float)image.Width,Height/(float)image.Height);
        float w=image.Width*scale,h=image.Height*scale;
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        using(var attributes=new System.Drawing.Imaging.ImageAttributes()){
            var matrix=new System.Drawing.Imaging.ColorMatrix();matrix.Matrix33=opacity;attributes.SetColorMatrix(matrix);
            float x=(Width-w)/2,y=(Height-h)/2;
            g.DrawImage(image,new PointF[]{new PointF(x,y),new PointF(x+w,y),new PointF(x,y+h)},new RectangleF(0,0,image.Width,image.Height),GraphicsUnit.Pixel,attributes);
        }
    }
    void PaintImages(Graphics g){if(previousImage!=null)DrawCover(g,previousImage,1);if(Image!=null)DrawCover(g,Image,previousImage==null?1:FadeAmount);}
    protected override void Dispose(bool disposing){
        if(disposing){FinishFade();fadeTimer.Dispose();Image current=Image;base.Image=null;if(current!=null)current.Dispose();}
        base.Dispose(disposing);
    }
    protected override void OnPaint(PaintEventArgs e){
        if(Width<=1||Height<=1)return;
        Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(BackColor);
        using(GraphicsPath path=Skin.Round(new RectangleF(0,0,Width-1,Height-1),14)){
            GraphicsState saved=g.Save();g.SetClip(path);
            if(Image!=null)PaintImages(g);
            else{using(LinearGradientBrush b=new LinearGradientBrush(ClientRectangle,Skin.ActiveSurface,Skin.Surface,45))g.FillRectangle(b,ClientRectangle);Skin.Glyph(g,"brand",ClientRectangle,Skin.Accent);}
            g.Restore(saved);
        }
        Skin.Line(g,new RectangleF(.5f,.5f,Width-2,Height-2),14,Skin.Edge);
    }
}

class PlaylistPicker : Control {
    public readonly List<PlaylistEntry> Items=new List<PlaylistEntry>(); int selected=-1;
    readonly ContextMenuStrip menu=Skin.CreateMenu(true);
    public event EventHandler SelectedIndexChanged;
    public int SelectedIndex {get{return selected;}set{if(selected==value){Invalidate();return;}selected=value;Invalidate();if(SelectedIndexChanged!=null)SelectedIndexChanged(this,EventArgs.Empty);}}
    public PlaylistEntry SelectedItem {get{return selected>=0&&selected<Items.Count?Items[selected]:null;}set{SelectedIndex=Items.IndexOf(value);}}
    public PlaylistPicker(){SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.Selectable,true);Cursor=Cursors.Hand;TabStop=true;AccessibleRole=AccessibleRole.ComboBox;}
    protected override bool IsInputKey(Keys keyData){return (keyData&Keys.KeyCode)==Keys.Down||base.IsInputKey(keyData);}
    protected override void OnClick(EventArgs e){base.OnClick(e);Open();}
    protected override void OnKeyDown(KeyEventArgs e){if(e.KeyCode==Keys.Space||e.KeyCode==Keys.Enter||e.KeyCode==Keys.Down){e.Handled=true;Open();}base.OnKeyDown(e);}
    void Open(){
        if(IsDisposed||Disposing||Items.Count==0)return;
        if(menu.Visible){menu.Close();return;}
        // Closed is raised inside WinForms' click/dismiss processing. Keep the
        // menu alive for the control lifetime, rather than disposing it there.
        while(menu.Items.Count>0){ToolStripItem old=menu.Items[0];menu.Items.RemoveAt(0);old.Dispose();}
        menu.BackColor=Skin.Surface;menu.ForeColor=Skin.Ink;menu.Font=Font;
        for(int i=0;i<Items.Count;i++){
            PlaylistEntry entry=Items[i];
            ToolStripMenuItem item=new ToolStripMenuItem(entry.Name){Checked=i==selected,ForeColor=Skin.Ink,BackColor=Skin.Surface};
            item.Click+=delegate{
                if(IsDisposed||Disposing||!IsHandleCreated)return;
                // Navigation may change focus or open the SUNO window. Run it
                // after the menu's current mouse/keyboard event has finished.
                BeginInvoke((MethodInvoker)delegate{
                    if(IsDisposed||Disposing)return;
                    int index=Items.IndexOf(entry);if(index>=0)SelectedIndex=index;
                });
            };
            menu.Items.Add(item);
        }
        menu.Show(this,new Point(0,Height));
    }
    protected override void Dispose(bool disposing){if(disposing)menu.Dispose();base.Dispose(disposing);}
    protected override void OnPaint(PaintEventArgs e){
        Graphics g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(Parent.BackColor);Skin.Fill(g,new RectangleF(1,1,Width-2,Height-2),11,Skin.Surface);Skin.Line(g,new RectangleF(1,1,Width-2,Height-2),11,Focused?Skin.Accent:Skin.Edge);
        TextRenderer.DrawText(g,SelectedItem==null?"プレイリスト":SelectedItem.Name,Font,new Rectangle(15,0,Width-48,Height),Skin.Ink,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);Skin.Glyph(g,"chevron",new Rectangle(Width-32,0,22,Height),Skin.Muted);
    }
}

class ModernTrackList : Control {
    public readonly List<string> Items=new List<string>();
    public int ItemHeight=44; int selected=-1,offset; bool updating,draggingScroll,eyeInteraction;
    public event DrawItemEventHandler DrawItem;
    public event Action<int> VisibilityRequested;
    public int IndexAt(Point point){return point.Y<0||point.Y>=Height?-1:(point.Y+offset)/ItemHeight<Items.Count?(point.Y+offset)/ItemHeight:-1;}
    bool EyeAt(Point point){return point.X>=8&&point.X<39&&IndexAt(point)>=0;}
    protected override void OnMouseClick(MouseEventArgs e){if(e.Button==MouseButtons.Left&&EyeAt(e.Location)){if(VisibilityRequested!=null)VisibilityRequested(IndexAt(e.Location));return;}base.OnMouseClick(e);}
    protected override void OnDoubleClick(EventArgs e){if(eyeInteraction)return;base.OnDoubleClick(e);}
    public int SelectedIndex {get{return selected>=Items.Count?-1:selected;}set{selected=value;Invalidate();}}
    public ModernTrackList(){SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.Selectable|ControlStyles.StandardDoubleClick,true);TabStop=true;AccessibleRole=AccessibleRole.List;Cursor=Cursors.Hand;}
    protected override AccessibleObject CreateAccessibilityInstance(){return new TrackListAccessibility(this);}
    sealed class TrackListAccessibility : ControlAccessibleObject {
        readonly ModernTrackList owner;
        public TrackListAccessibility(ModernTrackList control):base(control){owner=control;}
        public override int GetChildCount(){return owner.Items.Count;}
        public override AccessibleObject GetChild(int index){return index>=0&&index<owner.Items.Count?new TrackAccessibility(owner,index):null;}
        public override AccessibleObject GetSelected(){return GetChild(owner.SelectedIndex);}
        public override AccessibleObject GetFocused(){return owner.Focused?GetSelected():null;}
    }
    sealed class TrackAccessibility : AccessibleObject {
        readonly ModernTrackList owner;readonly int index;
        public TrackAccessibility(ModernTrackList control,int item){owner=control;index=item;}
        public override string Name {get{return owner.Items[index];}set{}}
        public override string Description {get{return "このキューだけ一時ON/OFF。Spaceで切替、EnterでON曲を再生。";}}
        public override AccessibleRole Role {get{return AccessibleRole.CheckButton;}}
        public override AccessibleObject Parent {get{return owner.AccessibilityObject;}}
        public override string DefaultAction {get{return "一時ON/OFFを切り替える";}}
        public override Rectangle Bounds {get{return owner.RectangleToScreen(new Rectangle(0,index*owner.ItemHeight-owner.offset,owner.Width-12,owner.ItemHeight));}}
        public override AccessibleStates State {get{return AccessibleStates.Selectable|AccessibleStates.Focusable|(owner.SelectedIndex==index?AccessibleStates.Selected:0)|(Name.EndsWith(" / ON")?AccessibleStates.Checked:0);}}
        public override void DoDefaultAction(){if(index<owner.Items.Count){owner.SelectedIndex=index;if(owner.VisibilityRequested!=null)owner.VisibilityRequested(index);}}
    }
    public void BeginUpdate(){updating=true;selected=-1;offset=0;}
    public void EndUpdate(){updating=false;Invalidate();}
    int MaxOffset{get{return Math.Max(0,Items.Count*ItemHeight-Height);}}
    void ScrollTo(int value){offset=Math.Max(0,Math.Min(MaxOffset,value));Invalidate();}
    protected override void OnMouseWheel(MouseEventArgs e){ScrollTo(offset-e.Delta/120*ItemHeight*2);base.OnMouseWheel(e);}
    protected override void OnMouseDown(MouseEventArgs e){eyeInteraction=EyeAt(e.Location);Focus();if(e.X>Width-12&&MaxOffset>0){draggingScroll=true;Capture=true;ScrollTo((int)(e.Y/(float)Height*MaxOffset));}else{int i=(e.Y+offset)/ItemHeight;SelectedIndex=i<Items.Count?i:-1;}base.OnMouseDown(e);}
    protected override void OnMouseMove(MouseEventArgs e){if(draggingScroll)ScrollTo((int)(e.Y/(float)Height*MaxOffset));base.OnMouseMove(e);}
    protected override void OnMouseUp(MouseEventArgs e){draggingScroll=false;Capture=false;base.OnMouseUp(e);}
    protected override bool IsInputKey(Keys keyData){return keyData==Keys.Up||keyData==Keys.Down||keyData==Keys.Home||keyData==Keys.End||base.IsInputKey(keyData);}
    protected override void OnKeyDown(KeyEventArgs e){
        if(e.KeyCode==Keys.Up)SelectedIndex=Math.Max(0,selected-1);else if(e.KeyCode==Keys.Down)SelectedIndex=Math.Min(Items.Count-1,selected+1);else if(e.KeyCode==Keys.Home)SelectedIndex=0;else if(e.KeyCode==Keys.End)SelectedIndex=Items.Count-1;
        else{base.OnKeyDown(e);return;}e.Handled=true;if(selected*ItemHeight<offset)ScrollTo(selected*ItemHeight);if((selected+1)*ItemHeight>offset+Height)ScrollTo((selected+1)*ItemHeight-Height);base.OnKeyDown(e);
    }
    protected override void OnPaint(PaintEventArgs e){
        if(updating)return;e.Graphics.Clear(BackColor);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;offset=Math.Min(offset,MaxOffset);
        for(int i=offset/ItemHeight;i<Items.Count&&i*ItemHeight-offset<Height;i++)if(DrawItem!=null)DrawItem(this,new DrawItemEventArgs(e.Graphics,Font,new Rectangle(0,i*ItemHeight-offset,Width-12,ItemHeight),i,i==selected?DrawItemState.Selected:DrawItemState.Default,ForeColor,BackColor));
        if(MaxOffset>0){float h=Math.Max(24,Height*Height/(float)(Items.Count*ItemHeight));Skin.Fill(e.Graphics,new RectangleF(Width-5,(Height-h)*offset/MaxOffset,3,h),1.5f,Skin.Muted);}
    }
}
