using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
sealed class SharedStartupPlayer : PlayerForm {public SharedStartupPlayer():base(new string[0]){}protected override void OnShown(EventArgs e){}}
static class SharedStartupTests {
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    static object Call(PlayerForm form,string method,params object[] args) {
        return typeof(PlayerForm).GetMethod(method,Private).Invoke(form,args);
    }

    static void Check(bool value,string message) {
        if(!value)throw new Exception(message);
    }

    static string RawState(PlayerForm form) {return (string)Call(form,"StateWithLyricsDiagnostics");}
    static Snapshot State(PlayerForm form) {return new JavaScriptSerializer().Deserialize<Snapshot>(RawState(form));}

    static Track WaitForLyrics(PlayerForm form,string source) {
        var until=DateTime.UtcNow.AddSeconds(3);
        do {
            Call(form,"Render");
            var track=State(form).track;
            if(track!=null&&track.media!=null&&track.media.lyricsSource==source) {
                var store=typeof(PlayerForm).GetField("localLyrics",Private).GetValue(form);
                if((bool)store.GetType().GetMethod("HasChecked").Invoke(store,new[]{Call(form,"CurrentLyricsSongId")}))
                    return track;
            }
            Thread.Sleep(20);
        } while(DateTime.UtcNow<until);
        throw new Exception("Could not find lyrics source "+source);
    }

