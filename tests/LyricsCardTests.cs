using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

static class LyricsCardTests {
    const string SongId = "00000000-0000-4000-8000-000000000071";
    const string SongUrl = "https://suno.com/song/" + SongId;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static Form host;
    static WebView2 browser;
    static string fixtureBody;

    static void Check(bool passed, string description) {
        if (!passed) throw new Exception(description);
        Console.WriteLine("PASS " + description);
    }

    static string CardPage(bool isPublic, bool hidden, bool editable, bool duplicate) {
        var clip = new {id = SongId, is_public = isPublic, metadata = new {make_instrumental = false}};
        string frame = "0:" + Json.Serialize(clip);
        string card = "<section" + (hidden ? " hidden" : "") + (editable ? " contenteditable='true'" : "") +
            "><div><h3>Lyrics</h3></div><p class='whitespace-pre-wrap'><span>visible opening</span>" +
            "<button onclick=\"this.parentElement.innerHTML='visible opening<br>visible ending<button>Less</button>'\">" +
            "... More</button></p></section>";
        return "<!doctype html><meta charset='utf-8'><link rel='canonical' href='" + SongUrl + "'>" +
            "<button>Log in</button>" + card + (duplicate ? card : "") +
            "<script>self.__next_f=[];</script><script>self.__next_f.push(" +
            Json.Serialize(new object[] {1, frame}) + ");</script>";
    }

    static async Task Navigate(string body) {
        fixtureBody = body;
        var loaded = new TaskCompletionSource<bool>();
        EventHandler<CoreWebView2NavigationCompletedEventArgs> handler = null;
        handler = (sender, args) => {
            browser.CoreWebView2.NavigationCompleted -= handler;
            loaded.TrySetResult(args.IsSuccess);
        };
        browser.CoreWebView2.NavigationCompleted += handler;
        browser.CoreWebView2.Navigate(SongUrl);
        Check(await loaded.Task, "fixture navigation");
    }

    static async Task<string> Extract() {
        var field = typeof(OfficialLyricsReader).GetField("PublicLyricsScript", BindingFlags.NonPublic | BindingFlags.Static);
        string script = (string)field.GetRawConstantValue();
        return await browser.CoreWebView2.ExecuteScriptAsync(script + "(" + Json.Serialize(SongId) + ")");
    }

    static string WelcomePage(bool sticky=false, string extraClose="", string extraDialog="") {
        return CardPage(true, false, false, false) +
            "<div role='dialog' aria-modal='true' aria-labelledby='welcome-title'>" +
            "<h2 id='welcome-title'>Join Fixture artist on Suno</h2><p>Like what you hear? Make your own music.</p>" +
            "<button type='button' aria-label='Close' onclick=\"window.welcomeClicks=(window.welcomeClicks||0)+1;" +
            (sticky?"":"this.parentElement.remove();") + "\">Close</button>" + extraClose + "</div>" + extraDialog;
    }

    static async Task WaitFor(Func<bool> done, string error) {
        for (int attempt=0;attempt<60;attempt++) {
            if (done()) return;
            await Task.Delay(200);
        }
        throw new TimeoutException(error);
    }

    static T ReaderField<T>(OfficialLyricsReader reader, string name) {
        return (T)typeof(OfficialLyricsReader).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(reader);
    }

    static Form ServeReader(OfficialLyricsReader reader, Func<string> body) {
        var page=ReaderField<Form>(reader, "page");
        page.Opacity=0;
        page.ControlAdded+=(sender,args)=> {
            var view=args.Control as WebView2;
            if (view==null) return;
            view.CoreWebView2InitializationCompleted+=(s,e)=> {
                if (!e.IsSuccess) return;
                var core=view.CoreWebView2;
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                core.WebResourceRequested+=(resource,request)=> {
                    bool song=request.Request.Uri==SongUrl;
                    byte[] bytes=Encoding.UTF8.GetBytes(song?body():"");
                    request.Response=core.Environment.CreateWebResourceResponse(new MemoryStream(bytes),
                        song?200:403,song?"OK":"Fixture refused","Content-Type: text/html");
                };
            };
        };
        return page;
    }

