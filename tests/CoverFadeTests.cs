using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

static class CoverFadeTests {
    static int passed;
    static void Check(bool value,string name){if(!value)throw new Exception(name);passed++;Console.WriteLine("PASS "+name);}
    static Bitmap Solid(Color color){Bitmap image=new Bitmap(80,80);using(Graphics g=Graphics.FromImage(image))g.Clear(color);return image;}
    static void Pump(int milliseconds){Stopwatch clock=Stopwatch.StartNew();while(clock.ElapsedMilliseconds<milliseconds){Application.DoEvents();Thread.Sleep(5);}Application.DoEvents();}
    static Color Pixel(ModernCover cover){using(Bitmap frame=new Bitmap(cover.Width,cover.Height)){cover.DrawToBitmap(frame,cover.ClientRectangle);return frame.GetPixel(cover.Width/2,cover.Height/2);}}
    static bool Disposed(Image image){try{int width=image.Width;return false;}catch(ArgumentException){return true;}}
    static object Field(ModernCover cover,string name){return typeof(ModernCover).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(cover);}
    [STAThread]static int Main(){
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        try{
            using(Form form=new Form{ClientSize=new Size(100,100),ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-2000,-2000)})
            using(ModernCover cover=new ModernCover{Size=new Size(80,80),BackColor=Color.Black}){
                form.Controls.Add(cover);form.Show();Pump(20);
                Bitmap red=Solid(Color.Red),blue=Solid(Color.Blue);
                cover.ReplaceImage(red);Check(Pixel(cover).R>250,"first cover paints immediately");
                cover.ReplaceImage(blue);Color start=Pixel(cover);
                Check(ReferenceEquals(cover.Image,blue)&&start.R>240&&start.B<15,"Image exposes target while outgoing cover remains visible");
                Pump(180);Color early=Pixel(cover);Pump(160);Color middle=Pixel(cover);
                Check(early.R>early.B&&early.B>10&&middle.B>early.B&&middle.R<early.R,"real timer and paint produce progressive crossfade");
                Bitmap green=Solid(Color.Lime);cover.ReplaceImage(green);Color resumed=Pixel(cover);
                Check(Math.Abs(resumed.R-middle.R)<20&&Math.Abs(resumed.B-middle.B)<20&&resumed.G<15,"rapid replacement preserves visible composite");
                Check(Disposed(red)&&Disposed(blue),"rapid replacement releases both replaced source images");
                Pump(680);Color end=Pixel(cover);
                Check(end.G>250&&end.R<5&&end.B<5,"replacement reaches exact destination after 600 ms");
                Check(Field(cover,"previousImage")==null&&!((System.Windows.Forms.Timer)Field(cover,"fadeTimer")).Enabled,"completed fade releases bitmap and stops timer");
                Bitmap reset=Solid(Color.Yellow);cover.ReplaceImage(reset);Pump(70);cover.ReplaceImage(null);
                Check(cover.Image==null&&Disposed(green)&&Disposed(reset)&&Field(cover,"previousImage")==null,"playlist reset clears and disposes an active transition immediately");
                Pixel(cover);Pump(30);
                Bitmap last=Solid(Color.Cyan),pending=Solid(Color.Magenta);cover.ReplaceImage(last);cover.ReplaceImage(pending);cover.Dispose();Pump(50);
                Check(Disposed(last)&&Disposed(pending),"control disposal releases both images during animation");
                Bitmap late=Solid(Color.White);cover.ReplaceImage(late);Check(Disposed(late),"late replacement after disposal releases transferred image");
            }
            Console.WriteLine("Cover fade: "+passed+" PASS");return 0;
        }catch(Exception error){Console.Error.WriteLine(error);return 1;}
    }
}
