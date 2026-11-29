using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
sealed class SharedStartupPlayer : PlayerForm {public SharedStartupPlayer():base(new string[0]){}protected override void OnShown(EventArgs e){}}
static class SharedStartupTests {
    [STAThread]static int Main(){try{
        Application.EnableVisualStyles();
        string root=AppDomain.CurrentDomain.BaseDirectory;
        if(File.Exists(Path.Combine(root,"data/playlists.json")))throw new Exception("Startup test requires fresh settings");
        using(var form=new SharedStartupPlayer()){
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var settings=(SavedSettings)typeof(PlayerForm).GetField("settings",flags).GetValue(form);
            if(settings.playlists.Count!=2||settings.playlists[0].Url!="https://suno.com/album/ca996aaf-d397-4a36-b7f3-3b333ef51fc0"||settings.playlists[1].Url!="https://suno.com/playlist/2d25e0a1-e4e0-44ec-804a-568f0fdb409b")throw new Exception("Fresh ZIP must register exactly the two requested sample URLs");
            var lists=typeof(PlayerForm).GetField("playlists",flags).GetValue(form);
            var items=(List<PlaylistEntry>)lists.GetType().GetField("Items").GetValue(lists);
            if(items.Count!=2||(int)lists.GetType().GetProperty("SelectedIndex").GetValue(lists,null)!=0)throw new Exception("Fresh ZIP must expose the sample registrations through the ordinary library UI");
            if(!String.Equals(settings.playlists[0].Name,"Sample Album")||!String.Equals(settings.playlists[1].Name,"Sample Playlist"))throw new Exception("Sample labels must identify types without guessing owner/title");
            form.Show();Application.DoEvents();
            using(var image=new Bitmap(form.Width,form.Height)){form.DrawToBitmap(image,form.ClientRectangle);image.Save(Path.Combine(root,"shared-startup.png"));}
            Console.WriteLine("PASS extracted app constructs and renders the two sample registrations without network/auth initialization");
        }
        Console.WriteLine("Shared startup: 3 PASS");return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