    static void CheckBundledLyrics(string root,string profile) {
        const string song="0937ee77-8888-4444-aaaa-48436107d780";
        const string unknownSong="0937ee77-8888-4444-aaaa-48436107d781";
        const string bundled="Author-provided lyric";
        string bundleDirectory=Directory.CreateDirectory(Path.Combine(root,"shared-lyrics")).FullName;
        string bundledPath=Path.Combine(bundleDirectory,song+".lrc");
        File.WriteAllText(bundledPath,"[00:01.250]"+bundled+"\n[00:03.000]\n[00:04.500]Next cue");
        string localDirectory=Directory.CreateDirectory(Path.Combine(profile,"suno-lyrics")).FullName;
        string localMcp=Path.Combine(localDirectory,song+".json");
        string localLrc=Path.Combine(localDirectory,song+".lrc");
        var serializer=new JavaScriptSerializer();
        try {
            using(var form=new PlayerForm(new[]{"--profile",profile})) {
                var settings=(SavedSettings)typeof(PlayerForm).GetField("settings",Private).GetValue(form);
                Check(settings.officialLyricsConsent==null,"The bundled lyrics check needs an undecided profile");
                const string playbackPlaylist="https://suno.com/album/ca996aaf-d397-4a36-b7f3-3b333ef51fc0";
                var track=new Track {id=song.ToUpperInvariant(),title="Fixture song",position=1.5,playing=true,
                    media=new TrackMedia{id=song,lines=new LyricLine[0]}};
                var snapshot=new Snapshot {ready=true,track=track,tracks=new[]{track},playlistUrl=playbackPlaylist};
                typeof(PlayerForm).GetField("current",Private).SetValue(form,snapshot);
                typeof(PlayerForm).GetField("documentReady",Private).SetValue(form,true);
                Call(form,"Render");
                Check(RawState(form).Contains("\"lyricsEnabled\":false")&&!RawState(form).Contains(bundled),
                    "Bundled lyrics granted access before explicit opt-in");
                ((Task)Call(form,"ApplyLyricsConsent",true)).GetAwaiter().GetResult();
                var packaged=WaitForLyrics(form,"shared-lrc");
                Check(packaged.id==track.id&&packaged.media.id==track.id&&packaged.playing&&packaged.position==1.5&&
                    packaged.media.lines.Length==3&&packaged.media.lines[0].text==bundled&&
                    packaged.media.lines[0].start==1.25&&packaged.media.lines[0].end==null&&packaged.media.lines[1].text=="",
                    "The app-root LRC did not deliver exact-track line timing without a connected profile");
                Check(!((Button)typeof(PlayerForm).GetField("lyricsTrackAction",Private).GetValue(form)).Enabled,
                    "A bundled local cue unexpectedly offered a network retry");

                Call(form,"ToggleLyrics");
                Check(RawState(form).Contains("\"lyricsEnabled\":false")&&!RawState(form).Contains(bundled),
                    "Disabling display left bundled text in playback state");
                Call(form,"ToggleLyrics");
                WaitForLyrics(form,"shared-lrc");

                File.WriteAllText(localMcp,serializer.Serialize(new {audio_id=song,status="complete",
                    words=new[]{new{word="Profile MCP",start_s=2,end_s=3,success=true}}}));
                Call(form,"ResetCurrentLyrics");
                Check(WaitForLyrics(form,"suno-mcp").media.lines[0].text=="Profile MCP",
                    "Bundled text took priority over the profile's MCP file");
                File.WriteAllText(localLrc,"[00:01.500]Profile LRC");
                Call(form,"ResetCurrentLyrics");
                Check(WaitForLyrics(form,"local-lrc").media.lines[0].text=="Profile LRC",
                    "The profile's LRC no longer has first priority");
                File.WriteAllText(localLrc,"[00:62.0]bad timestamp");
                File.WriteAllText(localMcp,"");
                Call(form,"ResetCurrentLyrics");
                WaitForLyrics(form,"shared-lrc");

                track.id=unknownSong;
                track.media=new TrackMedia{id=unknownSong,lines=new LyricLine[0]};
                Call(form,"Render");
                Check(State(form).track.id==unknownSong&&!RawState(form).Contains(bundled),
                    "Changing the displayed song retained the previous bundled text");
                track.id=song;
                track.media=new TrackMedia{id=song,lines=new LyricLine[0]};
                WaitForLyrics(form,"shared-lrc");
                File.WriteAllText(bundledPath,"[00:62.0]corrupt bundled file");
                track.media=new TrackMedia{id=song,lyricsStatus="ready",lyricsSource="webview",
                    lines=new[]{new LyricLine{text="Official timing",start=2}}};
                Call(form,"ResetCurrentLyrics");
                Check(WaitForLyrics(form,"webview").media.lines[0].text=="Official timing",
                    "Corrupt bundled data blocked the ordinary official source");
                File.WriteAllText(bundledPath,"");
                Call(form,"ResetCurrentLyrics");
                Check(WaitForLyrics(form,"webview").media.lines[0].text=="Official timing",
                    "An empty bundled file blocked the ordinary official source");
                File.WriteAllText(bundledPath,"[00:01.250]"+bundled);
                Call(form,"ResetCurrentLyrics");
                Check(WaitForLyrics(form,"webview").media.lines[0].text=="Official timing",
                    "A bundled fallback replaced the song's existing official timing");
                track.media=new TrackMedia{id=song,lines=new LyricLine[0]};
                WaitForLyrics(form,"shared-lrc");
                ((Task)Call(form,"ApplyLyricsConsent",false)).GetAwaiter().GetResult();
                Check(RawState(form).Contains("\"lyricsEnabled\":false")&&!RawState(form).Contains(bundled),
                    "Revoking consent left bundled text in playback state");
            }
        } finally {
            File.Delete(bundledPath);
            File.Delete(localLrc);
            File.Delete(localMcp);
        }
        Console.WriteLine("PASS install-root timing, profile priority, consent, OFF, exact track, and invalid-file fallback");
    }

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
        string profile=Directory.CreateDirectory(Path.Combine(root,"existing-profile")).FullName;
        string profileSettings=Path.Combine(profile,"playlists.json");
        File.WriteAllText(profileSettings,"{\"lyricsEnabled\":true,\"officialLyricsConsent\":true,\"playlists\":[{\"Name\":\"Existing list\",\"Url\":\"https://suno.com/album/ca996aaf-d397-4a36-b7f3-3b333ef51fc0\"}]}");
        var original=File.ReadAllText(profileSettings);
        using(var form=new PlayerForm(new[]{"--profile",profile})) {
            var settings=(SavedSettings)typeof(PlayerForm).GetField("settings",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
            if(settings.officialLyricsConsent!=true||settings.playlists.Count!=1||settings.playlists[0].Name!="Existing list")
                throw new Exception("Explicit profile must preserve the user's opt-in and registered library");
        }
        if(File.ReadAllText(profileSettings)!=original)throw new Exception("Selecting a profile unexpectedly changed its settings");
        File.WriteAllText(profileSettings,original.Replace(",\"officialLyricsConsent\":true",""));
        CheckBundledLyrics(root,profile);
        Console.WriteLine("Shared startup: 4 PASS");return 0;
    }catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