    static async Task CheckWelcome(CoreWebView2Environment environment) {
        await Navigate(WelcomePage());
        Check(await Extract()=="1", "default extraction leaves the guest invitation for the user");
        Check(await browser.CoreWebView2.ExecuteScriptAsync("window.welcomeClicks || 0")=="0",
            "default extraction never pushes Close");
        string dismiss=OfficialLyricsReader.PublicLyricsScript+"("+Json.Serialize(SongId)+",true)";
        await Navigate(WelcomePage(extraClose:"<button aria-label='Close'>Another Close</button>"));
        Check(await browser.CoreWebView2.ExecuteScriptAsync(dismiss)=="1", "ambiguous invitation controls stay manual");
        const string cookie="<div id='cmp-first-layer' role='dialog' aria-modal='true' aria-labelledby='cmp-first-layer-title'>" +
            "<h2 id='cmp-first-layer-title'>We use cookies</h2><button id='cmp-first-layer-btn-customize'>Customize</button>" +
            "<button id='cmp-first-layer-btn-deny-all'>Reject all</button></div>";
        await Navigate(WelcomePage(extraDialog:cookie));
        Check(await browser.CoreWebView2.ExecuteScriptAsync(dismiss)=="0"&&
            await browser.CoreWebView2.ExecuteScriptAsync("window.welcomeClicks || 0")=="0",
            "a simultaneous cookie choice blocks the welcome action without changing it");

        bool sticky=false;
        using (var reader=new OfficialLyricsReader(environment,(id,response)=>Task.FromResult(0),()=>true)) {
            var page=ServeReader(reader,()=>WelcomePage(sticky));
            reader.Follow(SongId,true);
            await WaitFor(()=>reader.PublicLyricsFor(SongId)!=null,"Background invitation did not lead to public text.");
            var isolated=ReaderField<WebView2>(reader,"publicView");
            Check(!page.Visible&&isolated!=null&&reader.PublicLyricsFor(SongId)=="visible opening\nvisible ending",
                "hidden isolated view reads public lyrics after dismissing the invitation");
            Check(await isolated.CoreWebView2.ExecuteScriptAsync("window.welcomeClicks || 0")=="1",
                "hidden isolated view pushed only the single Close control");
            sticky=true;
            reader.RetryBackground(SongId);
            await WaitFor(()=>reader.PromptFor(SongId)==OfficialLyricsReader.Prompt.GuestWelcome,
                "A failed dismissal did not restore the manual welcome prompt.");
            isolated=ReaderField<WebView2>(reader,"publicView");
            reader.Follow(SongId,true);
            Check(await isolated.CoreWebView2.ExecuteScriptAsync("window.welcomeClicks || 0")=="1"&&
                reader.PublicLyricsFor(SongId)==null,"a persistent invitation is attempted once and stays manual");
        }
        using (var reader=new OfficialLyricsReader(environment,(id,response)=>Task.FromResult(0),()=>true)) {
            var page=ServeReader(reader,()=>WelcomePage());
            reader.Follow(SongId,true);
            reader.ShowPublicPage(SongId,host);
            await WaitFor(()=>reader.PromptFor(SongId)==OfficialLyricsReader.Prompt.GuestWelcome,
                "The visible invitation was not left for the user.");
            var shown=ReaderField<WebView2>(reader,"view");
            Check(page.Visible&&await shown.CoreWebView2.ExecuteScriptAsync("window.welcomeClicks || 0")=="0",
                "the candidate leaves the visible reader untouched");
        }
    }

    static async Task Run(string directory) {
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(directory, "webview"));
        await browser.EnsureCoreWebView2Async(environment);
        browser.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        browser.CoreWebView2.WebResourceRequested += (sender, args) => {
            bool isSong = args.Request.Uri == SongUrl;
            byte[] bytes = Encoding.UTF8.GetBytes(isSong ? fixtureBody : "");
            args.Response = environment.CreateWebResourceResponse(new MemoryStream(bytes), isSong ? 200 : 403,
                "fixture", "Content-Type: text/html; charset=utf-8");
        };

        await Navigate(CardPage(true, false, false, false));
        Check(await Extract() == "null", "public collapsed card expands without returning a partial line");
        string expanded = await Extract();
        Check(Json.Deserialize<string>(expanded) == "visible opening\nvisible ending", "expanded card returns full visible text only");

        await Navigate(CardPage(false, false, false, false));
        Check(await Extract() == "\"\"", "private card is rejected");
        Check(await browser.CoreWebView2.ExecuteScriptAsync("document.querySelectorAll('section p button').length") == "1",
            "private card was not expanded");

        await Navigate(CardPage(true, true, false, false));
        Check(await Extract() == "null", "hidden card rejected");
        await Navigate(CardPage(true, false, true, false));
        Check(await Extract() == "null", "editable card rejected");
        await Navigate(CardPage(true, false, false, true));
        Check(await Extract() == "null", "ambiguous duplicate cards rejected");

        string opening = "visible opening</span>";
        await Navigate(CardPage(true, false, false, false).Replace(opening,
            "visible opening<span aria-hidden='true'>secret</span></span>"));
        Check(await Extract() == "null", "hidden descendant is not consumed");
        await Navigate(CardPage(true, false, false, false).Replace(opening,
            "visible opening<span contenteditable='true'>draft</span></span>"));
        Check(await Extract() == "null", "editable descendant is not consumed");

        await Navigate(CardPage(true, false, false, false).Replace("<button>Log in</button>", "<button>Account</button>"));
        Check(await Extract() == "2", "signed-in or unverified page is not read as guest");
        await Navigate(CardPage(true, false, false, false).Replace("<link rel='canonical' href='" + SongUrl + "'>", ""));
        Check(await Extract() == "null", "missing canonical song identity is rejected");
        await CheckWelcome(environment);
    }

    [STAThread]
    static void Main(string[] args) {
        Application.EnableVisualStyles();
        host = new Form {ShowInTaskbar = false, Opacity = 0, Width = 900, Height = 680};
        browser = new WebView2 {Dock = DockStyle.Fill};
        host.Controls.Add(browser);
        host.Shown += async delegate {
            try { await Run(args[0]); }
            catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
            finally { host.Close(); }
        };
        Application.Run(host);
    }
}
